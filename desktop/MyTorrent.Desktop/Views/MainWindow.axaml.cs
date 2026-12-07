using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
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
        KeyDown += OnMainWindowKeyDown;
    }

    private void OnMainWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || DataContext is not MainShellViewModel vm) return;
        var ctrlOrMeta = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (vm.HandleGlobalKey(e.Key.ToString(), ctrlOrMeta, shift))
            e.Handled = true;
    }

    private void OnTitleBarDragCheck(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled) return;
        // Drag/double-click maximize only from non-interactive chrome in the top 38px strip
        var pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed || pt.Position.Y > 38) return;

        if (e.Source is Visual src)
        {
            var isInteractive = src.GetVisualAncestors().Append(src).Any(v =>
                v is Button or TextBox or ComboBox or CheckBox or NumericUpDown or ScrollBar or ListBoxItem);
            if (isInteractive) return;
        }

        if (e.ClickCount >= 2 && CanMaximize)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            e.Handled = true;
            return;
        }

        BeginMoveDrag(e);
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
