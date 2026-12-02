using System.Linq;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.ActionBlocker;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Events;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DoAfter;
using Content.Shared.DragDrop;
using Content.Shared.Examine;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.Containers;
using Robust.Shared.Map;

namespace Content.Server._Eclipse.AdvancedHealth;

public sealed class IntravenousSystem : EntitySystem
{
    [Dependency] private readonly ActionBlockerSystem _actions = default!;
    [Dependency] private readonly SharedDoAfterSystem _doAfter = default!;
    [Dependency] private readonly SharedInteractionSystem _interaction = default!;
    [Dependency] private readonly SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private readonly AdvancedBloodSystem _blood = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly ItemSlotsSystem _slots = default!;
    [Dependency] private readonly ReactiveSystem _reactive = default!;
    [Dependency] private readonly SharedAppearanceSystem _appearance = default!;
    [Dependency] private readonly SharedContainerSystem _containers = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    private const string BagSlot = "iv_bag";
    private const float LineRange = 1.5f;
    private const float FollowDistance = 0.8f;
    private const float FollowThreshold = 1.05f;
    private float _elapsed;

    public override void Initialize()
    {
        SubscribeLocalEvent<IntravenousStandComponent, DragDropDraggedEvent>(OnDrag);
        SubscribeLocalEvent<IntravenousStandComponent, IvConnectDoAfterEvent>(OnConnect);
        SubscribeLocalEvent<IntravenousStandComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<IntravenousStandComponent, GetVerbsEvent<Verb>>(OnVerbs);
        SubscribeLocalEvent<IntravenousStandComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<IntravenousStandComponent, EntInsertedIntoContainerMessage>(OnBagInserted);
        SubscribeLocalEvent<IntravenousStandComponent, EntRemovedFromContainerMessage>(OnBagRemoved);
    }

    private void OnDrag(Entity<IntravenousStandComponent> stand, ref DragDropDraggedEvent args)
    {
        if (args.Handled || stand.Comp.Patient != null || !HasComp<AdvancedHealthComponent>(args.Target)
            || !TryGetBag(stand, out _) || !CanConnect(args.User, stand, args.Target))
            return;

        args.Handled = _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, 3f,
            new IvConnectDoAfterEvent(), stand, target: args.Target, used: stand)
        { NeedHand = true, BreakOnMove = true, BreakOnDamage = true });
    }

    private bool TryGetBag(EntityUid stand, out EntityUid bag)
    {
        bag = _slots.GetItemOrNull(stand, BagSlot) ?? EntityUid.Invalid;
        return TryComp<BloodProductComponent>(bag, out var product) && product.Charges > 0
            || TryComp<IntravenousBagComponent>(bag, out _) && _solutions.TryGetSolution(bag, "iv", out _, out var solution) && solution.Volume > 0;
    }

    private bool CanConnect(EntityUid user, EntityUid stand, EntityUid patient)
        => _actions.CanConsciouslyPerformAction(user) && _actions.CanInteract(user, patient)
            && _interaction.InRangeUnobstructed(user, stand) && _interaction.InRangeUnobstructed(user, patient)
            && CanReachPatient(stand, patient) && TryComp<AdvancedHealthComponent>(patient, out var health)
            && _blood.HasVascularAccess((patient, health), user);

    private bool CanReachPatient(EntityUid stand, EntityUid patient)
        => TryComp<AdvancedHealthComponent>(patient, out var health) && health.HasBlood
            && health.BodyParts.Values.Any(part => part.Slot is BodyPartSlot.LeftForearm or BodyPartSlot.RightForearm
                && !part.IsDestroyed && !part.HasTourniquet)
            && _solutions.TryGetInjectableSolution(patient, out _, out _)
            && !_containers.IsEntityOrParentInContainer(stand) && !_containers.IsEntityOrParentInContainer(patient)
            && _interaction.InRangeUnobstructed(_transform.GetMapCoordinates(stand), _transform.GetMapCoordinates(patient), LineRange);

    private void OnConnect(Entity<IntravenousStandComponent> stand, ref IvConnectDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled || args.Target is not { } patient || stand.Comp.Patient != null
            || !TryGetBag(stand, out var bag) || !CanConnect(args.User, stand, patient)
            || EntityQuery<IntravenousStandComponent>().Any(other => other.Patient == patient))
            return;

        var protection = new TargetBeforeInjectEvent(args.User, stand, patient);
        RaiseLocalEvent(patient, ref protection);
        if (protection.Cancelled)
        {
            _popup.PopupEntity(Loc.GetString("injector-component-blocked-user"), patient, args.User);
            return;
        }

        _transform.Unanchor(stand.Owner);
        stand.Comp.Patient = patient;
        stand.Comp.Bag = bag;
        stand.Comp.FirstDose = true;
        UpdateAppearance(stand);
        args.Handled = true;
        _popup.PopupEntity(Loc.GetString("advanced-iv-connected"), patient, args.User);
    }

    private void OnVerbs(Entity<IntravenousStandComponent> stand, ref GetVerbsEvent<Verb> args)
    {
        if (!args.CanAccess || !args.CanInteract)
            return;

        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString(stand.Comp.Fast ? "advanced-iv-set-slow" : "advanced-iv-set-fast"),
            Act = () => stand.Comp.Fast = !stand.Comp.Fast,
        });
        if (stand.Comp.Patient != null)
            args.Verbs.Add(new Verb { Text = Loc.GetString("advanced-iv-disconnect"), Act = () => Disconnect(stand) });
    }

    private void OnExamine(Entity<IntravenousStandComponent> stand, ref ExaminedEvent args)
    {
        if (stand.Comp.Patient is { } patient && Exists(patient))
            args.PushText(Loc.GetString(stand.Comp.Fast ? "advanced-iv-running-fast" : "advanced-iv-running-slow", ("patient", Name(patient))));
    }

    private void OnMapInit(Entity<IntravenousStandComponent> stand, ref MapInitEvent args) => UpdateAppearance(stand);

    private void OnBagInserted(Entity<IntravenousStandComponent> stand, ref EntInsertedIntoContainerMessage args)
    {
        if (args.Container.ID == BagSlot)
            UpdateAppearance(stand);
    }

    private void OnBagRemoved(Entity<IntravenousStandComponent> stand, ref EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID == BagSlot)
            Disconnect(stand);
    }

    private void UpdateAppearance(Entity<IntravenousStandComponent> stand)
    {
        var status = stand.Comp.Patient != null
            ? IntravenousStandStatus.Connected
            : _slots.GetItemOrNull(stand, BagSlot) != null ? IntravenousStandStatus.Loaded : IntravenousStandStatus.Empty;
        _appearance.SetData(stand, IntravenousStandVisuals.Status, status);
    }

    private void Disconnect(Entity<IntravenousStandComponent> stand)
    {
        (stand.Comp.Patient, stand.Comp.Bag) = (null, null);
        UpdateAppearance(stand);
    }

    private bool TryFollowPatient(Entity<TransformComponent> stand, EntityUid patient)
    {
        if (!TryComp<TransformComponent>(patient, out var patientTransform)
            || stand.Comp.MapID == MapId.Nullspace || stand.Comp.MapID != patientTransform.MapID
            || _containers.IsEntityOrParentInContainer(stand) || _containers.IsEntityOrParentInContainer(patient))
            return false;

        var standPosition = _transform.GetMapCoordinates(stand);
        var patientPosition = _transform.GetMapCoordinates(patientTransform);
        var toPatient = patientPosition.Position - standPosition.Position;
        var distance = toPatient.Length();
        if (distance <= FollowThreshold)
            return true;

        // Check the line before moving so the stand stays on its side of a wall or a long jump.
        if (!_interaction.InRangeUnobstructed(standPosition, patientPosition, LineRange))
            return false;

        if (!stand.Comp.Anchored && !(TryComp<PullableComponent>(stand, out var pullable) && pullable.BeingPulled))
        {
            var trailingPosition = patientPosition.Position - toPatient * (FollowDistance / distance);
            _transform.SetMapCoordinates(stand, new MapCoordinates(trailingPosition, patientPosition.MapId));
        }

        return true;
    }

    public override void Update(float frameTime)
    {
        _elapsed += frameTime;
        var deliverDose = _elapsed >= 1f;
        if (deliverDose)
            _elapsed -= 1f;

        var stands = EntityQueryEnumerator<IntravenousStandComponent, TransformComponent>();
        while (stands.MoveNext(out var uid, out var stand, out var transform))
        {
            if (stand.Patient is not { } patient)
                continue;
            if (!TryFollowPatient((uid, transform), patient))
            {
                Disconnect((uid, stand));
                continue;
            }
            if (!deliverDose)
                continue;
            if (!CanReachPatient(uid, patient) || !TryGetBag(uid, out var bag) || stand.Bag != bag)
            {
                Disconnect((uid, stand));
                continue;
            }

            if (TryComp<BloodProductComponent>(bag, out var product))
            {
                var amount = stand.Fast ? 50f : 20f;
                if (product.ProductType is BloodProductType.Saline or BloodProductType.Ringers)
                {
                    var health = Comp<AdvancedHealthComponent>(patient);
                    amount = Math.Min(stand.Fast ? 100f : 50f, health.MaxBloodVolume - health.BloodVolume);
                    if (amount <= 0f)
                        continue;
                }

                if (!_blood.TransfusePortion(patient, bag, amount, stand.FirstDose))
                    Disconnect((uid, stand));
                stand.FirstDose = false;
            }
            else if (_solutions.TryGetSolution(bag, "iv", out var source, out _)
                && _solutions.TryGetInjectableSolution(patient, out var destination, out var contents))
            {
                var amount = FixedPoint2.Min(FixedPoint2.New(stand.Fast ? 0.6f : 0.2f), contents.AvailableVolume);
                if (amount <= 0)
                    continue;
                var dose = _solutions.SplitSolution(source.Value, amount);
                _reactive.DoEntityReaction(patient, dose, ReactionMethod.Injection);
                _solutions.Inject(patient, destination.Value, dose);
            }
        }
    }
}
