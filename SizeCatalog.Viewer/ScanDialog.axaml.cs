using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace SizeCatalog.Viewer;

public partial class ScanDialog : Window
{
    private readonly string initialDestination;
    private bool destinationSelected;

    public ScanDialog() : this(Path.GetFullPath("SizeCatalog.sqlite"), 4) { }

    internal ScanDialog(string database, int workers)
    {
        InitializeComponent();
        initialDestination = database;
        Output.Text = database;
        Workers.Value = workers;
        Root.Text = Environment.CurrentDirectory;
        Drive.IsCheckedChanged += (_, _) =>
        {
            if (Drive.IsChecked != true) return;
            Drives.ItemsSource = DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => d.RootDirectory.FullName).ToArray();
            Drives.SelectedIndex = 0;
        };
        Browse.Click += async (_, _) =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                { Title = "Choose folder to scan" }).ConfigureAwait(true);
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) Root.Text = path;
        };
        Save.Click += async (_, _) =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Choose catalog destination", DefaultExtension = "sqlite",
                SuggestedFileName = Path.GetFileName(Output.Text), ShowOverwritePrompt = false,
            }).ConfigureAwait(true);
            if (file?.TryGetLocalPath() is { } path)
            {
                destinationSelected = true;
                Output.Text = path;
            }
        };
        Cancel.Click += (_, _) => Close();
        Start.Click += (_, _) =>
        {
            try { Close(Request()); }
            catch (Exception ex) { Error.Text = ex.Message; }
        };
    }

    internal ScanRequest Request()
    {
        if (string.IsNullOrWhiteSpace(Output.Text)) throw new InvalidOperationException("Specify the catalog destination.");
        var path = Path.GetFullPath(Output.Text);
        if (Directory.Exists(path)) path = Path.Combine(path, "SizeCatalog.sqlite");
        bool explicitDestination = destinationSelected || !string.Equals(Output.Text, initialDestination, StringComparison.Ordinal);
        bool replaceRoots = explicitDestination && File.Exists(path);
        if (Workers.Value is not decimal count || count < 1 || count > 256 || count != decimal.Truncate(count))
            throw new InvalidOperationException("Choose 1 to 256 workers.");
        if (SystemScope.IsChecked == true) return new(path, (int)count, ReplaceRoots: replaceRoots);
        if (Drive.IsChecked == true) return new(path, (int)count, Drive: Drives.SelectedItem as string
            ?? throw new InvalidOperationException("Select a drive."), ReplaceRoots: replaceRoots);
        if (string.IsNullOrWhiteSpace(Root.Text) || !Directory.Exists(Root.Text))
            throw new InvalidOperationException("Select an existing folder.");
        return new(path, (int)count, Folder: Root.Text, ReplaceRoots: replaceRoots);
    }
}
