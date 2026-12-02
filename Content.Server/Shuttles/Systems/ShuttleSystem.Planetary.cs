using System.Numerics;
using Content.Server._Lavaland.Procedural.Components;
using Content.Server._Lavaland.Procedural.Systems;
using Content.Server._Lavaland.Shuttles.Systems;
using Content.Server.GameTicking;
using Content.Server.Popups;
using Content.Server.Shuttles.Components;
using Content.Shared._Lavaland.Procedural;
using Content.Shared.Chasm;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server.Shuttles.Systems;

public sealed partial class ShuttleSystem
{
    [Dependency] private readonly DockingConsoleSystem _miningConsole = default!;
    [Dependency] private readonly PopupSystem _planetPopup = default!;
    [Dependency] private readonly GameTicker _planetTicker = default!;
    [Dependency] private readonly LavalandSystem _miningPlanets = default!;

    private const int LandingProbeSpacing = 6;
    private const int LandingProbesPerTick = 24;
    private static readonly int[] LandingSearchRadii = [24, 48, PlanetSectors.SectorSize / 2];
    private static readonly Vector2[] LandingCandidates = BuildLandingCandidates();
    private static readonly TimeSpan PlanetLandingTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LandingPreloadHold = TimeSpan.FromSeconds(15);
    private readonly HashSet<EntityUid> _landingObstructions = new();
    private List<Entity<MapGridComponent>> _landingGrids = new();

    public void FTLToMiningSector(Entity<ShuttleComponent> shuttle, EntityUid planet, Vector2 center, EntityUid requester)
    {
        var transform = Transform(shuttle);
        if (transform.MapUid is not { } fromMap || !_gridQuery.TryComp(shuttle, out var grid) ||
            !_physicsQuery.TryComp(shuttle, out var physics))
            return;

        if (TryComp<LavalandMapComponent>(planet, out var destination) && destination.HasOrbitalLavaLakes &&
            PlanetSectors.IsLavaLake(PlanetSectors.LavaPlanetId, PlanetSectors.Radius, PlanetSectors.GetSector(center)))
            return;

        FTLToCoordinates(shuttle, shuttle.Comp, new EntityCoordinates(planet, center), Angle.Zero);
        if (!TryComp<FTLComponent>(shuttle, out var flight))
            return;

        var landing = EnsureComp<PlanetLandingComponent>(shuttle);
        landing.Planet = planet;
        landing.Requester = requester;
        landing.Center = center;
        landing.ReturnCoordinates = new EntityCoordinates(fromMap, _transform.GetWorldPosition(transform));
        landing.ReturnAngle = _transform.GetWorldRotation(transform);
        landing.HasLandingSite = false;
        StartLandingSearch(landing, grid, physics.LocalCenter);
        if (HasComp<LavalandMapComponent>(fromMap))
        {
            var returnArea = GetLandingBounds(grid, landing.ReturnCoordinates, landing.ReturnAngle);
            var reserveTime = TimeSpan.FromSeconds(Math.Max(DefaultStartupTime + DefaultTravelTime, 0f)) + PlanetLandingTimeout;
            _biomes.RequestSurfacePreload(fromMap, returnArea, reserveTime);
        }
        _miningConsole.UpdateConsolesUsing(shuttle);
    }

    private bool PrepareMiningLanding(Entity<FTLComponent, ShuttleComponent> shuttle)
    {
        if (!TryComp<PlanetLandingComponent>(shuttle, out var landing))
            return true;

        var flight = shuttle.Comp1;
        if (Exists(landing.Planet) && _gridQuery.TryComp(shuttle, out var craft) &&
            _physicsQuery.TryComp(shuttle, out var body))
        {
            if (landing.HasLandingSite)
            {
                var previousArea = GetLandingBounds(craft, flight.TargetCoordinates, flight.TargetAngle);
                if (_biomes.IsSurfacePreloaded(landing.Planet, previousArea) &&
                    CanLandOnSurface(shuttle, landing.Planet, previousArea, flight.VisualizerEntity))
                    return true;

                // A new obstruction during arrival starts a fresh search around the intended sector.
                landing.HasLandingSite = false;
                StartLandingSearch(landing, craft, body.LocalCenter);
            }

            if (landing.Deadline == default)
                landing.Deadline = _gameTiming.CurTime + PlanetLandingTimeout;

            _biomes.RequestSurfacePreload(landing.Planet, landing.LoadArea, LandingPreloadHold);
            if (_biomes.IsSurfacePreloaded(landing.Planet, landing.LoadArea))
            {
                if (TryFindMiningLanding(shuttle, landing, flight, craft, body.LocalCenter, out var coordinates, out var exhausted))
                {
                    landing.HasLandingSite = true;
                    flight.TargetCoordinates = coordinates;
                    Dirty(shuttle, flight);
                    return true;
                }

                if (exhausted)
                {
                    if (landing.SearchWindow + 1 == LandingSearchRadii.Length)
                        return AbortMiningLanding(shuttle, landing);

                    landing.SearchWindow++;
                    RequestLandingSearchWindow(landing, craft, body.LocalCenter);
                }
            }

            if (_gameTiming.CurTime < landing.Deadline)
                return false;
        }

        return AbortMiningLanding(shuttle, landing);
    }

    private bool AbortMiningLanding(Entity<FTLComponent, ShuttleComponent> shuttle, PlanetLandingComponent landing)
    {
        _planetPopup.PopupCursor(Loc.GetString("planet-landing-aborted"), landing.Requester);
        SetMiningReturnTarget(shuttle, landing);

        Dirty(shuttle, shuttle.Comp1);
        RemComp<PlanetLandingComponent>(shuttle);
        return true;
    }

    private void StartLandingSearch(PlanetLandingComponent landing, MapGridComponent craft, Vector2 localCenter)
    {
        landing.SearchWindow = 0;
        landing.NextCandidate = 0;
        // The first window starts loading during the jump. Start the timeout when the search runs.
        landing.Deadline = default;
        RequestLandingSearchWindow(landing, craft, localCenter);
    }

    private void RequestLandingSearchWindow(PlanetLandingComponent landing, MapGridComponent craft, Vector2 localCenter)
    {
        var hull = craft.LocalAABB.Translated(landing.Center - localCenter);
        landing.LoadArea = hull.Enlarged(LandingSearchRadii[landing.SearchWindow] + 4f);
        _biomes.RequestSurfacePreload(landing.Planet, landing.LoadArea, LandingPreloadHold);
    }

    private void RecordMiningLanding(EntityUid shuttle, TransformComponent transform, Vector2 localCenter)
    {
        if (!TryComp<PlanetLandingComponent>(shuttle, out var landing))
            return;

        RemComp<PlanetLandingComponent>(shuttle);
        if (transform.MapUid == landing.Planet)
        {
            _miningPlanets.RecordPlanetVisit(landing.Planet,
                Vector2.Transform(localCenter, _transform.GetWorldMatrix(transform)));
        }
    }

    private void SetMiningReturnTarget(Entity<FTLComponent, ShuttleComponent> shuttle, PlanetLandingComponent landing)
    {
        var departure = landing.ReturnCoordinates;
        var flight = shuttle.Comp1;

        if (Exists(departure.EntityId))
        {
            if (HasComp<LavalandMapComponent>(departure.EntityId))
            {
                var area = GetLandingBounds(Comp<MapGridComponent>(shuttle), departure, landing.ReturnAngle);
                if (_biomes.IsSurfacePreloaded(departure.EntityId, area) &&
                    CanLandOnSurface(shuttle, departure.EntityId, area, flight.VisualizerEntity))
                {
                    flight.TargetCoordinates = departure;
                    flight.TargetAngle = landing.ReturnAngle;
                    return;
                }
            }
            else if (TryGetFTLProximity(shuttle, departure, out var coordinates, out var angle))
            {
                flight.TargetCoordinates = coordinates;
                flight.TargetAngle = angle;
                return;
            }
        }

        // A blocked surface is unsafe for the generic proximity jump. Divert to station space.
        if (_mapSystem.TryGetMap(_planetTicker.DefaultMap, out var station) && !HasComp<MapGridComponent>(station) &&
            TryGetFTLProximity(shuttle, new EntityCoordinates(station.Value, Vector2.Zero), out var fallback, out var rotation))
        {
            flight.TargetCoordinates = fallback;
            flight.TargetAngle = rotation;
            return;
        }

        var emptyOrbit = _mapSystem.CreateMap(out _);
        flight.TargetCoordinates = new EntityCoordinates(emptyOrbit, Vector2.Zero);
        flight.TargetAngle = Angle.Zero;
    }

    private static Box2 GetLandingBounds(MapGridComponent craft, EntityCoordinates coordinates, Angle angle)
    {
        return new Box2Rotated(craft.LocalAABB, angle, Vector2.Zero).CalcBoundingBox()
            .Translated(coordinates.Position).Enlarged(1.5f);
    }

    internal bool IsLavaLakeLanding(EntityUid shuttle, EntityCoordinates coordinates, Angle angle)
    {
        return _gridQuery.TryComp(shuttle, out var grid) &&
            IsLandingAreaInLavaLake(coordinates.EntityId, GetLandingBounds(grid, coordinates, angle));
    }

    private bool IsLandingAreaInLavaLake(EntityUid planet, Box2 area)
    {
        return TryComp<LavalandMapComponent>(planet, out var destination) && destination.HasOrbitalLavaLakes &&
            PlanetSectors.IntersectsLavaLake(PlanetSectors.LavaPlanetId, area);
    }

    private bool TryFindMiningLanding(EntityUid shuttle, PlanetLandingComponent landing, FTLComponent flight,
        MapGridComponent craft, Vector2 localCenter, out EntityCoordinates coordinates, out bool exhausted)
    {
        coordinates = default;
        exhausted = false;
        var width = LandingSearchRadii[landing.SearchWindow] / LandingProbeSpacing * 2 + 1;
        var windowEnd = width * width;
        var batchEnd = Math.Min(landing.NextCandidate + LandingProbesPerTick, windowEnd);
        var sector = PlanetSectors.GetSector(landing.Center);

        while (landing.NextCandidate < batchEnd)
        {
            var center = landing.Center + LandingCandidates[landing.NextCandidate++];
            if (PlanetSectors.GetSector(center) != sector)
                continue;

            var candidate = new EntityCoordinates(landing.Planet, center - localCenter);
            var area = GetLandingBounds(craft, candidate, flight.TargetAngle);
            if (!CanLandOnSurface(shuttle, landing.Planet, area, flight.VisualizerEntity))
                continue;

            coordinates = candidate;
            return true;
        }

        exhausted = landing.NextCandidate == windowEnd;
        return false;
    }

    private static Vector2[] BuildLandingCandidates()
    {
        var candidates = new List<Vector2> { Vector2.Zero };
        var maxRadius = LandingSearchRadii[^1] / LandingProbeSpacing;
        for (var radius = 1; radius <= maxRadius; radius++)
        {
            for (var x = -radius; x <= radius; x++)
            {
                for (var y = -radius; y <= radius; y++)
                {
                    if (Math.Max(Math.Abs(x), Math.Abs(y)) == radius)
                        candidates.Add(new Vector2(x, y) * LandingProbeSpacing);
                }
            }
        }

        return candidates.ToArray();
    }

    private bool CanLandOnSurface(EntityUid shuttle, EntityUid planet, Box2 area, EntityUid? visualizer)
    {
        if (!_gridQuery.TryComp(planet, out var surface) || IsLandingAreaInLavaLake(planet, area))
            return false;

        var mapId = Transform(planet).MapID;
        _landingGrids.Clear();
        _mapManager.FindGridsIntersecting(mapId, area, ref _landingGrids, includeMap: false);
        foreach (var grid in _landingGrids)
        {
            if (grid.Owner != shuttle)
                return false;
        }

        for (var x = (int) MathF.Floor(area.Left); x <= (int) MathF.Floor(area.Right); x++)
        {
            for (var y = (int) MathF.Floor(area.Bottom); y <= (int) MathF.Floor(area.Top); y++)
            {
                if (!_mapSystem.TryGetTile(surface, new Vector2i(x, y), out var tile) || tile.IsEmpty)
                    return false;
            }
        }

        _landingObstructions.Clear();
        _lookup.GetEntitiesIntersecting(mapId, area, _landingObstructions, LookupFlags.Uncontained);
        foreach (var ent in _landingObstructions)
        {
            if (ent == shuttle || ent == planet || ent == visualizer)
                continue;

            // The shuttle can flatten natural rubble. Characters, player property and terrain
            // hazards must be avoided even if they appeared after the route was planned.
            if (!_biomes.IsGeneratedSurfaceEntity(planet, ent) || _bodyQuery.HasComp(ent) ||
                HasComp<ChasmComponent>(ent) || MetaData(ent).EntityPrototype?.ID is "FloorLavaEntity" or "FloorLiquidPlasmaEntity")
            {
                return false;
            }
        }

        return true;
    }
}
