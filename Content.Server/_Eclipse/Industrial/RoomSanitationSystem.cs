using Content.Server.Atmos.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._Eclipse.Industrial;
using Content.Shared.Atmos;
using Content.Shared.Body;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Examine;
using Content.Shared.Fluids.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Power.EntitySystems;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Eclipse.Industrial;

/// <summary>Bounded room scans per controller, never a flood-fill per machine or per frame.</summary>
public sealed class RoomSanitationSystem : EntitySystem
{
    [Dependency] private readonly SharedMapSystem _map = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly AtmosphereSystem _atmos = default!;
    [Dependency] private readonly SharedContainerSystem _containers = default!;
    [Dependency] private readonly SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    private float _elapsed;
    private readonly Dictionary<(EntityUid, Vector2i), (int Grade, float Cleanliness)> _rooms = new();
    private readonly Dictionary<(EntityUid, Vector2i), float> _floorContamination = new();
    private const float CleanBaseline = 65f;
    private const float DetachedOrganPenalty = 12f;
    private const float ExposedCorpsePenalty = 18f;

    public override void Initialize()
    {
        SubscribeLocalEvent<CleanroomControllerComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<RoomSanitationComponent, ExaminedEvent>(OnReading);
    }

    private void OnExamine(Entity<CleanroomControllerComponent> ent, ref ExaminedEvent args)
    {
        var reading = GetReading(ent);
        args.PushMarkup(Loc.GetString("industrial-cleanroom-reading", ("grade", reading.Grade), ("cleanliness", (int) reading.Cleanliness)));
    }

    private void OnReading(Entity<RoomSanitationComponent> ent, ref ExaminedEvent args)
    {
        if (ent.Comp.ReportOnExamine && !HasComp<CleanroomControllerComponent>(ent))
            args.PushMarkup(Loc.GetString("industrial-cleanroom-reading", ("grade", ent.Comp.Grade), ("cleanliness", (int) ent.Comp.Cleanliness)));
    }

    public override void Update(float frameTime)
    {
        _elapsed += frameTime;
        if (_elapsed < 2f)
            return;
        var step = MathF.Min(_elapsed, 4f);
        _elapsed = 0;
        _rooms.Clear();
        ScanFloorContamination();

        var controllers = EntityQueryEnumerator<CleanroomControllerComponent, TransformComponent>();
        while (controllers.MoveNext(out var uid, out var controller, out var xform))
        {
            if (!xform.Anchored || xform.GridUid is not { } gridUid || !TryComp<MapGridComponent>(gridUid, out var grid) ||
                !this.IsPowered(uid, EntityManager))
            {
                controller.Cleanliness = MathF.Max(0, controller.Cleanliness - step * 8);
                continue;
            }
            var origin = _map.TileIndicesFor(gridUid, grid, _transform.GetMapCoordinates(uid));
            var enclosed = TryGetRoom(gridUid, grid, origin, controller.MaximumTiles, out var tiles);
            var canPurify = enclosed && HasSafeAir(uid) && FloorPenalty(gridUid, tiles) <= 0f;
            controller.Cleanliness = Math.Clamp(controller.Cleanliness + step *
                (canPurify ? controller.PurificationPerSecond : -8f), 0, 100);
            if (!canPurify)
                continue;
            var grade = controller.Cleanliness >= (controller.Grade >= 2 ? 95 : 80) ? controller.Grade : 0;
            var cleanliness = Math.Max(CleanBaseline, controller.Cleanliness);
            foreach (var tile in tiles)
            {
                var key = (gridUid, tile);
                if (!_rooms.TryGetValue(key, out var old) || grade > old.Grade || grade == old.Grade && cleanliness > old.Cleanliness)
                    _rooms[key] = (grade, cleanliness);
            }
        }
        var readings = EntityQueryEnumerator<RoomSanitationComponent, TransformComponent>();
        while (readings.MoveNext(out var uid, out var reading, out var xform))
        {
            var value = GetReading(uid, xform);
            if (reading.Grade == value.Grade && MathF.Abs(reading.Cleanliness - value.Cleanliness) < 0.1f)
                continue;
            reading.Grade = value.Grade;
            reading.Cleanliness = value.Cleanliness;
            Dirty(uid, reading);
            var changed = new RoomSanitationChangedEvent();
            RaiseLocalEvent(uid, ref changed);
        }
    }

    /// <summary>Gets the current room reading shared by medical and industrial equipment.</summary>
    public (int Grade, float Cleanliness) GetReading(EntityUid uid, TransformComponent? xform = null)
    {
        if (!Resolve(uid, ref xform, false) || xform.GridUid is not { } gridUid || !TryComp<MapGridComponent>(gridUid, out var grid))
            return default;

        var origin = _map.TileIndicesFor(gridUid, grid, _transform.GetMapCoordinates(uid));
        if (_rooms.TryGetValue((gridUid, origin), out var reading))
            return reading;

        var enclosed = TryGetRoom(gridUid, grid, origin, 256, out var tiles);
        var baseline = enclosed && HasSafeAir(uid) ? CleanBaseline : 10f;
        reading = (0, enclosed ? Math.Max(0f, baseline - FloorPenalty(gridUid, tiles)) : 0f);
        foreach (var tile in tiles)
            _rooms.TryAdd((gridUid, tile), reading);
        _rooms.TryAdd((gridUid, origin), reading);
        return reading;
    }

    private bool HasSafeAir(EntityUid uid)
        => _atmos.GetContainingMixture(uid, ignoreExposed: true) is { } air && air.Pressure >= 60 && air.Pressure <= 140
            && air.Temperature >= 285 && air.Temperature <= 305
            && air.GetMoles(Gas.Plasma) < 0.01f && air.GetMoles(Gas.Tritium) < 0.01f;

    private void ScanFloorContamination()
    {
        _floorContamination.Clear();
        var puddles = EntityQueryEnumerator<PuddleComponent, TransformComponent>();
        while (puddles.MoveNext(out var puddle, out var component, out var xform))
        {
            if (xform.GridUid == null || !_solutions.TryGetSolution(puddle, component.SolutionName, out _, out var contents)
                || contents.Volume <= 0)
                continue;

            var biological = 0f;
            foreach (var (reagent, quantity) in contents.Contents)
            {
                if (_prototypes.TryIndex<ReagentPrototype>(reagent.Prototype, out var prototype) && prototype.Group == "Biological")
                    biological += quantity.Float();
            }

            var wetFloor = Math.Min(8f, contents.Volume.Float() * 0.20f);
            var biohazard = biological > 0f ? Math.Min(23f, 2f + biological * 0.65f) : 0f;
            AddFloorContamination(puddle, xform, wetFloor + biohazard);
        }

        var organs = EntityQueryEnumerator<OrganComponent, TransformComponent>();
        while (organs.MoveNext(out var uid, out var organ, out var xform))
        {
            if (xform.GridUid != null && organ.Body == null && !_containers.IsEntityOrParentInContainer(uid, xform: xform))
                AddFloorContamination(uid, xform, DetachedOrganPenalty);
        }

        var bodies = EntityQueryEnumerator<MobStateComponent, BloodstreamComponent, TransformComponent>();
        while (bodies.MoveNext(out var uid, out var state, out _, out var xform))
        {
            if (xform.GridUid != null && state.CurrentState == MobState.Dead && !_containers.IsEntityOrParentInContainer(uid, xform: xform))
                AddFloorContamination(uid, xform, ExposedCorpsePenalty);
        }
    }

    private void AddFloorContamination(EntityUid uid, TransformComponent xform, float penalty)
    {
        if (xform.GridUid is not { } gridUid || !TryComp<MapGridComponent>(gridUid, out var grid))
            return;

        var key = (gridUid, _map.TileIndicesFor(gridUid, grid, _transform.GetMapCoordinates(uid, xform)));
        _floorContamination[key] = _floorContamination.GetValueOrDefault(key) + penalty;
    }

    private float FloorPenalty(EntityUid grid, HashSet<Vector2i> tiles)
    {
        var total = 0f;
        foreach (var tile in tiles)
            total += _floorContamination.GetValueOrDefault((grid, tile));
        return total;
    }

    public bool TryGetRoom(EntityUid uid, MapGridComponent grid, Vector2i origin, int maximum, out HashSet<Vector2i> tiles)
    {
        tiles = new();
        var queue = new Queue<Vector2i>();
        queue.Enqueue(origin);
        while (queue.TryDequeue(out var tile))
        {
            if (tiles.Contains(tile) || Blocked(uid, grid, tile))
                continue;
            if (_map.GetTileRef(uid, grid, tile).Tile.IsEmpty || tiles.Count >= Math.Clamp(maximum, 1, 256))
                return false;
            tiles.Add(tile);
            foreach (var direction in SharedIndustrialProcessorSystem.CardinalDirections)
            {
                var next = tile.Offset(direction);
                var flag = direction switch
                {
                    Robust.Shared.Maths.Direction.North => AtmosDirection.North,
                    Robust.Shared.Maths.Direction.East => AtmosDirection.East,
                    Robust.Shared.Maths.Direction.South => AtmosDirection.South,
                    _ => AtmosDirection.West,
                };
                var opposite = direction switch
                {
                    Robust.Shared.Maths.Direction.North => AtmosDirection.South,
                    Robust.Shared.Maths.Direction.East => AtmosDirection.West,
                    Robust.Shared.Maths.Direction.South => AtmosDirection.North,
                    _ => AtmosDirection.East,
                };
                if (!EdgeBlocked(uid, grid, tile, flag) && !EdgeBlocked(uid, grid, next, opposite))
                    queue.Enqueue(next);
            }
        }
        return tiles.Count > 0;
    }

    private bool Blocked(EntityUid uid, MapGridComponent grid, Vector2i tile)
        => EdgeBlocked(uid, grid, tile, AtmosDirection.All, true);

    private bool EdgeBlocked(EntityUid uid, MapGridComponent grid, Vector2i tile, AtmosDirection direction, bool fully = false)
    {
        var entities = _map.GetAnchoredEntitiesEnumerator(uid, grid, tile);
        while (entities.MoveNext(out var entity))
        {
            if (TryComp<AirtightComponent>(entity, out var airtight) && airtight.AirBlocked &&
                (fully ? airtight.CurrentAirBlockedDirection == (int) AtmosDirection.All :
                    (airtight.CurrentAirBlockedDirection & (int) direction) != 0))
                return true;
        }
        return false;
    }
}
