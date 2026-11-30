using Robust.Shared.GameStates;

namespace Content.Shared.Movement.Components;

/// <summary>Marks a jump in progress and lists the low obstacles the jumper can cross or land on.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(raiseAfterAutoHandleState: true)]
public sealed partial class JumpFlightComponent : Component
{
    [AutoNetworkedField]
    public List<EntityUid> VaultedObstacles = new();

    [AutoNetworkedField]
    public bool RestoreAirborne;
}
