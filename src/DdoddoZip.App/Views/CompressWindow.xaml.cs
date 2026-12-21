using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DdoddoZip.App.Services;
using DdoddoZip.Core;
using Microsoft.Win32;

namespace DdoddoZip.App.Views;

public sealed record CompressRequest(string Destination, CompressOptions Options);

/// <summary>S3: name, location, format and level for a new archive.</summary>
public partial class CompressWindow : Window
{
    private ArchiveKind _kind = ArchiveKind.Zip;
    private CompressRequest? _result;

    private CompressWindow()
    {
        InitializeComponent();
    }

    public static CompressRequest? Ask(Window? owner, IReadOnlyList<string> sources)
    {
        var w = new CompressWindow();
        if (owner is { IsVisible: true }) w.Owner = owner;
        else { w.WindowStartupLocation = WindowStartupLocation.CenterScreen; w.ShowInTaskbar = true; }
        w.ShowInTaskbar = w.Owner is null;

        var settings = AppSettings.Current;
        var first = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sources[0]));
        w.FolderBox.Text = Path.GetDirectoryName(first) ?? first;
        w.NameBox.Text = NamePolicy.QuickArchiveBaseName(sources);

        SelectByTag(w.FormatGroup, Enum.TryParse<ArchiveKind>(settings.LastFormat, out var k) ? k.ToString() : nameof(ArchiveKind.Zip));
        SelectByTag(w.LevelGroup, Enum.TryParse<CompressLevel>(settings.LastLevel, out var l) ? l.ToString() : nameof(CompressLevel.Normal));
        w.CountAsync(sources);
        w.Loaded += (_, _) => { w.NameBox.Focus(); w.NameBox.SelectAll(); };

        w.ShowDialog();
        return w._result;
    }

    private static void SelectByTag(Panel group, string tag)
    {
        foreach (var rb in group.Children.OfType<RadioButton>())
            rb.IsChecked = (string)rb.Tag == tag;
    }

    private static string? SelectedTag(Panel group) =>
        group.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string;

    private async void CountAsync(IReadOnlyList<string> sources)
    {
        var (files, bytes) = await Task.Run(() => Compressor.Measure(sources)); // same rules as the real run
        SummaryText.Text = LocalizationManager.S("Comp_Summary", files.ToString("N0"), Fmt.Bytes((ulong)bytes));
    }

    private void Format_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && Enum.TryParse(tag, out ArchiveKind kind))
        {
            _kind = kind;
            ExtText.Text = ArchiveKindInfo.Extension(kind);
            bool hasLevel = kind != ArchiveKind.Tar; // plain TAR does not compress
            LevelBox.IsEnabled = hasLevel;
            LevelBox.Opacity = hasLevel ? 1 : 0.4;
            UpdatePasswordUi();
        }
    }

    // Only ZIP and 7Z can be encrypted; ZIP passwords must be English letters, digits and symbols.
    private static bool CanEncrypt(ArchiveKind kind) => kind is ArchiveKind.Zip or ArchiveKind.SevenZip;

    private static bool IsAsciiPassword(string pw) => pw.All(c => c is >= ' ' and <= '~');

    private void UsePassword_Changed(object sender, RoutedEventArgs e)
    {
        UpdatePasswordUi();
        if (UsePassword.IsChecked == true) Password1.Focus();
    }

    private void Password_Changed(object sender, RoutedEventArgs e) => UpdatePasswordUi();

    private void UpdatePasswordUi()
    {
        if (UsePassword is null) return; // during InitializeComponent
        bool can = CanEncrypt(_kind);
        UsePassword.IsEnabled = can;
        UsePassword.Content = can ? LocalizationManager.S("Comp_UsePassword") : LocalizationManager.S("Comp_UsePasswordDisabled");
        if (!can) UsePassword.IsChecked = false;
        PasswordPanel.Visibility = UsePassword.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        EncryptNames.IsEnabled = _kind == ArchiveKind.SevenZip;
        if (_kind != ArchiveKind.SevenZip) EncryptNames.IsChecked = false;

        var pw = Password1.Password;
        string hint;
        bool isError = false;
        if (_kind == ArchiveKind.Zip && pw.Length > 0 && !IsAsciiPassword(pw))
        {
            hint = LocalizationManager.S("Comp_HintZipAscii");
            isError = true;
        }
        else if (Password2.Password.Length > 0 && Password2.Password != pw)
        {
            hint = LocalizationManager.S("Comp_HintMismatch");
            isError = true;
        }
        else if (_kind == ArchiveKind.Zip)
            hint = LocalizationManager.S("Comp_HintZipInfo");
        else
            hint = LocalizationManager.S("Comp_Hint7zInfo");
        PasswordHint.Text = hint;
        PasswordHint.Foreground = isError
            ? (System.Windows.Media.Brush)Application.Current.Resources["Danger"]
            : (System.Windows.Media.Brush)Application.Current.Resources["Sub"];
    }

    private const long Megabyte = 1024 * 1024;

    /// <summary>Largest piece size that can be typed (1 TB).</summary>
    public const long MaxSplitMegabytes = 1024 * 1024;

    /// <summary>A typed piece size: a whole number of MB from 1 to <see cref="MaxSplitMegabytes"/>.</summary>
    public static bool TryParseSplitMegabytes(string? text, out long bytes)
    {
        bytes = 0;
        if (!long.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var mb) ||
            mb < 1 || mb > MaxSplitMegabytes)
            return false;
        bytes = mb * Megabyte;
        return true;
    }

    private void Split_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (SplitCustomPanel is null || SplitHint is null) return; // during InitializeComponent
        bool custom = SplitBox.SelectedItem == SplitCustomItem;
        SplitCustomPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        SplitHint.Visibility = SplitBox.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Focus after the drop-down has closed, which would otherwise take the focus back.
        if (custom) Dispatcher.BeginInvoke(() => { SplitCustomBox.Focus(); SplitCustomBox.SelectAll(); }, DispatcherPriority.Input);
    }

    /// <summary>False when the typed size is not valid. Null size = no splitting.</summary>
    private bool TryGetSplitSize(out long? bytes)
    {
        bytes = null;
        if (SplitBox.SelectedItem == SplitCustomItem)
        {
            if (!TryParseSplitMegabytes(SplitCustomBox.Text, out var typed)) return false;
            bytes = typed;
        }
        else if (SplitBox.SelectedItem is ComboBoxItem { Tag: string mb })
        {
            bytes = long.Parse(mb, CultureInfo.InvariantCulture) * Megabyte;
        }
        return true;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = LocalizationManager.S("Comp_PickFolder"), InitialDirectory = FolderBox.Text };
        if (dlg.ShowDialog(this) == true)
            FolderBox.Text = dlg.FolderName;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var ext = ArchiveKindInfo.Extension(_kind);
        if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            name = name[..^ext.Length];
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            MessageBox.Show(this, LocalizationManager.S("Comp_InvalidName"), LocalizationManager.S("Comp_Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            NameBox.Focus();
            return;
        }
        var folder = FolderBox.Text.Trim();
        if (!Directory.Exists(folder))
        {
            MessageBox.Show(this, LocalizationManager.S("Comp_NoFolder"), LocalizationManager.S("Comp_Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string? password = null;
        if (UsePassword.IsChecked == true && CanEncrypt(_kind))
        {
            password = Password1.Password;
            string? problem =
                password.Length == 0 ? LocalizationManager.S("Comp_EnterPassword") :
                password != Password2.Password ? LocalizationManager.S("Comp_MismatchCheck") :
                _kind == ArchiveKind.Zip && !IsAsciiPassword(password) ? LocalizationManager.S("Comp_ZipAsciiLong") :
                null;
            if (problem is not null)
            {
                MessageBox.Show(this, problem, LocalizationManager.S("Comp_Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
                Password1.Focus();
                return;
            }
        }

        if (!TryGetSplitSize(out var splitSize))
        {
            MessageBox.Show(this, LocalizationManager.S("Comp_SplitInvalid", MaxSplitMegabytes), LocalizationManager.S("Comp_Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            SplitCustomBox.Focus();
            SplitCustomBox.SelectAll();
            return;
        }

        var dest = Path.Combine(folder, name + ext);
        var volumes = splitSize is null ? [] : VolumeSplitter.ExistingVolumes(dest);
        string? question =
            volumes.Count > 0 ? LocalizationManager.S("Comp_SplitOverwriteVolumes", Path.GetFileName(dest), volumes.Count) :
            !File.Exists(dest) ? null :
            splitSize is null ? LocalizationManager.S("Comp_OverwriteAsk", Path.GetFileName(dest)) :
            LocalizationManager.S("Comp_SplitOverwriteSingle", Path.GetFileName(dest));
        if (question is not null)
        {
            var answer = MessageBox.Show(this, question, LocalizationManager.S("Comp_Title"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
        }

        var level = Enum.Parse<CompressLevel>(SelectedTag(LevelGroup) ?? nameof(CompressLevel.Normal));
        AppSettings.Current.LastFormat = _kind.ToString();
        AppSettings.Current.LastLevel = level.ToString();
        AppSettings.Current.Save();

        _result = new CompressRequest(dest, new CompressOptions
        {
            Kind = _kind,
            Level = level,
            Password = password,
            EncryptFileNames = password is not null && EncryptNames.IsChecked == true,
            SplitSizeBytes = splitSize,
        });
        Close();
    }
}
