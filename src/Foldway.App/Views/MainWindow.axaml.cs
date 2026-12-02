using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Foldway.App.ViewModels;

namespace Foldway.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
        KeyDown += OnWindowKeyDown;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainWindowViewModel vm)
        {
            vm.OpenFolderRequested = RevealFileInExplorer;
            vm.BrowseExecutableRequested = PickExecutableAsync;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.O)
        {
            e.Handled = true;
            _ = PickFilesAsync();
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
            DropZoneBorder.Classes.Add("dragover");
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        DropZoneBorder.Classes.Remove("dragover");
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        DropZoneBorder.Classes.Remove("dragover");
        if (DataContext is not MainWindowViewModel vm)
            return;

        var files = e.DataTransfer.TryGetFiles();
        if (files is null)
            return;

        var paths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>();

        vm.AddFiles(paths);
    }

    private async void OnAddFilesClick(object? sender, RoutedEventArgs e)
        => await PickFilesAsync();

    private async Task PickFilesAsync()
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        var top = GetTopLevel(this);
        if (top is null)
            return;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = true,
            Title = vm.Strings.ConvertAddFiles
        });

        var paths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>();

        vm.AddFiles(paths);
    }

    private async void OnBrowseOutputFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        var top = GetTopLevel(this);
        if (top is null)
            return;

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = false,
            Title = vm.Strings.SettingsOutputCustomFolder
        });

        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
            vm.CustomOutputDirectory = path;
    }

    private async void OnBrowseSevenZipClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        var top = GetTopLevel(this);
        if (top is null)
            return;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = vm.Strings.SettingsSevenZipPath,
            FileTypeFilter =
            [
                new FilePickerFileType("7-Zip CLI") { Patterns = ["7z.exe", "*.exe"] }
            ]
        });

        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
            vm.ManualSevenZipPath = path;
    }

    private async Task<string?> PickExecutableAsync(string engineId, string exeFileName)
    {
        var top = GetTopLevel(this);
        if (top is null)
            return null;

        var isOffice = string.Equals(engineId, "office", StringComparison.OrdinalIgnoreCase);
        var title = isOffice
            ? "Office (soffice.exe / WINWORD.EXE / POWERPNT.EXE / EXCEL.EXE)"
            : $"{engineId} ({exeFileName})";
        var patterns = isOffice
            ? new[] { "soffice.exe", "WINWORD.EXE", "POWERPNT.EXE", "EXCEL.EXE", "*.exe" }
            : new[] { exeFileName, "*.exe" };

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = title,
            FileTypeFilter =
            [
                new FilePickerFileType(isOffice ? "Office / LibreOffice CLI" : exeFileName) { Patterns = patterns }
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private static void RevealFileInExplorer(string filePath)
    {
        if (!File.Exists(filePath))
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
    }
}
