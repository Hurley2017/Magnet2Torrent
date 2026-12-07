using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using MyTorrent.UI.ViewModels;

namespace MyTorrent.UI.Views;

public partial class DownloadsView : UserControl
{
    public DownloadsView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DropEvent, OnDropAsync);
    }

    private void MagnetPasteBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is DownloadsViewModel vm)
        {
            e.Handled = true;
            vm.AddFromInputCommand.Execute(null);
        }
    }

    private async void OnDropAsync(object? sender, DragEventArgs e)
    {
        if (DataContext is not DownloadsViewModel vm) return;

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
        await vm.HandleDroppedPayloadsAsync(paths, text);
    }
}
