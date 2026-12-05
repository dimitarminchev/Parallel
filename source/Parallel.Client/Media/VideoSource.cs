using SkiaSharp;

namespace Parallel.Client.Media;

/// <summary>An immutable decoded picture shared between the decoder, the UI and the recorder.</summary>
public sealed class SharedFrame
{
    private readonly SKImage _image;
    private int _refs = 1;

    public SharedFrame(SKImage image) => _image = image;

    public SKImage Image => _image;

    internal void AddRef() => Interlocked.Increment(ref _refs);

    public void Release()
    {
        if (Interlocked.Decrement(ref _refs) == 0) _image.Dispose();
    }
}

/// <summary>
/// Holds the latest frame of one video stream (a camera or a shared screen).
/// Readers <see cref="Acquire"/> a frame, draw it and <see cref="SharedFrame.Release"/> it,
/// so a frame is never disposed while someone is still drawing it.
/// </summary>
public sealed class VideoSource
{
    private readonly object _lock = new();
    private SharedFrame? _current;

    public event Action? FrameChanged;

    public bool HasFrame { get { lock (_lock) return _current != null; } }

    /// <summary>Takes ownership of <paramref name="image"/>.</summary>
    public void Publish(SKImage image)
    {
        var frame = new SharedFrame(image);
        SharedFrame? old;
        lock (_lock) { old = _current; _current = frame; }
        old?.Release();
        FrameChanged?.Invoke();
    }

    public SharedFrame? Acquire()
    {
        lock (_lock)
        {
            _current?.AddRef();
            return _current;
        }
    }

    public void Clear()
    {
        SharedFrame? old;
        lock (_lock) { old = _current; _current = null; }
        if (old != null)
        {
            old.Release();
            FrameChanged?.Invoke();
        }
    }
}
