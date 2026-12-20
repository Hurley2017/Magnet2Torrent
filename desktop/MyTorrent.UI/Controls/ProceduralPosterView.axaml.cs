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

    public Thickness ContentPadding => IsCompact ? new Thickness(10, 10, 10, 12) : new Thickness(14, 12, 14, 40);
    public double MonogramFontSize => IsCompact ? 44 : 72;
    public double TitleFontSize => IsCompact ? 12 : 16;
    public double NoticeFontSize => IsCompact ? 9 : 10.5;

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
        HeroStack.Spacing = IsCompact ? 4 : 6;
        GeometricFrame.Width = IsCompact ? 76 : 128;
        GeometricFrame.Height = IsCompact ? 76 : 128;
        MonogramText.FontSize = MonogramFontSize;
        TitleText.FontSize = TitleFontSize;
        TitleText.MaxLines = IsCompact ? 2 : 3;
        NoticeTextBlock.FontSize = NoticeFontSize;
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
