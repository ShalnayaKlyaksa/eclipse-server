using Content.Shared.Buckle.Components;
using Content.Shared.Standing;

namespace Content.Shared._Eclipse.AdvancedHealth;

/// <summary>Patient positioning and the operating table's time advantage for surgery.</summary>
public sealed class SharedSurgicalPositionSystem : EntitySystem
{
    [Dependency] private readonly StandingStateSystem _standing = default!;

    public bool IsOnOperatingTable(EntityUid patient)
        => TryComp<BuckleComponent>(patient, out var buckle) && HasComp<OperatingTableComponent>(buckle.BuckledTo);

    public bool CanOperateOn(Entity<AdvancedHealthComponent> patient, EntityUid operatorUid)
        => operatorUid == patient.Owner
            ? !patient.Comp.IsUnconscious
            : patient.Comp.IsUnconscious || _standing.IsDown(patient.Owner) || IsOnOperatingTable(patient.Owner);

    public float OperationDelayMultiplier(EntityUid patient) => IsOnOperatingTable(patient) ? 1f : 1.25f;
}
