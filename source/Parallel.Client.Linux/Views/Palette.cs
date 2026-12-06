using Avalonia.Media;

namespace Parallel.Client.Linux.Views;

/// <summary>The app's dark palette (the same colors as the Windows and Android app).</summary>
public static class Palette
{
    public static readonly IBrush Background = Brush("#0B0B0B");
    public static readonly IBrush Panel = Brush("#1F2937");
    public static readonly IBrush Input = Brush("#111827");
    public static readonly IBrush InputBorder = Brush("#374151");
    public static readonly IBrush Control = Brush("#2B2B2B");
    public static readonly IBrush Accent = Brush("#03A9F4");
    public static readonly IBrush Danger = Brush("#F44336");
    public static readonly IBrush Success = Brush("#00D68F");
    public static readonly IBrush Inactive = Brush("#4B5563");
    public static readonly IBrush Speaking = Brush("#22C55E");
    public static readonly IBrush Text = Brushes.White;
    public static readonly IBrush TextMuted = Brush("#9CA3AF");
    public static readonly IBrush TextSubtle = Brush("#B6B6B6");
    public static readonly IBrush Overlay = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0));
    public static readonly IBrush Recording = Brush("#B91C1C");

    private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex)).ToImmutable();

    /// <summary>The brush a little lighter (hover).</summary>
    public static IBrush Lighter(IBrush brush) => brush is ISolidColorBrush solid
        ? new SolidColorBrush(Color.FromRgb(Lift(solid.Color.R), Lift(solid.Color.G), Lift(solid.Color.B)))
        : brush;

    private static byte Lift(byte value) => (byte)Math.Min(255, value + 22);
}
