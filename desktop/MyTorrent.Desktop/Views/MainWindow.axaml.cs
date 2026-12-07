using Avalonia.Controls;
using Avalonia.Input;
using MyTorrent.Desktop.Platform;
using MyTorrent.UI.ViewModels;

namespace MyTorrent.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly Func<bool> _shouldHideToTrayOnClose;
    private readonly Action _onActuallyClosing;
    private bool _forceClose;

    public MainWindow()
    {
        _shouldHideToTrayOnClose = () => false;
        _onActuallyClosing = () => { };
        InitializeComponent();
    }

    public MainWindow(
        MainShellViewModel viewModel,
        IPlatformIntegration platform,
        Func<bool> shouldHideToTrayOnClose,
        Action onActuallyClosing)
    {
        _shouldHideToTrayOnClose = shouldHideToTrayOnClose;
        _onActuallyClosing = onActuallyClosing;
        DataContext = viewModel;
        InitializeComponent();
        platform.ConfigureWindowBackdrop(this);
        Closing += OnMainWindowClosing;
        PointerPressed += OnTitleBarDragCheck;
    }

    private void OnTitleBarDragCheck(object? sender, PointerPressedEventArgs e)
    {
        // Allow dragging the extended-client-area window from the top 36px strip
        var pt = e.GetCurrentPoint(this);
        if (pt.Properties.IsLeftButtonPressed && pt.Position.Y <= 36)
        {
            BeginMoveDrag(e);
        }
    }

    public void ForceCloseWindow()
    {
        _forceClose = true;
        Close();
    }

    private void OnMainWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_forceClose && _shouldHideToTrayOnClose())
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _onActuallyClosing();
    }
}
