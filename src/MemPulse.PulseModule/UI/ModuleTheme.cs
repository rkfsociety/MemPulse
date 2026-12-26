using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MemPulse.PulseModule.UI;

internal static class ModuleTheme
{
    public static readonly IBrush SurfaceBackground = Brush.Parse("#0D131D");
    public static readonly IBrush PanelBackground = Brush.Parse("#121B27");
    public static readonly IBrush CardBackground = Brush.Parse("#182231");
    public static readonly IBrush CardAltBackground = Brush.Parse("#1E2C3D");
    public static readonly IBrush BorderBrush = Brush.Parse("#28384A");
    public static readonly IBrush BorderSubtleBrush = Brush.Parse("#28384A");
    public static readonly IBrush AccentBrush = Brush.Parse("#35B8EA");
    public static readonly IBrush AccentSoftBrush = Brush.Parse("#193A4C");
    public static readonly IBrush SuccessBrush = Brush.Parse("#39D4B3");
    public static readonly IBrush WarningBrush = Brush.Parse("#F3B75B");
    public static readonly IBrush DangerBrush = Brush.Parse("#F36E78");
    public static readonly IBrush TextPrimary = Brush.Parse("#F1F5F9");
    public static readonly IBrush TextSecondary = Brush.Parse("#D7DFEA");
    public static readonly IBrush TextMuted = Brush.Parse("#9BAABD");
    public static readonly IBrush TrackBrush = Brush.Parse("#28384A");

    public static IBrush SeverityBrush(double usedPercent) =>
        usedPercent switch
        {
            >= 88 => DangerBrush,
            >= 72 => WarningBrush,
            _ => AccentBrush
        };

    public static Color SeverityColor(double usedPercent) =>
        usedPercent switch
        {
            >= 88 => Color.Parse("#F36E78"),
            >= 72 => Color.Parse("#F3B75B"),
            _ => Color.Parse("#35B8EA")
        };

    public static Border CreateCard(Control child, Thickness? padding = null, IBrush? background = null) =>
        new()
        {
            Background = background ?? CardBackground,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = padding ?? new Thickness(16),
            Child = child
        };

    public static Button CreatePrimaryButton(string text) =>
        new()
        {
            Content = text,
            Background = AccentBrush,
            Foreground = Brush.Parse("#08111B"),
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(16, 9),
            CornerRadius = new CornerRadius(10),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Left
        };

    public static Button CreateSecondaryButton(string text) =>
        new()
        {
            Content = text,
            Background = CardAltBackground,
            Foreground = TextPrimary,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 8),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Left
        };

    public static Button CreateCompactButton(string text) =>
        new()
        {
            Content = text,
            Background = CardAltBackground,
            Foreground = TextSecondary,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 5),
            CornerRadius = new CornerRadius(10),
            FontSize = 13
        };

    public static TextBlock CreateSectionTitle(string text) =>
        new()
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = TextPrimary
        };

    public static TextBlock CreateMutedLabel(string text, double fontSize = 13) =>
        new()
        {
            Text = text,
            FontSize = fontSize,
            Foreground = TextMuted,
            TextWrapping = TextWrapping.Wrap
        };
}
