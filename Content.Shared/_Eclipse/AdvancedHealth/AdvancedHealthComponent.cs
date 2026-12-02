using Content.Shared.Damage;
using Robust.Shared.GameStates;
using Content.Shared.DoAfter;
using Robust.Shared.Serialization;
using Robust.Shared.Prototypes;

namespace Content.Shared._Eclipse.AdvancedHealth;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class AdvancedHealthComponent : Component
{
    /// <summary>
    /// Explicit anatomy override. When null, a profile whose ID matches HumanoidProfile.Species is used.
    /// </summary>
    [DataField] public ProtoId<AdvancedHealthAnatomyPrototype>? AnatomyProfile;

    [DataField, AutoNetworkedField] public Dictionary<BodyPartSlot, BodyPartState> BodyParts = new();
    // Local refresh caches; never replicated or persisted as medical state.
    public float LastLeftArmFunction = 1f;
    public float LastRightArmFunction = 1f;
    [DataField] public HashSet<string> ExpectedInternalOrgans = new();
    [DataField, AutoNetworkedField] public bool HasOrganDysfunction;
    [DataField, AutoNetworkedField] public float PulmonaryFunction = 1f;
    [DataField, AutoNetworkedField] public float BrainFunction = 1f;
    [DataField, AutoNetworkedField] public bool IsBrainDestroyed;
    [DataField, AutoNetworkedField] public float SystemicWeakness;
    public float EffectiveSystemicWeakness => Math.Max(SystemicWeakness, Math.Abs(ArterialPressureStrain) * 0.40f);
    [DataField, AutoNetworkedField] public float StomachVolume;
    [DataField, AutoNetworkedField] public float StomachCapacity;

    [DataField, AutoNetworkedField] public float BloodVolume = 5000f;
    [DataField, AutoNetworkedField] public float MaxBloodVolume = 5000f;
    /// <summary>Arterial oxygen saturation (SpO2), 0..100%.</summary>
    [DataField, AutoNetworkedField] public float Oxygenation = 100f;
    /// <summary>Current respiratory rate in breaths per minute.</summary>
    [DataField, AutoNetworkedField] public float RespiratoryRate = 14f;
    [DataField] public float ManualVentilationTime;
    [DataField, AutoNetworkedField] public bool IsManuallyVentilated;
    /// <summary>Modelled tidal volume in litres, before anatomical airway/lung restrictions.</summary>
    [DataField, AutoNetworkedField] public float TidalVolume = 0.5f;

    public float MinuteVentilation
    {
        get
        {
            if (!NeedsOxygen || IsHeartStopped && !IsManuallyVentilated || IsSuffocating)
                return 0f;
            var capacity = PulmonaryFunction * (1f - ClinicalLungImpairment);
            if (BodyParts.TryGetValue(BodyPartSlot.Neck, out var neck))
                capacity = Math.Min(capacity, neck.OrganFraction);
            return Math.Max(0f, RespiratoryRate * TidalVolume * capacity);
        }
    }

    public bool HasViableVentilationAirway => NeedsOxygen && !IsBrainDestroyed
        && PulmonaryFunction * (1f - ClinicalLungImpairment) > 0.05f
        && BodyParts.TryGetValue(BodyPartSlot.Neck, out var neck) && !neck.IsDestroyed && neck.OrganFraction > 0.05f
        && BodyParts.TryGetValue(BodyPartSlot.Chest, out var chest) && !chest.IsDestroyed;

    /// <summary>Effective blood loss in ml/s. Open wounds can still drain after death.</summary>
    public float GetBloodLossRate(BodyPartState part, bool postmortem = false)
    {
        if (postmortem && (!HasBlood || BloodVolume <= 0f))
            return 0f;

        var rate = 0f;
        var externalMultiplier = part.HasTourniquet && part.Slot.IsLimb()
            ? 1f - TourniquetEffectiveness : 1f;
        if (!postmortem)
            externalMultiplier *= 1f - MedicationClotting;
        foreach (var wound in part.Wounds)
        {
            rate += Math.Max(0f, wound.ExternalBleedingRate * externalMultiplier);
            if (!postmortem)
                rate += Math.Max(0f, wound.InternalBleedingRate);
        }
        return rate;
    }
    /// <summary>True while the body's respirator is below its suffocation threshold.</summary>
    [DataField, AutoNetworkedField] public bool IsSuffocating;
    /// <summary>Seconds spent in severe hypoxia; decays after oxygen is restored.</summary>
    [DataField, AutoNetworkedField] public float HypoxiaExposure;
    [DataField, AutoNetworkedField] public float Consciousness = 100f;
    [DataField, AutoNetworkedField] public float Pain;
    [DataField, AutoNetworkedField] public float Shock;
    [DataField, AutoNetworkedField] public float TraumaLoad;
    [DataField, AutoNetworkedField] public float InfectionLoad;
    [DataField, AutoNetworkedField] public float ToxinLoad;
    [DataField, AutoNetworkedField] public float RadiationLoad;
    [DataField, AutoNetworkedField] public float ClinicalPain;
    [DataField, AutoNetworkedField] public float ClinicalShock;
    [DataField, AutoNetworkedField] public float ClinicalLungImpairment;
    [DataField, AutoNetworkedField] public float ClinicalPressureLoss;
    [DataField, AutoNetworkedField] public float ClinicalFever;
    [DataField, AutoNetworkedField] public float MedicationClotting;
    [DataField, AutoNetworkedField] public float Analgesia;
    [DataField, AutoNetworkedField] public float Sedation;
    public bool IsUnderGeneralAnesthesia => IsUnconscious && Sedation >= 0.8f && Analgesia >= 0.65f;
    [DataField, AutoNetworkedField] public float RespiratoryDepression;
    [DataField, AutoNetworkedField] public float ClinicalPulseDrive;
    [DataField, AutoNetworkedField] public float ClinicalVascularSupport;
    /// <summary>Game physiology concentration in mmol/L, tuned separately from real treatment.</summary>
    [DataField, AutoNetworkedField] public float BloodGlucose = 5f;

    /// <summary>
    /// Physiological core body temperature in Kelvin. It follows the non-networked surface
    /// TemperatureComponent gradually so the medical display does not jump by several degrees.
    /// </summary>
    [DataField, AutoNetworkedField] public float BodyTemperature = 309.75f;

    /// <summary>Normal core temperature for this species, in Kelvin.</summary>
    [DataField, AutoNetworkedField] public float NormalBodyTemperature = 309.75f;

    /// <summary>Maximum core-temperature change per second, in Kelvin.</summary>
    [DataField] public float BodyTemperatureChangeRate = 0.02f;

    // --- Cardiovascular loop (simulated) ---
    /// <summary>Heart rate in beats per minute. Compensates (tachycardia) then decompensates (bradycardia → arrest).</summary>
    [DataField, AutoNetworkedField] public float HeartRate = 75f;
    /// <summary>Mean arterial pressure in mmHg.</summary>
    [DataField, AutoNetworkedField] public float MeanArterialPressure = 92f;
    /// <summary>Accumulated strain from low (-1 to 0) or high (0 to 1) arterial pressure.</summary>
    [DataField, AutoNetworkedField] public float ArterialPressureStrain;
    /// <summary>Tissue perfusion 0..1 (fraction of adequate blood delivery), derived from MAP.</summary>
    [DataField, AutoNetworkedField] public float Perfusion = 1f;
    /// <summary>Vascular tone multiplier; compensatory vasoconstriction raises it, decompensation drops it.</summary>
    [DataField, AutoNetworkedField] public float VascularTone = 1f;
    /// <summary>External chest-compression support (CPR) providing partial perfusion during arrest, 0..1.</summary>
    [DataField, AutoNetworkedField] public float CprSupport;
    [DataField] public float PostShockRhythmTime;
    /// <summary>Extra sympathetic/inotropic drive from drugs (e.g. epinephrine), decays over time.</summary>
    [DataField, AutoNetworkedField] public float AdrenalineDrive;

    /// <summary>Resting heart rate (bpm) with no physiological stress.</summary>
    [DataField] public float RestingHeartRate = 75f;
    /// <summary>Bradycardic heart rate at/below which the heart arrests.</summary>
    [DataField] public float BradyArrestHeartRate = 20f;
    /// <summary>Mean arterial pressure (mmHg) that counts as fully adequate perfusion.</summary>
    [DataField] public float AdequatePressure = 60f;
    /// <summary>Baseline mean arterial pressure (mmHg) at full volume, normal tone and rate.</summary>
    [DataField] public float BaselinePressure = 92f;

    // --- Blood type & oxygen carrying ---
    [DataField, AutoNetworkedField] public AboGroup BloodGroup = AboGroup.O;
    [DataField, AutoNetworkedField] public bool RhPositive = true;
    /// <summary>Choose one of the species' supported blood types on spawn.</summary>
    [DataField] public bool RandomizeBloodGroup = true;
    [DataField, AutoNetworkedField] public string BodyFluid = "Blood";
    [DataField, AutoNetworkedField] public string BloodType = "O+";
    [DataField, AutoNetworkedField] public string MedicalIdentity = "";
    [DataField, AutoNetworkedField] public bool BloodTypeConfirmed;
    /// <summary>Remaining severity of an incompatible-transfusion reaction, treated with supportive care.</summary>
    [DataField, AutoNetworkedField] public float TransfusionReaction;
    [DataField, AutoNetworkedField] public Color FluidColor = Color.Red;
    [DataField] public List<string> BloodTypes = new() { "O-", "O+", "A-", "A+", "B-", "B+", "AB-", "AB+" };
    [DataField] public string IncompatibleTransfusionPopup = "advanced-health-transfusion-incompatible";

    /// <summary>
    /// Fraction of blood volume that carries oxygen (red cells), 0..1. Crystalloids dilute it,
    /// whole blood restores it, incompatible transfusions destroy it (hemolysis); marrow regrows it.
    /// </summary>
    [DataField, AutoNetworkedField] public float OxygenCarryingCapacity = 1f;
    /// <summary>Per-second regeneration of oxygen-carrying capacity.</summary>
    [DataField] public float OxygenCarryingRegen = 0.0015f;

    // --- Immune defense ---
    /// <summary>Immune strength 0..100. Higher resists wound infection and disease.</summary>
    [DataField, AutoNetworkedField] public float ImmuneDefense = 100f;
    /// <summary>Per-second recovery of immune defense back toward 100.</summary>
    [DataField] public float ImmuneRegen = 0.05f;

    /// <summary>Condition score (0 = healthy, 1 = critical) for the health HUD and medical chip. Recovery is smoothed.</summary>
    [DataField, AutoNetworkedField] public float SmoothedConditionBadness;

    /// <summary>Last HumanHealth alert severity — used for hysteresis so the icon does not flicker.</summary>
    [DataField, AutoNetworkedField] public short CachedAlertSeverity;

    [DataField, AutoNetworkedField] public bool IsUnconscious;
    [DataField, AutoNetworkedField] public bool IsHeartStopped;
    [DataField, AutoNetworkedField] public CardiacArrestTrigger ArrestTrigger;
    [DataField, AutoNetworkedField] public float TimeSinceHeartStopped;
    [DataField, AutoNetworkedField] public float TimeBelowLethalOxygen;
    [DataField, AutoNetworkedField] public bool IsInAgonalState;
    [DataField, AutoNetworkedField] public bool HasBlood = true;
    [DataField, AutoNetworkedField] public bool HasPain = true;
    [DataField, AutoNetworkedField] public bool NeedsOxygen = true;
    [DataField, AutoNetworkedField] public bool CanFracture = true;

    [DataField] public float BleedingModifier = 1f;
    [DataField] public float PainModifier = 1f;
    [DataField] public float TraumaModifier = 1f;
    [DataField] public float OxygenationModifier = 1f;

    /// <summary>Resting breaths per minute.</summary>
    [DataField] public float RestingRespiratoryRate = 14f;
    /// <summary>Maximum compensatory respiratory rate.</summary>
    [DataField] public float MaxRespiratoryRate = 40f;
    /// <summary>Maximum SpO2 loss per second when oxygen cannot reach the blood.</summary>
    [DataField] public float OxygenDesaturationRate = 2.5f;
    /// <summary>Maximum SpO2 recovery per second after ventilation is restored.</summary>
    [DataField] public float OxygenRecoveryRate = 5f;
    /// <summary>SpO2 below which prolonged exposure starts threatening brain tissue.</summary>
    [DataField] public float SevereHypoxiaThreshold = 35f;
    /// <summary>Grace period of severe hypoxia before irreversible brain injury begins.</summary>
    [DataField] public float HypoxicBrainDamageDelay = 15f;
    /// <summary>Maximum head-organ integrity lost per second from hypoxia.</summary>
    [DataField] public float HypoxicBrainDamageRate = 1f;

    [DataField] public float CriticalBloodVolume = 2500f;
    [DataField] public float BloodDeathThreshold = 1000f;
    [DataField] public float CriticalOxygenation = 55f;
    [DataField] public float OxygenDeathThreshold = 15f;
    [DataField] public float CriticalTraumaThreshold = 90f;
    [DataField] public float LethalTraumaThreshold = 120f;
    [DataField] public float InstantDeathTraumaThreshold = 160f;
    [DataField] public float ShockUnconsciousThreshold = 70f;
    [DataField] public float ShockHeartStopThreshold = 95f;
    [DataField] public float HeartStoppedDeathTime = 120f;

    [DataField] public Dictionary<BodyPartSlot, float> BodyPartHitWeights = new();
    [DataField] public Dictionary<BodyPartSlot, float> BodyPartAccuracyPenalties = new();
    [DataField] public Dictionary<WoundType, float> WoundBleedingRates = new();
    [DataField] public Dictionary<WoundType, float> WoundPainValues = new();
    [DataField] public Dictionary<WoundType, float> WoundTraumaValues = new();

    [DataField] public float BandageEffectiveness = 0.55f;
    [DataField] public float PressureBandageEffectiveness = 0.8f;
    [DataField] public float TourniquetEffectiveness = 0.97f;
    [DataField] public float HemostaticEffectiveness = 0.7f;
    /// <summary>Game seconds of protected recovery for a stabilised fracture.</summary>
    [DataField] public float FractureHealingTime = 300f;
}

[Serializable, NetSerializable]
public enum CardiacArrestTrigger : byte
{
    Unknown,
    Shock,
    Trauma,
    Hypoxia,
    Bradycardia,
}

[RegisterComponent]
public sealed partial class AdvancedHealthHitContextComponent : Component
{
    public DamageSpecifier? BeforeArmor;
    public DamageSpecifier? AfterArmor;
    public EntityUid? Projectile;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class AimTargetComponent : Component
{
    [DataField, AutoNetworkedField] public BodyPartTarget CurrentTarget = BodyPartTarget.Auto;
    [DataField, AutoNetworkedField] public SurgicalOrganTarget SurgicalOrgan;
    [DataField, AutoNetworkedField] public bool AdvancedTargetingEnabled;
    [DataField] public float LastTargetChangeTime;
    /// <summary>Movement slow applied while precision-aiming at head/neck (0–1).</summary>
    [DataField] public float VitalAimSlowModifier = 0.82f;
}

public enum AdvancedTreatmentType : byte
{
    Bandage,
    PressureBandage,
    Tourniquet,
    Splint,
    Hemostatic,
    Suture,
    ForeignBodyRemoval,
    WoundCleaning,
    LocalAnesthesia,
    SurgicalAccess,
    InternalHemostasis,
    BoneFixation,
    SurgicalClosure,
    TourniquetRemoval,
    ClinicalExamination,
    BloodTest,
    MedicalImaging,
    MicrobiologyTest,
    ThoracicDrain,
    SourceControl,
    OrganRepair,
    Injection,
    XRay,
    Electrocardiogram,
    BandageRemoval,
    ChestBurnGraft,
    OrganExtraction,
    OrganImplantation,
    BruiseCare,
    BurnCare,
    SurgicalRetraction,
}

[RegisterComponent]
public sealed partial class AdvancedTreatmentComponent : Component
{
    [DataField(required: true)] public AdvancedTreatmentType Treatment;
    [DataField] public float Effectiveness = 1f;
    [DataField] public float Delay = 3f;
    [DataField] public bool Reusable;
}

[Serializable, NetSerializable]
public sealed partial class AdvancedTreatmentDoAfterEvent : SimpleDoAfterEvent;

/// <summary>
/// Do-after used by menu-driven self-treatment, carries the explicitly chosen body zone.
/// </summary>
[Serializable, NetSerializable]
public sealed partial class AdvancedTargetedTreatmentDoAfterEvent : SimpleDoAfterEvent
{
    [DataField] public BodyPartSlot Slot;
    [DataField] public AdvancedTreatmentType Treatment;
    [DataField] public float Effectiveness = 1f;
}

/// <summary>
/// Sent by the client health screen to request a treatment on a specific body zone using an item in hand.
/// </summary>
[Serializable, NetSerializable]
public sealed class AdvancedHealthSelfTreatmentRequestEvent : EntityEventArgs
{
    public NetEntity Target;
    public BodyPartSlot Slot;
    public AdvancedTreatmentType Treatment;

    public AdvancedHealthSelfTreatmentRequestEvent(NetEntity target, BodyPartSlot slot, AdvancedTreatmentType treatment)
    {
        Target = target;
        Slot = slot;
        Treatment = treatment;
    }
}
