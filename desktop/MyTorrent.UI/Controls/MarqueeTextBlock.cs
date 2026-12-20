using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace MyTorrent.UI.Controls;

/// <summary>
/// Displays single-line ellipsis-trimmed text at rest and smoothly marquees overflowing
/// titles in a seamless loop while <see cref="IsActive"/> is true (for example on card hover).
/// </summary>
public sealed class MarqueeTextBlock : UserControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<MarqueeTextBlock, string?>(nameof(Text));

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<MarqueeTextBlock, bool>(nameof(IsActive));

    public static readonly StyledProperty<double> GapProperty =
        AvaloniaProperty.Register<MarqueeTextBlock, double>(nameof(Gap), 36.0);

    public static readonly StyledProperty<double> SpeedPixelsPerSecondProperty =
        AvaloniaProperty.Register<MarqueeTextBlock, double>(nameof(SpeedPixelsPerSecond), 42.0);

    public static readonly StyledProperty<double> StartDelaySecondsProperty =
        AvaloniaProperty.Register<MarqueeTextBlock, double>(nameof(StartDelaySeconds), 0.28);

    private static readonly IBrush EdgeFadeMask = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Colors.Transparent, 0.0),
            new GradientStop(Colors.Black, 0.06),
            new GradientStop(Colors.Black, 0.94),
            new GradientStop(Colors.Transparent, 1.0)
        }
    };

    private readonly TextBlock _staticText;
    private readonly Canvas _marqueeCanvas;
    private readonly TextBlock _primaryText;
    private readonly TextBlock _duplicateText;
    private readonly TranslateTransform _primaryTransform = new();
    private readonly TranslateTransform _duplicateTransform = new();
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();

    private double _textWidth;
    private double _offset;
    private double _elapsedSinceStart;
    private bool _isScrolling;

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public double Gap
    {
        get => GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    public double SpeedPixelsPerSecond
    {
        get => GetValue(SpeedPixelsPerSecondProperty);
        set => SetValue(SpeedPixelsPerSecondProperty, value);
    }

    public double StartDelaySeconds
    {
        get => GetValue(StartDelaySecondsProperty);
        set => SetValue(StartDelaySecondsProperty, value);
    }

    public MarqueeTextBlock()
    {
        ClipToBounds = true;
        HorizontalAlignment = HorizontalAlignment.Stretch;

        _staticText = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        _primaryText = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            RenderTransform = _primaryTransform
        };

        _duplicateText = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            RenderTransform = _duplicateTransform
        };

        _marqueeCanvas = new Canvas
        {
            ClipToBounds = true,
            IsVisible = false,
            IsHitTestVisible = false,
            OpacityMask = EdgeFadeMask
        };
        _marqueeCanvas.Children.Add(_primaryText);
        _marqueeCanvas.Children.Add(_duplicateText);

        var root = new Panel { ClipToBounds = true };
        root.Children.Add(_staticText);
        root.Children.Add(_marqueeCanvas);
        Content = root;

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _timer.Tick += OnTick;

        SyncTypography();
        SyncText();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TextProperty)
        {
            SyncText();
            UpdateMarqueeState();
        }
        else if (change.Property == IsActiveProperty ||
                 change.Property == GapProperty ||
                 change.Property == BoundsProperty)
        {
            UpdateMarqueeState();
        }
        else if (change.Property == FontFamilyProperty ||
                 change.Property == FontSizeProperty ||
                 change.Property == FontWeightProperty ||
                 change.Property == FontStyleProperty ||
                 change.Property == ForegroundProperty)
        {
            SyncTypography();
            UpdateMarqueeState();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopMarquee();
    }

    private void SyncText()
    {
        var value = Text ?? string.Empty;
        _staticText.Text = value;
        _primaryText.Text = value;
        _duplicateText.Text = value;
    }

    private void SyncTypography()
    {
        ApplyTypography(_staticText);
        ApplyTypography(_primaryText);
        ApplyTypography(_duplicateText);
    }

    private void ApplyTypography(TextBlock tb)
    {
        tb.FontFamily = FontFamily;
        tb.FontSize = FontSize;
        tb.FontWeight = FontWeight;
        tb.FontStyle = FontStyle;
        tb.Foreground = Foreground;
    }

    private void UpdateMarqueeState()
    {
        if (!IsActive || string.IsNullOrEmpty(Text) || Bounds.Width <= 0)
        {
            StopMarquee();
            return;
        }

        _primaryText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _textWidth = _primaryText.DesiredSize.Width;

        if (_textWidth <= Bounds.Width + 1.0)
        {
            StopMarquee();
            return;
        }

        if (!_timer.IsEnabled)
        {
            _offset = 0;
            _elapsedSinceStart = 0;
            _isScrolling = false;
            PositionTracks();
            _clock.Restart();
            _timer.Start();
        }
        else
        {
            PositionTracks();
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!IsActive || Bounds.Width <= 0 || _textWidth <= Bounds.Width + 1.0)
        {
            StopMarquee();
            return;
        }

        var dt = Math.Min(_clock.Elapsed.TotalSeconds, 0.05);
        _clock.Restart();

        _elapsedSinceStart += dt;
        if (_elapsedSinceStart < StartDelaySeconds)
            return;

        if (!_isScrolling)
        {
            _isScrolling = true;
            _staticText.Opacity = 0;
            _marqueeCanvas.IsVisible = true;
        }

        var cycle = _textWidth + Math.Max(12.0, Gap);
        _offset -= SpeedPixelsPerSecond * dt;
        if (_offset <= -cycle)
            _offset += cycle;

        PositionTracks();
    }

    private void PositionTracks()
    {
        var cycle = _textWidth + Math.Max(12.0, Gap);
        var top = Math.Max(0, (Bounds.Height - _primaryText.DesiredSize.Height) / 2.0);
        Canvas.SetTop(_primaryText, top);
        Canvas.SetTop(_duplicateText, top);
        Canvas.SetLeft(_primaryText, 0);
        Canvas.SetLeft(_duplicateText, cycle);
        _primaryTransform.X = _offset;
        _duplicateTransform.X = _offset;
    }

    private void StopMarquee()
    {
        if (_timer.IsEnabled)
            _timer.Stop();
        _clock.Reset();
        _isScrolling = false;
        _offset = 0;
        _elapsedSinceStart = 0;
        _primaryTransform.X = 0;
        _duplicateTransform.X = 0;
        _marqueeCanvas.IsVisible = false;
        _staticText.Opacity = 1;
    }
}
