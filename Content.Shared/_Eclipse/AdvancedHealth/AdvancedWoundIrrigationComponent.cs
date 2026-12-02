using Robust.Shared.GameStates;

namespace Content.Shared._Eclipse.AdvancedHealth;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class AdvancedWoundIrrigationComponent : Component
{
    public const int FullReserve = 100;
    public const int PercentPerTreatment = 20;

    [DataField, AutoNetworkedField] public int SolutionPercent = FullReserve;
}
