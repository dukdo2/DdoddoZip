using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DdoddoZip.App.Services;
using DdoddoZip.App.ViewModels;
using DdoddoZip.App.Views;
using DdoddoZip.Core;
using Microsoft.Win32;

namespace DdoddoZip.App;

public sealed record RecentItem(string Name, string Detail, string Path);

/// <summary>S1 (empty) and S2 (archive opened).</summary>
public partial class MainWindow : Window
{
    private const ulong DragOutWithoutProgressLimit = 64UL * 1024 * 1024;

    private ArchiveSession? _session;
    private FolderNode? _root;
    private FolderNode? _current;
    private readonly Stack<FolderNode> _back = new();
    private int? _codePage;
    private ImageSource? _folderIcon;

    // Ctrl+F: while there is a query the list shows matches from the whole archive.
    private DispatcherTimer? _searchTimer;
    private bool _showingResults;

    // In-archive preview (F16): a light, debounced peek at the selected image or text file.
    private DispatcherTimer? _previewTimer;
    private int _previewGen;
    private const long PreviewImageMax = 20L * 1024 * 1024; // 20 MB
    private const long PreviewTextMax = 512 * 1024;         // 512 KB
    private static readonly HashSet<string> PreviewImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff" };
    private static readonly HashSet<string> PreviewTextExts = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".log", ".json", ".xml", ".csv", ".ini", ".cfg", ".conf", ".yml", ".yaml",
          ".html", ".htm", ".css", ".js", ".ts", ".cs", ".c", ".cpp", ".h", ".py", ".java", ".sql",
          ".bat", ".ps1", ".sh", ".srt", ".vtt" };

    private Point _dragStart;
    private bool _dragCandidate;
    private bool _draggingOut;

    public MainWindow()
    {
        InitializeComponent();
        ApplyTreeVisibility();
        ShowRecent();
        var support = SupportLinks.Any ? Visibility.Visible : Visibility.Collapsed;
        ToolSupport.Visibility = support;
        EmptySupport.Visibility = support;
        Loaded += async (_, _) => await StartupUpdateCheckAsync();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) ReleaseIdleMemory();
        };
    }

    // ───────────────────────── update (F20) ─────────────────────────

    private enum BannerMode { None, JustUpdated }

    private BannerMode _banner;
    private Version? _updatedFrom;

    /// <summary>
    /// After the window shows: if this is the first run after an update, show the "what's new"
    /// banner. Otherwise check GitHub for a newer version and, if there is one, download and
    /// install it in the background (one admin prompt, then the app reopens). Failures stay silent.
    /// </summary>
    private async Task StartupUpdateCheckAsync()
    {
        var settings = AppSettings.Current;
        var current = UpdateService.Current;
        var lastRun = Version.TryParse(settings.LastRunVersion, out var v) ? v : null;
        settings.LastRunVersion = current.ToString(3);
        settings.Save();

        if (lastRun is not null && lastRun < current)
        {
            _updatedFrom = lastRun;
            ShowBanner(LocalizationManager.S("Main_UpdatedTo", current.ToString(3)));
            return;
        }

        try
        {
            var newer = await UpdateService.GetNewerAsync();
            if (newer.Count > 0)
                await AutoUpdateAsync(newer[0]);
        }
        catch (Exception e) when (e is UpdateException or System.Text.Json.JsonException or OperationCanceledException) { }
    }

    /// <summary>
    /// Downloads the release in the background (reusing an already-verified file if present),
    /// checks its SHA-256, then runs the silent installer. Windows shows one admin prompt and the
    /// setup reopens DdoddoZip afterwards. Declining the prompt or any failure is silent, and the
    /// next launch tries again. Nothing is shown while downloading.
    /// </summary>
    private async Task AutoUpdateAsync(ReleaseInfo release)
    {
        string setup;
        try
        {
            setup = await UpdateService.CachedVerifiedPathAsync(release)
                    ?? await UpdateService.DownloadAsync(release, null, System.Threading.CancellationToken.None);
        }
        catch (UpdateException)
        {
            return; // no internet, bad file, etc.: stay silent and retry next launch
        }
#if DEBUG
        // Development check of the download and hash steps without installing anything.
        if (Environment.GetEnvironmentVariable("DDZ_NO_INSTALL") == "1")
        {
            MessageBox.Show(this, $"받기·해시 확인 완료 (설치는 건너뜀)\n{setup}\n{new FileInfo(setup).Length:N0} bytes", "DDZ_NO_INSTALL");
            return;
        }
#endif
        try
        {
            UpdateService.StartInstaller(setup);
        }
        catch (Win32Exception) // declined the admin prompt (1223) or could not start: try again next launch
        {
            return;
        }
        Application.Current.Shutdown();
    }

    private void ShowBanner(string text)
    {
        _banner = BannerMode.JustUpdated;
        BannerText.Text = text;
        BannerText.FontWeight = FontWeights.SemiBold;
        BannerSecondary.Content = LocalizationManager.S("Main_BtnWhatsNew");
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private void HideBanner()
    {
        _banner = BannerMode.None;
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    /// <summary>"바뀐 점 보기" on the post-update banner: shows the notes of the versions just installed.</summary>
    private async void BannerSecondary_Click(object sender, RoutedEventArgs e)
    {
        if (_banner != BannerMode.JustUpdated || _updatedFrom is not { } from) return;
        HideBanner();
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var installed = await UpdateService.GetInstalledSinceAsync(from);
            Mouse.OverrideCursor = null;
            if (installed.Count > 0) NotesWindow.ShowInstalled(this, installed);
            else ShellNative.OpenWithShell(UpdateService.RepositoryUrl + "/releases");
        }
        catch (Exception ex) when (ex is UpdateException or System.Text.Json.JsonException)
        {
            Mouse.OverrideCursor = null;
            ErrorWindow.Show(this, LocalizationManager.S("Main_WhatsNewTitle"), LocalizationManager.S("Main_WhatsNewLoadFail"), ex.Message);
        }
    }

    private void BannerClose_Click(object sender, RoutedEventArgs e) => HideBanner();

    private void About_Click(object sender, RoutedEventArgs e) =>
        AboutWindow.Show(this, focusSupport: false);

    private void Settings_Click(object sender, RoutedEventArgs e) => SettingsWindow.Show(this);

    private void Support_Click(object sender, RoutedEventArgs e) =>
        AboutWindow.Show(this, focusSupport: true);

    // ───────────────────────── opening ─────────────────────────

    /// <summary>"x.tar.gz" bigger than this opens with the progress window (its TAR is unpacked first).</summary>
    private const long CompoundTarProgressLimit = 32L * 1024 * 1024;

    public async void OpenArchive(string path, int? codePage = null)
    {
        var options = new ArchiveOpenOptions { CodePage = codePage };
        _folderIcon ??= ShellNative.GetTypeInfo("folder", isFolder: true).Icon;
        var folderIcon = _folderIcon;

        // Opening and building the folder tree both run off the UI thread, so archives with
        // hundreds of thousands of entries do not freeze the window.
        Opened Load(ArchiveSession s) =>
            new(s, FolderNode.Build(Path.GetFileName(s.ArchivePath), s.Entries, folderIcon));

        // A split one (".001") always gets the window: the first piece's size says nothing about the whole.
        if (ArchiveSession.IsCompoundTar(path) && (path.EndsWith(".001", StringComparison.Ordinal) || SafeLength(path) > CompoundTarProgressLimit))
        {
            var opened = await Operation.RunAsync(this, LocalizationManager.S("Main_Opening", Path.GetFileName(path)),
                (p, ia, ct) => Load(ArchiveSession.Open(path, options, ia, ct, p)), LocalizationManager.S("Main_CantOpen"));
            if (opened is not null) Show(opened, codePage);
            return;
        }

        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var interaction = new WpfInteraction(this);
            var opened = await Task.Run(() => Load(ArchiveSession.Open(path, options, interaction)));
            Show(opened, codePage);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ArchiveException e)
        {
            Mouse.OverrideCursor = null;
            ErrorWindow.Show(this, LocalizationManager.S("Main_CantOpen"), Operation.Friendly(e), e.ToString(),
                e.Kind == ArchiveErrorKind.NotArchive ? Path.GetFileName(path) : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Mouse.OverrideCursor = null;
            ErrorWindow.Show(this, LocalizationManager.S("Main_CantOpen"), LocalizationManager.S("Main_CantReadFile") + " " + e.Message, e.ToString());
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    private sealed record Opened(ArchiveSession Session, FolderNode Root);

    private static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    private void Show(Opened opened, int? codePage)
    {
        var old = _session;
        if (old is not null) ReleaseArchiveReferences();
        _folderIcon ??= ShellNative.GetTypeInfo("folder", isFolder: true).Icon;
        _session = opened.Session;
        _codePage = codePage;
        if (old is not null) _ = Task.Run(old.Dispose);

        BuildView(opened.Root);
        AppSettings.Current.AddRecent(opened.Session.ArchivePath);
    }

    private void BuildView(FolderNode root)
    {
        var session = _session!;
        var archiveName = Path.GetFileName(session.ArchivePath);
        _root = root;
        ResetSearchBar();
        FolderTree.ItemsSource = new[] { _root };
        _back.Clear();
        _current = null;
        Navigate(_root, push: false);

        Title = LocalizationManager.S("Main_TitleWithFile", archiveName);
        EmptyView.Visibility = Visibility.Collapsed;
        ArchiveView.Visibility = Visibility.Visible;

        var files = session.Entries.Count(e => !e.IsDirectory);
        var archiveSize = (ulong)session.ArchiveBytes;
        var total = session.TotalSize;
        FormatText.Text = session.FormatName;
        CountText.Text = LocalizationManager.S("Main_FileCount", files.ToString("N0"));
        RatioText.Text = total > 0
            ? $"{Fmt.Bytes(total)} → {Fmt.Bytes(archiveSize)} ({100.0 * archiveSize / total:N0}%)"
            : Fmt.Bytes(archiveSize);

        if (session.NameEncoding is { Kind: not NameEncodingKind.Unknown } enc)
        {
            EncodingTag.Visibility = Visibility.Visible;
            EncodingText.Text = _codePage is int cp ? LocalizationManager.S("Main_EncodingManual", cp) : LocalizationManager.S("Main_EncodingAuto", enc.Display);
        }
        else
        {
            EncodingTag.Visibility = Visibility.Collapsed;
        }
        EncodingButton.IsEnabled = session.NameEncoding is not null;
        CryptText.Text = session.HasEncryptedEntries ? LocalizationManager.S("Main_HasPassword") : LocalizationManager.S("Main_NoPassword");
    }

    // ───────────────────────── navigation ─────────────────────────

    private void Navigate(FolderNode node, bool push)
    {
        CloseSearch(); // going to a folder leaves the search results
        if (ReferenceEquals(node, _current)) return;
        if (push && _current is not null) _back.Push(_current);
        _current = node;

        for (var p = node.Parent; p is not null; p = p.Parent) p.IsExpanded = true;
        node.IsSelected = true;
        ShowFolder(node);
    }

    private void ShowFolder(FolderNode node)
    {
        var rows = new List<ItemRow>(node.Children.Count + node.Files.Count);
        foreach (var f in node.Children) rows.Add(FolderRow(f, ""));
        foreach (var e in node.Files) rows.Add(FileRow(e, ""));
        ShowRows(rows, searching: false);

        var parts = new List<string>();
        for (var p = node; p is not null; p = p.Parent) parts.Insert(0, p.Name);
        AddressText.Text = string.Join("  ›  ", parts);
        BackButton.IsEnabled = _back.Count > 0;
        UpButton.IsEnabled = node.Parent is not null;
    }

    private ItemRow FolderRow(FolderNode f, string location) => new()
    {
        Name = f.Name, IsFolder = true, Icon = _folderIcon, TypeName = LocalizationManager.S("Main_FileFolder"),
        Modified = f.Entry?.Modified, Folder = f, Entry = f.Entry, Location = location,
    };

    private static ItemRow FileRow(ArchiveEntry e, string location)
    {
        var (icon, type) = ShellNative.GetTypeInfo(e.Name, isFolder: false);
        return new ItemRow
        {
            Name = e.Name, IsFolder = false, Icon = icon, TypeName = type, Size = e.Size,
            PackedSize = e.PackedSize, Modified = e.Modified, IsEncrypted = e.IsEncrypted, Entry = e,
            Location = location,
        };
    }

    private void ShowRows(List<ItemRow> rows, bool searching)
    {
        _showingResults = searching;
        LocationColumn.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        PackedColumn.Visibility = searching ? Visibility.Collapsed : Visibility.Visible; // room for the location
        SearchCountBadge.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        SearchEmptyText.Visibility = searching && rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (searching) SearchCountText.Text = LocalizationManager.S("Main_SearchCount", rows.Count.ToString("N0"));

        FileList.ItemsSource = new ListCollectionView(rows) { CustomSort = new RowComparer("Name", ListSortDirection.Ascending) };
        foreach (var c in FileList.Columns) c.SortDirection = null;
        FileList.Columns[0].SortDirection = ListSortDirection.Ascending;
        UpdateSelectionText();
        ShowPreviewMessage(null, LocalizationManager.S("Preview_Hint"));
    }

    private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FolderNode node && !ReferenceEquals(node, _current))
            Navigate(node, push: true);
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (SearchBar.Visibility == Visibility.Visible)
        {
            // Backspace in an already empty search box must not close the bar.
            if (!SearchBox.IsKeyboardFocused) CloseSearch();
            return;
        }
        if (_back.Count > 0) Navigate(_back.Pop(), push: false);
    }

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_current?.Parent is { } parent) Navigate(parent, push: true);
    }

    // ───────────────────────── search (Ctrl+F) ─────────────────────────

    // Ctrl+F or the toolbar button: show the search bar and type into it.
    private void Find_Executed(object sender, ExecutedRoutedEventArgs e) => OpenSearch();

    private void Search_Click(object sender, RoutedEventArgs e) => OpenSearch();

    private void OpenSearch()
    {
        if (_root is null) return;
        SearchBar.Visibility = Visibility.Visible;
        BackButton.IsEnabled = true; // "back" now means back to the folder
        SearchBar.UpdateLayout();    // a box that was just shown cannot take the focus before this
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void SearchClose_Click(object sender, RoutedEventArgs e) => CloseSearch();

    /// <summary>Hides the search bar and returns to the folder that was shown before.</summary>
    private void CloseSearch()
    {
        if (SearchBar.Visibility != Visibility.Visible) return;
        bool hadResults = _showingResults;
        // Keep the keyboard on the list, but do not pull it away from the folder tree.
        bool refocus = SearchBar.IsKeyboardFocusWithin || FileList.IsKeyboardFocusWithin;
        ResetSearchBar();
        if (hadResults && _current is not null) ShowFolder(_current);
        else BackButton.IsEnabled = _back.Count > 0;
        if (refocus) FileList.Focus();
    }

    private void ResetSearchBar()
    {
        SearchBar.Visibility = Visibility.Collapsed; // first: clearing the text must not redraw the list
        SearchBox.Text = "";
        _searchTimer?.Stop();
    }

    // Wait for a pause in typing: a search over hundreds of thousands of names should not run per key.
    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchBar.Visibility != Visibility.Visible) return;
        if (_searchTimer is null)
        {
            _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _searchTimer.Tick += (_, _) => RunSearch();
        }
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void RunSearch()
    {
        _searchTimer?.Stop();
        if (_root is null || _current is null || SearchBar.Visibility != Visibility.Visible) return;

        var query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            if (!_showingResults) return;
            ShowFolder(_current);
            BackButton.IsEnabled = true;
            return;
        }

        var hits = ArchiveSearch.Find(_root, query);
        var rows = new List<ItemRow>(hits.Count);
        foreach (var hit in hits)
            rows.Add(hit.Folder is { } folder ? FolderRow(folder, hit.Location) : FileRow(hit.Entry!, hit.Location));
        ShowRows(rows, searching: true);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || SearchBar.Visibility != Visibility.Visible) return;
        CloseSearch();
        e.Handled = true;
    }

    // Enter or ↓ in the box: move on to the first result.
    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Down)) return;
        e.Handled = true;
        RunSearch(); // do not wait for the pause
        if (FileList.Items.Count == 0) return;
        var first = FileList.Items[0];
        FileList.SelectedItems.Clear();
        FileList.SelectedItem = first;
        FileList.ScrollIntoView(first);
        FileList.UpdateLayout();
        if (FileList.ItemContainerGenerator.ContainerFromItem(first) is DataGridRow row)
        {
            FileList.CurrentCell = new DataGridCellInfo(first, FileList.Columns[0]);
            row.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
    }

    private void FileList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<DataGridRow>(d) is { Item: ItemRow row })
            Activate(row);
    }

    private void FileList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && FileList.SelectedItem is ItemRow row)
        {
            Activate(row);
            e.Handled = true;
        }
    }

    private void Activate(ItemRow row)
    {
        if (row.IsFolder && row.Folder is not null) Navigate(row.Folder, push: true);
        else if (row.Entry is not null) OpenEntry(row.Entry);
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectionText();
        SchedulePreview();
    }

    // ───────────────────────── preview (F16) ─────────────────────────

    // Wait a moment before previewing so holding an arrow key through the list does not extract
    // every file it passes over.
    private void SchedulePreview()
    {
        if (_previewTimer is null)
        {
            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _previewTimer.Tick += (_, _) => { _previewTimer!.Stop(); _ = UpdatePreviewAsync(); };
        }
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private async Task UpdatePreviewAsync()
    {
        int gen = ++_previewGen;
        if (_session is not { } session) { ShowPreviewMessage(null, LocalizationManager.S("Preview_Hint")); return; }

        var rows = SelectedRows();
        if (rows.Count != 1 || rows[0].IsFolder || rows[0].Entry is not { } entry)
        {
            ShowPreviewMessage(null, LocalizationManager.S("Preview_Hint"));
            return;
        }

        string ext = Path.GetExtension(entry.Name);
        bool isImage = PreviewImageExts.Contains(ext);
        bool isText = PreviewTextExts.Contains(ext);
        if (!isImage && !isText) { ShowPreviewMessage(entry.Name, LocalizationManager.S("Preview_Unsupported")); return; }
        long max = isImage ? PreviewImageMax : PreviewTextMax;
        if (entry.Size > (ulong)max) { ShowPreviewMessage(entry.Name, LocalizationManager.S("Preview_TooBig")); return; }
        if (entry.IsEncrypted && session.Password is null) { ShowPreviewMessage(entry.Name, LocalizationManager.S("Preview_Encrypted")); return; }

        ShowPreviewMessage(entry.Name, LocalizationManager.S("Preview_Loading"));
        string temp = TempFiles.NewFolder();
        try
        {
            string? parent = Path.GetDirectoryName(entry.Path);
            await Task.Run(() => session.Extract(new ExtractOptions
            {
                Destination = temp, Indices = [entry.Index], BaseFolder = parent ?? "",
                FolderMode = FolderMode.Never, Overwrite = OverwriteMode.Overwrite, Password = session.Password,
            }));
            if (gen != _previewGen) return; // the selection moved on while we were extracting

            var file = Directory.EnumerateFiles(temp).FirstOrDefault();
            if (file is null) { ShowPreviewMessage(entry.Name, LocalizationManager.S("Preview_CantShow")); return; }
            if (isImage) ShowPreviewImage(entry.Name, file);
            else ShowPreviewText(entry.Name, file, max);
        }
        catch (Exception ex) when (ex is ArchiveException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (gen == _previewGen) ShowPreviewMessage(entry.Name, LocalizationManager.S("Preview_CantShow"));
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private const int PreviewDecodeWidth = 1000;

    private void ShowPreviewImage(string name, string file)
    {
        try
        {
            // The preview pane is small: decode large pictures at reduced size (a 6000x4000 photo
            // would otherwise take ~96 MB), but never enlarge small ones.
            int width = 0;
            try
            {
                using var header = File.OpenRead(file);
                width = BitmapFrame.Create(header, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                    BitmapCacheOption.None).PixelWidth;
            }
            catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                width = 0; // unknown: the decode below decides
            }

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;          // read now so the temp file can be deleted
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(file);
            if (width > PreviewDecodeWidth) bmp.DecodePixelWidth = PreviewDecodeWidth;
            bmp.EndInit();
            bmp.Freeze();
            PreviewImage.Source = bmp;
            SetPreview(name, image: true, text: false);
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            ShowPreviewMessage(name, LocalizationManager.S("Preview_CantShow"));
        }
    }

    private void ShowPreviewText(string name, string file, long max)
    {
        try
        {
            var bytes = File.ReadAllBytes(file);
            if (bytes.Length > max) Array.Resize(ref bytes, (int)max);
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes); }     // valid UTF-8?
            catch (DecoderFallbackException) { text = Encoding.UTF8.GetString(bytes); } // else show it leniently
            PreviewText.Text = text;
            PreviewTextScroll.ScrollToHome();
            SetPreview(name, image: false, text: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowPreviewMessage(name, LocalizationManager.S("Preview_CantShow"));
        }
    }

    private void ShowPreviewMessage(string? name, string message)
    {
        PreviewImage.Source = null;
        PreviewMessage.Text = message;
        SetPreview(name, image: false, text: false);
    }

    private void ReleaseArchiveReferences()
    {
        ++_previewGen;
        _previewTimer?.Stop();
        ResetSearchBar();
        _showingResults = false;
        ShowPreviewMessage(null, LocalizationManager.S("Preview_Hint"));
        FileList.SelectedItems.Clear();
        FileList.ItemsSource = null;
        FolderTree.ItemsSource = null;
        _root = null;
        _current = null;
        _back.Clear();
        _folderIcon = null;
        ShellNative.ClearIconCache();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
    }

    private void ReleaseIdleMemory()
    {
        ShowPreviewMessage(null, LocalizationManager.S("Preview_Hint"));
        ShellNative.ClearIconCache();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
    }

    private void SetPreview(string? name, bool image, bool text)
    {
        PreviewName.Text = name ?? "";
        PreviewImage.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
        PreviewTextScroll.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
        PreviewMessage.Visibility = image || text ? Visibility.Collapsed : Visibility.Visible;
        if (!text) PreviewText.Text = "";
        if (!image) PreviewImage.Source = null;
    }

    private void UpdateSelectionText()
    {
        var rows = SelectedRows();
        if (rows.Count == 0)
        {
            SelectionText.Text = "";
            return;
        }
        ulong size = 0;
        // Search results can hold a folder and something inside it: its size is already in the folder's.
        var folders = _showingResults ? rows.Where(r => r.Folder is not null).Select(r => r.Folder!).ToHashSet() : null;
        foreach (var r in rows)
        {
            if (folders is { Count: > 0 } && IsInside(r, folders)) continue;
            if (r.IsFolder && r.Folder is not null) size += r.Folder.TotalSize; // pre-summed in FolderNode.Build
            else if (r.Entry is not null) size += r.Entry.Size;
        }
        SelectionText.Text = LocalizationManager.S("Main_SelectionCount", rows.Count.ToString("N0"), Fmt.Bytes(size));
    }

    private static bool IsInside(ItemRow row, HashSet<FolderNode> folders)
    {
        var path = PathOf(row);
        foreach (var folder in folders)
            if (path.Length > folder.Path.Length && path[folder.Path.Length] == '\\' &&
                path.StartsWith(folder.Path, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private void FileList_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var dir = e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        foreach (var c in FileList.Columns) c.SortDirection = null;
        e.Column.SortDirection = dir;
        if (FileList.ItemsSource is ListCollectionView view)
            view.CustomSort = new RowComparer(e.Column.SortMemberPath, dir);
    }

    // ───────────────────────── extract ─────────────────────────

    private List<ItemRow> SelectedRows() => FileList.SelectedItems.OfType<ItemRow>().ToList();

    private List<ArchiveEntry> CollectEntries(IEnumerable<ItemRow> rows)
    {
        var list = new List<ArchiveEntry>();
        foreach (var r in rows)
        {
            if (r.IsFolder && r.Folder is not null)
            {
                list.AddRange(r.Folder.CollectEntries());
            }
            else if (r.Entry is not null)
            {
                list.Add(r.Entry);
            }
        }
        return list;
    }

    private void Extract_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        var (indices, baseFolder, entries) = CurrentSelection();
        var totalFiles = _session.Entries.Count(x => !x.IsDirectory);
        var selectedFiles = entries.Count(x => !x.IsDirectory);
        var req = ExtractWindow.Ask(this, _session.ArchivePath, selectedFiles, totalFiles, _session.HasSingleRoot(entries, baseFolder));
        if (req is null) return;
        RunExtract(new ExtractOptions
        {
            Destination = req.Destination, FolderMode = req.FolderMode, Overwrite = req.Overwrite,
            Indices = indices, BaseFolder = baseFolder,
        }, req.OpenAfter);
    }

    private void ExtractHere_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        var (indices, baseFolder, _) = CurrentSelection();
        RunExtract(new ExtractOptions
        {
            Destination = Path.GetDirectoryName(_session.ArchivePath)!, FolderMode = FolderMode.Auto,
            Indices = indices, BaseFolder = baseFolder,
        }, AppSettings.Current.OpenFolderAfterExtract);
    }

    /// <summary>F15: reads every file and checks it without writing anything.</summary>
    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        var session = _session;
        var name = Path.GetFileName(session.ArchivePath);
        var result = await Operation.RunAsync(this, LocalizationManager.S("Main_Testing", name),
            (p, ia, ct) => session.Test(ia, p, ct), LocalizationManager.S("Main_TestIncomplete"));
        if (result is null) return;

        var total = session.Entries.Count(x => !x.IsDirectory);
        if (result.HasProblems)
            ErrorWindow.ShowProblems(this, LocalizationManager.S("Main_TestResult"), result, total);
        else
            MessageBox.Show(this, LocalizationManager.S("Main_TestOk", result.FilesTested.ToString("N0")), LocalizationManager.S("Main_TestResult"),
                MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Selected rows, or the whole archive when nothing is selected.</summary>
    private (IReadOnlyCollection<int>? Indices, string? BaseFolder, List<ArchiveEntry> Entries) CurrentSelection()
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return (null, null, [.. _session!.Entries]);
        var entries = CollectEntries(rows);
        // Search results can hold a folder and a file inside it: count each entry once.
        if (_showingResults) entries = entries.DistinctBy(x => x.Index).ToList();
        return (entries.Select(x => x.Index).ToList(), BaseFolderOf(rows), entries);
    }

    /// <summary>
    /// The archive folder the selected rows are extracted relative to: the folder shown, or for
    /// search results (which can be anywhere) the deepest folder that holds all of them.
    /// </summary>
    private string? BaseFolderOf(IReadOnlyList<ItemRow> rows) =>
        _showingResults ? ArchiveSearch.CommonBaseFolder(rows.Select(PathOf)) : _current?.Path;

    private static string PathOf(ItemRow row) => row.Folder?.Path ?? row.Entry!.Path;

    private async void RunExtract(ExtractOptions options, bool openAfter)
    {
        var session = _session!;
        var name = Path.GetFileName(session.ArchivePath);
        var result = await Operation.RunAsync(this, LocalizationManager.S("Main_Extracting", name),
            (p, ia, ct) => session.Extract(options, ia, p, ct), LocalizationManager.S("Main_ExtractIncomplete"));
        if (result is null) return;

        if (result.HasProblems)
            ErrorWindow.ShowProblems(this, LocalizationManager.S("Main_ExtractIncomplete"), result, result.FilesWritten + result.Skipped + result.Failures.Count + result.BlockedPaths.Count);
        if (openAfter && Directory.Exists(result.OutputDirectory))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{result.OutputDirectory}\"") { UseShellExecute = true });
    }

    /// <summary>Double-click on a file: extract it to a temp folder and open it with its program.</summary>
    private async void OpenEntry(ArchiveEntry entry)
    {
        var session = _session!;
        var temp = TempFiles.NewFolder();
        var parent = Path.GetDirectoryName(entry.Path) ?? "";
        var result = await Operation.RunAsync(this, LocalizationManager.S("Main_Opening", entry.Name),
            (p, ia, ct) => session.Extract(new ExtractOptions
            {
                Destination = temp, Indices = [entry.Index], BaseFolder = parent,
                FolderMode = FolderMode.Never, Overwrite = OverwriteMode.Overwrite,
            }, ia, p, ct), LocalizationManager.S("Main_CantOpenFile"));
        if (result is null) return;
        if (result.HasProblems)
        {
            ErrorWindow.ShowProblems(this, LocalizationManager.S("Main_CantOpenFile"), result, 1);
            return;
        }

        var file = Directory.EnumerateFiles(temp).FirstOrDefault();
        if (file is null) return;
        try { ShellNative.OpenWithShell(file); }
        catch (Win32Exception ex) { ErrorWindow.Show(this, LocalizationManager.S("Main_CantOpenFile"), LocalizationManager.S("Main_NoProgramForFile"), ex.Message); }
    }

    // ───────────────────────── drag out ─────────────────────────

    private void FileList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(FileList);
        _dragCandidate = e.OriginalSource is DependencyObject d && FindParent<DataGridRow>(d) is not null;
    }

    private async void FileList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragCandidate || e.LeftButton != MouseButtonState.Pressed || _session is null) return;
        var pos = e.GetPosition(FileList);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _dragCandidate = false;
        var rows = SelectedRows();
        if (rows.Count == 0) return;

        var baseFolder = BaseFolderOf(rows);
        // What lands at the top of the temporary folder: the first step below the base folder.
        int skip = string.IsNullOrEmpty(baseFolder) ? 0 : baseFolder.Length + 1;
        var topNames = rows.Select(r => PathOf(r)[skip..].Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        await DragOutAsync(FileList, CollectEntries(rows), baseFolder, topNames, rows.Count(r => r.IsFolder));
    }

    /// <summary>
    /// Extracts the entries to a temporary folder and starts a file drag from <paramref name="source"/>, so they can be
    /// dropped in Explorer or on the desktop. Shared by the file list and the folder tree (same size / progress policy).
    /// </summary>
    /// <param name="baseFolder">Archive folder that becomes the root of what is written.</param>
    /// <param name="topNames">Names of the top-level items that end up in the temporary folder.</param>
    /// <param name="folderCount">How many of those top-level items are folders (an empty folder is still worth dropping).</param>
    private async Task DragOutAsync(UIElement source, List<ArchiveEntry> entries, string? baseFolder,
        IReadOnlyList<string> topNames, int folderCount)
    {
        if (_session is not { } session || entries.Count == 0) return;
        var options = new ExtractOptions
        {
            Destination = TempFiles.NewFolder(), Indices = entries.Select(x => x.Index).ToList(),
            BaseFolder = baseFolder, FolderMode = FolderMode.Never, Overwrite = OverwriteMode.Overwrite,
        };
        ulong size = 0;
        foreach (var x in entries) size += x.Size;

        ExtractResult? result;
        if (size <= DragOutWithoutProgressLimit && !entries.Any(x => x.IsEncrypted))
        {
            try { result = await Task.Run(() => session.Extract(options)); }
            catch (ArchiveException ex) { ErrorWindow.Show(this, LocalizationManager.S("Main_CantExtractOut"), Operation.Friendly(ex), ex.ToString()); return; }
        }
        else
        {
            result = await Operation.RunAsync(this, LocalizationManager.S("Main_PreparingDragOut"),
                (p, ia, ct) => session.Extract(options, ia, p, ct), LocalizationManager.S("Main_CantExtractOut"));
        }
        if (result is null || result.FilesWritten + folderCount == 0) return;

        var paths = topNames
            .Select(n => PathGuard.SanitizeRelative(n, out _))
            .Where(n => n is not null)
            .Select(n => Path.Combine(options.Destination, n!))
            .Where(p => File.Exists(p) || Directory.Exists(p))
            .ToArray();
        if (paths.Length == 0) return;

        _draggingOut = true;
        try
        {
            DragDrop.DoDragDrop(source, new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            _draggingOut = false;
        }
    }

    // ── left folder tree: drag a folder out (1.5) ──

    private Point _treeDragStart;
    private FolderNode? _treeDragNode;

    private void FolderTree_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _treeDragStart = e.GetPosition(FolderTree);
        _treeDragNode = null;
        if (e.OriginalSource is not DependencyObject d) return;
        if (FindParent<System.Windows.Controls.Primitives.ToggleButton>(d) is not null) return; // the expand arrow
        if (FindParent<TreeViewItem>(d) is { DataContext: FolderNode node }) _treeDragNode = node;
    }

    private async void FolderTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_treeDragNode is not { } node || e.LeftButton != MouseButtonState.Pressed || _session is null) return;
        var pos = e.GetPosition(FolderTree);
        if (Math.Abs(pos.X - _treeDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _treeDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _treeDragNode = null;
        var entries = node.CollectEntries();
        if (node.Parent is { } parent)
        {
            // A folder: it lands in Explorer as a folder of the same name.
            await DragOutAsync(FolderTree, entries, parent.Path, [node.Name], folderCount: 1);
        }
        else
        {
            // The archive's root: drop its contents (the root has no folder name of its own).
            var names = node.Children.Select(c => c.Name).Concat(node.Files.Select(f => f.Name)).ToList();
            await DragOutAsync(FolderTree, entries, "", names, node.Children.Count);
        }
    }

    // ── show / hide the folder tree (1.5) ──

    private double _treeWidth = 220;

    private void TreeToggle_Click(object sender, RoutedEventArgs e)
    {
        var settings = AppSettings.Current;
        if (settings.ShowFolderTree && FolderTree.ActualWidth > 0) _treeWidth = FolderTree.ActualWidth;
        settings.ShowFolderTree = !settings.ShowFolderTree;
        settings.Save();
        ApplyTreeVisibility();
    }

    private void ApplyTreeVisibility()
    {
        bool show = AppSettings.Current.ShowFolderTree;
        FolderTree.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        TreeSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        TreeColumn.MinWidth = show ? 120 : 0;
        TreeColumn.Width = new GridLength(show ? _treeWidth : 0);
        TreeSplitterColumn.Width = show ? GridLength.Auto : new GridLength(0);
        TreeToggleBadge.SetResourceReference(Border.BackgroundProperty, show ? "AccentLight" : "Hover");
    }

    // ── right-click menu on the file list: hash check (1.5) ──

    // Right-click selects the row under the pointer (unless it is already part of the selection).
    private void FileList_PreviewRightDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<DataGridRow>(d) is { Item: ItemRow row } &&
            !FileList.SelectedItems.Contains(row))
        {
            FileList.SelectedItems.Clear();
            FileList.SelectedItem = row;
        }
    }

    private void FileList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) { e.Handled = true; return; } // empty area: no menu
        HashMenuItem.IsEnabled = rows is [{ IsFolder: false, Entry: not null }];
    }

    private void Hash_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || SelectedRows() is not [{ IsFolder: false, Entry: { } entry }]) return;
        HashWindow.Show(this, _session, entry);
    }

    // ───────────────────────── drag in / compress ─────────────────────────

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_draggingOut && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (_draggingOut || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        // Return to Explorer first: a dialog opened here would hold up the window the files came from.
        Dispatcher.BeginInvoke(() => HandlePaths(files));
    }

    /// <summary>
    /// Files dropped on the window or passed on the command line: one archive (or the pieces of one
    /// split set) opens, several archives are extracted as a batch, anything else is compressed.
    /// </summary>
    public async void HandlePaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 1)
        {
            if (ArchiveTypes.LooksLikeArchive(paths[0])) OpenArchive(paths[0]);
            else StartCompress(paths);
            return;
        }

        if (!paths.All(BatchExtract.IsArchiveOrPiece))
        {
            StartCompress(paths);
            return;
        }

        var archives = BatchExtract.Group(paths);
        if (archives.Count == 1) OpenArchive(archives[0]);
        else await ShellCommandRunner.ExtractBatchWithDialog(this, archives);
    }

    private void NewArchive_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = LocalizationManager.S("Main_SelectFilesTitle"),
            Multiselect = true,
            Filter = LocalizationManager.S("Main_AllFilesFilter"),
        };
        if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
            StartCompress(dlg.FileNames);
    }

    public async void StartCompress(IReadOnlyList<string> sources)
    {
        var req = CompressWindow.Ask(this, sources);
        if (req is null) return;
        var result = await Operation.RunAsync(this, LocalizationManager.S("Main_Compressing", Path.GetFileName(req.Destination)),
            (p, ia, ct) => Compressor.Compress(sources, req.Destination, req.Options, p, ct), LocalizationManager.S("Main_CompressFailed"));
        if (result is not null)
            ShellNative.SelectInExplorer(result.OutputPath);
    }

    // ───────────────────────── misc ─────────────────────────

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = LocalizationManager.S("Main_OpenArchive"), Filter = ArchiveTypes.OpenFilter };
        if (dlg.ShowDialog(this) == true)
            OpenArchive(dlg.FileName);
    }

    private void Encoding_Click(object sender, RoutedEventArgs e)
    {
        var current = _codePage?.ToString() ?? "0";
        foreach (var item in EncodingMenu.Items.OfType<MenuItem>())
            item.IsChecked = (string)item.Tag == current;
        EncodingMenu.PlacementTarget = EncodingButton;
        EncodingMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        EncodingMenu.IsOpen = true;
    }

    private void EncodingItem_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || sender is not MenuItem { Tag: string tag }) return;
        var cp = int.Parse(tag);
        OpenArchive(_session.ArchivePath, cp == 0 ? null : cp);
    }

    private void ShowRecent()
    {
        var items = AppSettings.Current.RecentFiles
            .Where(File.Exists)
            .Select(p => new RecentItem(
                Path.GetFileName(p),
                $"{Path.GetDirectoryName(p)} · {Fmt.Relative(File.GetLastAccessTime(p))}",
                p))
            .ToList();
        RecentList.ItemsSource = items;
        RecentPanel.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Recent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path }) OpenArchive(path);
    }

    protected override void OnClosed(EventArgs e)
    {
        var session = _session;
        ReleaseArchiveReferences();
        _session = null;
        base.OnClosed(e);
        if (session is not null) Task.Run(session.Dispose).Wait(2000);
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        for (var d = child; d is not null; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is T t) return t;
        return null;
    }

    /// <summary>Folders first, then the chosen column, with Explorer-style number ordering.</summary>
    private sealed class RowComparer(string member, ListSortDirection direction) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            var a = (ItemRow)x!;
            var b = (ItemRow)y!;
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
            int r = member switch
            {
                "Size" => Nullable.Compare(a.Size, b.Size),
                "PackedSize" => Nullable.Compare(a.PackedSize, b.PackedSize),
                "TypeName" => string.Compare(a.TypeName, b.TypeName, StringComparison.CurrentCultureIgnoreCase),
                "Modified" => Nullable.Compare(a.Modified, b.Modified),
                "Location" => ShellNative.CompareNames(a.Location, b.Location),
                _ => 0,
            };
            if (r == 0) r = ShellNative.CompareNames(a.Name, b.Name);
            return direction == ListSortDirection.Descending ? -r : r;
        }
    }
}
