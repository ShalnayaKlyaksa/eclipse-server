using System.IO;
using Lidgren.Network;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace Content.Shared.PDA;

public static class PdaSpeakerLimits
{
    public const int TrackBytes = 4 * 1024 * 1024;
    public const int ChunkBytes = 8192;
    public const int Tracks = 8;
    public const int Audience = 12;
    public const float Radius = 9f;
    public const float LeaveRadius = 11f;
    public const int PacketsPerSecond = 64;
    public const int ServerBytesPerSecond = 768 * 1024;
    internal const int SequenceChannel = 12;
}

public enum PdaSpeakerMode : byte
{
    Off,
    Paused,
    Playing,
}

public enum PdaSpeakerResult : byte
{
    Upload,
    Ready,
    Refused,
    TooLarge,
    InvalidAudio,
    Stopped,
}

[Serializable, NetSerializable]
public sealed class PdaSpeakerOfferEvent(NetEntity device, Guid track, int bytes, uint attempt, float position, bool playing) : EntityEventArgs
{
    public readonly NetEntity Device = device;
    public readonly Guid Track = track;
    public readonly int Bytes = bytes;
    public readonly uint Attempt = attempt;
    public readonly float Position = position;
    public readonly bool Playing = playing;
}

[Serializable, NetSerializable]
public sealed class PdaSpeakerControlEvent(uint attempt, PdaSpeakerMode mode, float position) : EntityEventArgs
{
    public readonly uint Attempt = attempt;
    public readonly PdaSpeakerMode Mode = mode;
    public readonly float Position = position;
}

[Serializable, NetSerializable]
public sealed class PdaSpeakerGrantEvent(uint attempt, int stream, PdaSpeakerResult result) : EntityEventArgs
{
    public readonly uint Attempt = attempt;
    public readonly int Stream = stream;
    public readonly PdaSpeakerResult Result = result;
}

public sealed class MsgPdaSpeakerChunk : NetMessage
{
    public override MsgGroups MsgGroup => MsgGroups.EntityEvent;
    public override int SequenceChannel => PdaSpeakerLimits.SequenceChannel;

    public int Stream;
    public int Offset;
    public byte[] Data = [];
    public int DataOffset;
    public int Count;

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer)
    {
        Stream = buffer.ReadInt32();
        Offset = buffer.ReadInt32();
        Count = buffer.LengthBytes - buffer.PositionInBytes;
        // Check the wire size before allocating the payload. A malformed message is disconnected by NetManager.
        if (Count is <= 0 or > PdaSpeakerLimits.ChunkBytes)
            throw new InvalidDataException("Invalid PDA speaker packet size.");
        Data = buffer.ReadBytes(Count);
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer)
    {
        buffer.Write(Stream);
        buffer.Write(Offset);
        buffer.Write(Data, DataOffset, Count);
    }
}

/// <summary>Ordered with the audio it describes so the receiver can bound its allocation before any chunk.</summary>
public sealed class MsgPdaSpeakerState : NetMessage
{
    public override MsgGroups MsgGroup => MsgGroups.EntityEvent;
    public override int SequenceChannel => PdaSpeakerLimits.SequenceChannel;

    public int Stream;
    public NetEntity Device;
    public int Bytes;
    public PdaSpeakerMode Mode;
    public float Position;
    public TimeSpan Time;

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer)
    {
        Stream = buffer.ReadInt32();
        Device = buffer.ReadNetEntity();
        Bytes = buffer.ReadInt32();
        Mode = (PdaSpeakerMode) buffer.ReadByte();
        Position = buffer.ReadFloat();
        Time = TimeSpan.FromTicks(buffer.ReadInt64());
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer)
    {
        buffer.Write(Stream);
        buffer.Write(Device);
        buffer.Write(Bytes);
        buffer.Write((byte) Mode);
        buffer.Write(Position);
        buffer.Write(Time.Ticks);
    }
}
