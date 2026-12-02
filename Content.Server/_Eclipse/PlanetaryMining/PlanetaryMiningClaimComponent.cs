namespace Content.Server._Eclipse.PlanetaryMining;

[RegisterComponent]
public sealed partial class PlanetaryMiningClaimComponent : Component
{
    [DataField]
    public float Threat;

    public bool CanOperate;
    public bool Warned;
    public bool WaveAnnounced;
    public int PendingRaiders;
    public TimeSpan WaveDeadline;
    public TimeSpan NextPickupRequest;
    public readonly List<EntityUid> Attackers = new();
}

[RegisterComponent]
public sealed partial class PlanetaryMiningRaiderComponent : Component
{
    public bool SpawnedByClaim;
    public bool PausedForVacantPlanet;
    public (EntityUid Planet, Vector2i Sector) Origin;
}

[RegisterComponent]
public sealed partial class PlanetaryMiningTurretComponent : Component;
