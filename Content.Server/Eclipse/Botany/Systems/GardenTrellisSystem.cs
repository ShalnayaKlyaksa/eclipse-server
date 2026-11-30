using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Shared.Eclipse.Botany;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server.Eclipse.Botany.Systems;

public sealed class GardenTrellisSystem : EntitySystem
{
    private static readonly EntProtoId Stake = "GardenCropStake";
    private static readonly Vector2i[] Directions = [new(1, 0), new(0, 1)];
    private static readonly TimeSpan AttemptInterval = TimeSpan.FromSeconds(20);
    private const int WeedThreshold = 5;

    [Dependency] private readonly SharedAppearanceSystem _appearance = default!;
    [Dependency] private readonly SharedMapSystem _map = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly PlantHolderSystem _plants = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    private TimeSpan _nextAttempt;

    public override void Initialize()
    {
        SubscribeLocalEvent<GardenStakeComponent, AfterInteractEvent>(OnUseStake);
        SubscribeLocalEvent<GardenTrellisComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<GardenTrellisComponent, GetVerbsEvent<AlternativeVerb>>(OnVerbs);
        SubscribeLocalEvent<GardenTrellisComponent, ExaminedEvent>(OnExamine);
    }

    private void OnUseStake(Entity<GardenStakeComponent> stake, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target || !HasComp<PlantHolderComponent>(target) ||
            EntityManager.IsQueuedForDeletion(stake))
            return;

        args.Handled = true;
        if (!Transform(target).Anchored)
        {
            _popup.PopupEntity(Loc.GetString("garden-trellis-anchor"), target, args.User);
            return;
        }

        var trellis = EnsureComp<GardenTrellisComponent>(target);
        if (trellis.Stakes >= 2)
        {
            _popup.PopupEntity(Loc.GetString("garden-trellis-full"), target, args.User);
            return;
        }

        trellis.Stakes++;
        _appearance.SetData(target, GardenTrellisVisuals.Stakes, trellis.Stakes);
        QueueDel(stake);
    }

    private void OnMapInit(Entity<GardenTrellisComponent> ent, ref MapInitEvent args)
    {
        _appearance.SetData(ent, GardenTrellisVisuals.Stakes, ent.Comp.Stakes);
    }

    private void OnVerbs(Entity<GardenTrellisComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || ent.Comp.Stakes <= 0)
            return;

        var user = args.User;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("garden-trellis-remove"),
            Act = () =>
            {
                if (ent.Comp.Stakes <= 0)
                    return;

                ent.Comp.Stakes--;
                _appearance.SetData(ent, GardenTrellisVisuals.Stakes, ent.Comp.Stakes);
                _hands.TryPickupAnyHand(user, SpawnNextToOrDrop(Stake, user));
            },
        });
    }

    private void OnExamine(Entity<GardenTrellisComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || ent.Comp.Stakes <= 0 || !TryComp<PlantHolderComponent>(ent, out var bed))
            return;

        if (ent.Comp.Stakes == 1)
            args.PushText(Loc.GetString("garden-trellis-parent"));
        else if (bed.Seed != null)
            args.PushText(Loc.GetString("garden-trellis-occupied"));
        else if (bed.WeedLevel >= WeedThreshold)
            args.PushText(Loc.GetString("garden-trellis-weeds"));
        else if (!IsWateredAndFed(bed))
            args.PushText(Loc.GetString("garden-trellis-dry"));
        else if (FindHybrid(Transform(ent), out var hasParents) is { } hybrid)
            args.PushText(Loc.GetString("garden-trellis-crossing",
                ("crop", Loc.GetString(_prototypes.Index(hybrid.Result).DisplayName))));
        else
            args.PushText(Loc.GetString(hasParents ? "garden-trellis-incompatible" : "garden-trellis-parents-needed"));
    }

    public override void Update(float frameTime)
    {
        if (_timing.CurTime < _nextAttempt)
            return;

        _nextAttempt = _timing.CurTime + AttemptInterval;
        TryGrowHybrids();
    }

    public void TryGrowHybrids()
    {
        var beds = EntityQueryEnumerator<GardenTrellisComponent, PlantHolderComponent, TransformComponent>();
        while (beds.MoveNext(out var uid, out var trellis, out var bed, out var transform))
        {
            if (trellis.Stakes != 2 || bed.Seed != null || bed.WeedLevel >= WeedThreshold || !IsWateredAndFed(bed))
                continue;

            var hybrid = FindHybrid(transform, out var hasParents);
            if (!hasParents)
                continue;

            if (hybrid != null && _random.Prob(hybrid.TrellisChance))
                _plants.TryPlantSeed(uid, _prototypes.Index(hybrid.Result).Clone(), component: bed);
            else if (_random.Prob(0.1f))
            {
                bed.WeedLevel = WeedThreshold;
                _plants.UpdateSprite(uid, bed);
            }
        }
    }

    private PlantHybridPrototype? FindHybrid(TransformComponent transform, out bool hasParents)
    {
        hasParents = false;
        if (!transform.Anchored || !TryComp<MapGridComponent>(transform.GridUid, out var grid))
            return null;

        var tile = _map.TileIndicesFor(grid.Owner, grid, transform.Coordinates);
        foreach (var offset in Directions)
        {
            var first = FindParent(grid, tile - offset);
            var second = FindParent(grid, tile + offset);
            if (first == null || second == null)
                continue;

            hasParents = true;
            foreach (var hybrid in _prototypes.EnumeratePrototypes<PlantHybridPrototype>())
            {
                if (hybrid.TrellisChance > 0 && hybrid.Matches(first, second, _prototypes))
                    return hybrid;
            }
        }

        return null;
    }

    private SeedData? FindParent(MapGridComponent grid, Vector2i tile)
    {
        var neighbors = _map.GetAnchoredEntitiesEnumerator(grid.Owner, grid, tile);
        while (neighbors.MoveNext(out var next))
        {
            if (next is not { } uid || !TryComp<GardenTrellisComponent>(uid, out var trellis) || trellis.Stakes != 1 ||
                !TryComp<PlantHolderComponent>(uid, out var bed) || Paused(uid) || bed.Dead || bed.Health <= 0 ||
                bed.Seed is not { Viable: true, Seedless: false } seed || bed.Age < seed.Maturation || !IsWateredAndFed(bed))
                continue;

            return seed;
        }

        return null;
    }

    private static bool IsWateredAndFed(PlantHolderComponent bed)
    {
        return bed.WaterLevel > 10 && bed.NutritionLevel > 5;
    }
}
