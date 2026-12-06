using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Parallel.Client.Audio;
using Parallel.Shared.Protocol;

namespace Parallel.Client.Linux.Platform;

/// <summary>
/// Microphone capture and multi-participant playback (16 kHz mono PCM16) through the PulseAudio "simple"
/// API, which Ubuntu's PipeWire also serves (pipewire-pulse). Like the Windows engine: each remote
/// participant has a small jitter buffer, a playback thread mixes them in 20 ms frames, and the mix plus
/// the local microphone goes to the meeting recorder.
/// </summary>
internal sealed class PulseAudioEngine : IAudioEngine
{
    private const int FrameSamples = AudioFormat.SampleRate * AudioFormat.FrameMilliseconds / 1000;
    private const int MaxJitterSamples = AudioFormat.SampleRate * 300 / 1000;

    private readonly ConcurrentDictionary<int, PcmQueue> _remote = new();
    private readonly PcmQueue _localForRecording = new();
    private Thread? _playbackThread, _microphoneThread;
    private volatile bool _playing, _recording;
    private IntPtr _playback, _microphone;

    public event Action<byte[], byte>? MicrophoneFrame;
    public Action<short[], int>? RecordingSink { get; set; }
    public bool IsMicrophoneRunning => _recording;

    // ------------------------------------------------------------------ devices

    /// <summary>"Default microphone" first, then the PulseAudio sources (without speaker monitors), by description.</summary>
    public static IReadOnlyList<(string Name, string? Device)> GetMicrophones()
    {
        var list = new List<(string, string?)> { ("Default microphone", null) };
        try
        {
            using var pactl = Process.Start(new ProcessStartInfo("pactl", "list sources")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                Environment = { ["LC_ALL"] = "C" },
            });
            if (pactl == null) return list;
            string output = pactl.StandardOutput.ReadToEnd();
            pactl.WaitForExit(2000);
            string? name = null;
            foreach (var raw in output.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("Name: ")) name = line[6..];
                else if (line.StartsWith("Description: ") && name != null)
                {
                    if (!name.EndsWith(".monitor")) list.Add((line[13..], name));
                    name = null;
                }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // pactl (package pulseaudio-utils) is missing: only the default microphone is offered.
        }
        return list;
    }

    // ------------------------------------------------------------------ playback

    public void StartPlayback()
    {
        if (_playing) return;
        // About 60 ms of output buffering: low latency without underruns.
        _playback = Pulse.Open(Pulse.StreamPlayback, null, "Meeting audio", targetBytes: FrameSamples * 2 * 3);
        _playing = true;
        _playbackThread = new Thread(PlaybackLoop) { IsBackground = true, Name = "Audio playback", Priority = ThreadPriority.Highest };
        _playbackThread.Start();
    }

    private void PlaybackLoop()
    {
        var mix = new float[FrameSamples];
        var samples = new short[FrameSamples];
        var local = new short[FrameSamples];
        var pcm = new short[FrameSamples];
        try
        {
            while (_playing)
            {
                Array.Clear(mix);
                foreach (var queue in _remote.Values)
                {
                    int read = queue.Read(samples);
                    for (int i = 0; i < read; i++) mix[i] += samples[i] / 32768f;
                }
                for (int i = 0; i < FrameSamples; i++) pcm[i] = (short)(Math.Clamp(mix[i], -1f, 1f) * short.MaxValue);

                // Blocks until the server has room: this paces the loop at real time.
                Pulse.Write(_playback, MemoryMarshal.AsBytes(pcm.AsSpan()));

                var sink = RecordingSink;
                if (sink != null)
                {
                    int read = _localForRecording.Read(local);
                    for (int i = 0; i < FrameSamples; i++)
                    {
                        float both = mix[i] + (i < read ? local[i] / 32768f : 0);
                        pcm[i] = (short)(Math.Clamp(both, -1f, 1f) * short.MaxValue);
                    }
                    sink(pcm, FrameSamples);
                }
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Audio playback stopped: {ex.Message}");
        }
    }

    public void PlayRemote(int participantId, ReadOnlySpan<byte> pcm)
    {
        var queue = _remote.GetOrAdd(participantId, _ => new PcmQueue());
        // If the network delivered a burst, drop the backlog instead of letting latency creep up.
        if (queue.Count > MaxJitterSamples) queue.Clear();
        queue.Write(MemoryMarshal.Cast<byte, short>(pcm));
    }

    public void RemoveParticipant(int participantId) => _remote.TryRemove(participantId, out _);

    // ------------------------------------------------------------------ microphone

    public void StartMicrophone(int deviceNumber = 0)
    {
        if (_recording) return;
        var mics = GetMicrophones();
        string? device = mics[Math.Clamp(deviceNumber, 0, mics.Count - 1)].Device;
        _microphone = Pulse.Open(Pulse.StreamRecord, device, "Microphone", targetBytes: FrameSamples * 2);
        _recording = true;
        _microphoneThread = new Thread(MicrophoneLoop) { IsBackground = true, Name = "Microphone", Priority = ThreadPriority.AboveNormal };
        _microphoneThread.Start();
    }

    private void MicrophoneLoop()
    {
        var handle = _microphone;
        try
        {
            while (_recording)
            {
                var frame = new byte[AudioFormat.BytesPerFrame];
                Pulse.Read(handle, frame);
                if (!_recording) break;
                if (RecordingSink != null) _localForRecording.Write(MemoryMarshal.Cast<byte, short>(frame.AsSpan()));
                MicrophoneFrame?.Invoke(frame, AudioLevel.Compute(frame));
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Microphone stopped: {ex.Message}");
        }
    }

    public void StopMicrophone()
    {
        if (!_recording) return;
        _recording = false;
        _microphoneThread?.Join(TimeSpan.FromSeconds(1));   // a read returns within one 20 ms frame
        _microphoneThread = null;
        Pulse.Close(ref _microphone);
        _localForRecording.Clear();
    }

    public void Dispose()
    {
        StopMicrophone();
        _playing = false;
        _playbackThread?.Join(TimeSpan.FromSeconds(1));
        _playbackThread = null;
        Pulse.Close(ref _playback);
        _remote.Clear();
    }
}

/// <summary>A thread-safe FIFO of PCM samples (one participant's jitter buffer).</summary>
internal sealed class PcmQueue
{
    private readonly object _lock = new();
    private short[] _buffer = new short[AudioFormat.SampleRate];   // grows if needed
    private int _start, _count;

    public int Count { get { lock (_lock) return _count; } }

    public void Write(ReadOnlySpan<short> samples)
    {
        lock (_lock)
        {
            if (_count + samples.Length > _buffer.Length)
            {
                var bigger = new short[Math.Max(_buffer.Length * 2, _count + samples.Length)];
                CopyOut(bigger.AsSpan(0, _count));
                _buffer = bigger;
                _start = 0;
            }
            int end = (_start + _count) % _buffer.Length;
            int first = Math.Min(samples.Length, _buffer.Length - end);
            samples[..first].CopyTo(_buffer.AsSpan(end));
            samples[first..].CopyTo(_buffer);
            _count += samples.Length;
        }
    }

    /// <summary>Copies up to <paramref name="destination"/>.Length samples; returns how many.</summary>
    public int Read(Span<short> destination)
    {
        lock (_lock)
        {
            int n = Math.Min(destination.Length, _count);
            CopyOut(destination[..n]);
            _start = (_start + n) % _buffer.Length;
            _count -= n;
            return n;
        }
    }

    public void Clear() { lock (_lock) { _start = 0; _count = 0; } }

    private void CopyOut(Span<short> destination)
    {
        int first = Math.Min(destination.Length, _buffer.Length - _start);
        _buffer.AsSpan(_start, first).CopyTo(destination);
        _buffer.AsSpan(0, destination.Length - first).CopyTo(destination[first..]);
    }
}

/// <summary>The PulseAudio simple API (libpulse-simple.so.0).</summary>
internal static unsafe partial class Pulse
{
    private const string SimpleLib = "libpulse-simple.so.0";
    private const string Lib = "libpulse.so.0";

    public const int StreamPlayback = 1, StreamRecord = 2;
    private const int SampleS16Le = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttr
    {
        public uint MaxLength, TLength, PreBuf, MinReq, FragSize;
    }

    /// <param name="targetBytes">Playback: the target buffer length. Record: the fragment size.</param>
    public static IntPtr Open(int direction, string? device, string streamName, int targetBytes)
    {
        var spec = new SampleSpec { Format = SampleS16Le, Rate = AudioFormat.SampleRate, Channels = AudioFormat.Channels };
        var attr = new BufferAttr { MaxLength = uint.MaxValue, TLength = uint.MaxValue, PreBuf = uint.MaxValue, MinReq = uint.MaxValue, FragSize = uint.MaxValue };
        if (direction == StreamPlayback) { attr.TLength = (uint)targetBytes; attr.MinReq = (uint)AudioFormat.BytesPerFrame; }
        else attr.FragSize = (uint)targetBytes;

        IntPtr handle;
        int error;
        try
        {
            handle = pa_simple_new(null, "Parallel", direction, device, streamName, &spec, IntPtr.Zero, &attr, &error);
        }
        catch (DllNotFoundException)
        {
            throw new InvalidOperationException("PulseAudio client library not found (package libpulse0).");
        }
        if (handle == IntPtr.Zero) throw new InvalidOperationException($"Audio device unavailable: {ErrorText(error)}");
        return handle;
    }

    public static void Write(IntPtr handle, ReadOnlySpan<byte> data)
    {
        int error;
        fixed (byte* p = data)
            if (pa_simple_write(handle, p, (nuint)data.Length, &error) < 0) throw new IOException(ErrorText(error));
    }

    public static void Read(IntPtr handle, Span<byte> data)
    {
        int error;
        fixed (byte* p = data)
            if (pa_simple_read(handle, p, (nuint)data.Length, &error) < 0) throw new IOException(ErrorText(error));
    }

    public static void Close(ref IntPtr handle)
    {
        if (handle != IntPtr.Zero) pa_simple_free(handle);
        handle = IntPtr.Zero;
    }

    private static string ErrorText(int error)
    {
        try { return Marshal.PtrToStringUTF8(pa_strerror(error)) ?? $"error {error}"; }
        catch (DllNotFoundException) { return $"error {error}"; }
    }

    [LibraryImport(SimpleLib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr pa_simple_new(string? server, string name, int direction, string? device, string streamName,
        SampleSpec* spec, IntPtr channelMap, BufferAttr* attr, int* error);
    [LibraryImport(SimpleLib)] private static partial int pa_simple_write(IntPtr s, byte* data, nuint bytes, int* error);
    [LibraryImport(SimpleLib)] private static partial int pa_simple_read(IntPtr s, byte* data, nuint bytes, int* error);
    [LibraryImport(SimpleLib)] private static partial void pa_simple_free(IntPtr s);
    [LibraryImport(Lib)] private static partial IntPtr pa_strerror(int error);
}
