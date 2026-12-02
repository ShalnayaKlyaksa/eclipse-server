using Content.Server.Audio;
using Content.Server.Atmos.Piping.EntitySystems;
using Content.Server.Power.EntitySystems;
using Content.Shared.Construction;
using Content.Shared.Construction.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Examine;
using Content.Shared.Movement.Pulling.Events;
using Content.Shared.Power;
using Robust.Shared.Timing;

namespace Content.Server.Construction;

/// <inheritdoc/>
public sealed class FlatpackSystem : SharedFlatpackSystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly AmbientSoundSystem _ambientSound = default!;
    [Dependency] private readonly ItemSlotsSystem _itemSlots = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<FlatpackCreatorComponent, FlatpackCreatorStartPackBuiMessage>(OnStartPack);
        SubscribeLocalEvent<FlatpackCreatorComponent, PowerChangedEvent>(OnPowerChanged);
        SubscribeLocalEvent<RepackableStructureComponent, UserUnanchoredEvent>(OnRepack,
            after: [typeof(AtmosUnsafeUnanchorSystem)]);
        SubscribeLocalEvent<RepackableStructureComponent, PullAttemptEvent>(OnPull);
        SubscribeLocalEvent<RepackableStructureComponent, ExaminedEvent>(OnRepackExamine);
    }

    private void OnRepack(Entity<RepackableStructureComponent> structure, ref UserUnanchoredEvent args)
    {
        var pack = Spawn(structure.Comp.Pack, Transform(structure).Coordinates);
        if (TryComp<FlatpackComponent>(pack, out var flatpack) && StoreStructure((pack, flatpack), structure))
            return;

        Del(pack);
        _transform.AnchorEntity(structure);
    }

    private static void OnPull(Entity<RepackableStructureComponent> structure, ref PullAttemptEvent args)
    {
        args.Cancelled = true;
    }

    private void OnRepackExamine(Entity<RepackableStructureComponent> structure, ref ExaminedEvent args)
    {
        args.PushMarkup(Loc.GetString("flatpack-repack-examine"));
    }

    private void OnStartPack(Entity<FlatpackCreatorComponent> ent, ref FlatpackCreatorStartPackBuiMessage args)
    {
        var (uid, comp) = ent;
        if (!this.IsPowered(ent, EntityManager) || comp.Packing)
            return;

        if (!_itemSlots.TryGetSlot(uid, comp.SlotId, out var itemSlot) || itemSlot.Item is not { } board)
            return;

        if (!TryGetFlatpackCreationCost(ent, board, out var cost))
            return;

        if (!MaterialStorage.CanChangeMaterialAmount(uid, cost))
            return;

        _itemSlots.SetLock(uid, comp.SlotId, true);
        comp.Packing = true;
        comp.PackEndTime = _timing.CurTime + comp.PackDuration;
        Appearance.SetData(uid, FlatpackCreatorVisuals.Packing, true);
        _ambientSound.SetAmbience(uid, true);
        Dirty(uid, comp);
    }

    private void OnPowerChanged(Entity<FlatpackCreatorComponent> ent, ref PowerChangedEvent args)
    {
        if (args.Powered)
            return;
        FinishPacking(ent, true);
    }

    private void FinishPacking(Entity<FlatpackCreatorComponent> ent, bool interrupted)
    {
        var (uid, comp) = ent;

        _itemSlots.SetLock(uid, comp.SlotId, false);
        comp.Packing = false;
        Appearance.SetData(uid, FlatpackCreatorVisuals.Packing, false);
        _ambientSound.SetAmbience(uid, false);
        Dirty(uid, comp);

        if (interrupted)
            return;

        if (!_itemSlots.TryGetSlot(uid, comp.SlotId, out var itemSlot) || itemSlot.Item is not { } board)
            return;

        if (!TryGetFlatpackCreationCost(ent, board, out var cost) ||
            !TryGetFlatpackResultPrototype(board, out var proto))
            return;

        if (!MaterialStorage.TryChangeMaterialAmount((ent, null), cost))
            return;

        var flatpack = Spawn(comp.BaseFlatpackPrototype, Transform(ent).Coordinates);
        SetupFlatpack(flatpack, proto.Value, board);
        Del(board);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<FlatpackCreatorComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (!comp.Packing)
                continue;

            if (_timing.CurTime < comp.PackEndTime)
                continue;

            FinishPacking((uid, comp), false);
        }
    }
}
