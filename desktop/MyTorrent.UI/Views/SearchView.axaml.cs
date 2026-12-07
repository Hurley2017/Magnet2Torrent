using Avalonia.Controls;
using Avalonia.Input;
using MyTorrent.UI.ViewModels;

namespace MyTorrent.UI.Views;

public partial class SearchView : UserControl
{
    public SearchView()
    {
        InitializeComponent();
    }

    private void SearchInputBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SearchViewModel vm)
        {
            e.Handled = true;
            vm.SearchCommand.Execute(null);
        }
    }
}
