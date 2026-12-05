using System.Collections.Concurrent;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Parallel.Shared.Protocol;

namespace Parallel.Client.Audio;

/// <summary>
/// Microphone capture and multi-participant playback (16 kHz mono PCM).
/// Each remote participant gets a small jitter buffer feeding a mixer; the mixer output passes
/// through a tap so the meeting recorder receives exactly what is played, plus the local microphone.
/// </summary>
public sealed class AudioEngine : IAudioEngine
{
    private static readonly WaveFormat PcmFormat = new(AudioFormat.SampleRate, AudioFormat.BitsPerSample, AudioFormat.Channels);
    private static readonly TimeSpan MaxJitter = TimeSpan.FromMilliseconds(300);

    private readonly ConcurrentDictionary<int, (BufferedWaveProvider Buffer, ISampleProvider Input)> _remote = new();
    private readonly MixingSampleProvider _mixer;
    private readonly RecordingTap _tap;
    private readonly BufferedWaveProvider _localForRecording;
    private WaveOut? _output;
    private WaveIn? _microphone;
    private readonly byte[] _pending = new byte[AudioFormat.BytesPerFrame];
    private int _pendingCount;

    public AudioEngine()
    {
        _mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.SampleRate, AudioFormat.Channels)) { ReadFully = true };
        _localForRecording = new BufferedWaveProvider(PcmFormat, TimeSpan.FromSeconds(1)) { DiscardOnBufferOverflow = true, ReadFully = true };
        _tap = new RecordingTap(_mixer, _localForRecording.ToSampleProvider());
    }

    /// <summary>Raised for every 20 ms microphone frame: PCM16 bytes and a 0-255 level.</summary>
    public event Action<byte[], byte>? MicrophoneFrame;

    /// <summary>Receives the final mixed meeting audio (PCM16) while set. Called on the audio thread.</summary>
    public Action<short[], int>? RecordingSink
    {
        get => _tap.Sink;
        set => _tap.Sink = value;
    }

    public bool IsMicrophoneRunning => _microphone != null;

    public static IReadOnlyList<string> GetMicrophones()
    {
        var list = new List<string>();
        for (int i = 0; i < WaveIn.DeviceCount; i++) list.Add(WaveIn.GetCapabilities(i).ProductName);
        return list;
    }

    public void StartPlayback()
    {
        if (_output != null) return;
        _output = new WaveOut { BufferMilliseconds = 40, NumberOfBuffers = 3 };
        _output.Init(_tap);
        _output.Play();
    }

    public void StartMicrophone(int deviceNumber = 0)
    {
        if (_microphone != null) return;
        if (WaveIn.DeviceCount == 0) throw new InvalidOperationException("No microphone found.");
        _microphone = new WaveIn
        {
            DeviceNumber = Math.Clamp(deviceNumber, 0, WaveIn.DeviceCount - 1),
            WaveFormat = PcmFormat,
            BufferMilliseconds = AudioFormat.FrameMilliseconds,
            NumberOfBuffers = 4,
        };
        _microphone.DataAvailable += OnMicrophoneData;
        _microphone.StartRecording();
    }

    public void StopMicrophone()
    {
        var mic = _microphone;
        _microphone = null;
        if (mic == null) return;
        mic.DataAvailable -= OnMicrophoneData;
        try { mic.StopRecording(); } catch { }
        mic.Dispose();
        _pendingCount = 0;
    }

    private void OnMicrophoneData(object? sender, WaveInEventArgs e)
    {
        // Re-slice whatever the driver delivers into exact 20 ms frames.
        int offset = 0;
        while (offset < e.BytesRecorded)
        {
            int take = Math.Min(AudioFormat.BytesPerFrame - _pendingCount, e.BytesRecorded - offset);
            Buffer.BlockCopy(e.Buffer, offset, _pending, _pendingCount, take);
            _pendingCount += take;
            offset += take;
            if (_pendingCount == AudioFormat.BytesPerFrame)
            {
                var frame = (byte[])_pending.Clone();
                _pendingCount = 0;
                if (RecordingSink != null) _localForRecording.AddSamples(frame, 0, frame.Length);
                MicrophoneFrame?.Invoke(frame, ComputeLevel(frame));
            }
        }
    }

    /// <summary>Maps RMS loudness (-60..0 dBFS) to 0..255.</summary>
    public static byte ComputeLevel(ReadOnlySpan<byte> pcm16)
    {
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm16);
        if (samples.Length == 0) return 0;
        double sum = 0;
        foreach (var s in samples) sum += (double)s * s;
        double rms = Math.Sqrt(sum / samples.Length) / short.MaxValue;
        if (rms <= 0) return 0;
        double db = 20 * Math.Log10(rms);
        return (byte)Math.Clamp((db + 60) / 60 * 255, 0, 255);
    }

    public void PlayRemote(int participantId, ReadOnlySpan<byte> pcm)
    {
        var entry = _remote.GetOrAdd(participantId, _ =>
        {
            var buffer = new BufferedWaveProvider(PcmFormat, TimeSpan.FromSeconds(1))
            {
                DiscardOnBufferOverflow = true,
                ReadFully = true,
            };
            var input = buffer.ToSampleProvider();
            _mixer.AddMixerInput(input);
            return (buffer, input);
        });

        // If the network delivered a burst, drop the backlog instead of letting latency creep up.
        if (entry.Buffer.BufferedDuration > MaxJitter) entry.Buffer.ClearBuffer();
        entry.Buffer.AddSamples(pcm);
    }

    public void RemoveParticipant(int participantId)
    {
        if (_remote.TryRemove(participantId, out var entry)) _mixer.RemoveMixerInput(entry.Input);
    }

    public void Dispose()
    {
        StopMicrophone();
        _output?.Stop();
        _output?.Dispose();
        _output = null;
        foreach (var id in _remote.Keys) RemoveParticipant(id);
    }

    /// <summary>Pass-through sample provider that hands the mixed output (+ local mic) to the recorder.</summary>
    private sealed class RecordingTap : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly ISampleProvider _local;
        private float[] _localBuffer = [];
        private short[] _pcm = [];

        public RecordingTap(ISampleProvider source, ISampleProvider local)
        {
            _source = source;
            _local = local;
        }

        public volatile Action<short[], int>? Sink;

        public WaveFormat WaveFormat => _source.WaveFormat;

        public int Read(Span<float> buffer)
        {
            int read = _source.Read(buffer);
            var sink = Sink;
            if (sink == null || read == 0) return read;

            if (_localBuffer.Length < read) _localBuffer = new float[read];
            if (_pcm.Length < read) _pcm = new short[read];
            _local.Read(_localBuffer.AsSpan(0, read));
            for (int i = 0; i < read; i++)
            {
                float mixed = buffer[i] + _localBuffer[i];
                _pcm[i] = (short)(Math.Clamp(mixed, -1f, 1f) * short.MaxValue);
            }
            sink(_pcm, read);
            return read;
        }
    }
}
