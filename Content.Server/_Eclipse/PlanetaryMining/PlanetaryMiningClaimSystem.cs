using System.Numerics;
using Content.Server._Eclipse.Industrial;
using Content.Server._Lavaland.Procedural.Components;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Systems;
using Content.Server.Popups;
using Content.Server.Power.EntitySystems;
using Content.Shared._Eclipse.Industrial;
using Content.Shared._Lavaland.Procedural;
using Content.Shared.Chasm;
using Content.Shared.CombatMode;
using Content.Shared.Construction.EntitySystems;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Mind;
using Content.Shared.Mobs.Systems;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.Power;
using Content.Shared.Roles.Jobs;
using Content.Shared.Weapons.Melee;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Eclipse.PlanetaryMining;

public sealed class PlanetaryMiningClaimSystem : EntitySystem
{
    internal const string ClaimTargetKey = "ClaimTarget";
    private const string ClaimCoordinatesKey = "ClaimCoordinates";
    private const float OperatingRadius = 20f;
    private const int MaxAttackers = 24;
    private const int WaveBatchSize = 4;
    private const int ThreatLimit = 90;
    private const int WarningThreshold = 75;
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan WavePlacementWindow = TimeSpan.FromSeconds(15);
    private static readonly EntProtoId LavaRaider = "EclipseClaimRaiderGoliath";
    private static readonly EntProtoId IceRaider = "EclipseClaimRaiderBasilisk";
    private static readonly EntProtoId DunesRaider = "EclipseClaimRaiderHivelord";

    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly SharedMapSystem _map = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly AnchorableSystem _anchorable = default!;
    [Dependency] private readonly SharedMindSystem _minds = default!;
    [Dependency] private readonly SharedJobSystem _jobs = default!;
    [Dependency] private readonly MobStateSystem _mobs = default!;
    [Dependency] private readonly NPCSystem _npc = default!;
    [Dependency] private readonly HTNSystem _htn = default!;
    [Dependency] private readonly SharedMeleeWeaponSystem _melee = default!;
    [Dependency] private readonly PopupSystem _popup = default!;

    private readonly List<(MapCoordinates Location, Vector2i Sector)> _miners = new();
    private readonly HashSet<EntityUid> _occupiedPlanets = new();
    private readonly HashSet<(EntityUid Planet, Vector2i Sector)> _threatSectors = new();
    private readonly HashSet<(EntityUid Planet, Vector2i Sector)> _pendingSectors = new();
    private readonly Dictionary<(EntityUid Planet, Vector2i Sector), int> _installedDrills = new();
    private readonly Dictionary<(EntityUid Planet, Vector2i Sector), int> _activeRaiders = new();
    private readonly HashSet<Vector2i> _waveTiles = new();
    private TimeSpan _nextUpdate;

    public override void Initialize()
    {
        UpdatesBefore.Add(typeof(IndustrialExtractionSystem));
        SubscribeLocalEvent<PlanetaryMiningClaimComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<PlanetaryMiningClaimComponent, AnchorStateChangedEvent>(OnAnchorChanged);
        SubscribeLocalEvent<PlanetaryMiningTurretComponent, AnchorStateChangedEvent>(OnTurretAnchorChanged);
        SubscribeLocalEvent<PlanetaryMiningTurretComponent, PowerChangedEvent>(OnTurretPowerChanged);
    }

    public override void Update(float frameTime)
    {
        if (_timing.CurTime < _nextUpdate)
            return;

        _nextUpdate = _timing.CurTime + UpdateInterval;
        var claims = EntityQueryEnumerator<PlanetaryMiningClaimComponent, IndustrialExtractorComponent, TransformComponent>();
        var raiders = EntityQueryEnumerator<PlanetaryMiningRaiderComponent, HTNComponent, TransformComponent>();
        var hasClaim = claims.MoveNext(out var uid, out var claim, out var extractor, out var xform);
        var hasRaider = raiders.MoveNext(out var raider, out var raid, out var ai, out var raiderTransform);
        if (!hasClaim && !hasRaider)
            return;

        CollectSurfacePlayers();
        _activeRaiders.Clear();
        while (hasRaider)
        {
            UpdateRaiderAI((raider, raid!, ai!, raiderTransform!));
            hasRaider = raiders.MoveNext(out raider, out raid, out ai, out raiderTransform);
        }

        _threatSectors.Clear();
        CollectInstalledDrills();
        while (hasClaim)
        {
            UpdateClaim(uid, claim!, extractor!, xform!);
            hasClaim = claims.MoveNext(out uid, out claim, out extractor, out xform);
        }
    }

    private void CollectSurfacePlayers()
    {
        _miners.Clear();
        _occupiedPlanets.Clear();
        var players = EntityQueryEnumerator<ActorComponent, TransformComponent>();
        while (players.MoveNext(out var player, out var actor, out var xform))
        {
            if (xform.MapUid is not { } map || !HasComp<LavalandMapComponent>(map) || !_mobs.IsAlive(player))
                continue;

            _occupiedPlanets.Add(map);
            if (!_minds.TryGetMind(actor.PlayerSession, out var mindId, out var mind) ||
                mind.OwnedEntity != player ||
                !_jobs.MindHasJobWithId(mindId, "SalvageSpecialist"))
            {
                continue;
            }

            var location = _transform.GetMapCoordinates(player, xform);
            _miners.Add((location, PlanetSectors.GetSector(location.Position)));
        }
    }

    private void UpdateRaiderAI(Entity<PlanetaryMiningRaiderComponent, HTNComponent, TransformComponent> raider)
    {
        var (uid, raid, ai, transform) = raider;
        if (!raid.SpawnedByClaim || !_mobs.IsAlive(uid))
            return;

        _activeRaiders[raid.Origin] = _activeRaiders.GetValueOrDefault(raid.Origin) + 1;
        if (HasComp<ActorComponent>(uid))
            return;

        var occupied = transform.MapUid is { } map && _occupiedPlanets.Contains(map);
        var mayResume = ai.Enabled || raid.PausedForVacantPlanet;
        var lostTarget = ai.Blackboard.TryGetValue<EntityUid>(ClaimTargetKey, out var target, EntityManager) &&
            (!TryComp<TransformComponent>(target, out var drill) || !drill.Anchored || drill.MapUid != transform.MapUid ||
                !HasComp<PlanetaryMiningClaimComponent>(target));
        if (lostTarget)
        {
            ai.Blackboard.Remove<EntityUid>(ClaimTargetKey);
            ai.Blackboard.Remove<EntityCoordinates>(ClaimCoordinatesKey);
        }

        if (ai.Enabled && (!occupied || lostTarget))
            _htn.SetHTNEnabled((uid, ai), false);

        if (occupied && mayResume && !ai.Enabled)
            _htn.SetHTNEnabled((uid, ai), true, NextRaidPlanDelay());

        raid.PausedForVacantPlanet = !occupied && mayResume;
    }

    private void CollectInstalledDrills()
    {
        _installedDrills.Clear();
        _pendingSectors.Clear();
        var drills = EntityQueryEnumerator<PlanetaryMiningClaimComponent, IndustrialExtractorComponent, TransformComponent>();
        while (drills.MoveNext(out var uid, out var claim, out _, out var transform))
        {
            if (!TryGetClaimSector(uid, transform, out var key, out _))
                continue;

            _installedDrills[key] = _installedDrills.GetValueOrDefault(key) + 1;
            if (claim.PendingRaiders > 0)
                _pendingSectors.Add(key);
        }
    }

    private bool TryGetClaimSector(EntityUid uid, TransformComponent transform,
        out (EntityUid Planet, Vector2i Sector) key, out MapCoordinates location)
    {
        key = default;
        location = default;
        if (!transform.Anchored || transform.MapUid is not { } map || transform.GridUid != map ||
            !HasComp<LavalandMapComponent>(map))
        {
            return false;
        }

        location = _transform.GetMapCoordinates(uid, transform);
        key = (map, PlanetSectors.GetSector(location.Position));
        return PlanetSectors.IsSelectable(key.Sector);
    }

    private void UpdateClaim(EntityUid uid, PlanetaryMiningClaimComponent claim, IndustrialExtractorComponent extractor, TransformComponent xform)
    {
        claim.CanOperate = false;
        if (!TryGetClaimSector(uid, xform, out var key, out var location))
        {
            claim.PendingRaiders = 0;
            return;
        }

        var miners = 0;
        foreach (var (miner, minerSector) in _miners)
        {
            if (miner.MapId != location.MapId || PlanetSectors.Distance(key.Sector, minerSector) > 1)
                continue;

            miners++;
            if (Vector2.DistanceSquared(location.Position, miner.Position) <= OperatingRadius * OperatingRadius)
                claim.CanOperate = true;
        }

        if (claim.PendingRaiders > 0)
        {
            ReleaseWaveBatch(uid, claim, key, location);
            return;
        }

        if (!claim.CanOperate || extractor.State != IndustrialProcessorState.Working ||
            _pendingSectors.Contains(key) || !_threatSectors.Add(key))
            return;

        claim.Threat = MathF.Min(ThreatLimit, claim.Threat + ThreatPerSecond(miners));
        if (!claim.Warned && claim.Threat >= WarningThreshold)
        {
            claim.Warned = true;
            _popup.PopupEntity(Loc.GetString("planetary-mining-claim-wave-warning"), uid, PopupType.LargeCaution);
        }

        if (claim.Threat < ThreatLimit)
            return;

        claim.Attackers.RemoveAll(attacker => TerminatingOrDeleted(attacker) || !_mobs.IsAlive(attacker));
        var available = MaxAttackers - _activeRaiders.GetValueOrDefault(key);
        if (available <= 0)
            return;

        var drills = 0;
        foreach (var (nearby, count) in _installedDrills)
        {
            if (nearby.Planet == key.Planet && PlanetSectors.Distance(key.Sector, nearby.Sector) <= 1)
                drills += count;
        }

        claim.PendingRaiders = Math.Min(available, Math.Min(MaxAttackers, 12 + 4 * (drills - 1)));
        claim.WaveDeadline = _timing.CurTime + WavePlacementWindow;
        claim.WaveAnnounced = false;
        claim.Threat = 0;
        claim.Warned = false;
        _pendingSectors.Add(key);
        ReleaseWaveBatch(uid, claim, key, location);
    }

    private void ReleaseWaveBatch(EntityUid uid, PlanetaryMiningClaimComponent claim,
        (EntityUid Planet, Vector2i Sector) key, MapCoordinates location)
    {
        if (_timing.CurTime >= claim.WaveDeadline || !_occupiedPlanets.Contains(key.Planet) ||
            !TryComp<LavalandMapComponent>(key.Planet, out var planet) || !TryComp<MapGridComponent>(key.Planet, out var grid))
        {
            claim.PendingRaiders = 0;
            return;
        }

        var active = _activeRaiders.GetValueOrDefault(key);
        var amount = Math.Min(Math.Min(claim.PendingRaiders, WaveBatchSize), MaxAttackers - active);
        if (amount <= 0)
            return;

        var prototype = planet.PrototypeId?.Id switch
        {
            "EclipseIceMoon" => IceRaider,
            "EclipseAshDunes" => DunesRaider,
            _ => LavaRaider,
        };

        var spawned = SpawnRaiders(uid, claim, (key.Planet, grid), location, key, prototype, amount);
        if (spawned == 0)
            return;

        _activeRaiders[key] = active + spawned;
        claim.PendingRaiders -= spawned;
        if (claim.WaveAnnounced)
            return;

        claim.WaveAnnounced = true;
        _popup.PopupEntity(Loc.GetString("planetary-mining-claim-wave-start"), uid, PopupType.LargeCaution);
    }

    private int SpawnRaiders(EntityUid uid, PlanetaryMiningClaimComponent claim, Entity<MapGridComponent> grid,
        MapCoordinates location, (EntityUid Planet, Vector2i Sector) key, EntProtoId prototype, int amount)
    {
        var center = _map.TileIndicesFor(grid, location);
        _waveTiles.Clear();
        var spawned = 0;
        // Only use materialized ground. If the nearby terrain is blocked, the warning stays active and the wave retries.
        for (var attempt = 0; attempt < amount * 12 && spawned < amount; attempt++)
        {
            var x = _random.Next(-13, 14);
            var y = _random.Next(-13, 14);
            if (Math.Max(Math.Abs(x), Math.Abs(y)) < 7)
                continue;

            var tile = center + new Vector2i(x, y);
            if (!_waveTiles.Add(tile) || !_map.TryGetTileRef(grid, grid.Comp, tile, out var floor) || floor.Tile.IsEmpty ||
                !_anchorable.TileFree(grid, tile, (int) CollisionGroup.MobLayer, (int) CollisionGroup.MobMask))
            {
                continue;
            }

            var anchored = _map.GetAnchoredEntitiesEnumerator(grid, grid.Comp, tile);
            var hazardous = false;
            while (anchored.MoveNext(out var entity))
            {
                if (!HasComp<ChasmComponent>(entity) && MetaData(entity.Value).EntityPrototype?.ID is not ("FloorLavaEntity" or "FloorLiquidPlasmaEntity"))
                    continue;

                hazardous = true;
                break;
            }

            if (hazardous)
                continue;

            var coordinates = _map.GridTileToLocal(grid, grid.Comp, tile);
            var raider = Spawn(prototype, coordinates);
            var raid = Comp<PlanetaryMiningRaiderComponent>(raider);
            raid.SpawnedByClaim = true;
            raid.Origin = key;
            var ai = Comp<HTNComponent>(raider);
            ai.PlanCooldown += _random.NextFloat(0f, 0.3f);
            ai.PlanAccumulator = NextRaidPlanDelay();
            _npc.SetBlackboard(raider, ClaimTargetKey, uid, ai);
            _npc.SetBlackboard(raider, ClaimCoordinatesKey, new EntityCoordinates(uid, Vector2.Zero), ai);
            if (_melee.TryGetWeapon(raider, out _, out var weapon))
                _npc.SetBlackboard(raider, "MeleeRange", weapon.Range * 0.95f, ai);
            claim.Attackers.Add(raider);
            spawned++;
        }

        return spawned;
    }

    private float NextRaidPlanDelay() => _random.NextFloat(0.1f, 0.55f);

    private static float ThreatPerSecond(int miners) => 1f + 0.25f * Math.Clamp(miners - 1, 0, 4);

    private void OnAnchorChanged(Entity<PlanetaryMiningClaimComponent> claim, ref AnchorStateChangedEvent args)
    {
        if (!args.Anchored)
        {
            claim.Comp.CanOperate = false;
            claim.Comp.PendingRaiders = 0;
        }
    }

    private void OnTurretAnchorChanged(Entity<PlanetaryMiningTurretComponent> turret, ref AnchorStateChangedEvent args)
        => UpdateTurret(turret);

    private void OnTurretPowerChanged(Entity<PlanetaryMiningTurretComponent> turret, ref PowerChangedEvent args)
        => UpdateTurret(turret);

    private void UpdateTurret(EntityUid turret)
    {
        if (TerminatingOrDeleted(turret) || !TryComp<HTNComponent>(turret, out var ai))
            return;

        var transform = Transform(turret);
        var enabled = transform.Anchored && transform.GridUid == transform.MapUid &&
            HasComp<LavalandMapComponent>(transform.MapUid) && this.IsPowered(turret, EntityManager);
        _htn.SetHTNEnabled((turret, ai), enabled);
    }

    private void OnExamine(Entity<PlanetaryMiningClaimComponent> claim, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        args.PushMarkup(Loc.GetString(claim.Comp.CanOperate ? "planetary-mining-claim-staffed" : "planetary-mining-claim-idle"));
        args.PushMarkup(Loc.GetString("planetary-mining-claim-smelting"));
        if (claim.Comp.CanOperate && claim.Comp.Warned)
            args.PushMarkup(Loc.GetString("planetary-mining-claim-wave-warning"));
    }
}

/// <summary>
/// Attacks a fixed claim while it remains reachable, without rebuilding a movement plan for every hit.
/// </summary>
public sealed partial class PlanetaryRaidAttackOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entities = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    private SharedCombatModeSystem _combat = default!;
    private SharedInteractionSystem _interaction = default!;
    private SharedMeleeWeaponSystem _melee = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _combat = sysManager.GetEntitySystem<SharedCombatModeSystem>();
        _interaction = sysManager.GetEntitySystem<SharedInteractionSystem>();
        _melee = sysManager.GetEntitySystem<SharedMeleeWeaponSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
        => _combat.SetInCombatMode(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner), true);

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!blackboard.TryGetValue<EntityUid>(PlanetaryMiningClaimSystem.ClaimTargetKey, out var target, _entities) ||
            !_entities.TryGetComponent<TransformComponent>(target, out var drill) || !drill.Anchored ||
            !_entities.TryGetComponent<TransformComponent>(owner, out var raider) || drill.MapUid != raider.MapUid ||
            !_melee.TryGetWeapon(owner, out var weaponUid, out var weapon) ||
            !raider.Coordinates.TryDistance(_entities, drill.Coordinates, out var distance) || distance > weapon.Range)
        {
            return HTNOperatorStatus.Failed;
        }

        if (weapon.NextAttack > _timing.CurTime)
            return HTNOperatorStatus.Continuing;

        if (!_interaction.InRangeUnobstructed((owner, raider), (target, drill), weapon.Range))
            return HTNOperatorStatus.Failed;

        return _melee.AttemptLightAttack(owner, weaponUid, weapon, target)
            ? HTNOperatorStatus.Continuing
            : HTNOperatorStatus.Failed;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
        => _combat.SetInCombatMode(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner), false);

    public override void PlanShutdown(NPCBlackboard blackboard)
        => _combat.SetInCombatMode(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner), false);
}
