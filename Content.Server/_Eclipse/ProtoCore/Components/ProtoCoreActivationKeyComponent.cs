namespace Content.Server._Eclipse.ProtoCore.Components;

[RegisterComponent]
public sealed partial class ProtoCoreActivationKeyComponent : Component
{
    /// <summary>
    /// Zero shift keys bypass the hacking device requirement and use a shorter meltdown timer.
    /// </summary>
    [DataField]
    public bool ZeroShift;

    [DataField]
    public float ZeroShiftMeltdownTime = 320f;
}

/// <summary>Marks the station's standard key for trackers assigned to retrieve it.</summary>
[RegisterComponent]
public sealed partial class ProtoCoreStationKeyComponent : Component;
