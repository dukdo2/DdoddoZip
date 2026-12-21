namespace DdoddoZip.Core;

/// <summary>
/// Reads the numbered pieces of a split archive as the one file they were cut from: read-only and
/// seekable, so 7-Zip and the file name detection work on it like on any other archive.
/// </summary>
internal sealed class VolumeStream : Stream
{
    private readonly string[] _paths;
    private readonly long[] _starts; // offset of each piece in the whole; the last item is the total length
    private FileStream? _current;
    private int _currentIndex = -1;
    private long _position;

    public VolumeStream(IReadOnlyList<string> paths)
    {
        _paths = [.. paths];
        _starts = new long[_paths.Length + 1];
        for (int i = 0; i < _paths.Length; i++)
            _starts[i + 1] = _starts[i] + new FileInfo(_paths[i]).Length;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _starts[^1];

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Fills the whole buffer across piece borders; 7-Zip expects a short read only at the end.</summary>
    public override int Read(Span<byte> buffer)
    {
        int done = 0;
        while (done < buffer.Length && _position < Length)
        {
            var part = PartAt(_position);
            int want = (int)Math.Min(buffer.Length - done, _starts[part + 1] - _position);
            var file = Open(part);
            file.Position = _position - _starts[part];
            int n = file.Read(buffer.Slice(done, want));
            if (n == 0) break; // the piece shrank after it was opened
            done += n;
            _position += n;
        }
        return done;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => Length + offset,
        };
        if (target < 0) throw new IOException("Seek before the start of the archive.");
        return _position = target;
    }

    private int PartAt(long position)
    {
        int i = Math.Max(_currentIndex, 0);
        while (i > 0 && position < _starts[i]) i--;
        while (position >= _starts[i + 1]) i++;
        return i;
    }

    private FileStream Open(int part)
    {
        if (part == _currentIndex && _current is not null) return _current;
        _current?.Dispose();
        _current = null;
        _current = new FileStream(_paths[part], FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.RandomAccess);
        _currentIndex = part;
        return _current;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _current?.Dispose();
            _current = null;
        }
        base.Dispose(disposing);
    }
}
