using System.Linq;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.ActionBlocker;
using Content.Shared.Body;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Popups;
using Robust.Shared.Containers;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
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
    [Dependency] private readonly SharedSurgicalPositionSystem _position = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly IRobustRandom _random = default!;

    private static readonly ProtoId<MedicalConditionPrototype> Rejection = "AdvancedGraftRejection";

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

    private bool CanOperate(EntityUid user, Entity<AdvancedHealthComponent> patient, EntityUid tool) => _position.CanOperateOn(patient, user)
        && _hands.GetActiveItem(user) == tool && _treatments.CanTreat(user, tool)
        && _actions.CanInteract(user, patient.Owner)
        && (user == patient.Owner || _interaction.InRangeUnobstructed(user, patient.Owner));

    internal bool TryUseTool(EntityUid user, Entity<AdvancedHealthComponent> patient, EntityUid tool, BodyPartSlot slot)
    {
        if (TryComp<OrganComponent>(tool, out var graft) && graft.Category is { } graftCategory
            && AdvancedOrganAnatomy.Region(graftCategory.Id) == slot)
            return OpenMinigame(user, patient, tool, tool, slot, AdvancedTreatmentType.OrganImplantation);

        if (!TryComp<AimTargetComponent>(user, out var aim) || aim.SurgicalOrgan == SurgicalOrganTarget.None
            || !patient.Comp.BodyParts.TryGetValue(slot, out var part))
            return false;

        var category = aim.SurgicalOrgan.ToString();
        if (AdvancedOrganAnatomy.Region(category) != slot || !patient.Comp.ExpectedInternalOrgans.Contains(category)
            || !CanOperate(user, patient, tool))
            return false;

        if (_treatments.MatchesTreatmentItem(tool, AdvancedTreatmentType.WoundCleaning))
        {
            if (!part.IsSurgicalOpen && !part.IsDestroyed && !part.HasBandage && !part.OrganTransplantPlanned)
            {
                part.OrganTransplantPlanned = true;
                Dirty(patient);
            }
            return false; // Proceed through the usual wound cleaning action.
        }

        if (!IsClamp(tool) || AdvancedTreatmentRules.IsNeeded(part, AdvancedTreatmentType.InternalHemostasis,
                patient.Comp.IsUnderGeneralAnesthesia))
            return false; // The same instrument still handles internal bleeding.

        if (AdvancedTreatmentRules.GetOrganSurgeryBlocker(part, patient.Comp.IsUnderGeneralAnesthesia) is { } blocker)
        {
            _popup.PopupEntity(Loc.GetString(blocker), patient, user);
            return true;
        }

        foreach (var organ in _organs.Organs(patient))
            if (Comp<OrganComponent>(organ).Category?.Id == category)
                return OpenMinigame(user, patient, tool, organ, slot, AdvancedTreatmentType.OrganExtraction);

        _popup.PopupEntity(Loc.GetString("organ-transplant-blocked-missing"), patient, user);
        return true;
    }

    private void OnOrganUsed(Entity<OrganComponent> organ, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } patient
            || !TryComp<AdvancedHealthComponent>(patient, out var health)
            || organ.Comp.Category is not { } category || !AdvancedOrganAnatomy.IsTransplantable(category.Id)
            || AdvancedOrganAnatomy.Region(category.Id) is not { } slot)
            return;

        args.Handled = TryUseTool(args.User, (patient, health), organ, slot);
        if (!args.Handled && _hands.GetActiveItem(args.User) == organ.Owner)
        {
            var message = "organ-transplant-cannot-implant";
            if (!_position.CanOperateOn((patient, health), args.User))
                message = args.User == patient ? "advanced-health-surgery-needs-operator" : "advanced-health-surgery-patient-position";
            else if (health.BodyParts.TryGetValue(slot, out var part)
                && AdvancedTreatmentRules.GetOrganSurgeryBlocker(part, health.IsUnderGeneralAnesthesia) is { } blocker)
                message = blocker;

            _popup.PopupEntity(Loc.GetString(message), patient, args.User);
            args.Handled = true;
        }
    }

    private bool IsClamp(EntityUid tool) => _treatments.MatchesTreatmentItem(tool, AdvancedTreatmentType.InternalHemostasis);

    private bool OpenMinigame(EntityUid user, Entity<AdvancedHealthComponent> patient, EntityUid tool, EntityUid organ,
        BodyPartSlot slot, AdvancedTreatmentType treatment)
    {
        if (!CanComplete(user, patient, tool, organ, out _, out var organHealth, out _))
            return false;

        if (treatment == AdvancedTreatmentType.OrganImplantation && organHealth.DonorBloodType is { } donorType
            && organHealth.DonorBodyFluid is { } donorFluid && GetRejectionRisk(patient.Comp, organHealth) > 0f)
            _popup.PopupEntity(Loc.GetString("organ-transplant-blood-mismatch",
                ("donor", BloodCompatibility.Format(donorFluid, donorType)),
                ("recipient", BloodCompatibility.Format(patient.Comp.BodyFluid, patient.Comp.BloodType))),
                patient, user, PopupType.MediumCaution);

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
        if (patient.Comp.BodyParts.TryGetValue(operation.Slot, out var part)
            && AdvancedTreatmentRules.GetOrganSurgeryBlocker(part, patient.Comp.IsUnderGeneralAnesthesia) is { } blocker)
        {
            _popup.PopupEntity(Loc.GetString(blocker), patient, user);
            return;
        }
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
        if (!CanComplete(user, patient, tool, organ, out var part, out _, out _))
            return false;

        var delay = (tool == organ ? 8f : 6f) * (part.IsSurgicallyRetracted ? 0.75f : 1f) * _position.OperationDelayMultiplier(patient.Owner);
        return _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, delay,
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
            || anatomy.Category is not { } category || !AdvancedOrganAnatomy.IsTransplantable(category.Id)
            || !TryComp<AdvancedOrganHealthComponent>(organ, out var state)
            || !patient.Comp.BodyParts.TryGetValue(state.Region, out var region)
            || AdvancedTreatmentRules.GetOrganSurgeryBlocker(region, patient.Comp.IsUnderGeneralAnesthesia) != null
            || !_containers.TryGetContainer(patient, BodyComponent.ContainerID, out var container))
            return false;

        if (tool == organ)
        {
            if (anatomy.Body != null || state.Integrity <= 0f || !patient.Comp.ExpectedInternalOrgans.Contains(category.Id)
                || container.ContainedEntities.Any(uid => TryComp<OrganComponent>(uid, out var installed) && installed.Category == category))
                return false;
        }
        else if (!IsClamp(tool) || !container.ContainedEntities.Contains(organ))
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

            BeginGraft(patient.Comp, (organ, organHealth));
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
            _equipment.FinishProcedure(tool, patient, part, AdvancedTreatmentType.OrganExtraction);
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

    internal float GetRejectionRisk(AdvancedHealthComponent recipient, AdvancedOrganHealthComponent graft)
    {
        if (!recipient.HasBlood || graft.DonorBloodType is not { } donorType || graft.DonorBodyFluid is not { } donorFluid)
            return 0f;
        if (recipient.BodyFluid != donorFluid)
            return 0.7f;

        if (BloodCompatibility.TryParse(recipient.BloodType, out var recipientAbo, out var recipientRh)
            && BloodCompatibility.TryParse(donorType, out var donorAbo, out var donorRh))
            return BloodCompatibility.IsCompatible(recipientAbo, recipientRh, donorAbo, donorRh) ? 0f : 0.5f;

        if (recipient.BloodType == donorType
            || _prototypes.TryIndex<AdvancedHealthBloodCompatibilityPrototype>(recipient.BloodType, out var compatibility)
                && compatibility.CompatibleDonors.Contains(donorType))
            return 0f;

        return 0.5f;
    }

    private void BeginGraft(AdvancedHealthComponent recipient, Entity<AdvancedOrganHealthComponent> organ)
    {
        if (organ.Comp.GraftRecipientIdentity == recipient.MedicalIdentity)
            return;

        organ.Comp.GraftRecipientIdentity = recipient.MedicalIdentity;
        var risk = GetRejectionRisk(recipient, organ.Comp);
        organ.Comp.RejectionDelay = risk > 0f && _random.Prob(risk) ? 25f : 0f;
        _organs.SetCondition(organ, Rejection, 0f);
    }

    internal float AdvanceRejection(Entity<AdvancedHealthComponent> body, Entity<AdvancedOrganHealthComponent> organ, float elapsed)
    {
        if (organ.Comp.GraftRecipientIdentity == null)
            return 0f;

        if (organ.Comp.RejectionDelay > 0f)
        {
            organ.Comp.RejectionDelay = Math.Max(0f, organ.Comp.RejectionDelay - elapsed);
            if (organ.Comp.RejectionDelay > 0f)
                return 0f;

            _organs.SetCondition(organ, Rejection, 0.15f);
            _popup.PopupEntity(Loc.GetString("organ-transplant-rejection-onset", ("organ", MetaData(organ).EntityName)),
                body, body, PopupType.MediumCaution);
            return 0.15f;
        }

        if (organ.Comp.Conditions.Find(condition => condition.Prototype == Rejection) is not { } reaction)
            return 0f;

        var severity = Math.Min(0.9f, reaction.Severity + elapsed * 0.0125f);
        _organs.SetCondition(organ, Rejection, severity);
        return severity;
    }
}
