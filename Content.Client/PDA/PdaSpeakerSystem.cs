using System.IO;
using Content.Shared.CCVar;
using Content.Shared.GameTicking;
using Content.Shared.PDA;
using Lidgren.Network;
using Robust.Client.Audio;
using Robust.Client.Player;
using Robust.Shared.Audio.Sources;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Client.PDA;

public sealed class PdaSpeakerSystem : EntitySystem
{
    [Dependency] private readonly IClientNetManager _net = default!;
    [Dependency] private readonly IPlayerManager _players = default!;
    [Dependency] private readonly IAudioManager _audio = default!;
    [Dependency] private readonly IConfigurationManager _config = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly PdaSystem _pda = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    private static readonly TimeSpan OfferInterval = TimeSpan.FromSeconds(2.05);
    private static readonly TimeSpan ControlInterval = TimeSpan.FromSeconds(0.2);
    private static readonly TimeSpan UploadInterval = TimeSpan.FromSeconds(0.075);
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(50);
    private readonly Dictionary<int, Incoming> _incoming = new();
    private Outgoing? _outgoing;
    private TimeSpan _nextOffer;
    private TimeSpan _nextControl;
    private TimeSpan _nextUpload;
    private uint _nextAttempt;

    public bool HasHeadphones => _players.LocalEntity is { } actor && _pda.HasMediaHeadphones(actor);

    public override void Initialize()
    {
        SubscribeNetworkEvent<PdaSpeakerGrantEvent>(OnGrant);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => Clear());
    }

    public override void Shutdown()
    {
        Clear();
        base.Shutdown();
    }

    internal void SelectTrack(PdaMediaPlayerControl owner, EntityUid device, Guid key, long bytes, Func<Stream> open)
    {
        ClearTrack(owner);
        _outgoing = new Outgoing(owner, device, key, bytes, open) { Playing = true, Time = _timing.RealTime };
    }

    internal void SetPlayback(PdaMediaPlayerControl owner, float position, bool playing, bool stop)
    {
        if (_outgoing is not { } track || track.Owner != owner)
            return;

        track.Position = position;
        track.Time = _timing.RealTime;
        track.Playing = playing;
        if (stop)
        {
            CancelAttempt(track);
            track.Refused = false;
            track.Owner.SpeakerFeedback(null);
        }
        else
        {
            track.Dirty = track.Attempt != 0;
            if (playing && track.Attempt == 0)
                track.Refused = false;
        }
    }

    internal void ClearTrack(PdaMediaPlayerControl owner)
    {
        if (_outgoing is not { } track || track.Owner != owner)
            return;
        CancelAttempt(track);
        _outgoing = null;
    }

    public override void FrameUpdate(float frameTime)
    {
        if (_outgoing is { } outgoing)
            UpdateOutgoing(outgoing);

        foreach (var track in _incoming.Values)
        {
            if (track.Mode == PdaSpeakerMode.Playing)
                UpdateListener(track);
        }
    }

    private void UpdateOutgoing(Outgoing track)
    {
        var channel = _net.ServerChannel;
        if (channel is not { IsConnected: true })
            return;

        if (HasHeadphones)
        {
            if (track.Attempt != 0 || track.Refused)
                track.Owner.SpeakerFeedback(null);
            CancelAttempt(track);
            track.Refused = false;
            return;
        }

        var now = _timing.RealTime;
        if (track.Attempt == 0)
        {
            if (!track.Playing || track.Refused || now < _nextOffer)
                return;
            if (track.Bytes is < 12 or > PdaSpeakerLimits.TrackBytes)
            {
                Refuse(track, "pda-media-speaker-too-large");
                return;
            }

            if (!TryGetNetEntity(track.Device, out var device) || !device.Value.Valid)
                return;
            _nextOffer = now + OfferInterval;
            track.Attempt = ++_nextAttempt;
            track.Expires = now + ReplyTimeout;
            RaiseNetworkEvent(new PdaSpeakerOfferEvent(device.Value, track.Key, (int) track.Bytes,
                track.Attempt, PlaybackPosition(track), track.Playing));
            track.Owner.SpeakerFeedback("pda-media-speaker-uploading");
            return;
        }

        if (!track.Ready && now >= track.Expires)
        {
            Refuse(track, "pda-media-speaker-unavailable");
            return;
        }

        if (track.Dirty && now >= _nextControl)
        {
            _nextControl = now + ControlInterval;
            track.Dirty = false;
            RaiseNetworkEvent(new PdaSpeakerControlEvent(track.Attempt,
                track.Playing ? PdaSpeakerMode.Playing : PdaSpeakerMode.Paused, PlaybackPosition(track)));
        }

        if (track.Upload == null || now < _nextUpload)
            return;
        _nextUpload = now + UploadInterval;
        try
        {
            for (var i = 0; i < 2 && track.Sent < track.Bytes; i++)
            {
                var chunk = new MsgPdaSpeakerChunk
                {
                    Stream = track.Stream,
                    Offset = track.Sent,
                    Count = Math.Min(PdaSpeakerLimits.ChunkBytes, (int) track.Bytes - track.Sent),
                    Data = track.Chunk,
                };
                if (!channel.CanSendImmediately(NetDeliveryMethod.ReliableOrdered, chunk.SequenceChannel))
                    return;
                track.Upload.ReadExactly(chunk.Data.AsSpan(0, chunk.Count));
                _net.ClientSendMessage(chunk);
                track.Sent += chunk.Count;
            }
            if (track.Sent == track.Bytes)
                CloseUpload(track);
        }
        catch (IOException)
        {
            Refuse(track, "pda-media-speaker-invalid");
        }
    }

    private void OnGrant(PdaSpeakerGrantEvent msg)
    {
        if (_outgoing is not { } track || track.Attempt != msg.Attempt)
            return;

        if (msg.Result == PdaSpeakerResult.Upload)
        {
            if (HasHeadphones)
            {
                CancelAttempt(track);
                return;
            }
            try
            {
                track.Upload = track.Open();
                if (track.Upload.Length != track.Bytes)
                    throw new InvalidDataException();
                track.Stream = msg.Stream;
            }
            catch (Exception)
            {
                Refuse(track, "pda-media-speaker-invalid");
            }
            return;
        }

        if (msg.Result == PdaSpeakerResult.Ready)
        {
            track.Ready = true;
            track.Owner.SpeakerFeedback(null);
            return;
        }

        Refuse(track, msg.Result switch
        {
            PdaSpeakerResult.TooLarge => "pda-media-speaker-too-large",
            PdaSpeakerResult.InvalidAudio => "pda-media-speaker-invalid",
            _ => "pda-media-speaker-unavailable",
        });
    }

    private void Refuse(Outgoing track, string feedback)
    {
        CancelAttempt(track);
        track.Refused = true;
        if (!HasHeadphones)
            track.Owner.SpeakerFeedback(feedback);
    }

    private void CancelAttempt(Outgoing track)
    {
        if (track.Attempt != 0 && _net.ServerChannel is { IsConnected: true })
            RaiseNetworkEvent(new PdaSpeakerControlEvent(track.Attempt, PdaSpeakerMode.Off, 0));
        track.Attempt = 0;
        track.Stream = 0;
        track.Sent = 0;
        track.Ready = false;
        track.Dirty = false;
        CloseUpload(track);
    }

    private static void CloseUpload(Outgoing track)
    {
        track.Upload?.Dispose();
        track.Upload = null;
    }

    private float PlaybackPosition(Outgoing track) => Math.Clamp(
        track.Position + (track.Playing ? (float) (_timing.RealTime - track.Time).TotalSeconds : 0), 0, 600);

    internal void ReceiveState(MsgPdaSpeakerState msg)
    {
        if (msg.Bytes == 0)
        {
            if (_incoming.Remove(msg.Stream, out var removed))
                removed.ReleaseAudio();
            return;
        }

        if (!_incoming.TryGetValue(msg.Stream, out var track))
        {
            if (msg.Mode == PdaSpeakerMode.Off || msg.Bytes is < 12 or > PdaSpeakerLimits.TrackBytes ||
                _incoming.Count >= PdaSpeakerLimits.Tracks)
                return;
            track = new Incoming(new byte[msg.Bytes]);
            _incoming.Add(msg.Stream, track);
        }

        track.Device = msg.Device;
        track.Mode = msg.Mode;
        track.Position = msg.Position;
        track.Time = msg.Time;
        track.NeedsSync = true;
        if (msg.Mode == PdaSpeakerMode.Off)
            track.ReleaseAudio();
        else if (msg.Mode == PdaSpeakerMode.Paused)
            track.Source?.Pause();
    }

    internal void ReceiveChunk(MsgPdaSpeakerChunk msg)
    {
        if (!_incoming.TryGetValue(msg.Stream, out var track) || msg.Offset != track.Received ||
            msg.Count > track.Data.Length - track.Received)
            return;

        msg.Data.AsSpan().CopyTo(track.Data.AsSpan(track.Received));
        track.Received += msg.Count;
    }

    private void UpdateListener(Incoming track)
    {
        var volume = _config.GetCVar(CCVars.PdaSpeakerVolume);
        if (!(volume > 0) || _players.LocalEntity is not { } player ||
            !TryGetEntity(track.Device, out var device) || !TryComp<TransformComponent>(device, out var sourceTransform) ||
            !TryComp<TransformComponent>(player, out var listenerTransform) || sourceTransform.MapID != listenerTransform.MapID)
        {
            track.ReleaseAudio();
            return;
        }

        var distance = (_transform.GetWorldPosition(sourceTransform) - _transform.GetWorldPosition(listenerTransform)).Length();
        if (distance >= PdaSpeakerLimits.Radius)
        {
            if (track.Source != null)
                track.Source.Gain = 0;
            return;
        }
        if (track.Received != track.Data.Length || track.Invalid)
            return;

        if (track.Source == null)
        {
            try
            {
                using var file = new MemoryStream(track.Data, writable: false);
                track.Buffer = PdaLocalAudio.Load(_audio, file);
                track.Source = _audio.CreateAudioSource(track.Buffer) ?? throw new InvalidOperationException();
                track.Source.Global = true;
                track.NeedsSync = true;
            }
            catch (Exception)
            {
                track.Invalid = true;
                track.ReleaseAudio();
                return;
            }
        }

        var position = track.Position + Math.Max(0, (float) (_timing.ServerTime - track.Time).TotalSeconds);
        if (position >= track.Buffer!.Length.TotalSeconds)
        {
            track.Source.StopPlaying();
            return;
        }
        track.Source.Gain = 0.30f * Math.Min(volume, 1) * (1 - distance / PdaSpeakerLimits.Radius);
        if (!track.NeedsSync)
            return;
        track.NeedsSync = false;
        track.Source.PlaybackPosition = position;
        track.Source.StartPlaying();
    }

    private void Clear()
    {
        if (_outgoing is { } outgoing)
            CloseUpload(outgoing);
        _outgoing = null;
        foreach (var track in _incoming.Values)
            track.ReleaseAudio();
        _incoming.Clear();
    }

    private sealed class Outgoing(PdaMediaPlayerControl owner, EntityUid device, Guid key, long bytes, Func<Stream> open)
    {
        public readonly PdaMediaPlayerControl Owner = owner;
        public readonly EntityUid Device = device;
        public readonly Guid Key = key;
        public readonly long Bytes = bytes;
        public readonly Func<Stream> Open = open;
        public readonly byte[] Chunk = new byte[PdaSpeakerLimits.ChunkBytes];
        public uint Attempt;
        public int Stream;
        public int Sent;
        public Stream? Upload;
        public TimeSpan Expires;
        public TimeSpan Time;
        public float Position;
        public bool Playing;
        public bool Dirty;
        public bool Ready;
        public bool Refused;
    }

    private sealed class Incoming(byte[] data)
    {
        public readonly byte[] Data = data;
        public int Received;
        public NetEntity Device;
        public PdaSpeakerMode Mode;
        public float Position;
        public TimeSpan Time;
        public IAudioSource? Source;
        public AudioStream? Buffer;
        public bool NeedsSync;
        public bool Invalid;

        public void ReleaseAudio()
        {
            Source?.Dispose();
            Source = null;
            Buffer?.Dispose();
            Buffer = null;
        }
    }
}
