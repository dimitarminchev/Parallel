using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Parallel.Client.Media;
using SkiaSharp;

namespace Parallel.Client.Linux.Views;

/// <summary>
/// Draws a <see cref="VideoSource"/> with the shared Skia drawing code (<see cref="FrameDrawing"/>), straight
/// onto Avalonia's own Skia canvas. Redraws are coalesced to at most one per UI frame.
/// </summary>
public sealed class VideoView : Control
{
    private VideoSource? _source;
    private int _redrawPending;

    public VideoSource? Source
    {
        get => _source;
        set
        {
            if (ReferenceEquals(_source, value)) return;
            if (_source != null) _source.FrameChanged -= OnFrameChanged;
            _source = value;
            if (_source != null) _source.FrameChanged += OnFrameChanged;
            InvalidateVisual();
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
        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _redrawPending, 0);
            InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    public override void Render(DrawingContext context) =>
        context.Custom(new DrawOperation(new Rect(Bounds.Size), _source, Initials, Fill, EmptyText));

    /// <summary>Stops listening to the source; call when the view leaves the layout.</summary>
    public void Detach() => Source = null;

    private sealed class DrawOperation(Rect bounds, VideoSource? source, string? initials, bool fill, string? emptyText) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } leaseFeature) return;
            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            var rect = SKRect.Create(0, 0, (float)bounds.Width, (float)bounds.Height);

            canvas.Save();
            canvas.ClipRect(rect);
            using (var background = new SKPaint { Color = FrameDrawing.TileBackground })
                canvas.DrawRect(rect, background);

            var frame = source?.Acquire();
            try
            {
                if (frame != null)
                {
                    FrameDrawing.DrawImage(canvas, frame.Image, rect, fill);
                }
                else if (initials != null)
                {
                    FrameDrawing.DrawPlaceholder(canvas, rect, initials);
                }
                else if (emptyText != null)
                {
                    using var font = new SKFont(SKTypeface.Default, Math.Max(14, rect.Height / 30f));
                    using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, 160) };
                    canvas.DrawText(emptyText, rect.MidX, rect.MidY, SKTextAlign.Center, font, paint);
                }
            }
            finally
            {
                frame?.Release();
                canvas.Restore();
            }
        }
    }
}
