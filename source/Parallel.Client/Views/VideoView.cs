using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;
using Parallel.Client.Media;

namespace Parallel.Client.Views;

/// <summary>Renders a <see cref="VideoSource"/> with Skia. Redraws are coalesced to at most one per UI frame.</summary>
public sealed class VideoView : SKCanvasView
{
    private VideoSource? _source;
    private int _redrawPending;

    public VideoView()
    {
        IgnorePixelScaling = false;
        BackgroundColor = Colors.Transparent;
    }

    public VideoSource? Source
    {
        get => _source;
        set
        {
            if (ReferenceEquals(_source, value)) return;
            if (_source != null) _source.FrameChanged -= OnFrameChanged;
            _source = value;
            if (_source != null) _source.FrameChanged += OnFrameChanged;
            InvalidateSurface();
        }
    }

    /// <summary>Shown in a circle when there is no video.</summary>
    public string? Initials { get; set; }

    /// <summary>Crop to fill the view (cameras) instead of letterboxing (screen shares).</summary>
    public bool Fill { get; set; } = true;

    /// <summary>Text drawn when there is no frame and no initials (e.g. "Waiting for screen...").</summary>
    public string? EmptyText { get; set; }

    private void OnFrameChanged()
    {
        if (Interlocked.Exchange(ref _redrawPending, 1) == 1) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Volatile.Write(ref _redrawPending, 0);
            InvalidateSurface();
        });
    }

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        canvas.Clear(FrameDrawing.TileBackground);
        var rect = SKRect.Create(0, 0, e.Info.Width, e.Info.Height);

        var frame = _source?.Acquire();
        try
        {
            if (frame != null)
            {
                FrameDrawing.DrawImage(canvas, frame.Image, rect, Fill);
            }
            else if (Initials != null)
            {
                FrameDrawing.DrawPlaceholder(canvas, rect, Initials);
            }
            else if (EmptyText != null)
            {
                using var font = new SKFont(SKTypeface.Default, Math.Max(14, e.Info.Height / 30f));
                using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, 160) };
                canvas.DrawText(EmptyText, rect.MidX, rect.MidY, SKTextAlign.Center, font, paint);
            }
        }
        finally
        {
            frame?.Release();
        }
    }

    /// <summary>Stops listening to the source; call when the view leaves the layout.</summary>
    public void Detach() => Source = null;
}
