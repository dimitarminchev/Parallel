using System.Text;

namespace Parallel.Client.Recording;

/// <summary>
/// Minimal AVI (RIFF) writer: one Motion-JPEG video stream + one PCM audio stream, with an idx1 index.
/// Plays in VLC, Windows Media Player / Movies &amp; TV, ffmpeg, Premiere, etc.
/// AVI 1.0 is limited to ~2 GB, so <see cref="MeetingRecorder"/> rolls over to a new file well before that.
/// </summary>
public sealed class AviWriter : IDisposable
{
    private const uint AVIF_HASINDEX = 0x10;
    private const uint AVIF_ISINTERLEAVED = 0x100;
    private const uint AVIIF_KEYFRAME = 0x10;

    private readonly FileStream _stream;
    private readonly BinaryWriter _writer;
    private readonly int _width, _height, _fps;
    private readonly int _sampleRate, _channels, _bitsPerSample;
    private readonly List<(uint FourCC, uint Flags, uint Offset, uint Size)> _index = new(64 * 1024);
    private long _moviListPosition;
    private int _videoFrames;
    private long _audioBytes;
    private int _maxVideoChunk, _maxAudioChunk;
    private bool _disposed;

    private static readonly uint Fcc00dc = FourCC("00dc");
    private static readonly uint Fcc01wb = FourCC("01wb");

    public AviWriter(string path, int width, int height, int fps, int sampleRate, int channels, int bitsPerSample)
    {
        _width = width; _height = height; _fps = fps;
        _sampleRate = sampleRate; _channels = channels; _bitsPerSample = bitsPerSample;
        _stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 20);
        _writer = new BinaryWriter(_stream, Encoding.ASCII, leaveOpen: true);

        WriteHeaders();
        _moviListPosition = _stream.Position;
        WriteFourCC("LIST");
        _writer.Write(0u);              // patched on close
        WriteFourCC("movi");
    }

    public string Path => _stream.Name;
    public long Length => _stream.Position;
    public int VideoFrames => _videoFrames;

    public void WriteVideoFrame(ReadOnlySpan<byte> jpeg)
    {
        WriteChunk(Fcc00dc, jpeg, AVIIF_KEYFRAME);
        _videoFrames++;
        _maxVideoChunk = Math.Max(_maxVideoChunk, jpeg.Length);
    }

    public void WriteAudio(ReadOnlySpan<byte> pcm)
    {
        WriteChunk(Fcc01wb, pcm, AVIIF_KEYFRAME);
        _audioBytes += pcm.Length;
        _maxAudioChunk = Math.Max(_maxAudioChunk, pcm.Length);
    }

    private void WriteChunk(uint fourCC, ReadOnlySpan<byte> data, uint flags)
    {
        uint offset = (uint)(_stream.Position - (_moviListPosition + 8));   // relative to the 'movi' fourcc
        _writer.Write(fourCC);
        _writer.Write((uint)data.Length);
        _writer.Write(data);
        if ((data.Length & 1) != 0) _writer.Write((byte)0);              // chunks are word aligned
        _index.Add((fourCC, flags, offset, (uint)data.Length));
    }

    private void WriteHeaders()
    {
        int blockAlign = _channels * _bitsPerSample / 8;

        long riff = BeginChunk("RIFF");
        WriteFourCC("AVI ");

        long hdrl = BeginChunk("LIST");
        WriteFourCC("hdrl");

        long avih = BeginChunk("avih");
        _writer.Write((uint)(1_000_000 / _fps));                                  // dwMicroSecPerFrame
        _writer.Write((uint)(_maxVideoChunk * _fps + _sampleRate * blockAlign));  // dwMaxBytesPerSec
        _writer.Write(0u);                                                        // dwPaddingGranularity
        _writer.Write(AVIF_HASINDEX | AVIF_ISINTERLEAVED);                        // dwFlags
        _writer.Write((uint)_videoFrames);                                        // dwTotalFrames
        _writer.Write(0u);                                                        // dwInitialFrames
        _writer.Write(2u);                                                        // dwStreams
        _writer.Write((uint)Math.Max(_maxVideoChunk, 1 << 16));                   // dwSuggestedBufferSize
        _writer.Write((uint)_width);
        _writer.Write((uint)_height);
        _writer.Write(0u); _writer.Write(0u); _writer.Write(0u); _writer.Write(0u);
        EndChunk(avih);

        // ---- video stream
        long strl = BeginChunk("LIST");
        WriteFourCC("strl");
        long strh = BeginChunk("strh");
        WriteFourCC("vids");
        WriteFourCC("MJPG");
        _writer.Write(0u);                        // dwFlags
        _writer.Write((ushort)0);                 // wPriority
        _writer.Write((ushort)0);                 // wLanguage
        _writer.Write(0u);                        // dwInitialFrames
        _writer.Write(1u);                        // dwScale
        _writer.Write((uint)_fps);                // dwRate  -> fps = rate / scale
        _writer.Write(0u);                        // dwStart
        _writer.Write((uint)_videoFrames);        // dwLength
        _writer.Write((uint)Math.Max(_maxVideoChunk, 1 << 16));
        _writer.Write(uint.MaxValue);             // dwQuality (-1 = default)
        _writer.Write(0u);                        // dwSampleSize
        _writer.Write((short)0); _writer.Write((short)0); _writer.Write((short)_width); _writer.Write((short)_height);
        EndChunk(strh);
        long strf = BeginChunk("strf");           // BITMAPINFOHEADER
        _writer.Write(40u);
        _writer.Write(_width);
        _writer.Write(_height);
        _writer.Write((ushort)1);
        _writer.Write((ushort)24);
        _writer.Write(FourCC("MJPG"));
        _writer.Write((uint)(_width * _height * 3));
        _writer.Write(0); _writer.Write(0); _writer.Write(0u); _writer.Write(0u);
        EndChunk(strf);
        EndChunk(strl);

        // ---- audio stream
        strl = BeginChunk("LIST");
        WriteFourCC("strl");
        strh = BeginChunk("strh");
        WriteFourCC("auds");
        _writer.Write(0u);                                    // fccHandler
        _writer.Write(0u);
        _writer.Write((ushort)0);
        _writer.Write((ushort)0);
        _writer.Write(0u);
        _writer.Write((uint)blockAlign);                      // dwScale
        _writer.Write((uint)(_sampleRate * blockAlign));      // dwRate (bytes/s) -> samples/s = rate / scale
        _writer.Write(0u);
        _writer.Write((uint)(_audioBytes / blockAlign));      // dwLength in samples
        _writer.Write((uint)Math.Max(_maxAudioChunk, 4096));
        _writer.Write(uint.MaxValue);
        _writer.Write((uint)blockAlign);                      // dwSampleSize
        _writer.Write(0L);
        EndChunk(strh);
        strf = BeginChunk("strf");                            // WAVEFORMATEX
        _writer.Write((ushort)1);                             // PCM
        _writer.Write((ushort)_channels);
        _writer.Write((uint)_sampleRate);
        _writer.Write((uint)(_sampleRate * blockAlign));
        _writer.Write((ushort)blockAlign);
        _writer.Write((ushort)_bitsPerSample);
        _writer.Write((ushort)0);
        EndChunk(strf);
        EndChunk(strl);

        EndChunk(hdrl);

        // The RIFF size is patched in Dispose; leave the writer positioned after the header.
        _ = riff;
    }

    private long BeginChunk(string fourCC)
    {
        WriteFourCC(fourCC);
        long sizePosition = _stream.Position;
        _writer.Write(0u);
        return sizePosition;
    }

    private void EndChunk(long sizePosition)
    {
        long end = _stream.Position;
        _stream.Position = sizePosition;
        _writer.Write((uint)(end - sizePosition - 4));
        _stream.Position = end;
    }

    private void WriteFourCC(string s) => _writer.Write(FourCC(s));

    private static uint FourCC(string s) => (uint)(s[0] | (s[1] << 8) | (s[2] << 16) | (s[3] << 24));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        long moviEnd = _stream.Position;

        // idx1
        WriteFourCC("idx1");
        _writer.Write((uint)(_index.Count * 16));
        foreach (var e in _index)
        {
            _writer.Write(e.FourCC);
            _writer.Write(e.Flags);
            _writer.Write(e.Offset);
            _writer.Write(e.Size);
        }
        long fileEnd = _stream.Position;

        // movi LIST size
        _stream.Position = _moviListPosition + 4;
        _writer.Write((uint)(moviEnd - _moviListPosition - 8));

        // Rewrite the header with final counts (same byte layout), then the RIFF size.
        _stream.Position = 0;
        WriteHeaders();
        _stream.Position = 4;
        _writer.Write((uint)(fileEnd - 8));

        _writer.Flush();
        _writer.Dispose();
        _stream.Dispose();
    }
}
