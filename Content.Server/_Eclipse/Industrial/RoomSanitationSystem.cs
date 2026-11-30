using Content.Server.Atmos.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._Eclipse.Industrial;
using Content.Shared.Atmos;
using Content.Shared.Examine;
using Content.Shared.Fluids.Components;
using Content.Shared.Power.EntitySystems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._Eclipse.Industrial;

/// <summary>Bounded room scans per controller, never a flood-fill per machine or per frame.</summary>
public sealed class RoomSanitationSystem : EntitySystem
{
    [Dependency] private readonly SharedMapSystem _map = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly AtmosphereSystem _atmos = default!;
    private float _elapsed;
    private readonly Dictionary<(EntityUid, Vector2i), (int Grade, float Cleanliness)> _rooms = new();
    private readonly HashSet<(EntityUid, Vector2i)> _spills = new();
    private const float CleanBaseline = 65f;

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
        _spills.Clear();
        var puddles = EntityQueryEnumerator<PuddleComponent, TransformComponent>();
        while (puddles.MoveNext(out var puddle, out _, out var puddleXform))
        {
            if (puddleXform.GridUid is { } gridUid && TryComp<MapGridComponent>(gridUid, out var grid))
                _spills.Add((gridUid, _map.TileIndicesFor(gridUid, grid, _transform.GetMapCoordinates(puddle))));
        }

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
            var canPurify = enclosed && HasSafeAir(uid) && !HasSpills(gridUid, tiles);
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
        reading = (0, !enclosed ? 0f : !HasSafeAir(uid) ? 10f : HasSpills(gridUid, tiles) ? 25f : CleanBaseline);
        foreach (var tile in tiles)
            _rooms.TryAdd((gridUid, tile), reading);
        _rooms.TryAdd((gridUid, origin), reading);
        return reading;
    }

    private bool HasSafeAir(EntityUid uid)
        => _atmos.GetContainingMixture(uid, ignoreExposed: true) is { } air && air.Pressure >= 60 && air.Pressure <= 140
            && air.Temperature >= 285 && air.Temperature <= 305
            && air.GetMoles(Gas.Plasma) < 0.01f && air.GetMoles(Gas.Tritium) < 0.01f;

    private bool HasSpills(EntityUid grid, HashSet<Vector2i> tiles)
    {
        foreach (var tile in tiles)
            if (_spills.Contains((grid, tile)))
                return true;
        return false;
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
