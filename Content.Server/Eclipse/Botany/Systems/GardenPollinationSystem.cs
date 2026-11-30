using System.Linq;
using Content.Server._Eclipse.Beekeeping;
using Content.Server.Botany.Components;
using Content.Shared._Eclipse.Beekeeping;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Physics;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server.Eclipse.Botany.Systems;

/// <summary>Schedules worker trips between apiaries and flowering beds.</summary>
public sealed class GardenPollinationSystem : EntitySystem
{
    private const float ForageRange = 4;
    private const int BedsPerFlight = 4;
    private const float NectarPerVisit = 0.1f;
    private static readonly TimeSpan DispatchInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FlightCheckInterval = TimeSpan.FromSeconds(0.2);

    [Dependency] private readonly EntityLookupSystem _lookup = default!;
    [Dependency] private readonly SharedContainerSystem _containers = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedInteractionSystem _interaction = default!;
    [Dependency] private readonly ApiarySystem _apiaries = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    private readonly Dictionary<EntityUid, FlightBatch> _flights = new();
    private readonly List<EntityUid> _completedBatches = new();
    private TimeSpan _nextDispatch;
    private TimeSpan _nextFlightCheck;
    private uint _dispatchRound;

    private sealed record FlightBatch(BeeGenome Queen, EntityCoordinates Origin, List<Visit> Visits);

    private sealed record Visit(EntityUid Bed, EntityCoordinates Destination, ApiaryFlight Route)
    {
        public bool Landed;
        public EntProtoId? Comb;
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ApiaryComponent, ApiaryHarvestEvent>(OnHarvest);
        SubscribeLocalEvent<ApiaryComponent, ExaminedEvent>(OnExamine);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        if (now >= _nextFlightCheck)
        {
            _nextFlightCheck = now + FlightCheckInterval;
            AdvanceFlights(now);
        }

        if (now < _nextDispatch)
            return;
        _nextDispatch = now + DispatchInterval;
        DispatchFlights(now);
    }

    public void DispatchFlights(TimeSpan now)
    {
        // One bed can feed only one hive per dispatch, even if hives overlap.
        var assigned = new HashSet<EntityUid>();
        var hives = new List<(EntityUid Uid, ApiaryComponent Hive, TransformComponent Transform)>();
        var query = EntityQueryEnumerator<ApiaryComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var hive, out var xform))
        {
            if (hive.Mother != null && CanFly(uid, hive, xform) && !_flights.ContainsKey(uid))
                hives.Add((uid, hive, xform));
        }

        // Alternate which hive gets first choice, so overlapping colonies can share beds.
        for (var index = 0; index < hives.Count; index++)
        {
            var (uid, hive, xform) = hives[(int) ((_dispatchRound + (uint) index) % (uint) hives.Count)];
            var queen = hive.Mother!;
            var plants = _lookup.GetEntitiesInRange<PlantHolderComponent>(xform.Coordinates, ForageRange)
                .Where(plant => CanPollinate(plant.Comp))
                .OrderBy(ent => ent.Owner.Id)
                .ToArray();
            if (plants.Length == 0)
                continue;

            var origin = _transform.GetMapCoordinates(uid, xform);
            var visits = new List<Visit>(BedsPerFlight);
            var first = (int) (_dispatchRound * BedsPerFlight % (uint) plants.Length);
            for (var i = 0; i < plants.Length && visits.Count < BedsPerFlight; i++)
            {
                var plant = plants[(first + i) % plants.Length];
                var bedXform = Transform(plant.Owner);
                if (assigned.Contains(plant.Owner)
                    || !TryRoute(uid, xform, origin, plant.Owner, bedXform, out var distance))
                    continue;

                assigned.Add(plant.Owner);
                var route = new ApiaryFlight(GetNetEntity(plant.Owner),
                    now + TimeSpan.FromSeconds(visits.Count * 0.2f), 0.6f + distance * 0.22f);
                visits.Add(new Visit(plant.Owner, bedXform.Coordinates, route));
            }

            if (visits.Count == 0)
                continue;

            _flights.Add(uid, new FlightBatch(queen, xform.Coordinates, visits));
            var visual = EnsureComp<ApiaryFlightsComponent>(uid);
            visual.Species = queen.Dominant;
            PublishRoutes(uid, visual, visits);
        }

        _dispatchRound++;
    }

    public void AdvanceFlights(TimeSpan now)
    {
        foreach (var (uid, batch) in _flights)
        {
            if (!TryComp<ApiaryFlightsComponent>(uid, out var visual) || !TryComp<ApiaryComponent>(uid, out var hive)
                || !TryComp<TransformComponent>(uid, out var xform) || !CanFly(uid, hive, xform)
                || hive.Mother != batch.Queen || xform.Coordinates != batch.Origin)
            {
                if (visual != null)
                    PublishRoutes(uid, visual, []);
                _completedBatches.Add(uid);
                continue;
            }

            var origin = _transform.GetMapCoordinates(uid, xform);
            var routesChanged = false;
            for (var i = batch.Visits.Count - 1; i >= 0; i--)
            {
                var visit = batch.Visits[i];
                var age = (float) (now - visit.Route.Departure).TotalSeconds;
                var nextCheck = visit.Landed
                    ? 2 * visit.Route.TravelSeconds + ApiaryFlightsComponent.FlowerSeconds
                    : visit.Route.TravelSeconds;
                if (age < nextCheck)
                    continue;

                if (!TryComp<TransformComponent>(visit.Bed, out var bedXform) || bedXform.Coordinates != visit.Destination
                    || !TryRoute(uid, xform, origin, visit.Bed, bedXform, out _))
                {
                    batch.Visits.RemoveAt(i);
                    routesChanged = true;
                    continue;
                }

                if (!visit.Landed)
                {
                    if (TryComp<PlantHolderComponent>(visit.Bed, out var bed) && CanPollinate(bed))
                    {
                        var seed = bed.Seed!;
                        // Explosive and hostile crops do not gain extra yield through bees.
                        if (seed.PacketPrototype != "BombomatoSeeds" && seed.ProductPrototypes.All(id => id != "MobTomatoKiller"))
                            bed.BeePollinated = true;
                        visit.Comb = seed.ApiaryComb;
                        visit.Landed = true;
                    }
                    else
                    {
                        batch.Visits.RemoveAt(i);
                        routesChanged = true;
                    }

                    continue;
                }

                var frame = hive.FrameDurability > 0 ? hive.FrameKind : "None";
                var nectar = NectarPerVisit * ApiaryFrameRules.ForageMultiplier(frame);
                hive.Nectar = Math.Min(ApiaryComponent.ReservoirCapacity, hive.Nectar + nectar);
                hive.ForageNectar += nectar;
                if (visit.Comb is { } comb)
                    hive.ForageSamples[comb] = hive.ForageSamples.GetValueOrDefault(comb) + 1;
                batch.Visits.RemoveAt(i);
            }

            if (routesChanged || batch.Visits.Count == 0)
                PublishRoutes(uid, visual, batch.Visits);
            if (batch.Visits.Count == 0)
                _completedBatches.Add(uid);
        }

        foreach (var hive in _completedBatches)
            _flights.Remove(hive);
        _completedBatches.Clear();

        UpdateDefenseFlights(now);
    }

    private void UpdateDefenseFlights(TimeSpan now)
    {
        var query = EntityQueryEnumerator<ApiaryComponent>();
        while (query.MoveNext(out var uid, out var hive))
        {
            if (hive.AggressionSeconds > 0 && hive.SmokeSeconds <= 0 && hive.Mother is { } queen
                && hive.Aggressor is { } offender && TryComp<MobStateComponent>(offender, out var mob)
                && mob.CurrentState == MobState.Alive && !_apiaries.Protected(offender)
                && _interaction.InRangeUnobstructed(uid, offender, ApiarySystem.RetaliationRange))
            {
                var target = GetNetEntity(offender);
                var visual = EnsureComp<ApiaryFlightsComponent>(uid);
                if (visual.Defense?.Target == target)
                    continue;

                visual.Species = queen.Dominant;
                visual.Defense = new ApiaryDefenseFlight(target, now);
                Dirty(uid, visual);
            }
            else if (TryComp<ApiaryFlightsComponent>(uid, out var existing) && existing.Defense.HasValue)
            {
                existing.Defense = null;
                Dirty(uid, existing);
            }
        }
    }

    private void PublishRoutes(EntityUid uid, ApiaryFlightsComponent visual, List<Visit> visits)
    {
        visual.Routes = visits.Select(visit => visit.Route).ToArray();
        Dirty(uid, visual);
    }

    private bool CanFly(EntityUid uid, ApiaryComponent hive, TransformComponent xform)
        => hive.Enabled && hive.AggressionSeconds <= 0 && !Paused(uid) && xform.Anchored && xform.GridUid != null
           && hive.Status is "apiary-status-working" or "apiary-status-feed";

    private static bool CanPollinate(PlantHolderComponent bed)
        => bed.Seed is { } seed && !bed.Dead && bed.Health > 0 && bed.Age >= seed.Maturation
           && bed.WaterLevel > 10 && bed.NutritionLevel > 5;

    private bool TryRoute(EntityUid hive, TransformComponent xform, MapCoordinates origin, EntityUid bed,
        TransformComponent bedXform, out float distance)
    {
        distance = 0;
        if (Paused(bed) || !bedXform.Anchored || bedXform.GridUid != xform.GridUid)
            return false;

        var destination = _transform.GetMapCoordinates(bed, bedXform);
        var path = destination.Position - origin.Position;
        distance = path.Length();
        return distance > 0 && _interaction.InRangeUnobstructed(origin, destination, ForageRange,
            CollisionGroup.FlyingMobMask | CollisionGroup.InteractImpassable, uid => uid == hive || uid == bed);
    }

    public static EntProtoId? PredictComb(ApiaryComponent hive) => hive.ForageSamples
        .OrderByDescending(sample => sample.Value)
        .ThenBy(sample => sample.Key.Id, StringComparer.Ordinal)
        .Select(sample => (EntProtoId?) sample.Key)
        .FirstOrDefault();

    private void OnHarvest(Entity<ApiaryComponent> ent, ref ApiaryHarvestEvent args)
    {
        var comb = PredictComb(ent.Comp);
        ent.Comp.ForageSamples.Clear();
        if (comb == null)
            return;

        var count = ApiaryFrameRules.ForageMultiplier(args.FrameKind);
        for (var i = 0; i < count; i++)
            _containers.Insert(SpawnNextToOrDrop(comb.Value, ent), ent.Comp.Output);
    }

    private void OnExamine(Entity<ApiaryComponent> ent, ref ExaminedEvent args)
    {
        if (args.IsInDetailsRange)
            args.PushText(Loc.GetString("garden-apiary-forage-hint"));
    }
}
