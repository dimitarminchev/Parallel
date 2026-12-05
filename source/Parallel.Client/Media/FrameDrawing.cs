using SkiaSharp;

namespace Parallel.Client.Media;

/// <summary>Drawing helpers shared by on-screen video views and the recording compositor.</summary>
public static class FrameDrawing
{
    public static readonly SKColor TileBackground = new(0x1F, 0x29, 0x37);
    public static readonly SKColor Accent = new(0x3B, 0x82, 0xF6);
    public static readonly SKColor Speaking = new(0x22, 0xC5, 0x5E);
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    /// <summary>Draws the image into <paramref name="dest"/>: letterboxed (fit) or cropped (fill).</summary>
    public static void DrawImage(SKCanvas canvas, SKImage image, SKRect dest, bool fill)
    {
        float scale = fill
            ? Math.Max(dest.Width / image.Width, dest.Height / image.Height)
            : Math.Min(dest.Width / image.Width, dest.Height / image.Height);
        float w = image.Width * scale, h = image.Height * scale;
        var target = SKRect.Create(dest.MidX - w / 2, dest.MidY - h / 2, w, h);
        canvas.Save();
        canvas.ClipRect(dest);
        canvas.DrawImage(image, target, Sampling);
        canvas.Restore();
    }

    public static void DrawPlaceholder(SKCanvas canvas, SKRect dest, string initials)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = Accent };
        float radius = Math.Min(dest.Width, dest.Height) * 0.18f;
        canvas.DrawCircle(dest.MidX, dest.MidY, radius, paint);
        using var font = new SKFont(SKTypeface.Default, radius * 0.8f);
        paint.Color = SKColors.White;
        canvas.DrawText(initials, dest.MidX, dest.MidY + radius * 0.28f, SKTextAlign.Center, font, paint);
    }

    public static void DrawLabel(SKCanvas canvas, SKRect dest, string text, float size)
    {
        using var font = new SKFont(SKTypeface.Default, size);
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 150) };
        float width = font.MeasureText(text) + size;
        var box = SKRect.Create(dest.Left + size * 0.5f, dest.Bottom - size * 2f, width, size * 1.5f);
        canvas.DrawRoundRect(box, size * 0.3f, size * 0.3f, paint);
        paint.Color = SKColors.White;
        canvas.DrawText(text, box.Left + size * 0.5f, box.Bottom - size * 0.42f, SKTextAlign.Left, font, paint);
    }

    /// <summary>Draws one participant tile (camera or placeholder, name label, speaking border).</summary>
    public static void DrawTile(SKCanvas canvas, SKRect dest, VideoSource source, string initials, string label, bool speaking)
    {
        using var bg = new SKPaint { Color = TileBackground };
        canvas.DrawRect(dest, bg);
        var frame = source.Acquire();
        try
        {
            if (frame != null) DrawImage(canvas, frame.Image, dest, fill: true);
            else DrawPlaceholder(canvas, dest, initials);
        }
        finally
        {
            frame?.Release();
        }
        DrawLabel(canvas, dest, label, Math.Clamp(dest.Height / 14f, 11f, 22f));
        if (speaking)
        {
            using var border = new SKPaint { Color = Speaking, IsStroke = true, StrokeWidth = 4 };
            canvas.DrawRect(SKRect.Inflate(dest, -2, -2), border);
        }
    }

    /// <summary>Lays out n tiles in a near-square grid inside bounds.</summary>
    public static IEnumerable<SKRect> Grid(SKRect bounds, int count, float gap)
    {
        if (count <= 0) yield break;
        int cols = (int)Math.Ceiling(Math.Sqrt(count * bounds.Width / bounds.Height * 9 / 16));
        cols = Math.Clamp(cols, 1, count);
        int rows = (int)Math.Ceiling(count / (double)cols);
        float w = (bounds.Width - gap * (cols + 1)) / cols;
        float h = (bounds.Height - gap * (rows + 1)) / rows;
        for (int i = 0; i < count; i++)
        {
            int r = i / cols, c = i % cols;
            yield return SKRect.Create(bounds.Left + gap + c * (w + gap), bounds.Top + gap + r * (h + gap), w, h);
        }
    }
}
