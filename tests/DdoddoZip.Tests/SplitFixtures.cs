using System.IO.Compression;
using System.Text;

namespace DdoddoZip.Tests;

/// <summary>
/// Writes split ZIP and RAR sets byte by byte: 7z.dll can read them but cannot make them.
/// Only what the tests need (ZIP: deflate and ZipCrypto; RAR4/RAR5: stored files).
/// </summary>
internal static class SplitFixtures
{
    // ---- ZIP: "name.z01", "name.z02", ..., "name.zip" ------------------------------------

    /// <returns>Paths of the pieces in order; the last one is the ".zip".</returns>
    public static List<string> Zip(string zipPath, IReadOnlyList<(string Name, byte[] Data)> files, int pieceSize,
        Encoding? nameEncoding = null, string? password = null)
    {
        var disks = new List<MemoryStream> { new() };
        // Headers stay whole on one disk, file data runs across disks (what split ZIP tools do).
        (int Disk, int Offset) Header(byte[] bytes)
        {
            if (disks[^1].Length + bytes.Length > pieceSize) disks.Add(new MemoryStream());
            var at = (disks.Count - 1, (int)disks[^1].Length);
            disks[^1].Write(bytes);
            return at;
        }
        void Data(byte[] bytes)
        {
            for (int done = 0; done < bytes.Length;)
            {
                if (disks[^1].Length == pieceSize) disks.Add(new MemoryStream());
                int n = (int)Math.Min(bytes.Length - done, pieceSize - disks[^1].Length);
                disks[^1].Write(bytes, done, n);
                done += n;
            }
        }

        Header(Bytes(w => w.Write(0x08074b50u))); // marks the first disk of a split archive
        var central = new List<byte[]>();
        foreach (var (name, data) in files)
        {
            var nameBytes = (nameEncoding ?? Encoding.UTF8).GetBytes(name);
            ushort flags = (ushort)((nameEncoding is null ? 0x0800 : 0) | (password is null ? 0 : 1));
            uint crc = Crc32(data);
            var deflated = new MemoryStream();
            using (var z = new DeflateStream(deflated, CompressionLevel.Fastest, leaveOpen: true)) z.Write(data);
            var packed = password is null ? deflated.ToArray() : ZipCrypto(deflated.ToArray(), password, crc);
            ushort method = (ushort)(data.Length == 0 ? 0 : 8); // DeflateStream writes nothing for no input

            var (disk, offset) = Header(Bytes(w =>
            {
                w.Write(0x04034b50u); w.Write((ushort)20); w.Write(flags); w.Write(method);
                w.Write((ushort)0); w.Write((ushort)0x5921); // 2024-09-01
                w.Write(crc); w.Write(packed.Length); w.Write(data.Length);
                w.Write((ushort)nameBytes.Length); w.Write((ushort)0); w.Write(nameBytes);
            }));
            Data(packed);
            central.Add(Bytes(w =>
            {
                w.Write(0x02014b50u); w.Write((ushort)20); w.Write((ushort)20); w.Write(flags); w.Write(method);
                w.Write((ushort)0); w.Write((ushort)0x5921);
                w.Write(crc); w.Write(packed.Length); w.Write(data.Length);
                w.Write((ushort)nameBytes.Length); w.Write((ushort)0); w.Write((ushort)0);
                w.Write((ushort)disk); w.Write((ushort)0); w.Write(0x20u); w.Write(offset); w.Write(nameBytes);
            }));
        }

        var placed = central.Select(Header).ToList();
        int cdSize = central.Sum(c => c.Length);
        if (disks[^1].Length + 22 > pieceSize) disks.Add(new MemoryStream());
        int last = disks.Count - 1;
        Header(Bytes(w =>
        {
            w.Write(0x06054b50u); w.Write((ushort)last); w.Write((ushort)placed[0].Disk);
            w.Write((ushort)placed.Count(p => p.Disk == last)); w.Write((ushort)placed.Count);
            w.Write(cdSize); w.Write(placed[0].Offset); w.Write((ushort)0);
        }));

        var stem = zipPath[..^4];
        var paths = disks.Select((d, i) => i == last ? zipPath : $"{stem}.z{i + 1:D2}").ToList();
        for (int i = 0; i < disks.Count; i++) File.WriteAllBytes(paths[i], disks[i].ToArray());
        return paths;
    }

    private static byte[] ZipCrypto(byte[] plain, string password, uint crc)
    {
        uint k0 = 0x12345678, k1 = 0x23456789, k2 = 0x34567890;
        void Update(byte b)
        {
            k0 = CrcStep(k0, b);
            k1 = (k1 + (k0 & 0xFF)) * 134775813 + 1;
            k2 = CrcStep(k2, (byte)(k1 >> 24));
        }
        foreach (var b in Encoding.ASCII.GetBytes(password)) Update(b);

        var header = new byte[12];
        header[11] = (byte)(crc >> 24); // the password check byte
        var result = new byte[12 + plain.Length];
        for (int i = 0; i < result.Length; i++)
        {
            byte p = i < 12 ? header[i] : plain[i - 12];
            uint t = k2 | 2;
            result[i] = (byte)(p ^ (byte)((t * (t ^ 1)) >> 8));
            Update(p);
        }
        return result;
    }

    // ---- RAR: "name.part1.rar", ... or the old "name.rar", "name.r00", ... -----------------

    /// <summary>RAR 5 volumes of at most <paramref name="pieceData"/> file bytes each.</summary>
    public static List<string> Rar5(string stem, IReadOnlyList<(string Name, byte[] Data)> files, int pieceData)
    {
        var volumes = Plan(files, pieceData);
        var paths = new List<string>();
        for (int v = 0; v < volumes.Count; v++)
        {
            var bytes = new MemoryStream();
            bytes.Write([0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00]);
            void Block(Action<BinaryWriter> body)
            {
                var content = Bytes(body);
                var sized = Bytes(w => { VInt(w, (ulong)content.Length); w.Write(content); });
                bytes.Write(BitConverter.GetBytes(Crc32(sized)));
                bytes.Write(sized);
            }
            Block(w => // main header
            {
                VInt(w, 1); VInt(w, 0);
                VInt(w, v == 0 ? 1u : 3u); // volume; later ones also carry their number
                if (v > 0) VInt(w, (ulong)v);
            });
            foreach (var chunk in volumes[v])
            {
                Block(w =>
                {
                    VInt(w, 2);
                    VInt(w, (ulong)(2 | (chunk.Before ? 8 : 0) | (chunk.After ? 16 : 0)));
                    VInt(w, (ulong)chunk.Part.Length);
                    VInt(w, 4); // has CRC32
                    VInt(w, (ulong)chunk.Whole.Length); VInt(w, 0x20);
                    w.Write(Crc32(chunk.After ? chunk.Part : chunk.Whole));
                    VInt(w, 0); VInt(w, 0); // stored, made on Windows
                    var name = Encoding.UTF8.GetBytes(chunk.Name.Replace('\\', '/'));
                    VInt(w, (ulong)name.Length); w.Write(name);
                });
                bytes.Write(chunk.Part);
            }
            Block(w => { VInt(w, 5); VInt(w, 0); VInt(w, v < volumes.Count - 1 ? 1u : 0u); });

            var path = $"{stem}.part{v + 1}.rar";
            File.WriteAllBytes(path, bytes.ToArray());
            paths.Add(path);
        }
        return paths;
    }

    /// <summary>RAR 4 volumes (ASCII names). <paramref name="oldNames"/>: ".rar", ".r00", ".r01"...</summary>
    public static List<string> Rar4(string stem, IReadOnlyList<(string Name, byte[] Data)> files, int pieceData,
        bool oldNames = false)
    {
        var volumes = Plan(files, pieceData);
        var paths = new List<string>();
        for (int v = 0; v < volumes.Count; v++)
        {
            var bytes = new MemoryStream();
            bytes.Write([0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00]);
            void Block(byte type, int flags, byte[] body)
            {
                var head = Bytes(w => { w.Write(type); w.Write((ushort)flags); w.Write((ushort)(7 + body.Length)); w.Write(body); });
                bytes.Write(BitConverter.GetBytes((ushort)Crc32(head)));
                bytes.Write(head);
            }
            Block(0x73, 0x0001 | (oldNames ? 0 : 0x0010) | (v == 0 ? 0x0100 : 0), new byte[6]);
            foreach (var chunk in volumes[v])
            {
                var name = Encoding.ASCII.GetBytes(chunk.Name);
                Block(0x74, 0x8000 | (chunk.Before ? 1 : 0) | (chunk.After ? 2 : 0), Bytes(w =>
                {
                    w.Write(chunk.Part.Length); w.Write(chunk.Whole.Length); w.Write((byte)2);
                    w.Write(Crc32(chunk.After ? chunk.Part : chunk.Whole));
                    w.Write(0x59210000u); w.Write((byte)20); w.Write((byte)0x30); // stored
                    w.Write((ushort)name.Length); w.Write(0x20u); w.Write(name);
                }));
                bytes.Write(chunk.Part);
            }
            Block(0x7B, 0x4000 | (v < volumes.Count - 1 ? 1 : 0), []);

            var path = !oldNames ? $"{stem}.part{v + 1}.rar" : v == 0 ? $"{stem}.rar" : $"{stem}.r{v - 1:D2}";
            File.WriteAllBytes(path, bytes.ToArray());
            paths.Add(path);
        }
        return paths;
    }

    private sealed record Chunk(string Name, byte[] Whole, byte[] Part, bool Before, bool After);

    /// <summary>Which bytes of which file go into each volume.</summary>
    private static List<List<Chunk>> Plan(IReadOnlyList<(string Name, byte[] Data)> files, int pieceData)
    {
        var volumes = new List<List<Chunk>> { new() };
        int room = pieceData;
        foreach (var (name, data) in files)
        {
            int done = 0;
            do
            {
                if (room == 0) { volumes.Add([]); room = pieceData; }
                int n = Math.Min(room, data.Length - done);
                volumes[^1].Add(new Chunk(name, data, data[done..(done + n)], done > 0, done + n < data.Length));
                done += n;
                room -= n;
            } while (done < data.Length);
        }
        return volumes;
    }

    // ---- shared --------------------------------------------------------------------------

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream)) write(writer);
        return stream.ToArray();
    }

    private static void VInt(BinaryWriter w, ulong value)
    {
        for (; value >= 0x80; value >>= 7) w.Write((byte)(value | 0x80));
        w.Write((byte)value);
    }

    private static uint CrcStep(uint crc, byte b)
    {
        crc ^= b;
        for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xEDB88320u & (0u - (crc & 1)));
        return crc;
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var b in data) crc = CrcStep(crc, b);
        return ~crc;
    }
}
