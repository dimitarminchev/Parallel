using System.Collections.Concurrent;
using System.Diagnostics;
using SkiaSharp;
using Parallel.Client.Media;
using Parallel.Shared.Protocol;

namespace Parallel.Client.Recording;

/// <summary>
/// Records the meeting as it is heard and seen: the mixed audio of everyone (including the local
/// microphone) plus a composed video layout (screen share + speakers, or the participant grid).
///
/// Timing is driven by the audio clock: every time enough audio samples have been written for the
/// next video frame, the most recent composed picture is written. Audio and video therefore stay in
/// sync for arbitrarily long meetings. Output rolls over to a new numbered file before reaching 1 GB,
/// so there is no length limit.
/// </summary>
public sealed class MeetingRecorder : IDisposable
{
    private const long SegmentLimitBytes = 1_000_000_000;

    private readonly string _folder;
    private readonly string _baseName;
    private readonly int _width, _height, _fps, _quality;
    private readonly Action<SKCanvas, int, int> _render;
    private readonly BlockingCollection<byte[]> _audioQueue = new(new ConcurrentQueue<byte[]>(), 500);
    private readonly List<string> _files = new();
    private readonly CancellationTokenSource _cts = new();
    private Thread? _composerThread;
    private Thread? _writerThread;
    private AviWriter? _writer;
    private byte[]? _latestJpeg;
    private byte[] _blankJpeg = [];
    private long _segmentSamples;
    private long _totalSamples;
    private int _segmentNumber;

    public MeetingRecorder(string folder, int width, int height, int fps, int quality, Action<SKCanvas, int, int> render)
    {
        _folder = folder;
        _width = width & ~1;
        _height = height & ~1;
        _fps = fps;
        _quality = quality;
        _render = render;
        _baseName = $"Meeting_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}";
    }

    public IReadOnlyList<string> Files { get { lock (_files) return _files.ToList(); } }

    public TimeSpan Elapsed => TimeSpan.FromSeconds((double)Interlocked.Read(ref _totalSamples) / AudioFormat.SampleRate);

    public string Folder => _folder;

    public void Start()
    {
        Directory.CreateDirectory(_folder);
        _blankJpeg = RenderFrame(blank: true);
        OpenSegment();

        _composerThread = new Thread(ComposeLoop) { IsBackground = true, Name = "Recorder composer", Priority = ThreadPriority.BelowNormal };
        _writerThread = new Thread(WriteLoop) { IsBackground = true, Name = "Recorder writer" };
        _composerThread.Start();
        _writerThread.Start();
    }

    /// <summary>Called on the audio thread with mixed PCM16 mono samples.</summary>
    public void OnAudio(short[] samples, int count)
    {
        if (_audioQueue.IsAddingCompleted) return;
        var bytes = new byte[count * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        _audioQueue.TryAdd(bytes);
    }

    private void OpenSegment()
    {
        _segmentNumber++;
        string path = Path.Combine(_folder, $"{_baseName}_part{_segmentNumber:000}.avi");
        _writer = new AviWriter(path, _width, _height, _fps, AudioFormat.SampleRate, AudioFormat.Channels, AudioFormat.BitsPerSample);
        _segmentSamples = 0;
        lock (_files) _files.Add(path);
    }

    private void ComposeLoop()
    {
        var interval = TimeSpan.FromSeconds(1.0 / _fps);
        var sw = Stopwatch.StartNew();
        long frame = 0;
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                Volatile.Write(ref _latestJpeg, RenderFrame(blank: false));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Recorder compose failed: {ex.Message}");
            }
            frame++;
            var wait = interval * frame - sw.Elapsed;
            if (wait > TimeSpan.Zero) _cts.Token.WaitHandle.WaitOne(wait);
            else frame = (long)(sw.Elapsed / interval);   // fell behind: skip ahead rather than spiral
        }
    }

    private byte[] RenderFrame(bool blank)
    {
        var info = new SKImageInfo(_width, _height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(0x11, 0x18, 0x27));
        if (!blank) _render(canvas, _width, _height);
        canvas.Flush();
        using var pixmap = surface.PeekPixels();
        return JpegCodec.EncodeBgra(pixmap.GetPixels(), _width, _height, pixmap.RowBytes, _quality);
    }

    private void WriteLoop()
    {
        try
        {
            foreach (var chunk in _audioQueue.GetConsumingEnumerable())
            {
                var writer = _writer!;
                writer.WriteAudio(chunk);
                int samples = chunk.Length / 2;
                _segmentSamples += samples;
                Interlocked.Add(ref _totalSamples, samples);

                // Emit as many video frames as the audio clock says are due.
                while ((long)writer.VideoFrames * AudioFormat.SampleRate < _segmentSamples * _fps)
                {
                    writer.WriteVideoFrame(Volatile.Read(ref _latestJpeg) ?? _blankJpeg);
                }

                if (writer.Length >= SegmentLimitBytes)
                {
                    writer.Dispose();
                    OpenSegment();
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Recorder write failed: {ex}");
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _audioQueue.CompleteAdding();
        _composerThread?.Join();
        _writerThread?.Join();
        _writer?.Dispose();
        _writer = null;
        _audioQueue.Dispose();
        _cts.Dispose();
    }
}
