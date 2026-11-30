using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._Eclipse.Beekeeping;

/// <summary>Transient paths for the worker sprites, replicated with their hive.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ApiaryFlightsComponent : Component
{
    public const float FlowerSeconds = 0.4f;

    [AutoNetworkedField] public string Species = "";
    [AutoNetworkedField] public ApiaryFlight[] Routes = [];
    [AutoNetworkedField] public ApiaryDefenseFlight? Defense;
}

[Serializable, NetSerializable]
public readonly record struct ApiaryFlight(NetEntity Bed, TimeSpan Departure, float TravelSeconds);

[Serializable, NetSerializable]
public readonly record struct ApiaryDefenseFlight(NetEntity Target, TimeSpan Departure);
