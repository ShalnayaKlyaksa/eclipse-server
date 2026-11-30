using System.Linq;

namespace Content.Shared._Eclipse.AdvancedHealth;

/// <summary>The chip and server use the same indications; an internal bleed is not a bandaging target.</summary>
public static class AdvancedTreatmentRules
{
    public static bool IsOperative(AdvancedTreatmentType treatment) => treatment is
        AdvancedTreatmentType.SurgicalAccess or AdvancedTreatmentType.InternalHemostasis
        or AdvancedTreatmentType.BoneFixation or AdvancedTreatmentType.SurgicalClosure
        or AdvancedTreatmentType.ThoracicDrain or AdvancedTreatmentType.SourceControl or AdvancedTreatmentType.OrganRepair
        or AdvancedTreatmentType.ChestBurnGraft or AdvancedTreatmentType.SurgicalRetraction;

    public static bool CanGraftChestBurn(BodyPartState part) => part.Slot == BodyPartSlot.Chest
        && part.IsDestroyed && part.OrganIntegrity > 0f && part.MaxSkinIntegrity > 0f && part.MaxMuscleIntegrity > 0f
        && part.Wounds.Any(wound => wound.Type == WoundType.Burn && wound.Severity >= WoundSeverity.Severe);

    // The initial trauma operations cover limbs and trunk; cranial/spinal access needs its own procedure.
    public static bool NeedsSurgicalAccess(BodyPartState part) => part.Slot is not (BodyPartSlot.Head or BodyPartSlot.Neck)
        && (CanGraftChestBurn(part) || part.OrganTransplantPlanned || part.ClinicalProcedures.Contains(AdvancedTreatmentType.SourceControl)
            || part.ClinicalProcedures.Contains(AdvancedTreatmentType.OrganRepair)
            || part.Wounds.Any(wound => wound.InternalBleedingRate > 0.001f)
            || part.Slot.IsLimb() && part.Wounds.Any(wound => wound.Type == WoundType.Fracture
                && wound.Severity >= WoundSeverity.Severe && !wound.IsBoneFixed));

    public static bool IsNeeded(BodyPartState part, AdvancedTreatmentType treatment, bool generalAnesthesia = false)
    {
        var graftable = CanGraftChestBurn(part);
        if (part.IsDestroyed && treatment is not (AdvancedTreatmentType.Bandage
            or AdvancedTreatmentType.PressureBandage or AdvancedTreatmentType.BandageRemoval or AdvancedTreatmentType.Tourniquet
            or AdvancedTreatmentType.Hemostatic or AdvancedTreatmentType.TourniquetRemoval or AdvancedTreatmentType.WoundCleaning)
            && !(graftable && treatment is (AdvancedTreatmentType.LocalAnesthesia
                or AdvancedTreatmentType.SurgicalAccess or AdvancedTreatmentType.ForeignBodyRemoval
                or AdvancedTreatmentType.ChestBurnGraft))
            && !(part.Slot == BodyPartSlot.Chest && part.IsSurgicalOpen && treatment is (AdvancedTreatmentType.LocalAnesthesia
                or AdvancedTreatmentType.SurgicalClosure or AdvancedTreatmentType.InternalHemostasis)))
            return false;
        var external = part.Wounds.Any(wound => wound.ExternalBleedingRate > 0.01f);
        var dirty = part.Wounds.Any(wound => wound.IsDirty);
        var anesthetized = part.LocalAnesthesia > 0f || generalAnesthesia;
        return treatment switch
        {
            AdvancedTreatmentType.Injection or AdvancedTreatmentType.ClinicalExamination or AdvancedTreatmentType.BloodTest
                or AdvancedTreatmentType.MedicalImaging or AdvancedTreatmentType.MicrobiologyTest => true,
            AdvancedTreatmentType.XRay => true,
            AdvancedTreatmentType.Electrocardiogram => part.Slot == BodyPartSlot.Chest,
            AdvancedTreatmentType.ThoracicDrain => part.Slot == BodyPartSlot.Chest
                && anesthetized && part.ClinicalProcedures.Contains(treatment),
            AdvancedTreatmentType.SourceControl or AdvancedTreatmentType.OrganRepair => part.IsSurgicalOpen
                && anesthetized && part.ClinicalProcedures.Contains(treatment),
            AdvancedTreatmentType.ChestBurnGraft => graftable && part.IsSurgicalOpen && part.IsSurgicalSitePrepared
                && anesthetized && !dirty && !part.HasBandage && part.ForeignBodyCount == 0
                && !part.Wounds.Any(wound => wound.HasForeignBody || wound.InternalBleedingRate > 0.001f),
            AdvancedTreatmentType.Bandage or AdvancedTreatmentType.PressureBandage => external && !part.IsBandageDirty,
            AdvancedTreatmentType.BandageRemoval => part.HasBandage,
            AdvancedTreatmentType.Hemostatic => external,
            AdvancedTreatmentType.BruiseCare or AdvancedTreatmentType.BurnCare => !part.IsSurgicalOpen && !part.HasBandage
                && part.Wounds.Any(wound => CanTreatTopically(wound, treatment)),
            AdvancedTreatmentType.Tourniquet => part.Slot.IsLimb() && external && !part.HasTourniquet,
            AdvancedTreatmentType.Splint => part.Slot.IsLimb() && !part.IsSplinted
                && part.Wounds.Any(wound => wound.Type == WoundType.Fracture),
            AdvancedTreatmentType.Suture => !part.IsSurgicalOpen && !part.HasBandage && !dirty && part.Wounds.Any(wound =>
                wound.Type is WoundType.Cut or WoundType.Puncture or WoundType.Gunshot or WoundType.Shrapnel
                && !wound.HasForeignBody && !wound.IsSutured && wound.InternalBleedingRate <= 0.001f),
            AdvancedTreatmentType.ForeignBodyRemoval => !part.HasBandage && (part.ForeignBodyCount > 0
                || part.Wounds.Any(wound => wound.HasForeignBody)),
            AdvancedTreatmentType.WoundCleaning => !part.HasBandage
                && (dirty || !part.IsSurgicalSitePrepared && (!part.IsDestroyed || graftable)
                    && (part.IsSurgicalOpen || NeedsSurgicalAccess(part))),
            AdvancedTreatmentType.LocalAnesthesia => !anesthetized
                && (part.IsSurgicalOpen || NeedsSurgicalAccess(part)
                    || part.ClinicalProcedures.Contains(AdvancedTreatmentType.ThoracicDrain)),
            AdvancedTreatmentType.SurgicalAccess => !part.IsSurgicalOpen && !part.HasBandage && part.IsSurgicalSitePrepared
                && anesthetized && !dirty && NeedsSurgicalAccess(part),
            AdvancedTreatmentType.SurgicalRetraction => part.IsSurgicalOpen && part.IsSurgicalSitePrepared
                && !part.IsSurgicallyRetracted && anesthetized && !dirty,
            AdvancedTreatmentType.InternalHemostasis => part.IsSurgicalOpen && anesthetized
                && part.Wounds.Any(wound => wound.InternalBleedingRate > 0.001f),
            AdvancedTreatmentType.BoneFixation => part.Slot.IsLimb() && part.IsSurgicalOpen
                && anesthetized && !dirty
                && !part.Wounds.Any(wound => wound.InternalBleedingRate > 0.001f)
                && part.Wounds.Any(wound => wound.Type == WoundType.Fracture && !wound.IsBoneFixed),
            AdvancedTreatmentType.SurgicalClosure => part.IsSurgicalOpen && !dirty
                && anesthetized && !NeedsSurgicalAccess(part),
            AdvancedTreatmentType.TourniquetRemoval => part.HasTourniquet,
            _ => false,
        };
    }

    public static bool CanTreatTopically(Wound wound, AdvancedTreatmentType treatment)
        => wound.Type == (treatment == AdvancedTreatmentType.BruiseCare ? WoundType.Bruise : WoundType.Burn)
            && wound.Trauma > 0f && !wound.IsDirty && !wound.HasForeignBody
            && wound.ExternalBleedingRate <= 0.01f && wound.InternalBleedingRate <= 0.001f;
}
