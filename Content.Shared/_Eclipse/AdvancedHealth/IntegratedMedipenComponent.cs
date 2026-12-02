using Content.Shared.Actions;

namespace Content.Shared._Eclipse.AdvancedHealth;

/// <summary>Provides an internal path from a cartridge in the suit to the current wearer.</summary>
[RegisterComponent]
public sealed partial class IntegratedMedipenComponent : Component
{
    public EntityUid? Action;
}

[RegisterComponent]
public sealed partial class MedipenCartridgeComponent : Component;

public sealed partial class ActivateIntegratedMedipenEvent : InstantActionEvent;
