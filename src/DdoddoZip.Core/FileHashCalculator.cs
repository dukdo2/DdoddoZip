using System.Security.Cryptography;

namespace DdoddoZip.Core;

/// <summary>SHA-256 and MD5 of one file, both as lowercase hex.</summary>
public readonly record struct FileHashes(string Sha256, string Md5, long Length);

/// <summary>
/// Stream based SHA-256 / MD5 calculation and a forgiving comparison of hex strings.
/// MD5 is offered only because download pages still publish it as a checksum; it is not used for security.
/// </summary>
public static class FileHashCalculator
{
    private const int BufferSize = 1024 * 1024;

    /// <summary>Reads the stream once and returns both hashes. Cancellable between reads.</summary>
    public static async Task<FileHashes> ComputeAsync(
        Stream stream, IProgress<long>? progress = null, CancellationToken cancellationToken = default)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var buffer = new byte[BufferSize];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            md5.AppendData(buffer, 0, read);
            total += read;
            progress?.Report(total);
        }
        return new FileHashes(
            Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant(),
            Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant(),
            total);
    }

    /// <summary>Synchronous convenience wrapper over <see cref="ComputeAsync"/>.</summary>
    public static FileHashes Compute(Stream stream, CancellationToken cancellationToken = default) =>
        ComputeAsync(stream, null, cancellationToken).GetAwaiter().GetResult();

    /// <summary>
    /// Removes spaces, hyphens, colons and a leading "0x" so that "AB-CD ef", "ab:cd:ef" and "abcdef"
    /// all read the same. Letters are lowercased.
    /// </summary>
    public static string Normalize(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return "";
        var sb = new System.Text.StringBuilder(hex.Length);
        foreach (var c in hex)
        {
            if (char.IsWhiteSpace(c) || c == '-' || c == ':' || c == '_') continue;
            sb.Append(char.ToLowerInvariant(c));
        }
        if (sb.Length > 2 && sb[0] == '0' && sb[1] == 'x') sb.Remove(0, 2);
        return sb.ToString();
    }

    /// <summary>True when both are non-empty and equal after <see cref="Normalize"/>.</summary>
    public static bool CompareHex(string? actual, string? expected)
    {
        var a = Normalize(actual);
        var e = Normalize(expected);
        return a.Length > 0 && a.Length == e.Length && string.Equals(a, e, StringComparison.Ordinal);
    }
}
