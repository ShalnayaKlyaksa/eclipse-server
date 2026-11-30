using Robust.Shared.Serialization;

namespace Content.Shared._Eclipse.AdvancedHealth;

[Serializable, NetSerializable]
public readonly record struct ClinicalAssayChannel(int Positive, int Blank)
{
    public const int MinimumPositive = 80;
    public const int MaximumBlank = 20;

    public bool Passes => Positive >= MinimumPositive && Blank <= MaximumBlank;
}

[Serializable, NetSerializable]
public sealed class ClinicalBloodAssayOpenedEvent(NetEntity analyzer, int assayId, List<ClinicalAssayChannel> channels,
    ClinicalTest method) : EntityEventArgs
{
    public NetEntity Analyzer = analyzer;
    public int AssayId = assayId;
    public List<ClinicalAssayChannel> Channels = channels;
    public ClinicalTest Method = method;
}

[Serializable, NetSerializable]
public sealed class ClinicalBloodAssaySubmittedEvent(NetEntity analyzer, int assayId, int channel, int background = -1) : EntityEventArgs
{
    public NetEntity Analyzer = analyzer;
    public int AssayId = assayId;
    public int Channel = channel;
    public int Background = background;
}
