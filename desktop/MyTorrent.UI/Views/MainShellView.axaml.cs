using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using MyTorrent.UI.ViewModels;

namespace MyTorrent.UI.Views;

public partial class MainShellView : UserControl
{
    public MainShellView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragEnterEvent, OnDragEnter);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDropAsync);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainShellViewModel vm)
        {
            vm.FocusSearchRequested += () => SearchViewControl.FocusSearchInput();
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainShellViewModel.IsMagnetModalVisible) && vm.IsMagnetModalVisible)
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => MagnetModalInputBox.Focus());
            };
        }
    }

    private void ModalBackdrop_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainShellViewModel vm) return;
        if (vm.IsConfirmDialogVisible) vm.ConfirmDialogCancelCommand.Execute(null);
        else if (vm.IsMagnetModalVisible) vm.CloseMagnetModalCommand.Execute(null);
        else if (vm.IsFilePickerVisible) vm.CancelFilePickerCommand.Execute(null);
        e.Handled = true;
    }

    private void ModalCard_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Prevent clicks inside modal cards from bubbling to the backdrop dismiss handler
        e.Handled = true;
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (DataContext is MainShellViewModel vm && HasSupportedDragPayload(e))
        {
            vm.IsGlobalDragOver = true;
            e.DragEffects = DragDropEffects.Copy;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = HasSupportedDragPayload(e) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        if (DataContext is MainShellViewModel vm)
            vm.IsGlobalDragOver = false;
    }

    private async void OnDropAsync(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainShellViewModel vm) return;
        vm.IsGlobalDragOver = false;

        var paths = new List<string>();
        var files = e.DataTransfer.TryGetFiles();
        if (files != null)
        {
            foreach (var f in files)
            {
                var localPath = f.TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(localPath))
                    paths.Add(localPath);
            }
        }

        var text = e.DataTransfer.TryGetText();
        var handled = false;
        foreach (var p in paths)
        {
            if (p.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
            {
                await vm.HandleIncomingPayloadAsync(p);
                handled = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(text) && text.Trim().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            await vm.HandleIncomingPayloadAsync(text.Trim());
            handled = true;
        }

        if (!handled)
            vm.ShowToastError("Unsupported Drop", "Drop a .torrent file or magnet:? URI.");

        e.Handled = true;
    }

    private static bool HasSupportedDragPayload(DragEventArgs e)
    {
        if (e.DataTransfer.TryGetFiles()?.Any() == true)
            return true;
        var text = e.DataTransfer.TryGetText();
        return !string.IsNullOrWhiteSpace(text) && text.Trim().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);
    }
}
