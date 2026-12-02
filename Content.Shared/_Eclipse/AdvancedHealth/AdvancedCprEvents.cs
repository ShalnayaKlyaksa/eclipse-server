using Robust.Shared.Serialization;

namespace Content.Shared._Eclipse.AdvancedHealth;

public sealed class AdvancedCprRhythm
{
    public const int TargetCompressions = 24;
    public const double InitialPeriod = 0.60;

    private const double FastestPeriod = 0.45;
    private const double SlowestPeriod = 0.75;
    private const double MinimumHold = 0.10;
    private const double MaximumHold = 0.45;
    private const double MinimumRest = 0.10;

    private double? _pressedAt;
    private double? _releasedAt;
    private double? _period;
    private double _rest;
    public int CompressionsPerMinute { get; private set; }

    public bool Press(double time)
    {
        if (_pressedAt != null && _releasedAt == null)
            return false;

        _period = time - _pressedAt;
        _rest = time - _releasedAt ?? 0;
        _pressedAt = time;
        _releasedAt = null;
        return true;
    }

    public AdvancedCprFeedback Release(double time)
    {
        if (_pressedAt is not { } pressedAt || _releasedAt != null)
            return AdvancedCprFeedback.Ignored;

        _releasedAt = time;
        if (_period is { } period)
        {
            CompressionsPerMinute = period > 0 ? (int) Math.Min(999, Math.Round(60 / period)) : 0;
            if (period < FastestPeriod)
                return AdvancedCprFeedback.TooFast;
            if (period > SlowestPeriod)
                return AdvancedCprFeedback.TooSlow;
            if (_rest < MinimumRest)
                return AdvancedCprFeedback.ReleaseBetween;
        }

        var hold = time - pressedAt;
        if (hold < MinimumHold)
            return AdvancedCprFeedback.HoldLonger;
        if (hold > MaximumHold)
            return AdvancedCprFeedback.ReleaseSooner;
        return _period != null ? AdvancedCprFeedback.Good : AdvancedCprFeedback.FindTempo;
    }
}

[Serializable, NetSerializable]
public enum AdvancedCprInput : byte
{
    Press,
    Release,
    Cancel,
}

[Serializable, NetSerializable]
public enum AdvancedCprFeedback : byte
{
    Ignored,
    FindTempo,
    Good,
    TooFast,
    TooSlow,
    HoldLonger,
    ReleaseSooner,
    ReleaseBetween,
    Restarted,
    NoPulse,
    PulsePresent,
}

[Serializable, NetSerializable]
public sealed class AdvancedCprOpenEvent(int id) : EntityEventArgs
{
    public readonly int Id = id;
}

[Serializable, NetSerializable]
public sealed class AdvancedCprInputEvent(int id, AdvancedCprInput input) : EntityEventArgs
{
    public readonly int Id = id;
    public readonly AdvancedCprInput Input = input;
}

[Serializable, NetSerializable]
public sealed class AdvancedCprStatusEvent(int id, int hits, AdvancedCprFeedback feedback,
    int compressionsPerMinute, bool stopped) : EntityEventArgs
{
    public readonly int Id = id;
    public readonly int Hits = hits;
    public readonly AdvancedCprFeedback Feedback = feedback;
    public readonly int CompressionsPerMinute = compressionsPerMinute;
    public readonly bool Stopped = stopped;
}
