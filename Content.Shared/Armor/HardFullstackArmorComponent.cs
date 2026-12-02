using Content.Shared.Inventory;
using Robust.Shared.GameStates;

namespace Content.Shared.Armor;

/// <summary>Armor whose shell blocks needles while worn in the configured slots.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class HardFullstackArmorComponent : Component
{
    [DataField, AutoNetworkedField]
    public SlotFlags Slots = SlotFlags.OUTERCLOTHING;
}
