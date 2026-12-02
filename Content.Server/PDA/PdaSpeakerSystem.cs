using System.IO;
using System.Linq;
using Content.Server.Eclipse.Economy;
using Content.Shared.ActionBlocker;
using Content.Shared.CCVar;
using Content.Shared.GameTicking;
using Content.Shared.Interaction;
using Content.Shared.Inventory.Events;
using Content.Shared.PDA;
using Content.Shared.Radio.Components;
using Lidgren.Network;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.Enums;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server.PDA;

/// <summary>Relays a bounded copy of a track to nearby listeners. Playback changes carry no audio.</summary>
public sealed class PdaSpeakerSystem : EntitySystem
{
    [Dependency] private readonly IServerNetManager _net = default!;
    [Dependency] private readonly IPlayerManager _players = default!;
    [Dependency] private readonly INetConfigurationManager _config = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly EclipseCurrencyManager _wallet = default!;
    [Dependency] private readonly PdaSystem _pda = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedContainerSystem _containers = default!;
    [Dependency] private readonly SharedInteractionSystem _interaction = default!;
    [Dependency] private readonly ActionBlockerSystem _actions = default!;

    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(0.25);
    private static readonly TimeSpan OfferInterval = TimeSpan.FromSeconds(1.75);
    private static readonly TimeSpan ControlInterval = TimeSpan.FromSeconds(0.15);
    private static readonly TimeSpan UploadTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(2);
    private const int MaxUploads = 4;

    private readonly Dictionary<NetUserId, Track> _tracks = new();
    private readonly Dictionary<NetUserId, RateWindow> _rates = new();
    private readonly List<(Track Track, Listener Listener)> _deliveries = new();
    private TimeSpan _nextScan;
    private TimeSpan _nextRateCleanup;
    private int _nextStream;
    private int _deliveryCursor;
    private float _outgoingBytes;

    public override void Initialize()
    {
        SubscribeNetworkEvent<PdaSpeakerOfferEvent>(OnOffer);
        SubscribeNetworkEvent<PdaSpeakerControlEvent>(OnControl);
        SubscribeLocalEvent<ActorComponent, DidEquipEvent>(OnActorEquipped);
        SubscribeLocalEvent<HeadsetComponent, EntInsertedIntoContainerMessage>(OnHeadsetKeyInserted);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => ClearTracks());
        _net.RegisterNetMessage<MsgPdaSpeakerChunk>(OnChunk);
        _net.RegisterNetMessage<MsgPdaSpeakerState>();
        _players.PlayerStatusChanged += OnPlayerStatusChanged;
    }

    public override void Shutdown()
    {
        _players.PlayerStatusChanged -= OnPlayerStatusChanged;
        base.Shutdown();
    }

    private void OnOffer(PdaSpeakerOfferEvent offer, EntitySessionEventArgs args)
    {
        var sender = args.SenderSession;
        var now = _timing.RealTime;
        if (!CountPacket(sender.Channel, out var limit) || now < limit.NextOffer)
            return;
        limit.NextOffer = now + OfferInterval;

        if (!TryGetEntity(offer.Device, out var device) ||
            !CanBroadcast(sender, device.Value) ||
            !_wallet.GetDesktop(sender.UserId).Owned.Contains(PdaCosmetics.MediaPlayerId) ||
            offer.Attempt == 0 || offer.Track == Guid.Empty || !ValidPosition(offer.Position))
        {
            Reply(sender, offer.Attempt, 0, PdaSpeakerResult.Refused);
            return;
        }

        if (offer.Bytes is < 12 or > PdaSpeakerLimits.TrackBytes)
        {
            Reply(sender, offer.Attempt, 0, PdaSpeakerResult.TooLarge);
            return;
        }

        _tracks.TryGetValue(sender.UserId, out var old);
        var mode = offer.Playing ? PdaSpeakerMode.Playing : PdaSpeakerMode.Paused;
        if (old is { Ready: true } && old.Key == offer.Track && old.Data.Length == offer.Bytes)
        {
            old.Attempt = offer.Attempt;
            old.Device = device.Value;
            SetPlayback(old, mode, offer.Position);
            Reply(sender, old.Attempt, old.Stream, PdaSpeakerResult.Ready);
            return;
        }

        if ((old == null && _tracks.Count >= PdaSpeakerLimits.Tracks) ||
            _tracks.Values.Count(track => !track.Ready && track != old) >= MaxUploads)
        {
            Reply(sender, offer.Attempt, 0, PdaSpeakerResult.Refused);
            return;
        }

        if (old != null)
            Evict(sender.UserId, old);

        var track = new Track(sender, device.Value, offer.Track, offer.Attempt, ++_nextStream,
            new byte[offer.Bytes], now + UploadTimeout)
        {
            Mode = mode,
            Position = offer.Position,
            Since = now,
        };
        _tracks.Add(sender.UserId, track);
        Reply(sender, track.Attempt, track.Stream, PdaSpeakerResult.Upload);
    }

    private void OnChunk(MsgPdaSpeakerChunk msg)
    {
        var channel = msg.MsgChannel;
        if (!CountPacket(channel, out _))
            return;
        if (!_tracks.TryGetValue(channel.UserId, out var track) || track.Sender.Channel != channel ||
            track.Stream != msg.Stream || track.Ready || track.Expires <= _timing.RealTime ||
            msg.Offset != track.Received || msg.Count != Math.Min(PdaSpeakerLimits.ChunkBytes, track.Data.Length - track.Received))
            return;

        msg.Data.AsSpan().CopyTo(track.Data.AsSpan(track.Received));
        track.Received += msg.Count;
        if (track.Received != track.Data.Length)
            return;

        if (!CanBroadcast(track.Sender, track.Device))
        {
            Evict(channel.UserId, track);
            Reply(track.Sender, track.Attempt, track.Stream, PdaSpeakerResult.Stopped);
            return;
        }

        try
        {
            using var audio = new MemoryStream(track.Data, writable: false);
            track.Duration = PdaAudioFile.Inspect(audio).Seconds;
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            Evict(channel.UserId, track);
            Reply(track.Sender, track.Attempt, track.Stream, PdaSpeakerResult.InvalidAudio);
            return;
        }

        var position = PositionAt(track, _timing.RealTime);
        SetPlayback(track, track.Mode, position);
        Reply(track.Sender, track.Attempt, track.Stream, PdaSpeakerResult.Ready);
    }

    private void OnControl(PdaSpeakerControlEvent msg, EntitySessionEventArgs args)
    {
        var sender = args.SenderSession;
        if (!CountPacket(sender.Channel, out var limit) ||
            !_tracks.TryGetValue(sender.UserId, out var track) || track.Attempt != msg.Attempt)
            return;

        if (msg.Mode == PdaSpeakerMode.Off)
        {
            Stop(track);
            return;
        }

        var now = _timing.RealTime;
        if (now < limit.NextControl || !ValidPosition(msg.Position) ||
            msg.Mode is not (PdaSpeakerMode.Paused or PdaSpeakerMode.Playing) || track.Mode == PdaSpeakerMode.Off)
            return;
        limit.NextControl = now + ControlInterval;

        if (!CanBroadcast(sender, track.Device))
        {
            Stop(track, notify: true);
            return;
        }
        SetPlayback(track, msg.Mode, msg.Position);
    }

    private bool CanBroadcast(ICommonSession sender, EntityUid device) =>
        _config.GetCVar(CCVars.PdaSpeakerEnabled) &&
        sender.AttachedEntity is { } actor && HasComp<PdaComponent>(device) && !_pda.HasMediaHeadphones(actor) &&
        _actions.CanInteract(actor, device) &&
        (_transform.ContainsEntity(actor, device) ||
            !_containers.IsEntityInContainer(device) && _interaction.InRangeUnobstructed(actor, device));

    private void OnActorEquipped(EntityUid uid, ActorComponent component, DidEquipEvent ev) =>
        StopIfPrivate(uid);

    private void OnHeadsetKeyInserted(EntityUid uid, HeadsetComponent component, EntInsertedIntoContainerMessage ev)
    {
        if (ev.Container.ID == EncryptionKeyHolderComponent.KeyContainerName && HasComp<PdaMusicKeyComponent>(ev.Entity))
            StopIfPrivate(Transform(uid).ParentUid);
    }

    private void StopIfPrivate(EntityUid wearer)
    {
        if (_players.TryGetSessionByEntity(wearer, out var player) &&
            _tracks.TryGetValue(player.UserId, out var track) &&
            _pda.HasMediaHeadphones(wearer))
            Stop(track, notify: true);
    }

    private void SetPlayback(Track track, PdaSpeakerMode mode, float position)
    {
        if (mode != PdaSpeakerMode.Off)
            track.Emitter = GetEmitter(track);
        track.Position = track.Ready ? Math.Min(position, track.Duration) : position;
        track.Since = _timing.RealTime;
        track.Mode = mode;
        if (track.Ready)
            track.Expires = _timing.RealTime + TimeSpan.FromSeconds(track.Duration) + CacheLifetime;

        foreach (var listener in track.Listeners.Values)
        {
            if (listener.Audible)
                SendState(track, listener, mode);
        }
    }

    private static float PositionAt(Track track, TimeSpan now) =>
        track.Position + (track.Mode == PdaSpeakerMode.Playing
            ? Math.Max(0, (float) (now - track.Since).TotalSeconds)
            : 0);

    private void Stop(Track track, bool notify = false)
    {
        if (track.Mode == PdaSpeakerMode.Off)
            return;
        if (!track.Ready)
        {
            Evict(track.Sender.UserId, track);
        }
        else
        {
            SetPlayback(track, PdaSpeakerMode.Off, 0);
            track.Expires = _timing.RealTime + CacheLifetime;
            foreach (var listener in track.Listeners.Values)
                listener.Audible = false;
        }
        if (notify)
            Reply(track.Sender, track.Attempt, track.Stream, PdaSpeakerResult.Stopped);
    }

    private void Evict(NetUserId user, Track track)
    {
        foreach (var listener in track.Listeners.Values)
            SendState(track, listener, PdaSpeakerMode.Off, release: true);
        _tracks.Remove(user);
    }

    private void ClearTracks()
    {
        foreach (var (id, track) in _tracks.ToArray())
            Evict(id, track);
        _rates.Clear();
        _outgoingBytes = 0;
    }

    private void OnPlayerStatusChanged(object? sender, SessionStatusEventArgs args)
    {
        if (args.NewStatus != SessionStatus.Disconnected)
            return;
        if (_tracks.TryGetValue(args.Session.UserId, out var track))
            Evict(args.Session.UserId, track);
        foreach (var active in _tracks.Values)
            active.Listeners.Remove(args.Session.UserId);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.RealTime;
        if (now >= _nextScan)
        {
            _nextScan = now + ScanInterval;
            foreach (var (user, track) in _tracks.ToArray())
            {
                if (track.Expires <= now)
                {
                    if (track.Mode != PdaSpeakerMode.Off)
                        Reply(track.Sender, track.Attempt, track.Stream, PdaSpeakerResult.Stopped);
                    Evict(user, track);
                    continue;
                }
                if (track.Mode == PdaSpeakerMode.Off)
                    continue;
                if (!CanBroadcast(track.Sender, track.Device))
                {
                    Stop(track, notify: true);
                    continue;
                }
                if (!track.Ready)
                    continue;
                if (track.Mode == PdaSpeakerMode.Playing && PositionAt(track, now) >= track.Duration)
                {
                    Stop(track);
                    continue;
                }
                RefreshListeners(track);
            }
        }

        if (now >= _nextRateCleanup)
        {
            _nextRateCleanup = now + CacheLifetime;
            foreach (var (user, rate) in _rates.ToArray())
            {
                if (now - rate.Window > CacheLifetime)
                    _rates.Remove(user);
            }
        }

        DispatchAudio(frameTime);
    }

    private void RefreshListeners(Track track)
    {
        var origin = _transform.GetMapCoordinates(track.Device);
        var emitter = GetEmitter(track);
        var emitterMoved = emitter != track.Emitter;
        track.Emitter = emitter;
        var nearby = Filter.Empty().AddInRange(origin, PdaSpeakerLimits.LeaveRadius, _players, EntityManager).Recipients
            .Where(player => player != track.Sender && _config.GetClientCVar(player.Channel, CCVars.PdaSpeakerVolume) > 0)
            .ToDictionary(player => player.UserId);

        var audible = 0;
        foreach (var (id, listener) in track.Listeners)
        {
            if (!listener.Audible)
                continue;
            if (nearby.ContainsKey(id))
            {
                audible++;
                if (emitterMoved)
                    SendState(track, listener, track.Mode);
            }
            else
            {
                listener.Audible = false;
                SendState(track, listener, PdaSpeakerMode.Off);
            }
        }

        if (track.Mode != PdaSpeakerMode.Playing)
            return;
        foreach (var player in nearby.Values)
        {
            if (audible >= PdaSpeakerLimits.Audience)
                break;
            if (player.AttachedEntity is not { } entity ||
                (_transform.GetMapCoordinates(entity).Position - origin.Position).LengthSquared() >= PdaSpeakerLimits.Radius * PdaSpeakerLimits.Radius)
                continue;

            if (!track.Listeners.TryGetValue(player.UserId, out var listener))
            {
                listener = new Listener(player.Channel);
                track.Listeners.Add(player.UserId, listener);
            }
            if (listener.Audible)
                continue;
            listener.Audible = true;
            audible++;
            SendState(track, listener, track.Mode);
        }
    }

    private void DispatchAudio(float frameTime)
    {
        _outgoingBytes = Math.Min(8 * PdaSpeakerLimits.ChunkBytes,
            _outgoingBytes + frameTime * PdaSpeakerLimits.ServerBytesPerSecond);
        if (_outgoingBytes < PdaSpeakerLimits.ChunkBytes)
            return;

        _deliveries.Clear();
        foreach (var track in _tracks.Values)
        {
            if (!track.Ready || track.Mode != PdaSpeakerMode.Playing)
                continue;
            foreach (var listener in track.Listeners.Values)
            {
                if (listener.Audible && listener.Received < track.Data.Length)
                    _deliveries.Add((track, listener));
            }
        }

        for (var i = 0; i < _deliveries.Count && _outgoingBytes >= PdaSpeakerLimits.ChunkBytes; i++)
        {
            _deliveryCursor %= _deliveries.Count;
            var (track, listener) = _deliveries[_deliveryCursor++];
            var chunk = new MsgPdaSpeakerChunk
            {
                Stream = track.Stream,
                Offset = listener.Received,
                Data = track.Data,
                DataOffset = listener.Received,
                Count = Math.Min(PdaSpeakerLimits.ChunkBytes, track.Data.Length - listener.Received),
            };
            if (!listener.Channel.IsConnected || !listener.Channel.CanSendImmediately(NetDeliveryMethod.ReliableOrdered, chunk.SequenceChannel))
                continue;

            _net.ServerSendMessage(chunk, listener.Channel);
            listener.Received += chunk.Count;
            _outgoingBytes -= chunk.Count;
        }
    }

    private EntityUid GetEmitter(Track track) =>
        track.Sender.AttachedEntity is { } actor && _transform.ContainsEntity(actor, track.Device)
            ? actor
            : track.Device;

    private void SendState(Track track, Listener listener, PdaSpeakerMode mode, bool release = false)
    {
        if (!listener.Channel.IsConnected)
            return;
        listener.Channel.SendMessage(new MsgPdaSpeakerState
        {
            Stream = track.Stream,
            Device = mode == PdaSpeakerMode.Off ? default : GetNetEntity(track.Emitter),
            Bytes = release ? 0 : track.Data.Length,
            Mode = mode,
            Position = track.Position,
            Time = track.Since,
        });
    }

    private void Reply(ICommonSession player, uint attempt, int stream, PdaSpeakerResult result)
    {
        if (player.Channel.IsConnected)
            RaiseNetworkEvent(new PdaSpeakerGrantEvent(attempt, stream, result), player.Channel);
    }

    private bool CountPacket(INetChannel channel, out RateWindow rate)
    {
        var now = _timing.RealTime;
        if (!_rates.TryGetValue(channel.UserId, out rate!))
        {
            rate = new RateWindow { Window = now };
            _rates.Add(channel.UserId, rate);
        }

        if (now - rate.Window >= TimeSpan.FromSeconds(1))
        {
            rate.Window = now;
            rate.Packets = 0;
        }
        if (++rate.Packets <= PdaSpeakerLimits.PacketsPerSecond)
            return true;
        if (channel.IsConnected)
            channel.Disconnect("PDA audio packet limit exceeded.");
        return false;
    }

    private static bool ValidPosition(float seconds) => float.IsFinite(seconds) && seconds is >= 0 and <= 600;

    private sealed class RateWindow
    {
        public TimeSpan Window;
        public int Packets;
        public TimeSpan NextOffer;
        public TimeSpan NextControl;
    }

    private sealed class Track(ICommonSession sender, EntityUid device, Guid key, uint attempt, int stream, byte[] data, TimeSpan expires)
    {
        public readonly ICommonSession Sender = sender;
        public readonly Guid Key = key;
        public readonly int Stream = stream;
        public readonly byte[] Data = data;
        public readonly Dictionary<NetUserId, Listener> Listeners = new();
        public EntityUid Device = device;
        public EntityUid Emitter = device;
        public uint Attempt = attempt;
        public int Received;
        public TimeSpan Expires = expires;
        public float Duration;
        public float Position;
        public TimeSpan Since;
        public PdaSpeakerMode Mode;
        public bool Ready => Duration > 0;
    }

    private sealed class Listener(INetChannel channel)
    {
        public readonly INetChannel Channel = channel;
        public bool Audible;
        public int Received;
    }
}
