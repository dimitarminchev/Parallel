using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Android.Content;
using Android.Media;
using Android.Media.Audiofx;
using Parallel.Client.Audio;
using AFormat = Parallel.Shared.Protocol.AudioFormat;

namespace Parallel.Client.Droid;

/// <summary>
/// Android audio: AudioRecord (voice-communication source, so the platform echo canceller and
/// noise suppressor apply) and an AudioTrack fed by a mixer thread. Each remote participant has a
/// small jitter buffer; the blocking AudioTrack.Write paces the mixer in real time, which also makes
/// it the clock for the meeting recorder.
/// </summary>
internal sealed class AndroidAudioEngine : IAudioEngine
{
    private const int MaxQueuedFrames = 15;   // 300 ms: beyond this, latency is trimmed
    private const int PrebufferFrames = 2;    // 40 ms buffered before (re)starting a stream

    private readonly ConcurrentDictionary<int, JitterBuffer> _remote = new();
    private readonly ConcurrentQueue<short[]> _localForRecording = new();
    private readonly AudioManager? _audioManager;
    private Mode _previousMode;

    private AudioTrack? _track;
    private Thread? _playbackThread;
    private volatile bool _playing;

    private AudioRecord? _record;
    private AcousticEchoCanceler? _echoCanceler;
    private NoiseSuppressor? _noiseSuppressor;
    private Thread? _micThread;
    private volatile bool _micRunning;

    public AndroidAudioEngine()
    {
        _audioManager = Android.App.Application.Context.GetSystemService(Context.AudioService) as AudioManager;
    }

    public event Action<byte[], byte>? MicrophoneFrame;

    public Action<short[], int>? RecordingSink { get; set; }

    public bool IsMicrophoneRunning => _micRunning;

    // ------------------------------------------------------------------ playback

    public void StartPlayback()
    {
        if (_track != null) return;

        if (_audioManager != null)
        {
            // Communication mode routes through the voice path (enables hardware AEC on most phones).
            _previousMode = _audioManager.Mode;
            _audioManager.Mode = Mode.InCommunication;
#pragma warning disable CA1422 // SpeakerphoneOn is deprecated on API 31+, but still the simplest route to the loudspeaker.
            if (!IsHeadsetConnected()) _audioManager.SpeakerphoneOn = true;
#pragma warning restore CA1422
        }

        int minBuffer = AudioTrack.GetMinBufferSize(AFormat.SampleRate, ChannelOut.Mono, Encoding.Pcm16bit);
        _track = new AudioTrack.Builder()
            .SetAudioAttributes(new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.VoiceCommunication)!
                .SetContentType(AudioContentType.Speech)!
                .Build()!)
            .SetAudioFormat(new AudioFormat.Builder()
                .SetSampleRate(AFormat.SampleRate)!
                .SetEncoding(Encoding.Pcm16bit)!
                .SetChannelMask(ChannelOut.Mono)!
                .Build()!)
            .SetBufferSizeInBytes(Math.Max(minBuffer, AFormat.BytesPerFrame * 4))
            .SetTransferMode(AudioTrackMode.Stream)
            .Build();
        _track.Play();

        _playing = true;
        _playbackThread = new Thread(PlaybackLoop) { IsBackground = true, Name = "Audio playback", Priority = ThreadPriority.Highest };
        _playbackThread.Start();
    }

    private bool IsHeadsetConnected()
    {
        var devices = _audioManager?.GetDevices(GetDevicesTargets.Outputs);
        return devices != null && devices.Any(d => d.Type is AudioDeviceType.WiredHeadset or AudioDeviceType.WiredHeadphones
            or AudioDeviceType.BluetoothA2dp or AudioDeviceType.BluetoothSco or AudioDeviceType.UsbHeadset);
    }

    private void PlaybackLoop()
    {
        var mix = new float[AFormat.SamplesPerFrame];
        var output = new short[AFormat.SamplesPerFrame];
        var record = new short[AFormat.SamplesPerFrame];

        while (_playing)
        {
            Array.Clear(mix);
            foreach (var buffer in _remote.Values) buffer.MixInto(mix);

            for (int i = 0; i < mix.Length; i++)
                output[i] = (short)Math.Clamp(mix[i], short.MinValue, short.MaxValue);

            var sink = RecordingSink;
            if (sink != null)
            {
                // The recording also contains our own voice, which is never played back locally.
                _localForRecording.TryDequeue(out var local);
                for (int i = 0; i < record.Length; i++)
                    record[i] = (short)Math.Clamp(mix[i] + (local != null ? local[i] : 0), short.MinValue, short.MaxValue);
                sink(record, record.Length);
            }
            else
            {
                _localForRecording.Clear();
            }

            try
            {
                _track?.Write(output, 0, output.Length);   // blocks until there is room: real-time pacing
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AudioTrack write failed: {ex.Message}");
                Thread.Sleep(AFormat.FrameMilliseconds);
            }
        }
    }

    public void PlayRemote(int participantId, ReadOnlySpan<byte> pcm)
    {
        var buffer = _remote.GetOrAdd(participantId, _ => new JitterBuffer());
        var samples = MemoryMarshal.Cast<byte, short>(pcm).ToArray();
        buffer.Add(samples);
    }

    public void RemoveParticipant(int participantId) => _remote.TryRemove(participantId, out _);

    // ------------------------------------------------------------------ microphone

    public void StartMicrophone(int deviceNumber = 0)
    {
        if (_micRunning) return;

        int minBuffer = AudioRecord.GetMinBufferSize(AFormat.SampleRate, ChannelIn.Mono, Encoding.Pcm16bit);
        var record = new AudioRecord(AudioSource.VoiceCommunication, AFormat.SampleRate, ChannelIn.Mono, Encoding.Pcm16bit,
            Math.Max(minBuffer, AFormat.BytesPerFrame * 8));
        if (record.State != State.Initialized)
        {
            record.Release();
            throw new InvalidOperationException("The microphone could not be opened. Check that Parallel has microphone permission.");
        }

        if (AcousticEchoCanceler.IsAvailable)
        {
            _echoCanceler = AcousticEchoCanceler.Create(record.AudioSessionId);
            _echoCanceler?.SetEnabled(true);
        }
        if (NoiseSuppressor.IsAvailable)
        {
            _noiseSuppressor = NoiseSuppressor.Create(record.AudioSessionId);
            _noiseSuppressor?.SetEnabled(true);
        }

        record.StartRecording();
        _record = record;
        _micRunning = true;
        _micThread = new Thread(MicrophoneLoop) { IsBackground = true, Name = "Microphone", Priority = ThreadPriority.Highest };
        _micThread.Start();
    }

    private void MicrophoneLoop()
    {
        while (_micRunning)
        {
            var frame = new byte[AFormat.BytesPerFrame];
            int filled = 0;
            while (filled < frame.Length && _micRunning)
            {
                int n = _record?.Read(frame, filled, frame.Length - filled) ?? -1;
                if (n <= 0) { Thread.Sleep(5); continue; }
                filled += n;
            }
            if (filled < frame.Length) break;

            if (RecordingSink != null && _localForRecording.Count < MaxQueuedFrames)
                _localForRecording.Enqueue(MemoryMarshal.Cast<byte, short>(frame).ToArray());

            MicrophoneFrame?.Invoke(frame, AudioLevel.Compute(frame));
        }
    }

    public void StopMicrophone()
    {
        if (!_micRunning) return;
        _micRunning = false;
        try { _record?.Stop(); } catch { }
        _micThread?.Join(500);
        _micThread = null;
        _echoCanceler?.Release(); _echoCanceler = null;
        _noiseSuppressor?.Release(); _noiseSuppressor = null;
        _record?.Release();
        _record = null;
    }

    public void Dispose()
    {
        StopMicrophone();
        _playing = false;
        _playbackThread?.Join(500);
        _playbackThread = null;
        if (_track != null)
        {
            try { _track.Stop(); } catch { }
            _track.Release();
            _track = null;
        }
        if (_audioManager != null)
        {
#pragma warning disable CA1422
            _audioManager.SpeakerphoneOn = false;
#pragma warning restore CA1422
            _audioManager.Mode = _previousMode;
        }
        _remote.Clear();
    }

    /// <summary>Per-participant queue of 20 ms frames with a short prebuffer and latency trimming.</summary>
    private sealed class JitterBuffer
    {
        private readonly ConcurrentQueue<short[]> _frames = new();
        private bool _started;

        public void Add(short[] frame)
        {
            _frames.Enqueue(frame);
            // If a burst piled up (network hiccup), drop the oldest audio rather than lag behind.
            while (_frames.Count > MaxQueuedFrames && _frames.TryDequeue(out _)) { }
        }

        public void MixInto(float[] mix)
        {
            if (!_started)
            {
                if (_frames.Count < PrebufferFrames) return;
                _started = true;
            }
            if (!_frames.TryDequeue(out var frame))
            {
                _started = false;   // underrun: rebuild a small cushion before resuming
                return;
            }
            int n = Math.Min(frame.Length, mix.Length);
            for (int i = 0; i < n; i++) mix[i] += frame[i];
        }
    }
}
