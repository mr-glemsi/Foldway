using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Foldway.App.ViewModels;

namespace Foldway.App.Views;

public partial class MiniPopupWindow : Window
{
    public MiniPopupWindow()
    {
        InitializeComponent();

        DragHeader.PointerPressed += OnDragHeaderPointerPressed;
        PointerEntered += (_, _) => (DataContext as MiniPopupViewModel)?.SetPointerHover(true);
        PointerExited += (_, _) => (DataContext as MiniPopupViewModel)?.SetPointerHover(false);
        KeyDown += OnWindowKeyDown;
        SizeChanged += (_, _) => PositionBottomRight();
        Opened += (_, _) => PositionBottomRight();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MiniPopupViewModel vm)
        {
            vm.OpenFolderRequested = RevealFileInExplorer;
        }
    }

    public void ShowNearTray()
    {
        if (!IsVisible)
            Show();

        PositionBottomRight();
        Activate();
    }

    private void OnDragHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MiniPopupViewModel vm)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (vm.IsProgressMode || vm.IsDownloadingEngine)
                vm.CancelCommand.Execute(null);
            else
                vm.CloseCommand.Execute(null);
        }
        else if (e.Key == Key.Enter)
        {
            if (vm.IsPickerMode && vm.ConvertPickerCommand.CanExecute(null))
            {
                e.Handled = true;
                vm.ConvertPickerCommand.Execute(null);
            }
            else if (vm.IsMissingEngineMode && vm.DownloadAndConvertCommand.CanExecute(null))
            {
                e.Handled = true;
                vm.DownloadAndConvertCommand.Execute(null);
            }
            else if (vm.IsCompletedMode && vm.OpenFolderCommand.CanExecute(null))
            {
                e.Handled = true;
                vm.OpenFolderCommand.Execute(null);
            }
        }
    }

    private void PositionBottomRight()
    {
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is null)
            return;

        var scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
        var area = screen.WorkingArea;
        var marginPx = (int)Math.Round(16 * scaling);
        var widthPx = (int)Math.Round((Width > 0 ? Width : 400) * scaling);
        var heightPx = (int)Math.Round((Bounds.Height > 0 ? Bounds.Height : 160) * scaling);

        var x = Math.Max(area.X, area.Right - widthPx - marginPx);
        var y = Math.Max(area.Y, area.Bottom - heightPx - marginPx);
        Position = new PixelPoint(x, y);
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
