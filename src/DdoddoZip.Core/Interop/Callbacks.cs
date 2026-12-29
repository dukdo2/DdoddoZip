using System.Runtime.InteropServices;

namespace DdoddoZip.Core.Interop;

/// <summary>
/// Answers 7-Zip while it opens an archive: the password (7Z with encrypted file names) and, when
/// <c>volumeBasePath</c> is given, the other pieces of a split ZIP or RAR from the same folder.
/// 7-Zip keeps reading those pieces while the archive is open, so dispose only after closing it.
/// </summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class OpenCallback(
    string archivePath,
    string? password,
    bool previousWasWrong,
    IArchiveInteraction? interaction,
    CancellationToken ct,
    string? volumeBasePath = null) : IArchiveOpenCallback, IArchiveOpenVolumeCallback, ICryptoGetTextPassword, IDisposable
{
    private readonly List<InStreamWrapper> _volumes = [];
    private readonly List<string> _missing = [];
    private readonly Dictionary<string, long> _opened = new(StringComparer.OrdinalIgnoreCase); // path → size
    private Exception? _volumeError;

    public string? Password { get; private set; } = password;
    public bool PasswordRequested { get; private set; }
    public bool UserCancelled { get; private set; }

    /// <summary>Pieces 7-Zip asked for that are not in the folder.</summary>
    public IReadOnlyList<string> MissingVolumes => _missing;

    /// <summary>Size of the further pieces 7-Zip opened, without the base file.</summary>
    public long VolumeBytes => _opened.Sum(p => p.Value);

    /// <summary>A piece that is there but could not be opened or read.</summary>
    public Exception? VolumeError => _volumeError ?? _volumes.Select(v => v.Error).FirstOrDefault(e => e is not null);

    public int GetProperty(ItemPropId propId, ref PropVariant value)
    {
        value = default; // "unknown" unless filled below
        if (volumeBasePath is null)
            return HResult.S_OK;
        try
        {
            var file = new FileInfo(volumeBasePath);
            value = propId switch
            {
                ItemPropId.Name => PropVariant.FromString(file.Name),
                ItemPropId.IsDir => PropVariant.FromBool(false),
                ItemPropId.Size => PropVariant.FromUInt64((ulong)file.Length),
                ItemPropId.Attrib => PropVariant.FromUInt32((uint)file.Attributes),
                ItemPropId.CTime => PropVariant.FromFileTime(file.CreationTimeUtc),
                ItemPropId.ATime => PropVariant.FromFileTime(file.LastAccessTimeUtc),
                ItemPropId.MTime => PropVariant.FromFileTime(file.LastWriteTimeUtc),
                _ => default,
            };
            return HResult.S_OK;
        }
        catch (Exception e)
        {
            _volumeError = e;
            return HResult.E_FAIL;
        }
    }

    public int GetStream(string name, out IInStream? inStream)
    {
        inStream = null;
        if (ct.IsCancellationRequested)
            return HResult.E_ABORT;
        try
        {
            if (VolumePath(name) is not { } path)
                return HResult.S_FALSE;
            var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.RandomAccess);
            var volume = new InStreamWrapper(file);
            _volumes.Add(volume);
            if (!path.Equals(Path.GetFullPath(volumeBasePath!), StringComparison.OrdinalIgnoreCase))
                _opened[path] = file.Length;
            inStream = volume;
            return HResult.S_OK;
        }
        catch (FileNotFoundException)
        {
            if (!_missing.Contains(name, StringComparer.OrdinalIgnoreCase))
                _missing.Add(name);
            return HResult.S_FALSE;
        }
        catch (Exception e)
        {
            _volumeError = e;
            return HResult.E_FAIL;
        }
    }

    /// <summary>
    /// Full path of a piece next to the base file, or null when the name points anywhere else.
    /// Some formats store the next piece's name inside the archive, so it is not trusted.
    /// </summary>
    private string? VolumePath(string name)
    {
        if (volumeBasePath is null || string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null; // separators and ':' (drive letters, NTFS streams) are invalid name characters
        if (name[^1] is '.' or ' ')
            return null; // "..", "." and names Windows would silently shorten
        var folder = Path.GetDirectoryName(Path.GetFullPath(volumeBasePath))!;
        var full = Path.GetFullPath(Path.Combine(folder, name)); // device names ("NUL") resolve elsewhere
        return string.Equals(Path.GetDirectoryName(full), folder, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    public void Dispose()
    {
        foreach (var volume in _volumes)
            volume.Dispose();
        _volumes.Clear();
    }

    public int SetTotal(IntPtr files, IntPtr bytes) => HResult.S_OK;

    public int SetCompleted(IntPtr files, IntPtr bytes) =>
        ct.IsCancellationRequested ? HResult.E_ABORT : HResult.S_OK;

    public int CryptoGetTextPassword(out IntPtr password)
    {
        PasswordRequested = true;
        password = IntPtr.Zero;
        try
        {
            if (Password is null || previousWasWrong)
            {
                var answer = interaction?.AskPassword(archivePath, previousWasWrong);
                if (answer is null)
                {
                    UserCancelled = true;
                    return HResult.E_ABORT;
                }
                Password = answer;
                previousWasWrong = false;
            }
            password = Marshal.StringToBSTR(Password);
            return HResult.S_OK;
        }
        catch
        {
            return HResult.E_FAIL;
        }
    }
}

/// <summary>Receives extracted data from 7-Zip and writes it to disk safely.</summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class ExtractCallback : IArchiveExtractCallback, ICryptoGetTextPassword
{
    private enum ItemState { None, Directory, Writing, Skipped, Failed, Testing }

    private readonly string _archivePath;
    private readonly IReadOnlyDictionary<uint, (ArchiveEntry Entry, string FullPath)> _plan;
    private readonly bool _testMode;
    private readonly OverwriteMode _overwriteMode;
    private readonly IArchiveInteraction? _interaction;
    private readonly IProgress<ArchiveProgress>? _progress;
    private readonly CancellationToken _ct;
    private readonly ExtractResult _result;

    private OverwriteChoice? _rememberedChoice;
    private ulong _total;
    private ulong _completed;
    private string? _currentName;

    private ItemState _state;
    private uint _currentIndex;
    private string? _currentPath;
    private ArchiveEntry? _currentEntry;
    private FileStream? _file;
    private OutStreamWrapper? _out;
    // Folders already made in this run: skips a disk call per file in big archives.
    private readonly HashSet<string> _createdDirs = new(StringComparer.OrdinalIgnoreCase);
    private BackgroundWriter? _writer; // made on first use: tests and big files never need it
    private SpillStream? _spill;

    public string? Password { get; private set; }
    public bool PasswordWasAsked { get; private set; }
    public bool UserCancelled { get; private set; }
    public Exception? FatalError { get; private set; }
    public List<uint> WrongPasswordIndices { get; } = [];
    public List<(string FullPath, DateTime Modified)> Directories { get; } = [];

    public ExtractCallback(
        string archivePath,
        IReadOnlyDictionary<uint, (ArchiveEntry, string)> plan,
        bool testMode,
        OverwriteMode overwriteMode,
        string? password,
        IArchiveInteraction? interaction,
        IProgress<ArchiveProgress>? progress,
        ExtractResult result,
        CancellationToken ct)
    {
        _archivePath = archivePath;
        _plan = plan;
        _testMode = testMode;
        _overwriteMode = overwriteMode;
        Password = password;
        _interaction = interaction;
        _progress = progress;
        _result = result;
        _ct = ct;
    }

    public int SetTotal(ulong total)
    {
        _total = total;
        return HResult.S_OK;
    }

    public int SetCompleted(IntPtr completeValue)
    {
        if (completeValue != IntPtr.Zero)
            _completed = (ulong)Marshal.ReadInt64(completeValue);
        _progress?.Report(new ArchiveProgress(_completed, _total, _currentName));
        return _ct.IsCancellationRequested ? HResult.E_ABORT : HResult.S_OK;
    }

    public int GetStream(uint index, out ISequentialOutStream? outStream, AskMode askExtractMode)
    {
        outStream = null;
        _state = ItemState.None;
        _currentIndex = index;
        _currentPath = null;
        _currentEntry = null;

        if (!_plan.TryGetValue(index, out var item))
            return HResult.S_OK;

        _currentEntry = item.Entry;
        _currentName = item.Entry.Path;

        if (_testMode || askExtractMode != AskMode.Extract)
        {
            _state = askExtractMode == AskMode.Test ? ItemState.Testing : ItemState.None;
            return HResult.S_OK;
        }

        try
        {
            var full = item.FullPath;
            if (item.Entry.IsDirectory)
            {
                if (_createdDirs.Add(full))
                    Directory.CreateDirectory(full);
                if (item.Entry.Modified is { } dirTime)
                    Directories.Add((full, dirTime));
                _state = ItemState.Directory;
                return HResult.S_OK;
            }

            var parent = Path.GetDirectoryName(full)!;
            if (_createdDirs.Add(parent))
                Directory.CreateDirectory(parent);

            if (_writer?.DiskFull is { } diskFull)
            {
                FatalError = new ArchiveException(ArchiveErrorKind.Io,
                    CoreStrings.S("Core_WriteFailDisk", diskFull.Message), diskFull);
                return HResult.E_FAIL;
            }

            _writer?.WaitFor(full); // same name twice in one archive: let the first copy land
            if (Path.Exists(full))
            {
                switch (DecideOverwrite(full, item.Entry))
                {
                    case OverwriteChoice.Skip:
                        _state = ItemState.Skipped;
                        _result.Skipped++;
                        return HResult.S_OK;
                    case OverwriteChoice.Rename:
                        _writer?.WaitIdle(); // names still in the queue are not on disk yet
                        full = NamePolicy.GetUniqueFilePath(full);
                        break;
                    case OverwriteChoice.Cancel:
                        UserCancelled = true;
                        return HResult.E_ABORT;
                    case OverwriteChoice.Overwrite:
                        if (Directory.Exists(full))
                        {
                            Fail(item.Entry.Path, ArchiveErrorKind.Io, CoreStrings.S("Core_FolderSameName"));
                            return HResult.S_OK;
                        }
                        var attr = File.GetAttributes(full);
                        if ((attr & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
                            File.SetAttributes(full, FileAttributes.Normal);
                        break;
                }
            }

            if (item.Entry.Size is > 0 and <= (ulong)BackgroundWriter.SmallFileLimit)
            {
                // Small file: decode into memory, BackgroundWriter creates it on disk. The size comes
                // from the archive and can be a lie, so the buffer moves to disk if it grows past the limit.
                _spill = new SpillStream(full, BackgroundWriter.SmallFileLimit);
                _out = new OutStreamWrapper(_spill);
            }
            else
            {
                _file = new FileStream(full, new FileStreamOptions
                {
                    Mode = FileMode.Create,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = 1 << 16,
                    // Reserve the space up front for big files (less fragmentation, early "disk full").
                    PreallocationSize = item.Entry.Size >= (1 << 20) ? (long)item.Entry.Size : 0,
                });
                _out = new OutStreamWrapper(_file);
            }
            _currentPath = full;
            _state = ItemState.Writing;
            outStream = _out;
            return HResult.S_OK;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail(item.Entry.Path, ArchiveErrorKind.Io, e.Message);
            return HResult.S_OK; // keep going with the other files
        }
        catch (Exception e)
        {
            FatalError = e;
            return HResult.E_FAIL;
        }
    }

    private OverwriteChoice DecideOverwrite(string existing, ArchiveEntry entry)
    {
        if (_rememberedChoice is { } remembered)
            return remembered;

        switch (_overwriteMode)
        {
            case OverwriteMode.Overwrite: return OverwriteChoice.Overwrite;
            case OverwriteMode.Skip: return OverwriteChoice.Skip;
            case OverwriteMode.Rename: return OverwriteChoice.Rename;
        }

        if (_interaction is null)
            return OverwriteChoice.Skip;

        var info = new FileInfo(existing);
        var decision = _interaction.AskOverwrite(new OverwriteRequest(
            existing,
            info.Exists ? info.Length : 0,
            info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue,
            entry.Size,
            entry.Modified));
        if (decision.ApplyToAll && decision.Choice != OverwriteChoice.Cancel)
            _rememberedChoice = decision.Choice;
        return decision.Choice;
    }

    public int PrepareOperation(AskMode askExtractMode) => HResult.S_OK;

    public int SetOperationResult(OperationResult result)
    {
        var entry = _currentEntry;
        var path = _currentPath;
        var state = _state;
        var file = _file;
        _file = null;
        var spill = _spill;
        _spill = null;
        Exception? writeError = _out?.Error;

        try
        {
            if (spill is not null)
            {
                if (spill.File is { } spilled)
                    file = spilled; // grew past the limit: already on disk, finish it like a big file
                else if (writeError is null && result == OperationResult.Ok && entry is not null && path is not null)
                    (_writer ??= new BackgroundWriter()).Write(path, entry, spill.TakeMemory()); // the writer disposes it
                else
                    spill.Dispose();
            }
            bool onDisk = file is not null; // only then is there a half-written file to remove on failure
            if (file is not null)
            {
                if (writeError is null && result == OperationResult.Ok && entry is not null && path is not null)
                {
                    try { file.Flush(); } // write errors (disk full) show up here
                    catch (IOException e) { writeError = e; }
                    if (writeError is null)
                        SetTime(file, entry);
                }
                try { file.Dispose(); }
                catch (IOException e) { if (result == OperationResult.Ok) writeError ??= e; }
                if (writeError is null && result == OperationResult.Ok && path is not null && entry is not null)
                    ApplyAttributes(path, entry);
            }

            if (entry is null || state is ItemState.Skipped or ItemState.Failed or ItemState.None)
                return HResult.S_OK;

            if (writeError is not null)
            {
                if (onDisk) TryDelete(path);
                FatalError = new ArchiveException(ArchiveErrorKind.Io,
                    CoreStrings.S("Core_WriteFailDisk", writeError.Message), writeError);
                return HResult.E_FAIL;
            }

            if (result == OperationResult.Ok)
            {
                if (state == ItemState.Writing && path is not null)
                    _result.FilesWritten++;
                else if (state == ItemState.Testing && !entry.IsDirectory)
                {
                    _result.FilesTested++;
                }
                return HResult.S_OK;
            }

            if (state == ItemState.Writing && onDisk)
                TryDelete(path);

            bool maybePassword = entry.IsEncrypted &&
                result is OperationResult.WrongPassword or OperationResult.DataError or OperationResult.CrcError;
            if (maybePassword)
            {
                WrongPasswordIndices.Add(_currentIndex);
                Fail(entry.Path, ArchiveErrorKind.WrongPassword, CoreStrings.S("Core_WrongPassword"));
            }
            else
            {
                Fail(entry.Path, MapKind(result), Describe(result));
            }
            return HResult.S_OK;
        }
        finally
        {
            _out = null;
            _state = ItemState.None;
        }
    }

    public int CryptoGetTextPassword(out IntPtr password)
    {
        password = IntPtr.Zero;
        try
        {
            if (Password is null)
            {
                PasswordWasAsked = true;
                var answer = _interaction?.AskPassword(_archivePath, false);
                if (answer is null)
                {
                    UserCancelled = true;
                    return HResult.E_ABORT;
                }
                Password = answer;
            }
            password = Marshal.StringToBSTR(Password);
            return HResult.S_OK;
        }
        catch (Exception e)
        {
            FatalError = e;
            return HResult.E_FAIL;
        }
    }

    private void Fail(string path, ArchiveErrorKind kind, string message)
    {
        _state = ItemState.Failed;
        _result.Failures.Add(new ItemFailure(path, kind, message));
    }

    /// <summary>
    /// Waits until every written file is closed. Call once after IInArchive.Extract returns,
    /// also when it failed, before touching the output folder again.
    /// </summary>
    public void FinishWrites()
    {
        try { _file?.Dispose(); } catch (IOException) { }
        _file = null;
        _spill?.Dispose();
        _spill = null;
        if (_writer is null) return;
        foreach (var (entry, error) in _writer.Finish())
        {
            _result.FilesWritten--;
            _result.Failures.Add(new ItemFailure(entry.Path, ArchiveErrorKind.Io, error.Message));
        }
        if (_writer.DiskFull is { } full && FatalError is null)
            FatalError = new ArchiveException(ArchiveErrorKind.Io,
                CoreStrings.S("Core_WriteFailDisk", full.Message), full);
    }

    /// <summary>
    /// Sets the modified time through the open handle (after Flush, so no later write changes it).
    /// Reopening the file by path after closing it waited for the antivirus scan each time.
    /// </summary>
    private static void SetTime(FileStream file, ArchiveEntry entry)
    {
        if (entry.Modified is not { } m) return;
        try { File.SetLastWriteTimeUtc(file.SafeFileHandle, m); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    internal static void ApplyAttributes(string path, ArchiveEntry entry)
    {
        try
        {
            // Keep only read-only and hidden (new files already have "archive"); never "system".
            var attr = (FileAttributes)(entry.Attributes & 0x03);
            if (attr != 0 && (entry.Attributes & 0x8000) == 0) // 0x8000: unix permissions in high bits
                File.SetAttributes(path, attr);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Attributes are best effort.
        }
    }

    private static void TryDelete(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static ArchiveErrorKind MapKind(OperationResult r) => r switch
    {
        OperationResult.UnsupportedMethod => ArchiveErrorKind.Unsupported,
        OperationResult.WrongPassword => ArchiveErrorKind.WrongPassword,
        _ => ArchiveErrorKind.Corrupted,
    };

    private static string Describe(OperationResult r) => r switch
    {
        OperationResult.UnsupportedMethod => CoreStrings.S("Core_UnsupportedMethod"),
        OperationResult.DataError => CoreStrings.S("Core_DataError"),
        OperationResult.CrcError => CoreStrings.S("Core_CrcError"),
        OperationResult.Unavailable => CoreStrings.S("Core_Unavailable"),
        OperationResult.UnexpectedEnd => CoreStrings.S("Core_UnexpectedEnd"),
        OperationResult.DataAfterEnd => CoreStrings.S("Core_DataAfterEnd"),
        OperationResult.IsNotArc => CoreStrings.S("Core_IsNotArc"),
        OperationResult.HeadersError => CoreStrings.S("Core_HeadersError"),
        OperationResult.WrongPassword => CoreStrings.S("Core_WrongPassword"),
        _ => CoreStrings.S("Core_UnknownError", (int)r),
    };
}

internal sealed record UpdateItem(
    string? SourcePath,
    string ArchivePath,
    bool IsDirectory,
    ulong Size,
    FileAttributes Attributes,
    DateTime CreatedUtc,
    DateTime ModifiedUtc,
    DateTime AccessedUtc);

/// <summary>Feeds files to 7-Zip when creating an archive.</summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class UpdateCallback(
    IReadOnlyList<UpdateItem> items,
    string? password,
    IProgress<ArchiveProgress>? progress,
    CancellationToken ct) : IArchiveUpdateCallback, ICryptoGetTextPassword2
{
    private readonly object _lock = new();
    private readonly List<InStreamWrapper> _open = [];
    private ulong _total;
    private string? _currentName;

    public Exception? FatalError { get; private set; }

    /// <summary>
    /// Closes every file still open and reports read errors. ZIP compresses several files on
    /// worker threads at once, so streams cannot be closed one by one in SetOperationResult.
    /// </summary>
    public void Complete()
    {
        lock (_lock)
        {
            foreach (var s in _open)
            {
                try
                {
                    if (s.Error is { } readError)
                        FatalError ??= new ArchiveException(ArchiveErrorKind.Io, CoreStrings.S("Core_ReadError", readError.Message), readError);
                }
                finally
                {
                    s.Dispose(); // one failing handle must not leak the others
                }
            }
            _open.Clear();
        }
    }

    /// <summary>Source streams handed to the engine and not yet closed (for tests).</summary>
    internal int OpenStreamCount { get { lock (_lock) return _open.Count; } }

    public int SetTotal(ulong total)
    {
        _total = total;
        return HResult.S_OK;
    }

    public int SetCompleted(IntPtr completeValue)
    {
        ulong done = completeValue == IntPtr.Zero ? 0 : (ulong)Marshal.ReadInt64(completeValue);
        progress?.Report(new ArchiveProgress(done, _total, _currentName));
        return ct.IsCancellationRequested ? HResult.E_ABORT : HResult.S_OK;
    }

    public int GetUpdateItemInfo(uint index, out int newData, out int newProps, out uint indexInArchive)
    {
        newData = 1;
        newProps = 1;
        indexInArchive = uint.MaxValue;
        return HResult.S_OK;
    }

    public int GetProperty(uint index, ItemPropId propId, IntPtr value)
    {
        try
        {
            var item = items[(int)index];
            var pv = propId switch
            {
                ItemPropId.Path => PropVariant.FromString(item.ArchivePath),
                ItemPropId.IsDir => PropVariant.FromBool(item.IsDirectory),
                ItemPropId.Size => PropVariant.FromUInt64(item.Size),
                ItemPropId.Attrib => PropVariant.FromUInt32((uint)item.Attributes),
                ItemPropId.MTime => PropVariant.FromFileTime(item.ModifiedUtc),
                ItemPropId.CTime => PropVariant.FromFileTime(item.CreatedUtc),
                ItemPropId.ATime => PropVariant.FromFileTime(item.AccessedUtc),
                ItemPropId.IsAnti => PropVariant.FromBool(false),
                _ => default,
            };
            Marshal.StructureToPtr(pv, value, false);
            return HResult.S_OK;
        }
        catch (Exception e)
        {
            FatalError = e;
            return HResult.E_FAIL;
        }
    }

    public int GetStream(uint index, out ISequentialInStream? inStream)
    {
        inStream = null;
        var item = items[(int)index];
        _currentName = item.ArchivePath;
        if (item.IsDirectory || item.SourcePath is null)
            return HResult.S_OK;
        try
        {
            var source = item.SourcePath;
            var wrapper = new InStreamWrapper(() => new FileStream(source, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan));
            lock (_lock) _open.Add(wrapper);
            inStream = wrapper;
            return HResult.S_OK;
        }
        catch (Exception e)
        {
            FatalError = new ArchiveException(ArchiveErrorKind.Io,
                CoreStrings.S("Core_ReadFailInUse", item.SourcePath), e);
            return HResult.E_FAIL;
        }
    }

    // Streams are deliberately not closed here: SetOperationResult carries no item index, and
    // ZIP worker threads finish items out of order and may seek back to re-read a file. The
    // wrapper already releases its file handle at end of data; Complete() closes the rest.
    public int SetOperationResult(OperationResult result) => HResult.S_OK;

    public int CryptoGetTextPassword2(out int passwordIsDefined, out IntPtr pw)
    {
        passwordIsDefined = password is null ? 0 : 1;
        pw = Marshal.StringToBSTR(password ?? "");
        return HResult.S_OK;
    }
}
