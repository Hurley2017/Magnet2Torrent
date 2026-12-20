using Avalonia.Controls;
using Avalonia.Input;
using MyTorrent.UI.ViewModels;

namespace MyTorrent.UI.Views;

public partial class LibraryView : UserControl
{
    public LibraryView()
    {
        InitializeComponent();
    }

    private void LibrarySearchInputBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is LibraryViewModel vm)
        {
            e.Handled = true;
            vm.SearchCatalogCommand.Execute(null);
        }
    }

    private void DetailBackdrop_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is LibraryViewModel vm && vm.IsDetailOpen)
        {
            vm.CloseDetailsCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void DetailCard_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private void LibraryScrollViewer_OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer sv || DataContext is not LibraryViewModel vm)
            return;

        if (sv.Extent.Height <= sv.Viewport.Height + 10)
            return;

        if (sv.Offset.Y + sv.Viewport.Height >= sv.Extent.Height - 420)
        {
            _ = vm.LoadMoreAsync();
        }
    }
}
