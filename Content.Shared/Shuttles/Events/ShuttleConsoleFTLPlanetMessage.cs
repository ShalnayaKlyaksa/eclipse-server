using Robust.Shared.Serialization;

namespace Content.Shared.Shuttles.Events;

[Serializable, NetSerializable]
public sealed class ShuttleConsoleFTLPlanetMessage(string planetId, Vector2i sector) : BoundUserInterfaceMessage
{
    public readonly string PlanetId = planetId;
    public readonly Vector2i Sector = sector;
}
