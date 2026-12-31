using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Media;
using DdoddoZip.App.Services;
using DdoddoZip.Core;

namespace DdoddoZip.App.ViewModels;

public abstract class Bindable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>A folder inside the archive (left tree). Folders without their own entry are created on the fly.</summary>
public sealed class FolderNode : Bindable
{
    private bool _isExpanded;
    private bool _isSelected;

    public FolderNode(string name, string path, FolderNode? parent)
    {
        Name = name;
        Path = path;
        Parent = parent;
    }

    public string Name { get; }

    /// <summary>Path inside the archive ("" for the root).</summary>
    public string Path { get; }

    public FolderNode? Parent { get; }
    public ObservableCollection<FolderNode> Children { get; } = [];
    public List<ArchiveEntry> Files { get; } = [];
    public ArchiveEntry? Entry { get; set; }
    public ImageSource? Icon { get; set; }

    /// <summary>Uncompressed size of everything below this folder (its own entry, files and sub-folders). Filled by <see cref="Build"/>.</summary>
    public ulong TotalSize { get; private set; }

    /// <summary>Number of files (not folders) below this folder. Filled by <see cref="Build"/>.</summary>
    public int TotalFileCount { get; private set; }

    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public IEnumerable<FolderNode> SelfAndDescendants()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var d in c.SelfAndDescendants())
                yield return d;
    }

    /// <summary>The folder's own entry, every sub-folder entry and every file below it (what dragging this folder out extracts).</summary>
    public List<ArchiveEntry> CollectEntries()
    {
        var list = new List<ArchiveEntry>();
        foreach (var n in SelfAndDescendants())
        {
            if (n.Entry is not null) list.Add(n.Entry);
            list.AddRange(n.Files);
        }
        return list;
    }

    public static FolderNode Build(string archiveName, IReadOnlyList<ArchiveEntry> entries, ImageSource? folderIcon)
    {
        var root = new FolderNode(archiveName, "", null) { Icon = folderIcon, IsExpanded = true };
        var map = new Dictionary<string, FolderNode>(StringComparer.OrdinalIgnoreCase) { [""] = root };

        FolderNode GetFolder(string path)
        {
            if (map.TryGetValue(path, out var node)) return node;
            var cut = path.LastIndexOf('\\');
            var parent = GetFolder(cut < 0 ? "" : path[..cut]);
            node = new FolderNode(cut < 0 ? path : path[(cut + 1)..], path, parent) { Icon = folderIcon };
            parent.Children.Add(node);
            map[path] = node;
            return node;
        }

        foreach (var e in entries)
        {
            if (e.IsDirectory)
            {
                GetFolder(e.Path).Entry = e;
            }
            else
            {
                var cut = e.Path.LastIndexOf('\\');
                GetFolder(cut < 0 ? "" : e.Path[..cut]).Files.Add(e);
            }
        }

        foreach (var n in map.Values)
        {
            var sorted = n.Children.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            n.Children.Clear();
            foreach (var c in sorted) n.Children.Add(c);
        }
        root.Accumulate();
        return root;
    }

    // Post-order totals, so selecting a folder never has to walk its subtree again.
    private void Accumulate()
    {
        ulong size = Entry?.Size ?? 0;
        int count = 0;
        foreach (var f in Files)
        {
            size += f.Size;
            if (!f.IsDirectory) count++;
        }
        foreach (var c in Children)
        {
            c.Accumulate();
            size += c.TotalSize;
            count += c.TotalFileCount;
        }
        TotalSize = size;
        TotalFileCount = count;
    }
}

/// <summary>One match of a search over the whole archive: a folder or a file.</summary>
/// <param name="Location">Path of the folder that holds it ("" for the top level).</param>
public readonly record struct SearchHit(FolderNode? Folder, ArchiveEntry? Entry, string Location);

/// <summary>Search over every folder and file of an archive (Ctrl+F). Names only, no UI.</summary>
public static class ArchiveSearch
{
    /// <summary>
    /// A matcher for one query, ignoring case. With "*" or "?" the whole name must fit the pattern
    /// ("*.pdf"); otherwise the query may appear anywhere in the name. A blank query matches nothing.
    /// </summary>
    public static Func<string, bool> Matcher(string query)
    {
        var q = Composed(query.Trim());
        if (q.Length == 0) return static _ => false;
        if (q.AsSpan().IndexOfAny('*', '?') >= 0)
            return name => FileSystemName.MatchesSimpleExpression(q, Composed(name), ignoreCase: true);
        return name => Composed(name).Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Every match below <paramref name="root"/> (never the root itself). The list's count is the number found.</summary>
    public static List<SearchHit> Find(FolderNode root, string query)
    {
        var matches = Matcher(query);
        var hits = new List<SearchHit>();
        if (string.IsNullOrWhiteSpace(query)) return hits;
        foreach (var folder in root.SelfAndDescendants())
        {
            if (folder.Parent is { } parent && matches(folder.Name))
                hits.Add(new SearchHit(folder, folder.Entry, parent.Path));
            foreach (var file in folder.Files)
                if (matches(file.Name))
                    hits.Add(new SearchHit(null, file, folder.Path));
        }
        return hits;
    }

    /// <summary>
    /// The deepest folder that holds all the given items (paths inside the archive), "" for the top
    /// level. Extracting search results from here keeps same-named files of different folders apart.
    /// </summary>
    public static string CommonBaseFolder(IEnumerable<string> itemPaths)
    {
        string[]? common = null;
        int length = 0;
        foreach (var path in itemPaths)
        {
            var parts = path.Split('\\');
            var folders = parts.Length - 1;
            if (common is null)
            {
                common = parts;
                length = folders;
                continue;
            }
            int same = 0;
            while (same < length && same < folders && common[same].Equals(parts[same], StringComparison.OrdinalIgnoreCase))
                same++;
            length = same;
        }
        return common is null ? "" : string.Join('\\', common, 0, length);
    }

    // ZIPs made on macOS store Korean names decomposed (NFD); what people type is composed (NFC).
    private static string Composed(string s)
    {
        if (Ascii.IsValid(s)) return s;
        try { return s.IsNormalized() ? s : s.Normalize(); }
        catch (ArgumentException) { return s; } // unpaired surrogate in a broken name
    }
}

/// <summary>One row of the right-hand list: a folder or a file.</summary>
public sealed class ItemRow
{
    /// <summary>Folder that holds the item; shown only in search results.</summary>
    public string Location { get; init; } = "";

    public required string Name { get; init; }
    public required bool IsFolder { get; init; }
    public ImageSource? Icon { get; init; }
    public string TypeName { get; init; } = "";
    public ulong? Size { get; init; }
    public ulong? PackedSize { get; init; }
    public DateTime? Modified { get; init; }
    public bool IsEncrypted { get; init; }
    public FolderNode? Folder { get; init; }
    public ArchiveEntry? Entry { get; init; }

    public string SizeText => Size is { } s ? Fmt.Bytes(s) : "";
    public string PackedText => PackedSize is { } p ? Fmt.Bytes(p) : "";
    public string ModifiedText => Fmt.Date(Modified);
    public string DisplayName => IsEncrypted ? Name + " 🔒" : Name;
}
