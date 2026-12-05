using System.ComponentModel;
using System.Runtime.CompilerServices;
using Parallel.Client.Media;
using Parallel.Shared.Protocol;

namespace Parallel.Client.Session;

public sealed class Participant : INotifyPropertyChanged
{
    private MediaFlags _flags;
    private bool _isSpeaking;
    private readonly VideoSource? _localCamera;
    private readonly VideoSource? _localScreen;

    private Participant(int id, string displayName, bool isLocal, MediaFlags flags)
    {
        Id = id;
        DisplayName = displayName;
        IsLocal = isLocal;
        _flags = flags;
        if (isLocal) { _localCamera = new VideoSource(); _localScreen = new VideoSource(); }
        else Media = new ParticipantMedia();
    }

    public static Participant CreateLocal(int id, string name) => new(id, name, true, MediaFlags.None);
    public static Participant CreateRemote(ParticipantInfo info) => new(info.Id, info.DisplayName, false, info.Flags);

    public int Id { get; }
    public string DisplayName { get; }
    public bool IsLocal { get; }

    /// <summary>Decoders for a remote participant; null for the local user.</summary>
    public ParticipantMedia? Media { get; }

    public VideoSource Camera => _localCamera ?? Media!.Camera;
    /// <summary>Remote: decoded shared screen. Local: a throttled copy of our own capture, used only for recording.</summary>
    public VideoSource? Screen => Media?.Screen ?? _localScreen;

    public string Title => IsLocal ? $"{DisplayName} (you)" : DisplayName;

    public string Initials
    {
        get
        {
            var parts = DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length switch
            {
                0 => "?",
                1 => parts[0][..1].ToUpperInvariant(),
                _ => (parts[0][..1] + parts[^1][..1]).ToUpperInvariant(),
            };
        }
    }

    public MediaFlags Flags
    {
        get => _flags;
        set
        {
            if (_flags == value) return;
            _flags = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSharing));
            OnPropertyChanged(nameof(IsRecording));
        }
    }

    public bool IsSharing => _flags.HasFlag(MediaFlags.ScreenShare);
    public bool IsRecording => _flags.HasFlag(MediaFlags.Recording);

    public bool IsSpeaking
    {
        get => _isSpeaking;
        set { if (_isSpeaking != value) { _isSpeaking = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record ChatMessage(string Sender, string Text, DateTime Time, bool IsLocal)
{
    public string Header => $"{Sender}  ·  {Time:HH:mm}";
}
