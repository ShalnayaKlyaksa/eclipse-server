using System.Linq;
using System.Numerics;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Actions;
using Content.Shared.Actions.Components;
using Content.Shared.Buckle.Components;
using Content.Shared.Cloning.Events;
using Content.Shared.Climbing.Components;
using Content.Shared.Climbing.Systems;
using Content.Shared.Gravity;
using Content.Shared.Input;
using Content.Shared.Inventory;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.Throwing;
using Robust.Shared.Analyzers;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Input.Binding;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Shared.Movement.Systems;

public sealed partial class SharedJumpAbilitySystem : EntitySystem
{
    private const float GroundJumpDistance = 2.8f;
    private const float GroundJumpMinSpeed = 6.5f;
    private const float GroundJumpSpeedBonus = 0.75f;
    private const float SweepBackoff = 0.15f;
    private const float WallClearance = 0.03f;
    private const float MinShortJumpDuration = 0.25f;
    private static readonly SoundSpecifier GroundJumpSound =
        new SoundPathSpecifier("/Audio/Weapons/punchmiss.ogg", AudioParams.Default.WithPitchScale(1.33f).WithVolume(-5));

    [Dependency] private readonly ThrowingSystem _throwing = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly SharedGravitySystem _gravity = default!;
    [Dependency] private readonly SharedActionsSystem _actions = default!;
    [Dependency] private readonly SharedStunSystem _stun = default!;
    [Dependency] private readonly StandingStateSystem _standing = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedMoverController _mover = default!;
    [Dependency] private SharedAdvancedExertionSystem _exertion = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private RayCastSystem _rayCast = default!;
    [Dependency] private ClimbSystem _climb = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<JumpAbilityComponent, MapInitEvent>(OnInit);
        SubscribeLocalEvent<JumpAbilityComponent, ComponentShutdown>(OnShutdown);

        SubscribeLocalEvent<JumpAbilityComponent, GravityJumpEvent>(OnGravityJump);

        SubscribeLocalEvent<ActiveLeaperComponent, StartCollideEvent>(OnLeaperCollide);
        SubscribeLocalEvent<ActiveLeaperComponent, LandEvent>(OnLeaperLand);
        SubscribeLocalEvent<ActiveLeaperComponent, StopThrowEvent>(OnLeaperStopThrow);

        SubscribeLocalEvent<JumpAbilityComponent, CloningEvent>(OnClone);

        SubscribeLocalEvent<JumpFlightComponent, PreventCollideEvent>(OnJumpCollision);
        SubscribeLocalEvent<JumpFlightComponent, AfterAutoHandleStateEvent>(OnJumpState);
        SubscribeLocalEvent<JumpFlightComponent, LandEvent>(OnJumpLanding);
        SubscribeLocalEvent<JumpFlightComponent, StopThrowEvent>(OnStopJump);

        CommandBinds.Builder
            .Bind(ContentKeyFunctions.GroundJump, InputCmdHandler.FromDelegate(Jump, handle: false, outsidePrediction: false))
            .Register<SharedJumpAbilitySystem>();
    }

    public override void Shutdown()
    {
        CommandBinds.Unregister<SharedJumpAbilitySystem>();
        base.Shutdown();
    }

    private void Jump(ICommonSession? session)
    {
        if (session?.AttachedEntity is not { } uid
            || !TryComp<AdvancedExertionComponent>(uid, out var exertion))
            return;

        if (HasComp<ThrownItemComponent>(uid))
            return;

        if (!TryComp<InputMoverComponent>(uid, out var mover) || !mover.CanMove
            || !TryComp<PhysicsComponent>(uid, out var body) || body.BodyType != BodyType.KinematicController
            || !body.CanCollide || body.BodyStatus != BodyStatus.OnGround
            || HasComp<RelayInputMoverComponent>(uid)
            || TryComp<BuckleComponent>(uid, out var buckle) && buckle.Buckled
            || TryComp<PullableComponent>(uid, out var pullable) && pullable.BeingPulled
            || _containers.IsEntityInContainer(uid) || _standing.IsDown(uid) || _gravity.IsWeightless(uid))
        {
            _popup.PopupClient(Loc.GetString("jump-ability-failure"), uid, uid);
            return;
        }

        if ((GetEquipmentJump(uid, "outerClothing") ?? GetEquipmentJump(uid, "shoes")) is { } equipmentJump)
        {
            _actions.TryPerformAction(new RequestPerformActionEvent(GetNetEntity(equipmentJump)), uid);
            return;
        }

        if (exertion.Reserve < SharedAdvancedExertionSystem.JumpCost)
        {
            _popup.PopupClient(Loc.GetString("ground-jump-too-tired"), uid, uid);
            return;
        }

        var xform = Transform(uid);
        var (position, rotation) = _transform.GetWorldPositionRotation(xform);
        var direction = _mover.GetHeldMovementDirection(mover);
        if (direction == Vector2.Zero)
            direction = rotation.ToWorldVec();

        var speed = TryComp<MovementSpeedModifierComponent>(uid, out var movement)
            ? (mover.Sprinting ? movement.CurrentSprintSpeed : movement.CurrentWalkSpeed)
            : MovementSpeedModifierComponent.DefaultBaseSprintSpeed;
        var launchSpeed = Math.Max(GroundJumpMinSpeed, Math.Max(speed + GroundJumpSpeedBonus, Vector2.Dot(body.LinearVelocity, direction)));
        var distanceMultiplier = TryComp<JumpAbilityComponent>(uid, out var innateJump) ? innateJump.GroundJumpDistanceMultiplier : 1f;
        var path = direction * (GroundJumpDistance * distanceMultiplier);
        if (path == Vector2.Zero)
            return;

        var (jumpPath, obstacles) = PlanGroundJump(uid, xform, position, rotation, path);
        if (jumpPath != path || obstacles != null)
            launchSpeed = Math.Min(launchSpeed, jumpPath.Length() / MinShortJumpDuration);

        // Throwing adds its launch velocity to the existing velocity. Set the speed explicitly so
        // jumping while running gives the same small boost as jumping from a walk.
        var previousVelocity = body.LinearVelocity;
        _physics.SetLinearVelocity(uid, Vector2.Zero, body: body);
        if (!LaunchJump(uid, jumpPath, launchSpeed, GroundJumpSound, obstacles))
        {
            _physics.SetLinearVelocity(uid, previousVelocity, body: body);
            return;
        }
        if (obstacles != null)
            _physics.RegenerateContacts((uid, body));

        _exertion.ChargeJump((uid, exertion));
    }

    private EntityUid? GetEquipmentJump(EntityUid uid, string slot)
    {
        if (!_inventory.TryGetSlotEntity(uid, slot, out var item) || !TryComp<JumpAbilityComponent>(item, out var jump))
            return null;

        foreach (var action in _actions.GetActions(uid))
        {
            if (action.Comp.Container == item && MetaData(action).EntityPrototype?.ID == jump.Action.Id
                && HasComp<InstantActionComponent>(action))
                return action.Owner;
        }

        return null;
    }

    private (Vector2 Path, List<EntityUid>? Obstacles) PlanGroundJump(
        EntityUid uid, TransformComponent xform, Vector2 position, Angle rotation, Vector2 path)
    {
        if (xform.MapUid == null || !TryComp<FixturesComponent>(uid, out var fixtures))
            return (path, null);

        var fixture = fixtures.Fixtures.Values.FirstOrDefault(fixture => fixture.Hard && fixture.CollisionMask != 0);
        if (fixture == null)
            return (path, null);

        var distance = path.Length();
        if (distance < WallClearance)
            return (path, null);

        var canVault = TryComp<ClimbingComponent>(uid, out var climbing) && climbing.CanClimb
            && (!climbing.IsClimbing || climbing.ClimbedByJump);

        // Shape casts skip fixtures that overlap at the start. Start just behind the jumper
        // so pressing jump while already touching the obstacle still detects its leading edge.
        var direction = path / distance;
        var sweepDistance = distance + SweepBackoff;
        var filter = new QueryFilter
        {
            MaskBits = fixture.CollisionMask,
            LayerBits = fixture.CollisionLayer,
            IsIgnored = target => target == uid,
        };
        var hits = new List<(EntityUid Obstacle, float Distance)>();
        var landingDistance = distance;
        _rayCast.CastShape(xform.MapID, fixture.Shape, new Transform(position - direction * SweepBackoff, rotation),
            direction * sweepDistance, filter, CollectHit);

        if (landingDistance < WallClearance)
            return (Vector2.Zero, null);

        var obstacles = hits
            .Where(hit => hit.Distance < landingDistance)
            .OrderByDescending(hit => hit.Distance)
            .ThenBy(hit => GetNetEntity(hit.Obstacle).Id)
            .Select(hit => hit.Obstacle)
            .Distinct()
            .ToList();
        var jumpPath = landingDistance < distance ? direction * landingDistance : path;
        return (jumpPath, obstacles.Count > 0 ? obstacles : null);

        float CollectHit(FixtureProxy proxy, Vector2 point, Vector2 normal, float fraction, ref RayResult result)
        {
            var hitDistance = fraction * sweepDistance - SweepBackoff;
            if (canVault && _climb.IsVaultableSurface(proxy.Entity, proxy.Fixture))
                hits.Add((proxy.Entity, hitDistance));
            else
                landingDistance = Math.Min(landingDistance, hitDistance - WallClearance);

            return 1f;
        }
    }

    private void OnJumpCollision(Entity<JumpFlightComponent> ent, ref PreventCollideEvent args)
    {
        if (args.OurBody.BodyStatus == BodyStatus.InAir && ent.Comp.VaultedObstacles.Contains(args.OtherEntity)
            && _climb.IsVaultableSurface(args.OtherEntity, args.OtherFixture))
            args.Cancelled = true;
    }

    private void OnJumpState(Entity<JumpFlightComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        if (TryComp<PhysicsComponent>(ent, out var body) && body.Predict && body.CanCollide)
            _physics.RegenerateContacts((ent, body));
    }

    private void OnJumpLanding(Entity<JumpFlightComponent> ent, ref LandEvent args)
    {
        if (ent.Comp.VaultedObstacles.Count == 0 || _standing.IsDown(ent.Owner)
            || !TryComp<ClimbingComponent>(ent, out var climbing) || !climbing.CanClimb || climbing.IsClimbing)
            return;

        var map = Transform(ent).MapID;
        foreach (var obstacle in ent.Comp.VaultedObstacles)
        {
            if (!TryComp<ClimbableComponent>(obstacle, out var surface) || !surface.Vaultable
                || !TryComp<PhysicsComponent>(obstacle, out var body) || !body.CanCollide
                || Transform(obstacle).MapID != map
                || !_physics.TryGetDistance(ent, obstacle, out var distance) || distance > 0f)
                continue;

            _climb.Climb(ent, ent, obstacle, silent: true, climbing: climbing, comp: surface, moveToCenter: false);
            break;
        }
    }

    private void OnStopJump(Entity<JumpFlightComponent> ent, ref StopThrowEvent args)
    {
        if (ent.Comp.RestoreAirborne && TryComp<PhysicsComponent>(ent, out var body))
            _physics.SetBodyStatus(ent, body, BodyStatus.InAir);

        RemCompDeferred<JumpFlightComponent>(ent);
    }

    private void OnInit(Entity<JumpAbilityComponent> entity, ref MapInitEvent args)
    {
        if (!TryComp(entity, out ActionsComponent? comp))
            return;

        _actions.AddAction(entity, ref entity.Comp.ActionEntity, entity.Comp.Action, component: comp);
    }

    private void OnShutdown(Entity<JumpAbilityComponent> entity, ref ComponentShutdown args)
    {
        _actions.RemoveAction(entity.Owner, entity.Comp.ActionEntity);
    }

    private void OnLeaperCollide(Entity<ActiveLeaperComponent> entity, ref StartCollideEvent args)
    {
        _stun.TryKnockdown(entity.Owner, entity.Comp.KnockdownDuration, force: true);
        RemCompDeferred<ActiveLeaperComponent>(entity);
    }

    private void OnLeaperLand(Entity<ActiveLeaperComponent> entity, ref LandEvent args)
    {
        RemCompDeferred<ActiveLeaperComponent>(entity);
    }

    private void OnLeaperStopThrow(Entity<ActiveLeaperComponent> entity, ref StopThrowEvent args)
    {
        RemCompDeferred<ActiveLeaperComponent>(entity);
    }

    private void OnGravityJump(Entity<JumpAbilityComponent> entity, ref GravityJumpEvent args)
    {
        var user = args.Performer;
        if (_gravity.IsWeightless(user) || _standing.IsDown(user) || _containers.IsEntityInContainer(user)
            || HasComp<ThrownItemComponent>(user) || !TryComp<PhysicsComponent>(user, out var body)
            || (body.BodyStatus != BodyStatus.OnGround && !entity.Comp.AllowAirborne) || !body.CanCollide
            || TryComp<BuckleComponent>(user, out var buckle) && buckle.Buckled
            || TryComp<PullableComponent>(user, out var pullable) && pullable.BeingPulled)
        {
            if (entity.Comp.JumpFailedPopup != null)
                _popup.PopupClient(Loc.GetString(entity.Comp.JumpFailedPopup.Value), args.Performer, args.Performer);
            return;
        }

        var rotation = _transform.GetWorldRotation(user);
        var airborne = body.BodyStatus == BodyStatus.InAir;
        var direction = airborne && TryComp<InputMoverComponent>(user, out var mover) ? _mover.GetHeldMovementDirection(mover) : Vector2.Zero;
        if (direction == Vector2.Zero)
            direction = rotation.ToWorldVec();

        var previousVelocity = body.LinearVelocity;
        if (airborne)
            _physics.SetLinearVelocity(user, Vector2.Zero, body: body);

        if (!LaunchJump(user, direction * entity.Comp.JumpDistance, entity.Comp.JumpThrowSpeed, entity.Comp.JumpSound,
                ability: true, restoreAirborne: airborne))
        {
            if (airborne)
                _physics.SetLinearVelocity(user, previousVelocity, body: body);
            return;
        }

        if (entity.Comp.CanCollide)
        {
            var leaperComp = EnsureComp<ActiveLeaperComponent>(user);
            leaperComp.KnockdownDuration = entity.Comp.CollideKnockdown;
            Dirty(user, leaperComp);
        }

        args.Handled = true;
    }

    private bool LaunchJump(EntityUid user, Vector2 path, float speed, SoundSpecifier? sound,
        List<EntityUid>? obstacles = null, bool ability = false, bool restoreAirborne = false)
    {
        if (!ability && path == Vector2.Zero && TryComp<PhysicsComponent>(user, out var body))
        {
            // Use the normal flight and landing timer without applying an impulse into the obstacle.
            _physics.SetAwake((user, body), true);
            var start = _timing.CurTime;
            AddComp(user, new ThrownItemComponent
            {
                ThrownTime = start,
                LandTime = start + TimeSpan.FromSeconds(MinShortJumpDuration),
                Animate = false,
                StopOnSleep = false,
            });
            _physics.SetBodyStatus(user, body, BodyStatus.InAir);
        }
        else
        {
            _throwing.TryThrow(user, path, speed, playSound: ability && !restoreAirborne, doSpin: ability && !restoreAirborne, animated: false);
        }

        if (!HasComp<ThrownItemComponent>(user))
            return false;

        var flight = EnsureComp<JumpFlightComponent>(user);
        flight.VaultedObstacles = obstacles ?? new();
        flight.RestoreAirborne = restoreAirborne;
        Dirty(user, flight);
        _audio.PlayPredicted(sound, user, user);
        return true;
    }

    private void OnClone(Entity<JumpAbilityComponent> ent, ref CloningEvent args)
    {
        if (!args.Settings.EventComponents.Contains(Factory.GetRegistration(ent.Comp.GetType()).Name))
            return;

        // Make sure to set the datafields before adding the component so that the correct action gets spawned on map init.
        var targetComp = Factory.GetComponent<JumpAbilityComponent>();
        targetComp.Action = ent.Comp.Action;
        targetComp.JumpDistance = ent.Comp.JumpDistance;
        targetComp.GroundJumpDistanceMultiplier = ent.Comp.GroundJumpDistanceMultiplier;
        targetComp.JumpThrowSpeed = ent.Comp.JumpThrowSpeed;
        targetComp.AllowAirborne = ent.Comp.AllowAirborne;
        targetComp.CanCollide = ent.Comp.CanCollide;
        targetComp.CollideKnockdown = ent.Comp.CollideKnockdown;
        targetComp.JumpSound = ent.Comp.JumpSound;
        targetComp.JumpFailedPopup = ent.Comp.JumpFailedPopup;
        AddComp(args.CloneUid, targetComp, true);
    }
}
