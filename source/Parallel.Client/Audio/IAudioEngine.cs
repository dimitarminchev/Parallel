using System.Runtime.InteropServices;

namespace Parallel.Client.Audio;

/// <summary>
/// Microphone capture and multi-participant playback at 16 kHz mono PCM16.
/// Windows: NAudio (Platforms/Windows/WindowsAudioEngine.cs). Android: AudioRecord/AudioTrack.
/// </summary>
public interface IAudioEngine : IDisposable
{
    /// <summary>Raised for every 20 ms microphone frame: PCM16 bytes and a 0-255 level.</summary>
    event Action<byte[], byte>? MicrophoneFrame;

    /// <summary>Receives the final mixed meeting audio (remote + local mic, PCM16) while set.</summary>
    Action<short[], int>? RecordingSink { get; set; }

    bool IsMicrophoneRunning { get; }

    void StartPlayback();
    void StartMicrophone(int deviceNumber = 0);
    void StopMicrophone();
    void PlayRemote(int participantId, ReadOnlySpan<byte> pcm);
    void RemoveParticipant(int participantId);
}

public static class AudioLevel
{
    /// <summary>Maps RMS loudness (-60..0 dBFS) to 0..255.</summary>
    public static byte Compute(ReadOnlySpan<byte> pcm16)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm16);
        if (samples.Length == 0) return 0;
        double sum = 0;
        foreach (var s in samples) sum += (double)s * s;
        double rms = Math.Sqrt(sum / samples.Length) / short.MaxValue;
        if (rms <= 0) return 0;
        double db = 20 * Math.Log10(rms);
        return (byte)Math.Clamp((db + 60) / 60 * 255, 0, 255);
    }
}
