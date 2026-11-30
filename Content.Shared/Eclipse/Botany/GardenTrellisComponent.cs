using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared.Eclipse.Botany;

[RegisterComponent, NetworkedComponent]
public sealed partial class GardenTrellisComponent : Component
{
    [DataField]
    public int Stakes;
}

[Serializable, NetSerializable]
public enum GardenTrellisVisuals : byte
{
    Stakes,
}
