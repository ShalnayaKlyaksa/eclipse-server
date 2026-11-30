using Content.Shared._Eclipse.ImperialResponse;
using Content.Shared.Actions;
using Content.Shared.Doors.Components;
using Content.Shared.Doors.Systems;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Power.EntitySystems;
using Content.Shared.Silicons.StationAi;
using Content.Shared.StationAi;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Eclipse.ImperialResponse;

public sealed partial class ZeroShiftConsoleSystem : EntitySystem
{
    private static readonly EntProtoId EyePrototype = "ZeroShiftCameraEye";
    private static readonly EntProtoId CannonPrototype = "ShuttleGunZeroPotential";
    private static readonly EntProtoId LeaveAction = "ActionZeroShiftExit";
    private static readonly EntProtoId BoltAction = "ActionZeroShiftBolt";
    private static readonly EntProtoId FireAction = "ActionZeroShiftFire";

    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedDoorSystem _doors = default!;
    [Dependency] private SharedEyeSystem _eyes = default!;
    [Dependency] private SharedGunSystem _guns = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedMoverController _mover = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedPowerReceiverSystem _power = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private StationAiVisionSystem _vision = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ZeroShiftConsoleComponent, InteractHandEvent>(OnConsoleUsed);
        SubscribeLocalEvent<ZeroShiftConsoleComponent, ComponentShutdown>(OnConsoleShutdown);
        SubscribeLocalEvent<ZeroShiftOperatorComponent, ComponentShutdown>(OnOperatorShutdown);
        SubscribeLocalEvent<ZeroShiftOperatorComponent, PlayerDetachedEvent>(OnOperatorDetached);
        SubscribeLocalEvent<ZeroShiftOperatorComponent, ZeroShiftExitEvent>(OnExit);
        SubscribeLocalEvent<ZeroShiftOperatorComponent, ZeroShiftBoltEvent>(OnBolt);
        SubscribeLocalEvent<ZeroShiftOperatorComponent, ZeroShiftFireEvent>(OnFire);
    }

    private void OnConsoleUsed(Entity<ZeroShiftConsoleComponent> ent, ref InteractHandEvent args)
    {
        if (args.Handled)
            return;

        args.Handled = true;
        var user = args.User;
        if (!TryComp<ZeroShiftOperatorComponent>(user, out var op))
        {
            _popup.PopupEntity(Loc.GetString("imperial-response-console-auth"), ent, user);
            return;
        }

        if (ent.Comp.Operator != null || op.Console != null ||
            !TryComp<EyeComponent>(user, out var eye) || eye.Target != null ||
            HasComp<StationAiOverlayComponent>(user) || HasComp<RelayInputMoverComponent>(user) ||
            !CanOperate(ent, user))
            return;

        if (ent.Comp.StationGrid is not { } grid || !TryFindCamera(grid, out var camera))
        {
            _popup.PopupEntity(Loc.GetString("imperial-response-console-no-camera"), ent, user);
            return;
        }

        op.LastEyePosition = _transform.ToCoordinates(grid, _transform.GetMapCoordinates(camera));
        var viewer = Spawn(EyePrototype, op.LastEyePosition);
        op.PreviousDrawFov = eye.DrawFov;
        op.Console = ent;
        op.Eye = viewer;
        ent.Comp.Operator = user;
        var overlay = AddComp<StationAiOverlayComponent>(user);
        overlay.UseEyeGrid = true;
        Dirty(user, overlay);
        _eyes.SetDrawFov(user, false, eye);
        _eyes.SetTarget(user, viewer, eye);
        _mover.SetRelay(user, viewer);
        _actions.AddAction(user, ref op.LeaveAction, LeaveAction);
        _actions.AddAction(user, ref op.BoltAction, BoltAction);
        _actions.AddAction(user, ref op.FireAction, FireAction);
    }

    private bool TryFindCamera(EntityUid grid, out EntityUid camera)
    {
        var cameras = EntityQueryEnumerator<StationAiVisionComponent, TransformComponent>();
        while (cameras.MoveNext(out camera, out var vision, out var xform))
        {
            if (xform.GridUid == grid && vision.Enabled &&
                (!vision.NeedsAnchoring || xform.Anchored) &&
                (!vision.NeedsPower || _power.IsPowered(camera)))
                return true;
        }

        camera = EntityUid.Invalid;
        return false;
    }

    private bool CanOperate(Entity<ZeroShiftConsoleComponent> console, EntityUid user)
    {
        var consoleXform = Transform(console);
        return console.Comp.StationGrid is { } grid && TryComp(grid, out TransformComponent? stationXform) &&
               consoleXform.GridUid is { } shuttle && shuttle != grid &&
               consoleXform.MapID == stationXform.MapID && Transform(user).GridUid == shuttle &&
               consoleXform.Anchored && _power.IsPowered(console.Owner) && _mobState.IsAlive(user) &&
               _interaction.InRangeUnobstructed(user, console.Owner);
    }

    public override void Update(float frameTime)
    {
        var users = EntityQueryEnumerator<ZeroShiftOperatorComponent>();
        while (users.MoveNext(out var user, out var op))
        {
            if (op.Console is not { } console)
                continue;

            if (!TryComp<ZeroShiftConsoleComponent>(console, out var terminal) ||
                !IsOperating((user, op), (console, terminal)))
            {
                EndSession((user, op));
                continue;
            }

            if (op.Eye is not { } eye || !TryComp(eye, out TransformComponent? eyeXform))
            {
                EndSession((user, op));
                continue;
            }

            if (eyeXform.GridUid != terminal.StationGrid)
                _transform.SetCoordinates(eye, op.LastEyePosition);
            else
                op.LastEyePosition = _transform.ToCoordinates(terminal.StationGrid!.Value, _transform.GetMapCoordinates(eye));
        }
    }

    private bool IsOperating(Entity<ZeroShiftOperatorComponent> user, Entity<ZeroShiftConsoleComponent> console)
    {
        return console.Comp.Operator == user.Owner &&
               user.Comp.Eye is { } eye &&
               TryComp<EyeComponent>(user, out var eyeComp) && eyeComp.Target == eye &&
               TryComp<RelayInputMoverComponent>(user, out var relay) && relay.RelayEntity == eye &&
               CanOperate(console, user);
    }

    private bool TryGetVisibleTarget(Entity<ZeroShiftOperatorComponent> user, EntityCoordinates target,
        out EntityUid stationGrid, out MapCoordinates mapTarget)
    {
        stationGrid = EntityUid.Invalid;
        mapTarget = default;
        if (user.Comp.Console is not { } console || !TryComp<ZeroShiftConsoleComponent>(console, out var terminal) ||
            !IsOperating(user, (console, terminal)) || terminal.StationGrid is not { } grid ||
            !TryComp<MapGridComponent>(grid, out var mapGrid) ||
            !TryComp<BroadphaseComponent>(grid, out var broadphase) || !Exists(target.EntityId))
            return false;

        mapTarget = _transform.ToMapCoordinates(target);
        if (mapTarget.MapId != Transform(grid).MapID ||
            !_transform.GetMapCoordinates(user.Comp.Eye!.Value).InRange(mapTarget, 12f))
            return false;

        var local = _transform.ToCoordinates(grid, mapTarget);
        if (!_vision.IsAccessible((grid, broadphase, mapGrid), _maps.LocalToTile(grid, mapGrid, local)))
            return false;

        stationGrid = grid;
        return true;
    }

    private void OnBolt(Entity<ZeroShiftOperatorComponent> ent, ref ZeroShiftBoltEvent args)
    {
        if (args.Handled || !TryComp<DoorBoltComponent>(args.Target, out var bolts) || bolts.BoltWireCut ||
            !TryComp<StationAiWhitelistComponent>(args.Target, out var controls) || !controls.Enabled ||
            !TryGetVisibleTarget(ent, Transform(args.Target).Coordinates, out var station, out _) ||
            Transform(args.Target).GridUid != station)
            return;

        args.Handled = _doors.TrySetBoltDown((args.Target, bolts), !_doors.IsBolted(args.Target, bolts), ent);
    }

    private void OnFire(Entity<ZeroShiftOperatorComponent> ent, ref ZeroShiftFireEvent args)
    {
        if (args.Handled || !TryGetVisibleTarget(ent, args.Target, out var station, out var target))
            return;

        var shuttle = Transform(ent).GridUid;
        var guns = EntityQueryEnumerator<GunComponent, TransformComponent>();
        while (guns.MoveNext(out var uid, out var gun, out var xform))
        {
            if (xform.GridUid != shuttle || !xform.Anchored || MetaData(uid).EntityPrototype?.ID != CannonPrototype.Id)
                continue;

            if (!_transform.GetMapCoordinates(uid).InRange(target, 135f))
            {
                _popup.PopupEntity(Loc.GetString("imperial-response-console-range"), ent, ent);
                return;
            }

            args.Handled = _guns.AttemptShoot(ent, (uid, gun), _transform.ToCoordinates(station, target));
            return;
        }

        _popup.PopupEntity(Loc.GetString("imperial-response-console-no-gun"), ent, ent);
    }

    private void OnExit(Entity<ZeroShiftOperatorComponent> ent, ref ZeroShiftExitEvent args)
    {
        if (ent.Comp.Console == null)
            return;

        args.Handled = true;
        EndSession(ent);
    }

    private void OnOperatorDetached(Entity<ZeroShiftOperatorComponent> ent, ref PlayerDetachedEvent args) => EndSession(ent);

    private void OnOperatorShutdown(Entity<ZeroShiftOperatorComponent> ent, ref ComponentShutdown args) => EndSession(ent);

    private void OnConsoleShutdown(Entity<ZeroShiftConsoleComponent> ent, ref ComponentShutdown args)
    {
        if (ent.Comp.Operator is { } user && TryComp<ZeroShiftOperatorComponent>(user, out var op))
            EndSession((user, op));
    }

    private void EndSession(Entity<ZeroShiftOperatorComponent> ent)
    {
        if (ent.Comp.Console is not { } console)
            return;

        var viewer = ent.Comp.Eye;
        ent.Comp.Console = null;
        ent.Comp.Eye = null;
        if (TryComp<ZeroShiftConsoleComponent>(console, out var terminal) && terminal.Operator == ent.Owner)
            terminal.Operator = null;

        if (!TerminatingOrDeleted(ent))
        {
            if (TryComp<RelayInputMoverComponent>(ent, out var relay) && relay.RelayEntity == viewer)
                RemComp<RelayInputMoverComponent>(ent);

            if (TryComp<EyeComponent>(ent, out var eye) && eye.Target == viewer)
            {
                _eyes.SetTarget(ent, null, eye);
                _eyes.SetDrawFov(ent, ent.Comp.PreviousDrawFov, eye);
            }

            RemComp<StationAiOverlayComponent>(ent);
            _actions.RemoveAction(ent.Comp.LeaveAction);
            _actions.RemoveAction(ent.Comp.BoltAction);
            _actions.RemoveAction(ent.Comp.FireAction);
        }

        QueueDel(viewer);
    }
}
