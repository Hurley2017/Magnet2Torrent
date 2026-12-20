using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MyTorrent.UI.Services;

namespace MyTorrent.UI.Controls;

public partial class ProceduralPosterView : UserControl
{
    public static readonly StyledProperty<ProceduralCoverSpec?> CoverProperty =
        AvaloniaProperty.Register<ProceduralPosterView, ProceduralCoverSpec?>(nameof(Cover));

    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<ProceduralPosterView, bool>(nameof(IsCompact), false);

    public ProceduralCoverSpec? Cover
    {
        get => GetValue(CoverProperty);
        set => SetValue(CoverProperty, value);
    }

    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public Thickness ContentPadding => IsCompact ? new Thickness(6, 6) : new Thickness(12, 10);
    public Thickness CrestPadding => IsCompact ? new Thickness(7, 4) : new Thickness(11, 6);
    public double MonogramFontSize => IsCompact ? 12 : 17;
    public double TitleFontSize => IsCompact ? 10 : 12.5;
    public double NoticeFontSize => IsCompact ? 8.5 : 10;

    public ProceduralPosterView()
    {
        InitializeComponent();
        ApplySizing();
        ApplyCoverSpec(Cover);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CoverProperty)
        {
            ApplyCoverSpec(change.GetNewValue<ProceduralCoverSpec?>());
        }
        else if (change.Property == IsCompactProperty)
        {
            ApplySizing();
        }
    }

    private void ApplySizing()
    {
        ContentGrid.Margin = ContentPadding;
        HeroStack.Margin = IsCompact ? new Thickness(0) : new Thickness(0, 24, 0, 0);
        HeroStack.Spacing = IsCompact ? 4 : 8;
        GeometricFrame.Width = IsCompact ? 76 : 128;
        GeometricFrame.Height = IsCompact ? 76 : 128;
        MonogramText.FontSize = MonogramFontSize;
        TitleText.FontSize = TitleFontSize;
        TitleText.MaxLines = IsCompact ? 2 : 3;
        NoticeTextBlock.FontSize = NoticeFontSize;
        MonogramCrest.Padding = CrestPadding;
    }

    private void ApplyCoverSpec(ProceduralCoverSpec? spec)
    {
        if (spec == null) return;

        ArtRoot.Background = spec.BackgroundBrush;
        PrimaryOrb.Fill = spec.PrimaryOrbBrush;
        PrimaryOrb.Margin = spec.PrimaryOrbMargin;
        SecondaryOrb.Fill = spec.SecondaryOrbBrush;
        SecondaryOrb.Margin = spec.SecondaryOrbMargin;

        GeometricFrame.BorderBrush = spec.AccentBrush;
        GeometricFrame.CornerRadius = new CornerRadius(spec.GeometricCornerRadius);
        GeometricFrame.RenderTransform = new RotateTransform(spec.GeometricRotationDeg);

        MonogramCrest.BorderBrush = spec.AccentBrush;
        MonogramText.Text = spec.Monogram;
        TitleText.Text = spec.DisplayTitle;
        AccentRule.Background = spec.AccentBrush;
        NoticeTextBlock.Text = spec.NoticeText;
    }
}
