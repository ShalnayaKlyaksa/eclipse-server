using Content.Shared.DoAfter;
using Content.Shared.DragDrop;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._Eclipse.AdvancedHealth;

[RegisterComponent, NetworkedComponent]
public sealed partial class IntravenousStandComponent : Component
{
    public EntityUid? Patient;
    public EntityUid? Bag;
    public bool Fast;
    public bool FirstDose;
}

[Serializable, NetSerializable]
public enum IntravenousStandVisuals : byte
{
    Status,
}

[Serializable, NetSerializable]
public enum IntravenousStandStatus : byte
{
    Empty,
    Loaded,
    Connected,
}

[RegisterComponent]
public sealed partial class IntravenousBagComponent : Component;

[Serializable, NetSerializable]
public sealed partial class IvConnectDoAfterEvent : SimpleDoAfterEvent;

public sealed class SharedIntravenousSystem : EntitySystem
{
    public override void Initialize()
    {
        SubscribeLocalEvent<IntravenousStandComponent, CanDragEvent>(OnCanDrag);
        SubscribeLocalEvent<IntravenousStandComponent, CanDropDraggedEvent>(OnCanDrop);
    }

    private void OnCanDrag(Entity<IntravenousStandComponent> stand, ref CanDragEvent args) => args.Handled = true;

    private void OnCanDrop(Entity<IntravenousStandComponent> stand, ref CanDropDraggedEvent args)
    {
        args.Handled = true;
        args.CanDrop = HasComp<AdvancedHealthComponent>(args.Target);
    }
}
