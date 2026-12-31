using System.Windows;
using System.Windows.Controls;
using DdoddoZip.App.Services;
using DdoddoZip.Core;
using Microsoft.Win32;

namespace DdoddoZip.App.Views;

public sealed record ExtractRequest(string Destination, FolderMode FolderMode, OverwriteMode Overwrite, bool OpenAfter);

/// <summary>S4: where to extract and how to treat existing files.</summary>
public partial class ExtractWindow : Window
{
    private ExtractRequest? _result;

    private ExtractWindow()
    {
        InitializeComponent();
    }

    /// <param name="singleRoot">True when the chosen items already sit in one top-level folder.</param>
    public static ExtractRequest? Ask(Window? owner, string archivePath, int selectedFiles, int totalFiles, bool singleRoot)
    {
        var w = Create(owner, archivePath);
        var folderName = NamePolicy.ArchiveBaseName(archivePath);
        w.MakeFolder.Content = LocalizationManager.S("Ext_MakeFolder", folderName);
        w.MakeFolder.IsChecked = !singleRoot; // a single top folder would otherwise be nested twice
        w.SummaryText.Text = selectedFiles == totalFiles
            ? LocalizationManager.S("Ext_AllFiles", totalFiles.ToString("N0"))
            : LocalizationManager.S("Ext_SelectedFiles", selectedFiles.ToString("N0"), totalFiles.ToString("N0"));

        w.ShowDialog();
        return w._result;
    }

    /// <summary>
    /// Several archives at once: one destination (the first archive's folder to start with) and a
    /// folder per archive unless unchecked. The result's FolderMode applies to each archive.
    /// </summary>
    public static ExtractRequest? AskBatch(Window? owner, IReadOnlyList<string> archives)
    {
        var w = CreateBatch(owner, archives);
        w.ShowDialog();
        return w._result;
    }

    private static ExtractWindow CreateBatch(Window? owner, IReadOnlyList<string> archives)
    {
        var w = Create(owner, archives[0]);
        w.Title = LocalizationManager.S("Ext_BatchTitle");
        w.MakeFolder.Content = LocalizationManager.S("Ext_EachFolder");
        w.MakeFolder.IsChecked = true;
        w.SummaryText.Text = LocalizationManager.S("Ext_BatchSummary", archives.Count.ToString("N0"));
        w.ArchiveList.ItemsSource = archives.Select(Path.GetFileName).ToList();
        w.ArchiveListScroll.Visibility = Visibility.Visible;
        return w;
    }

    private static ExtractWindow Create(Window? owner, string archivePath)
    {
        var w = new ExtractWindow();
        if (owner is { IsVisible: true }) w.Owner = owner;
        else { w.WindowStartupLocation = WindowStartupLocation.CenterScreen; w.ShowInTaskbar = true; }
        w.FolderBox.Text = Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? "";
        w.OpenAfter.IsChecked = AppSettings.Current.OpenFolderAfterExtract;
        return w;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = LocalizationManager.S("Ext_PickFolder"), InitialDirectory = FolderBox.Text };
        if (dlg.ShowDialog(this) == true)
            FolderBox.Text = dlg.FolderName;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var folder = FolderBox.Text.Trim();
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder))
        {
            MessageBox.Show(this, LocalizationManager.S("Ext_FullPath"), LocalizationManager.S("Ext_Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var tag = OverwriteGroup.Children.OfType<RadioButton>().First(r => r.IsChecked == true).Tag as string;
        AppSettings.Current.OpenFolderAfterExtract = OpenAfter.IsChecked == true;
        AppSettings.Current.Save();

        _result = new ExtractRequest(
            folder,
            MakeFolder.IsChecked == true ? FolderMode.Always : FolderMode.Never,
            Enum.Parse<OverwriteMode>(tag!),
            OpenAfter.IsChecked == true);
        Close();
    }
}
