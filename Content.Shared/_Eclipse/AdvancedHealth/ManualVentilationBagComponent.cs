using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Shared._Eclipse.AdvancedHealth;

[RegisterComponent]
public sealed partial class ManualVentilationBagComponent : Component;

[Serializable, NetSerializable]
public sealed partial class ManualVentilationDoAfterEvent : SimpleDoAfterEvent;
