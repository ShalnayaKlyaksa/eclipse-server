using System.Linq;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.ActionBlocker;
using Content.Shared.Body;
using Content.Shared.Buckle.Components;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Popups;
using Robust.Shared.Containers;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Eclipse.AdvancedHealth;

public sealed class AdvancedOrganTransplantSystem : EntitySystem
{
    [Dependency] private readonly AdvancedDiseaseSystem _clinical = default!;
    [Dependency] private readonly AdvancedOrganHealthSystem _organs = default!;
    [Dependency] private readonly AdvancedTreatmentSystem _treatments = default!;
    [Dependency] private readonly ActionBlockerSystem _actions = default!;
    [Dependency] private readonly SharedContainerSystem _containers = default!;
    [Dependency] private readonly SharedDoAfterSystem _doAfter = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedInteractionSystem _interaction = default!;
    [Dependency] private readonly SharedMedicalConditionSystem _functions = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SurgicalEquipmentSystem _equipment = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    private readonly Dictionary<EntityUid, PendingOperation> _pending = new();
    private readonly record struct PendingOperation(EntityUid Patient, EntityUid Tool, EntityUid Organ,
        BodyPartSlot Slot, AdvancedTreatmentType Treatment, TimeSpan Expires);

    public override void Initialize()
    {
        SubscribeLocalEvent<OrganComponent, AfterInteractEvent>(OnOrganUsed);
        SubscribeLocalEvent<AdvancedHealthComponent, OrganTransplantDoAfterEvent>(OnCompleted);
        SubscribeLocalEvent<AimTargetComponent, ComponentShutdown>(OnAimShutdown);
    }

    private void OnAimShutdown(Entity<AimTargetComponent> user, ref ComponentShutdown args) => _pending.Remove(user);

    private static bool IsTransplantable(string category) => category is
        "Heart" or "Lungs" or "Stomach" or "Liver" or "Kidneys" or "Intestines";

    private bool CanOperate(EntityUid user, EntityUid patient, EntityUid tool) => user != patient
        && TryComp<BuckleComponent>(patient, out var buckle) && HasComp<OperatingTableComponent>(buckle.BuckledTo)
        && _hands.GetActiveItem(user) == tool && _treatments.CanTreat(user, tool)
        && _actions.CanInteract(user, patient) && _interaction.InRangeUnobstructed(user, patient);

    private static bool IsReady(BodyPartState part) => part.IsSurgicalOpen && !part.IsDestroyed
        && part.IsSurgicalSitePrepared && part.LocalAnesthesia > 0f && !part.HasBandage && part.ForeignBodyCount == 0
        && !part.Wounds.Any(wound => wound.IsDirty || wound.HasForeignBody || wound.InternalBleedingRate > 0.001f);

    internal bool TryUseTool(EntityUid user, Entity<AdvancedHealthComponent> patient, EntityUid tool, BodyPartSlot slot)
    {
        if (!TryComp<AimTargetComponent>(user, out var aim) || aim.SurgicalOrgan == SurgicalOrganTarget.None
            || !patient.Comp.BodyParts.TryGetValue(slot, out var part))
            return false;

        var category = aim.SurgicalOrgan.ToString();
        if (AdvancedOrganAnatomy.Region(category) != slot || !patient.Comp.ExpectedInternalOrgans.Contains(category)
            || !CanOperate(user, patient, tool))
            return false;

        if (_treatments.MatchesTreatmentItem(tool, AdvancedTreatmentType.WoundCleaning))
        {
            if (!part.IsSurgicalOpen && !part.IsDestroyed && !part.OrganTransplantPlanned)
            {
                part.OrganTransplantPlanned = true;
                Dirty(patient);
            }
            return false; // Proceed through the usual wound cleaning action.
        }

        if (!IsClamp(tool) || !IsReady(part))
            return false; // The same instrument still handles internal bleeding.

        foreach (var organ in _organs.Organs(patient))
            if (Comp<OrganComponent>(organ).Category?.Id == category)
                return OpenMinigame(user, patient, tool, organ, slot, AdvancedTreatmentType.OrganExtraction);

        return false;
    }

    private void OnOrganUsed(Entity<OrganComponent> organ, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } patient
            || !TryComp<AdvancedHealthComponent>(patient, out var health)
            || organ.Comp.Category is not { } category || !IsTransplantable(category.Id)
            || AdvancedOrganAnatomy.Region(category.Id) is not { } slot)
            return;

        if (TryComp<AimTargetComponent>(args.User, out var aim) && aim.SurgicalOrgan.ToString() == category.Id)
            args.Handled = OpenMinigame(args.User, (patient, health), organ, organ, slot, AdvancedTreatmentType.OrganImplantation);
        if (!args.Handled && _hands.GetActiveItem(args.User) == organ.Owner
            && TryComp<BuckleComponent>(patient, out var buckle) && HasComp<OperatingTableComponent>(buckle.BuckledTo))
        {
            _popup.PopupEntity(Loc.GetString("organ-transplant-cannot-implant"), patient, args.User);
            args.Handled = true;
        }
    }

    private bool IsClamp(EntityUid tool) => _treatments.MatchesTreatmentItem(tool, AdvancedTreatmentType.InternalHemostasis);

    private bool OpenMinigame(EntityUid user, Entity<AdvancedHealthComponent> patient, EntityUid tool, EntityUid organ,
        BodyPartSlot slot, AdvancedTreatmentType treatment)
    {
        if (!CanComplete(user, patient, tool, organ, out _, out _, out _))
            return false;

        if (!TryComp<ActorComponent>(user, out var actor))
            return TryBegin(user, patient, tool, organ);

        _pending[user] = new PendingOperation(patient, tool, organ, slot, treatment, _timing.CurTime + TimeSpan.FromMinutes(2));
        RaiseNetworkEvent(new AdvancedHealthOpenTreatmentEvent(GetNetEntity(patient), GetNetEntity(tool), slot, treatment),
            Filter.SinglePlayer(actor.PlayerSession));
        return true;
    }

    internal void CompleteMinigame(EntityUid user, Entity<AdvancedHealthComponent> patient, AdvancedHealthTreatmentCompleteEvent ev)
    {
        if (!TryGetEntity(ev.Tool, out var tool) || tool is not { } held
            || !TryGetPending(user, patient, held, ev.Slot, ev.Treatment, out var operation))
            return;

        _pending.Remove(user);
        if (!TryBegin(user, patient, operation.Tool, operation.Organ))
            _popup.PopupEntity(Loc.GetString("organ-transplant-field-changed"), patient, user);
    }

    internal bool CanInjure(EntityUid user, Entity<AdvancedHealthComponent> patient, EntityUid tool, BodyPartSlot slot,
        AdvancedTreatmentType treatment)
        => TryGetPending(user, patient, tool, slot, treatment, out _) && CanOperate(user, patient, tool);

    private bool TryGetPending(EntityUid user, EntityUid patient, EntityUid tool, BodyPartSlot slot,
        AdvancedTreatmentType treatment, out PendingOperation operation)
        => _pending.TryGetValue(user, out operation) && operation.Patient == patient && operation.Tool == tool
            && operation.Slot == slot && operation.Treatment == treatment && _timing.CurTime <= operation.Expires;

    private bool TryBegin(EntityUid user, Entity<AdvancedHealthComponent> patient, EntityUid tool, EntityUid organ)
    {
        if (!CanComplete(user, patient, tool, organ, out _, out _, out _))
            return false;

        return _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, tool == organ ? 8f : 6f,
            new OrganTransplantDoAfterEvent { Organ = GetNetEntity(organ) }, patient, target: patient, used: tool)
        {
            NeedHand = true,
            BreakOnMove = true,
            BreakOnDamage = true,
            WorkClass = PhysicalWorkClass.Medium,
            WorkingHands = 1,
        });
    }

    private bool CanComplete(EntityUid user, Entity<AdvancedHealthComponent> patient, EntityUid tool, EntityUid organ,
        out BodyPartState part, out AdvancedOrganHealthComponent organHealth, out BaseContainer body)
    {
        part = default!;
        organHealth = default!;
        body = default!;
        if (!CanOperate(user, patient, tool) || !TryComp<OrganComponent>(organ, out var anatomy)
            || anatomy.Category is not { } category || !IsTransplantable(category.Id)
            || !TryComp<AdvancedOrganHealthComponent>(organ, out var state)
            || !patient.Comp.BodyParts.TryGetValue(state.Region, out var region) || !IsReady(region)
            || !_containers.TryGetContainer(patient, BodyComponent.ContainerID, out var container))
            return false;

        if (tool == organ)
        {
            if (anatomy.Body != null || state.Integrity <= 0f || !patient.Comp.ExpectedInternalOrgans.Contains(category.Id)
                || container.ContainedEntities.Any(uid => TryComp<OrganComponent>(uid, out var installed) && installed.Category == category))
                return false;
        }
        else if (!IsClamp(tool) || !container.ContainedEntities.Contains(organ)
            || !_equipment.CanOperate(user, tool, AdvancedTreatmentType.InternalHemostasis))
            return false;

        part = region;
        organHealth = state;
        body = container;
        return true;
    }

    private void OnCompleted(Entity<AdvancedHealthComponent> patient, ref OrganTransplantDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || args.Target != patient.Owner || args.Used is not { } tool
            || !TryGetEntity(args.Organ, out var entity) || entity is not { } organ
            || !CanComplete(args.User, patient, tool, organ, out var part, out var organHealth, out var body))
            return;

        if (tool == organ)
        {
            if (!_containers.Insert(organ, body))
                return;

            organHealth.SurgicallyStabilized = true;
            part.PostoperativeRecovery = true;
        }
        else
        {
            if (!_containers.Remove(organ, body))
                return;

            if (patient.Comp.HasBlood && part.Wounds.FirstOrDefault(wound => wound.IsSurgicalIncision) is { } incision)
            {
                incision.InternalBleedingRate += 1f;
                part.IsBleeding = true;
            }
            _equipment.Contaminate(tool);
            _hands.TryPickupAnyHand(args.User, organ);
        }

        _organs.Examine((organ, organHealth), MedicalDetection.Surgery);
        _clinical.RefreshIndications(patient);
        Dirty(patient);
        _functions.Refresh((patient.Owner, patient.Comp));
        _popup.PopupEntity(Loc.GetString(tool == organ ? "organ-transplant-implanted" : "organ-transplant-extracted",
            ("organ", MetaData(organ).EntityName)), patient, args.User);
        args.Handled = true;
    }
}
