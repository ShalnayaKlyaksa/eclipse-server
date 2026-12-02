using System.Diagnostics.CodeAnalysis;
using Content.Shared.Administration.Logs;
using Content.Shared.Construction.Components;
using Content.Shared.Construction.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Database;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Materials;
using Content.Shared.Popups;
using Content.Shared.Rotatable;
using Content.Shared.Tools.Systems;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;

namespace Content.Shared.Construction;

public abstract class SharedFlatpackSystem : EntitySystem
{
    [Dependency] private readonly ISharedAdminLogManager _adminLogger = default!;
    [Dependency] private readonly INetManager _net = default!;
    [Dependency] protected readonly IPrototypeManager PrototypeManager = default!;
    [Dependency] private readonly AnchorableSystem _anchorable = default!;
    [Dependency] private readonly MetaDataSystem _metaData = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly SharedContainerSystem _container = default!;
    [Dependency] private readonly SharedMapSystem _map = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly EntityLookupSystem _lookup = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedToolSystem _tool = default!;
    [Dependency] protected readonly MachinePartSystem MachinePart = default!;
    [Dependency] protected readonly SharedAppearanceSystem Appearance = default!;
    [Dependency] protected readonly SharedMaterialStorageSystem MaterialStorage = default!;

    /// <inheritdoc/>
    public override void Initialize()
    {
        SubscribeLocalEvent<FlatpackComponent, InteractUsingEvent>(OnFlatpackInteractUsing);
        SubscribeLocalEvent<FlatpackComponent, ExaminedEvent>(OnFlatpackExamined);
        SubscribeLocalEvent<RepackableStructureComponent, RotateAttemptEvent>(OnStructureRotate);

        SubscribeLocalEvent<FlatpackCreatorComponent, ItemSlotInsertAttemptEvent>(OnInsertAttempt);
    }

    private void OnInsertAttempt(Entity<FlatpackCreatorComponent> ent, ref ItemSlotInsertAttemptEvent args)
    {
        if (args.Slot.ID != ent.Comp.SlotId || args.Cancelled)
            return;

        if (HasComp<MachineBoardComponent>(args.Item))
            return;

        if (TryComp<ComputerBoardComponent>(args.Item, out var computer) && computer.Prototype != null)
            return;

        args.Cancelled = true;
    }

    private void OnFlatpackInteractUsing(Entity<FlatpackComponent> ent, ref InteractUsingEvent args)
    {
        var (uid, comp) = ent;
        if (!_tool.HasQuality(args.Used, comp.QualityNeeded) || _container.IsEntityInContainer(ent))
            return;

        var xform = Transform(ent);

        if (xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var gridComp))
            return;

        args.Handled = true;

        if (comp.Entity == null)
        {
            Log.Error($"No entity prototype present for flatpack {ToPrettyString(ent)}.");

            if (_net.IsServer)
                QueueDel(ent);
            return;
        }

        if (!PrototypeManager.Resolve(comp.Entity, out var proto) ||
            !proto.TryGetComponent<FixturesComponent>(out var fixture, EntityManager.ComponentFactory))
        {
            return;
        }

        var (layer, mask) = SharedPhysicsSystem.GetHardCollision(fixture);
        var buildPos = _map.TileIndicesFor(grid, gridComp, xform.Coordinates);

        var canUnpack = comp.DeployAnchored
            ? HasRoomForStructure((grid, gridComp), buildPos, GetOrientedHalfSize(comp.UnpackHalfSize, comp.PackedRotation), layer, mask)
            : _anchorable.TileFree((grid, gridComp), buildPos, layer, mask);
        if (!canUnpack)
        {
            _popup.PopupPredicted(Loc.GetString("flatpack-unpack-no-room"), uid, args.User);
            return;
        }

        if (_net.IsServer)
        {
            var coordinates = _map.GridTileToLocal(grid, gridComp, buildPos);
            EntityUid spawn;
            if (_container.TryGetContainer(uid, FlatpackComponent.StructureContainer, out var container) &&
                container is ContainerSlot { ContainedEntity: { } structure })
            {
                if (!_container.Remove(structure, container, destination: coordinates, localRotation: comp.PackedRotation))
                    return;

                spawn = structure;
            }
            else
            {
                spawn = Spawn(comp.Entity, coordinates);
            }

            if (comp.DeployAnchored)
                _transform.AnchorEntity(spawn);
            _adminLogger.Add(LogType.Construction,
                LogImpact.Low,
                $"{ToPrettyString(args.User):player} unpacked {ToPrettyString(spawn):entity} at {xform.Coordinates} from {ToPrettyString(uid):entity}");
            QueueDel(uid);
        }

        _audio.PlayPredicted(comp.UnpackSound, args.Used, args.User);
    }

    private void OnStructureRotate(Entity<RepackableStructureComponent> structure, ref RotateAttemptEvent args)
    {
        var xform = Transform(structure);
        if (!xform.Anchored || xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var gridComp) ||
            !PrototypeManager.Resolve(structure.Comp.Pack, out var prototype) ||
            !prototype.TryGetComponent<FlatpackComponent>(out var pack, EntityManager.ComponentFactory) ||
            !pack.DeployAnchored || !TryComp<FixturesComponent>(structure, out var fixtures))
            return;

        var newHalfSize = GetOrientedHalfSize(pack.UnpackHalfSize, args.Rotation);
        if (newHalfSize == GetOrientedHalfSize(pack.UnpackHalfSize, xform.LocalRotation))
            return;

        var (layer, mask) = SharedPhysicsSystem.GetHardCollision(fixtures);
        var center = _map.TileIndicesFor(grid, gridComp, xform.Coordinates);
        if (HasRoomForStructure((grid, gridComp), center, newHalfSize, layer, mask, structure))
            return;

        args.Cancelled = true;
        _popup.PopupPredicted(Loc.GetString("rotatable-component-no-room"), structure, args.User);
    }

    private static Vector2i GetOrientedHalfSize(Vector2i halfSize, Angle rotation) =>
        rotation.GetCardinalDir() is Direction.East or Direction.West
            ? new Vector2i(halfSize.Y, halfSize.X)
            : halfSize;

    private bool HasRoomForStructure(Entity<MapGridComponent> grid, Vector2i center, Vector2i halfSize,
        int layer, int mask, EntityUid? ignore = null)
    {
        for (var x = -halfSize.X; x <= halfSize.X; x++)
        for (var y = -halfSize.Y; y <= halfSize.Y; y++)
        {
            var tile = center + new Vector2i(x, y);
            if (!_map.TryGetTileRef(grid, grid.Comp, tile, out var floor) || floor.Tile.IsEmpty)
                return false;

            foreach (var other in _map.GetAnchoredEntities(grid, tile))
            {
                if (other != ignore && HasComp<RepackableStructureComponent>(other))
                    return false;
            }

            var coordinates = _map.GridTileToLocal(grid, grid.Comp, tile);
            foreach (var other in _lookup.GetEntitiesIntersecting(coordinates, LookupFlags.Static))
            {
                if (other != ignore && TryComp<PhysicsComponent>(other, out var body) && body.CanCollide && body.Hard &&
                    ((body.CollisionMask & layer) != 0 || (body.CollisionLayer & mask) != 0))
                    return false;
            }
        }

        return true;
    }

    protected bool StoreStructure(Entity<FlatpackComponent> pack, EntityUid structure)
    {
        var rotation = Transform(structure).LocalRotation;
        var container = _container.EnsureContainer<ContainerSlot>(pack, FlatpackComponent.StructureContainer);
        if (!_container.Insert(structure, container))
            return false;

        pack.Comp.PackedRotation = rotation;
        Dirty(pack);
        return true;
    }

    private void OnFlatpackExamined(Entity<FlatpackComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;
        args.PushMarkup(Loc.GetString("flatpack-examine"));
    }

    protected void SetupFlatpack(Entity<FlatpackComponent?> ent, EntProtoId proto, EntityUid board)
    {
        if (!Resolve(ent, ref ent.Comp))
            return;

        ent.Comp.Entity = proto;
        var machinePrototype = PrototypeManager.Index<EntityPrototype>(proto);

        var meta = MetaData(ent);
        _metaData.SetEntityName(ent, Loc.GetString("flatpack-entity-name", ("name", machinePrototype.Name)), meta);
        _metaData.SetEntityDescription(ent, Loc.GetString("flatpack-entity-description", ("name", machinePrototype.Name)), meta);

        Dirty(ent, meta);
        Appearance.SetData(ent, FlatpackVisuals.Machine, MetaData(board).EntityPrototype?.ID ?? string.Empty);
    }

    /// <summary>
    /// Returns the prototype from a board that the flatpacker will create.
    /// </summary>
    public bool TryGetFlatpackResultPrototype(EntityUid board, [NotNullWhen(true)] out EntProtoId? prototype)
    {
        prototype = null;

        if (TryComp<MachineBoardComponent>(board, out var machine))
            prototype = machine.Prototype;
        else if (TryComp<ComputerBoardComponent>(board, out var computer))
            prototype = computer.Prototype;
        return prototype is not null;
    }

    /// <summary>
    /// Tries to get the cost to produce an item, fails if unable to produce it.
    /// </summary>
    /// <param name="entity">The flatpacking machine</param>
    /// <param name="machineBoard">The machine board to pack. If null, this implies we are packing a computer board</param>
    /// <param name="cost">Cost to produce</param>
    public bool TryGetFlatpackCreationCost(Entity<FlatpackCreatorComponent> entity, EntityUid machineBoard, out Dictionary<string, int> cost)
    {
        cost = new();
        Dictionary<ProtoId<MaterialPrototype>, int> baseCost;
        if (TryComp<MachineBoardComponent>(machineBoard, out var machineBoardComp))
        {
            if (!MachinePart.TryGetMachineBoardMaterialCost((machineBoard, machineBoardComp), out cost, -1))
                return false;
            baseCost = entity.Comp.BaseMachineCost;
        }
        else
            baseCost = entity.Comp.BaseComputerCost;

        foreach (var (mat, amount) in baseCost)
        {
            cost.TryAdd(mat, 0);
            cost[mat] -= amount;
        }

        return true;
    }
}
