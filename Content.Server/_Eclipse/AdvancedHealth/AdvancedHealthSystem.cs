using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Alert;
using Content.Shared.Armor;
using Content.Shared.Atmos.Components;
using Content.Shared._Eclipse.AdvancedHealth;
using System.Linq;
using Content.Server.Atmos.Components;
using Content.Server.Body.Components;
using Content.Server.Body.Systems;
using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Events;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Projectiles;
using Content.Shared.Stacks;
using Content.Shared.StepTrigger.Components;
using Content.Shared.Tag;
using Content.Shared.Temperature.Components;
using Content.Shared.Verbs;
using Robust.Shared.Random;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Content.Shared.FixedPoint;
using Content.Shared.Humanoid;
using Content.Shared.Rejuvenate;
using Robust.Shared.Prototypes;

namespace Content.Server._Eclipse.AdvancedHealth;

public sealed class AdvancedHealthSystem : EntitySystem
{
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly AlertsSystem _alerts = default!;

    /// <summary>Anatomy used when the entity's species has no anatomy prototype of its own.</summary>
    private static readonly ProtoId<AdvancedHealthAnatomyPrototype> FallbackAnatomy = "Human";

    public override void Initialize()
    {
        SubscribeLocalEvent<AdvancedHealthComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<AdvancedHealthComponent, BeforeAlertSeverityCheckEvent>(OnAlertSeverity);
        SubscribeLocalEvent<AdvancedHealthComponent, RejuvenateEvent>(OnRejuvenate);
        SubscribeLocalEvent<AdvancedHealthComponent, MobStateChangedEvent>(OnMobStateChanged);
    }

    private void OnRejuvenate(Entity<AdvancedHealthComponent> ent, ref RejuvenateEvent args)
    {
        var health = ent.Comp;
        foreach (var part in health.BodyParts.Values)
        {
            part.SkinIntegrity = part.MaxSkinIntegrity;
            part.MuscleIntegrity = part.MaxMuscleIntegrity;
            part.BoneIntegrity = part.MaxBoneIntegrity;
            part.VesselIntegrity = part.MaxVesselIntegrity;
            part.NerveIntegrity = part.MaxNerveIntegrity;
            part.OrganIntegrity = part.MaxOrganIntegrity;
            part.Wounds.Clear();
            part.Conditions.Clear();
            part.IsDestroyed = part.IsBleeding = part.IsBandaged = part.IsSplinted = part.HasTourniquet = false;
            part.ForeignBodyCount = 0;
            part.IsSurgicalOpen = part.IsSurgicalSitePrepared = part.IsSurgicallyRetracted = false;
            part.LocalAnesthesia = 0f;
            part.ClinicalProcedures.Clear();
            part.DirtyExposure = 0f;
            part.RefreshBandageState();
            part.OpenSurgicalExposure = 0f;
            part.PostoperativeRecovery = false;
            part.OrganTransplantPlanned = false;
        }
        health.BloodVolume = health.MaxBloodVolume;
        health.Oxygenation = health.Consciousness = health.ImmuneDefense = 100f;
        health.OxygenCarryingCapacity = health.Perfusion = 1f;
        health.VascularTone = 1f;
        health.TransfusionReaction = 0;
        health.HeartRate = health.RestingHeartRate;
        health.MeanArterialPressure = health.BaselinePressure;
        health.RespiratoryRate = health.NeedsOxygen ? health.RestingRespiratoryRate : 0f;
        health.BodyTemperature = health.NormalBodyTemperature;
        health.IsUnconscious = health.IsHeartStopped = health.IsInAgonalState = health.IsSuffocating = false;
        health.ArrestTrigger = CardiacArrestTrigger.Unknown;
        health.TimeSinceHeartStopped = health.TimeBelowLethalOxygen = health.HypoxiaExposure = 0f;
        health.Pain = health.Shock = health.TraumaLoad = health.InfectionLoad = health.ToxinLoad = health.RadiationLoad = 0f;
        health.ArterialPressureStrain = 0f;
        if (TryComp<BarotraumaComponent>(ent, out var pressure))
            pressure.PendingMedicalDamage = 0f;
        health.AdrenalineDrive = health.CprSupport = health.PostShockRhythmTime = health.SmoothedConditionBadness = 0f;
        health.ManualVentilationTime = 0f;
        health.IsManuallyVentilated = false;
        health.CachedAlertSeverity = 0;
        EntityManager.System<AdvancedOrganHealthSystem>().RejuvenateBody(ent);
        EntityManager.System<AdvancedDiseaseSystem>().Rejuvenate(ent);
        if (TryComp<RespiratorComponent>(ent, out var respirator))
            EntityManager.System<Content.Server.Body.Systems.RespiratorSystem>()
                .UpdateSaturation(ent, respirator.MaxSaturation - respirator.Saturation, respirator);

        if (TryComp<MobStateComponent>(ent, out var state))
            EntityManager.System<MobStateSystem>().ChangeMobState(ent, MobState.Alive, state);
        Dirty(ent);
        EntityManager.System<SharedMedicalConditionSystem>().Refresh((ent.Owner, ent.Comp));
        RefreshConditionAlert(ent, 0f);
    }

    private void OnMobStateChanged(Entity<AdvancedHealthComponent> ent, ref MobStateChangedEvent args)
    {
        if (args.NewMobState == MobState.Dead)
            SetAbsentVitals(ent);
    }

    internal void SetAbsentVitals(Entity<AdvancedHealthComponent> ent)
    {
        var health = ent.Comp;
        health.IsHeartStopped = health.IsUnconscious = true;
        health.IsInAgonalState = false;
        health.HeartRate = health.RespiratoryRate = health.Consciousness = 0f;
        health.Oxygenation = health.MeanArterialPressure = health.Perfusion = 0f;
        health.ArterialPressureStrain = 0f;
        health.ManualVentilationTime = 0f;
        health.MedicationClotting = 0f;
        health.IsManuallyVentilated = false;
        health.SmoothedConditionBadness = 1f;
        Dirty(ent);
        RefreshConditionAlert(ent, 0f);
    }

    private void OnAlertSeverity(EntityUid uid, AdvancedHealthComponent comp, BeforeAlertSeverityCheckEvent args)
    {
        if (args.CurrentAlert.Id != "HumanHealth")
            return;

        args.Severity = SeverityWithHysteresis(comp.SmoothedConditionBadness, comp.CachedAlertSeverity);
        comp.CachedAlertSeverity = args.Severity;
        args.CancelUpdate = true;
    }

    /// <summary>
    /// Applies a deadband around the level boundaries so the readout can't flicker between two
    /// severities when the condition score sits near a threshold.
    /// </summary>
    private static short SeverityWithHysteresis(float badness, short current)
    {
        const float margin = 0.05f;
        var raw = BadnessToSeverity(badness);
        if (raw == current)
            return current;

        // Only step to a worse level once clearly past the boundary; likewise for a better level.
        if (raw > current)
            return BadnessToSeverity(badness - margin) > current ? raw : current;
        return BadnessToSeverity(badness + margin) < current ? raw : current;
    }

    private static float ComputeInstantBadness(AdvancedHealthComponent h, AdvancedNutritionComponent? nutrition = null,
        AdvancedDiseaseComponent? disease = null)
    {
        var bloodLoss = h.HasBlood
            ? 1f - Math.Clamp(h.BloodVolume / Math.Max(1f, h.MaxBloodVolume), 0f, 1f)
            : 0f;
        var consciousnessLoss = 1f - Math.Clamp(h.Consciousness / 100f, 0f, 1f);
        var painLevel = h.HasPain ? Math.Clamp(h.Pain / 100f, 0f, 1f) : 0f;
        var oxygenLoss = h.NeedsOxygen
            ? 1f - Math.Clamp(h.Oxygenation / 100f, 0f, 1f)
            : 0f;

        // Healthy systems cannot average away a dangerous failure elsewhere in the body.
        var badness = Math.Max(Math.Max(bloodLoss, consciousnessLoss), Math.Max(painLevel * 0.7f, oxygenLoss));
        badness = Math.Max(badness, Math.Max(h.Shock / 100f, 1 - h.Perfusion));
        badness = Math.Max(badness, Math.Max(h.EffectiveSystemicWeakness, Math.Max(h.ToxinLoad, h.RadiationLoad) / 125f));
        badness = Math.Max(badness, Math.Clamp(h.TraumaLoad / Math.Max(1, h.InstantDeathTraumaThreshold), 0, 1));
        badness = Math.Max(badness, Math.Clamp((Math.Abs(h.BodyTemperature - h.NormalBodyTemperature) - 1) / 8, 0, 1));
        foreach (var part in h.BodyParts.Values)
            badness = Math.Max(badness, Math.Max(1 - part.GetFunction(h.HasBlood, h.CanFracture), part.GetConditionStage() * 0.22f));
        if (h.HasOrganDysfunction) badness = Math.Max(badness, 0.25f);
        if (nutrition != null)
        {
            badness = Math.Max(badness, Math.Max(nutrition.Malnutrition, nutrition.DehydrationStrain) * 0.85f);
            if (nutrition.RequiresCrawling)
                badness = Math.Max(badness, 0.6f);
            else if (nutrition.FoodDepleted || nutrition.WaterDepleted)
                badness = Math.Max(badness, 0.35f);
        }
        if (disease != null)
        {
            if (disease.Symptoms != ClinicalSymptoms.None) badness = Math.Max(badness, 0.22f);
            foreach (var severity in disease.Severity.Values) badness = Math.Max(badness, severity * 0.75f);
        }
        if (h.IsSuffocating) badness = Math.Max(badness, 0.45f);
        if (h.IsUnconscious || h.IsInAgonalState) badness = Math.Max(badness, 0.8f);
        return h.IsHeartStopped ? 1 : Math.Clamp(badness, 0, 1);
    }

    public void RefreshConditionAlert(Entity<AdvancedHealthComponent> ent, float elapsed)
    {
        TryComp<AdvancedNutritionComponent>(ent, out var nutrition);
        TryComp<AdvancedDiseaseComponent>(ent, out var disease);
        var instant = ComputeInstantBadness(ent.Comp, nutrition, disease);
        var previous = ent.Comp.SmoothedConditionBadness;
        // Show deteriorating vitals in the same tick. Smooth recovery to keep the indicator steady.
        ent.Comp.SmoothedConditionBadness = instant >= previous
            ? instant
            : MathHelper.Lerp(previous, instant, 1 - MathF.Exp(-elapsed / 5f));
        var severity = SeverityWithHysteresis(ent.Comp.SmoothedConditionBadness, ent.Comp.CachedAlertSeverity);
        if (Math.Abs(previous - ent.Comp.SmoothedConditionBadness) > 0.001f || ent.Comp.CachedAlertSeverity != severity)
        {
            ent.Comp.CachedAlertSeverity = severity;
            Dirty(ent);
        }
        // Physiological deterioration need not produce a DamageChangedEvent.
        // Update the live health alert directly without replacing the crit/death alert.
        if (_alerts.IsShowingAlert(ent.Owner, "HumanHealth")) _alerts.ShowAlert(ent.Owner, "HumanHealth", severity);
    }

    public static short BadnessToSeverity(float badness)
    {
        return badness switch
        {
            < 0.15f => 0,
            < 0.32f => 1,
            < 0.52f => 2,
            < 0.72f => 3,
            _ => 4,
        };
    }

    private void OnInit(Entity<AdvancedHealthComponent> ent, ref ComponentInit args)
    {
        EnsureComp<Content.Shared._Eclipse.Industrial.RoomSanitationComponent>(ent);
        foreach (var slot in Enum.GetValues<BodyPartSlot>())
        {
            if (!ent.Comp.BodyParts.ContainsKey(slot))
            {
                ent.Comp.BodyParts[slot] = new BodyPartState
                {
                    Slot = slot,
                    OrganIntegrity = slot.IsCore() ? 100f : 0f,
                };
            }
        }

        if (ent.Comp.BodyPartHitWeights.Count == 0)
        {
            ent.Comp.BodyPartHitWeights = new()
            {
                [BodyPartSlot.Head] = 8, [BodyPartSlot.Neck] = 3, [BodyPartSlot.Chest] = 22,
                [BodyPartSlot.Abdomen] = 18, [BodyPartSlot.Pelvis] = 8,
                [BodyPartSlot.LeftUpperArm] = 5, [BodyPartSlot.LeftForearm] = 4, [BodyPartSlot.LeftHand] = 2,
                [BodyPartSlot.RightUpperArm] = 5, [BodyPartSlot.RightForearm] = 4, [BodyPartSlot.RightHand] = 2,
                [BodyPartSlot.LeftThigh] = 6, [BodyPartSlot.LeftShin] = 4, [BodyPartSlot.LeftFoot] = 2,
                [BodyPartSlot.RightThigh] = 6, [BodyPartSlot.RightShin] = 4, [BodyPartSlot.RightFoot] = 2,
            };
        }

        if (ent.Comp.BodyPartAccuracyPenalties.Count == 0)
        {
            ent.Comp.BodyPartAccuracyPenalties = new()
            {
                [BodyPartSlot.Chest] = 0, [BodyPartSlot.Abdomen] = -10, [BodyPartSlot.Pelvis] = -15,
                [BodyPartSlot.Head] = -40, [BodyPartSlot.Neck] = -55,
                [BodyPartSlot.LeftUpperArm] = -25, [BodyPartSlot.RightUpperArm] = -25,
                [BodyPartSlot.LeftForearm] = -35, [BodyPartSlot.RightForearm] = -35,
                [BodyPartSlot.LeftHand] = -50, [BodyPartSlot.RightHand] = -50,
                [BodyPartSlot.LeftThigh] = -20, [BodyPartSlot.RightThigh] = -20,
                [BodyPartSlot.LeftShin] = -30, [BodyPartSlot.RightShin] = -30,
                [BodyPartSlot.LeftFoot] = -45, [BodyPartSlot.RightFoot] = -45,
            };
        }

        foreach (var type in Enum.GetValues<WoundType>())
        {
            ent.Comp.WoundBleedingRates.TryAdd(type, type switch
            {
                WoundType.Gunshot => 0.08f, WoundType.Puncture => 0.07f, WoundType.Cut => 0.06f,
                WoundType.Shrapnel => 0.065f, WoundType.OrganDamage => 0.04f, _ => 0f,
            });
            ent.Comp.WoundPainValues.TryAdd(type, type switch
            {
                WoundType.Fracture => 1.1f, WoundType.Burn => 0.9f, WoundType.Gunshot => 0.8f, _ => 0.7f,
            });
            ent.Comp.WoundTraumaValues.TryAdd(type, type switch
            {
                WoundType.Gunshot => 1f, WoundType.OrganDamage => 1.2f, WoundType.Fracture => 0.8f, _ => 0.6f,
            });
        }

        ApplyAnatomy(ent);

        // Begin with the species' actual temperature. Later changes are deliberately rate-limited
        // by the physiological tick so the thermometer cannot jump several degrees at once.
        if (TryComp<TemperatureComponent>(ent, out var temperature))
            ent.Comp.BodyTemperature = temperature.CurrentTemperature;
        if (TryComp<ThermalRegulatorComponent>(ent, out var regulator))
            ent.Comp.NormalBodyTemperature = regulator.NormalBodyTemperature;

        if (ent.Comp.RandomizeBloodGroup && ent.Comp.BloodTypes.Count > 0)
        {
            ent.Comp.BloodType = _random.Pick(ent.Comp.BloodTypes);
        }

        ent.Comp.MedicalIdentity = Guid.NewGuid().ToString("N");
        if (BloodCompatibility.TryParse(ent.Comp.BloodType, out var group, out var rh))
        {
            ent.Comp.BloodGroup = group;
            ent.Comp.RhPositive = rh;
        }
        if (TryComp<BloodstreamComponent>(ent, out var stream))
        {
            var bloodSystem = EntityManager.System<SharedBloodstreamSystem>();
            var currentReference = stream.BloodReferenceSolution;
            var reference = currentReference.Clone();
            reference.SetReagentData(bloodSystem.GetEntityBloodData(ent.Owner));
            bloodSystem.ChangeBloodReagents((ent.Owner, stream), reference);
        }
        ent.Comp.SmoothedConditionBadness = ComputeInstantBadness(ent.Comp);
        Dirty(ent);
    }

    private void ApplyAnatomy(Entity<AdvancedHealthComponent> ent)
    {
        var profileId = ent.Comp.AnatomyProfile?.ToString();
        if (profileId == null && TryComp<HumanoidProfileComponent>(ent, out var humanoid))
            profileId = humanoid.Species;

        if (profileId == null || !_prototypes.TryIndex<AdvancedHealthAnatomyPrototype>(profileId, out var anatomy))
            _prototypes.TryIndex(FallbackAnatomy, out anatomy);
        if (anatomy == null)
            return;

        ent.Comp.MaxBloodVolume = anatomy.MaxBloodVolume;
        ent.Comp.BloodVolume = anatomy.MaxBloodVolume;
        ent.Comp.HasBlood = anatomy.HasBlood;
        ent.Comp.HasPain = anatomy.HasPain;
        ent.Comp.NeedsOxygen = anatomy.NeedsOxygen;
        ent.Comp.TidalVolume = anatomy.TidalVolume;
        ent.Comp.CanFracture = anatomy.CanFracture;
        ent.Comp.BleedingModifier = anatomy.BleedingModifier;
        ent.Comp.PainModifier = anatomy.PainModifier;
        ent.Comp.TraumaModifier = anatomy.TraumaModifier;
        ent.Comp.OxygenationModifier = anatomy.OxygenationModifier;
        ent.Comp.BodyFluid = anatomy.BodyFluid;
        ent.Comp.FluidColor = anatomy.FluidColor;
        ent.Comp.BloodTypes = anatomy.BloodTypes;
        ent.Comp.IncompatibleTransfusionPopup = anatomy.IncompatibleTransfusionPopup;
        if (ent.Comp.BloodTypes.Count > 0 && !ent.Comp.BloodTypes.Contains(ent.Comp.BloodType))
            ent.Comp.BloodType = ent.Comp.BloodTypes[0];

        foreach (var slot in Enum.GetValues<BodyPartSlot>())
        {
            anatomy.BodyParts.TryGetValue(slot, out var partOverride);
            if (partOverride is { Enabled: false })
            {
                ent.Comp.BodyPartHitWeights[slot] = 0;
                continue;
            }

            var skin = partOverride?.SkinIntegrity ?? anatomy.DefaultSkinIntegrity;
            var muscle = partOverride?.MuscleIntegrity ?? anatomy.DefaultMuscleIntegrity;
            var bone = anatomy.CanFracture
                ? partOverride?.BoneIntegrity ?? anatomy.DefaultBoneIntegrity
                : 0f;
            var vessel = partOverride?.VesselIntegrity ?? anatomy.DefaultVesselIntegrity;
            var nerve = partOverride?.NerveIntegrity ?? anatomy.DefaultNerveIntegrity;
            var organ = slot.IsCore()
                ? partOverride?.OrganIntegrity ?? anatomy.DefaultOrganIntegrity
                : 0f;

            ent.Comp.BodyParts[slot] = new BodyPartState
            {
                Slot = slot,
                SkinIntegrity = skin, MaxSkinIntegrity = skin,
                MuscleIntegrity = muscle, MaxMuscleIntegrity = muscle,
                BoneIntegrity = bone, MaxBoneIntegrity = bone,
                VesselIntegrity = vessel, MaxVesselIntegrity = vessel,
                NerveIntegrity = nerve, MaxNerveIntegrity = nerve,
                OrganIntegrity = organ, MaxOrganIntegrity = organ,
            };

            if (partOverride != null && ent.Comp.BodyPartHitWeights.TryGetValue(slot, out var weight))
                ent.Comp.BodyPartHitWeights[slot] = weight * partOverride.HitWeightModifier;
        }
    }
}

public sealed class DamageToWoundSystem : EntitySystem
{
    private static readonly ProtoId<TagPrototype> GlassShardTag = "GlassShard";
    private static readonly ProtoId<TagPrototype> ReinforcedGlassShardTag = "ReinforcedGlassShard";

    [Dependency] private readonly TagSystem _woundTags = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly MobStateSystem _woundMobState = default!;

    private const float MinWoundDamage = 4f;
    private const float MinSurfaceWoundDamage = 1f;
    private const float ReferenceGunshotDamage = 16f;
    private const int MaxWoundsPerPart = 12;

    public override void Initialize()
    {
        SubscribeLocalEvent<AdvancedHealthComponent, BeforeDamageChangedEvent>(OnBeforeDamage);
        SubscribeLocalEvent<AdvancedHealthComponent, DamageModifyEvent>(OnDamageModify, after: [typeof(InventorySystem)]);
        SubscribeLocalEvent<AdvancedHealthComponent, DamageChangedEvent>(OnDamage);
    }

    private void OnBeforeDamage(Entity<AdvancedHealthComponent> ent, ref BeforeDamageChangedEvent args)
    {
        // DamageModifyEvent is skipped by attacks that ignore resistances. Do not reuse an older hit.
        if (!TryComp<AdvancedHealthHitContextComponent>(ent, out var ctx))
            return;

        ctx.BeforeArmor = null;
        ctx.AfterArmor = null;
    }

    private void OnDamageModify(Entity<AdvancedHealthComponent> ent, ref DamageModifyEvent args)
    {
        var ctx = EnsureComp<AdvancedHealthHitContextComponent>(ent);
        ctx.BeforeArmor = args.OriginalDamage;
        ctx.AfterArmor = args.Damage;
    }

    private void OnDamage(Entity<AdvancedHealthComponent> ent, ref DamageChangedEvent args)
    {
        if (args.DamageDelta is null)
            return;

        var poison = args.DamageDelta.DamageDict.GetValueOrDefault("Poison").Float();
        var radiation = args.DamageDelta.DamageDict.GetValueOrDefault("Radiation").Float();
        if (poison != 0f || radiation != 0f)
        {
            ent.Comp.ToxinLoad = Math.Clamp(ent.Comp.ToxinLoad + poison, 0f, 100f);
            ent.Comp.RadiationLoad = Math.Clamp(ent.Comp.RadiationLoad + radiation, 0f, 100f);
            Dirty(ent);
        }

        // Filter individual types: poison/radiation must neither hide nor inflate a physical injury.
        var traumatic = args.DamageDelta.DamageDict
            .Where(x => x.Value > FixedPoint2.Zero && !IsPhysiologicalDamage(x.Key))
            .ToArray();
        var residual = traumatic.Sum(x => x.Value.Float());

        if (TryComp<BarotraumaComponent>(ent, out var pressure) && pressure.ApplyingPressureDamage)
        {
            ApplyBarotrauma(ent, pressure, residual);
            return;
        }

        TryComp<AdvancedHealthHitContextComponent>(ent, out var hitCtx);
        var projectile = hitCtx?.Projectile ?? args.Origin;
        if (hitCtx != null)
            hitCtx.Projectile = null;

        var isStepDamage = args.Origin != null && HasComp<StepTriggerComponent>(args.Origin.Value);
        var isFireDamage = args.Origin == null && args.DamageDelta.DamageDict.GetValueOrDefault("Heat") > FixedPoint2.Zero
            && TryComp<FlammableComponent>(ent, out var flammable) && flammable.OnFire;
        var minDamage = isStepDamage || isFireDamage ? MinSurfaceWoundDamage : MinWoundDamage;
        var source = args.Origin;
        var isProjectile = TryComp<ProjectileComponent>(projectile, out var shot);
        if (!isStepDamage && shot != null)
            source = shot.Shooter;

        if (residual < minDamage)
            return;

        // Only damage accepted by the body can determine the wound type.
        var beforeArmor = hitCtx?.BeforeArmor?.DamageDict;
        var damageType = traumatic.MaxBy(applied => beforeArmor?.GetValueOrDefault(applied.Key) ?? applied.Value).Key;
        var original = beforeArmor?.GetValueOrDefault(damageType).Float() ?? 0f;
        var penetration = original > 0f && hitCtx?.AfterArmor is { } afterArmor
            ? Math.Clamp(afterArmor.DamageDict.GetValueOrDefault(damageType).Float() / original, 0f, 1f)
            : 1f;

        var slot = isStepDamage ? PickFootSlot() : SelectSlot(ent.Comp, source);
        var isGlass = args.Origin is { } origin &&
            (_woundTags.HasTag(origin, GlassShardTag) || _woundTags.HasTag(origin, ReinforcedGlassShardTag));
        var baseType = GetWoundType(damageType);
        if (baseType == WoundType.Gunshot && (isGlass || !isProjectile))
            baseType = WoundType.Puncture;
        var foreignBody = isGlass ? ForeignBodyKind.Glass : baseType == WoundType.Gunshot ? ForeignBodyKind.Bullet : ForeignBodyKind.Unknown;
        var (type, amount) = ResolveArmoredWound(baseType, penetration, original > 0f ? original : residual, residual);
        if (type is not (WoundType.Gunshot or WoundType.Puncture or WoundType.Shrapnel or WoundType.Cut)) foreignBody = ForeignBodyKind.Unknown;
        if (amount < minDamage)
            return;

        var severity = GetWoundSeverity(amount);

        if (type is WoundType.Gunshot or WoundType.Puncture or WoundType.Shrapnel && penetration < 0.7f)
            severity = (WoundSeverity) Math.Max(0, (int) severity - 1);

        // Armor can turn a penetrating hit into a bruise with much less systemic trauma.
        var scalesWithDamage = type == baseType && (type is WoundType.Bruise or WoundType.Cut or WoundType.Puncture
            || isFireDamage && damageType == "Heat");
        var bluntDamage = args.DamageDelta.DamageDict.GetValueOrDefault("Blunt").Float();
        CreateWound(ent, slot, type, severity, amount, bluntDamage, foreignBody, scalesWithDamage);
        if (TryComp<MobStateComponent>(ent, out var mobState))
            _woundMobState.UpdateMobState(ent, mobState, args.Origin);
    }

    private void ApplyBarotrauma(Entity<AdvancedHealthComponent> ent, BarotraumaComponent pressure, float amount)
    {
        if (amount <= 0f || _woundMobState.IsDead(ent)
            || !ent.Comp.BodyParts.TryGetValue(BodyPartSlot.Chest, out var chest) || chest.IsDestroyed)
            return;

        pressure.PendingMedicalDamage += amount;
        if (pressure.PendingMedicalDamage < MinWoundDamage)
            return;

        amount = pressure.PendingMedicalDamage;
        pressure.PendingMedicalDamage = 0f;
        CreateWound(ent, BodyPartSlot.Chest, WoundType.OrganDamage, GetWoundSeverity(amount), amount,
            0f, ForeignBodyKind.Unknown, false, closedPressureInjury: true);
        if (TryComp<MobStateComponent>(ent, out var mobState))
            _woundMobState.UpdateMobState(ent, mobState);
    }

    private static WoundSeverity GetWoundSeverity(float amount) => amount switch
    {
        < 15 => WoundSeverity.Minor,
        < 30 => WoundSeverity.Moderate,
        < 55 => WoundSeverity.Severe,
        _ => WoundSeverity.Critical,
    };

    private (WoundType type, float amount) ResolveArmoredWound(
        WoundType baseType, float penetration, float originalAmount, float residualAmount)
    {
        if (baseType is not (WoundType.Gunshot or WoundType.Puncture or WoundType.Shrapnel))
            return (baseType, residualAmount);

        if (penetration < 0.10f && residualAmount < 8f)
            return (baseType, 0f);

        if (penetration < 0.10f)
            return (WoundType.Bruise, Math.Max(MinWoundDamage, originalAmount * 0.18f));

        if (penetration >= 0.65f)
        {
            if (penetration < 0.82f && baseType == WoundType.Gunshot && _random.Prob(0.2f))
                return (WoundType.Puncture, residualAmount * 0.9f);
            return (baseType, residualAmount);
        }

        if (penetration >= 0.40f)
        {
            var roll = _random.NextFloat();
            if (roll < 0.50f)
                return (WoundType.Gunshot, residualAmount * 0.9f);
            if (roll < 0.82f)
                return (WoundType.Puncture, residualAmount * 0.75f);
            return (WoundType.Bruise, Math.Max(MinWoundDamage, originalAmount * 0.32f));
        }

        if (penetration >= 0.20f)
        {
            if (_random.Prob(0.28f))
                return (WoundType.Puncture, residualAmount * 0.55f);
            return (WoundType.Bruise, Math.Max(MinWoundDamage, originalAmount * 0.35f));
        }

        return (WoundType.Bruise, Math.Max(MinWoundDamage, originalAmount * 0.22f));
    }

    private BodyPartSlot PickFootSlot()
    {
        var slots = new[] { BodyPartSlot.LeftFoot, BodyPartSlot.RightFoot, BodyPartSlot.LeftShin, BodyPartSlot.RightShin };
        return _random.Pick(slots);
    }

    private BodyPartSlot SelectSlot(AdvancedHealthComponent health, EntityUid? source)
    {
        if (source != null &&
            TryComp<AimTargetComponent>(source, out var aim) &&
            aim.AdvancedTargetingEnabled &&
            aim.CurrentTarget != BodyPartTarget.Auto)
        {
            var desired = aim.CurrentTarget.ToSlot();
            var penalty = AimTargetSystem.GetDefaultPenalty(desired);
            var roll = _random.NextFloat(0, 100) + penalty;
            if (roll >= 25)
                return desired;
            if (roll >= 5)
                return _random.Pick(GetAdjacent(desired));
        }

        var total = health.BodyPartHitWeights.Values.Sum();
        var selection = _random.NextFloat(0, total);
        foreach (var (slot, weight) in health.BodyPartHitWeights)
        {
            selection -= weight;
            if (selection <= 0)
                return slot;
        }

        return BodyPartSlot.Chest;
    }

    private void CreateWound(Entity<AdvancedHealthComponent> ent, BodyPartSlot slot, WoundType type,
        WoundSeverity severity, float amount, float bluntDamage, ForeignBodyKind foreignBody, bool scalesWithDamage,
        bool closedPressureInjury = false)
    {
        slot = slot switch
        {
            BodyPartSlot.Neck => BodyPartSlot.Chest,
            BodyPartSlot.Pelvis => BodyPartSlot.Abdomen,
            _ => slot,
        };

        var part = ent.Comp.BodyParts[slot];
        var severityScale = 1f + (int) severity * 0.45f;
        var isPenetrating = type is WoundType.Puncture or WoundType.Gunshot or WoundType.Shrapnel;
        var bleedingScale = severityScale * ent.Comp.BleedingModifier * 1.8f;
        var external = ent.Comp.HasBlood && !closedPressureInjury
            ? amount * ent.Comp.WoundBleedingRates.GetValueOrDefault(type) * bleedingScale
            : 0f;
        var internalBleeding = ent.Comp.HasBlood && slot.IsCore() && isPenetrating
            ? amount * 0.035f * bleedingScale
            : 0f;
        var trauma = (scalesWithDamage ? Math.Max(1f, amount * 1.6f) : GetTrauma(slot, type, amount, severity)) *
                     ent.Comp.WoundTraumaValues.GetValueOrDefault(type, 1f) *
                     ent.Comp.TraumaModifier;

        if (!closedPressureInjury)
        {
            part.IsSurgicalSitePrepared = false;
            part.PostoperativeRecovery = false;
            part.SkinIntegrity = Math.Max(0, part.SkinIntegrity - amount * (type == WoundType.Burn ? 1.2f : 0.8f));
            part.MuscleIntegrity = Math.Max(0, part.MuscleIntegrity - amount * (isPenetrating ? 1f : 0.55f));
            part.VesselIntegrity = Math.Max(0, part.VesselIntegrity - (external + internalBleeding) * 3f);
            part.NerveIntegrity = Math.Max(0, part.NerveIntegrity - amount * (isPenetrating ? 0.35f : 0.1f));
            ApplyBoneDamage(ent.Comp, part, type, amount, bluntDamage);
        }
        if (slot.IsCore())
        {
            var organLoss = amount * (isPenetrating || closedPressureInjury ? 0.75f : 0.25f);
            part.OrganIntegrity = Math.Max(0, part.OrganIntegrity - organLoss);
            var organs = EntityManager.System<AdvancedOrganHealthSystem>();
            var organDamage = organLoss * 100f / Math.Max(1f, part.MaxOrganIntegrity);
            if (closedPressureInjury)
            {
                foreach (var organ in organs.Organs(ent.Owner))
                    if (Comp<Content.Shared.Body.OrganComponent>(organ).Category?.Id == "Lungs")
                        organs.Damage(organ, organDamage);
            }
            else
                organs.DamageRegion(ent.Owner, slot, organDamage);
            if (slot == BodyPartSlot.Chest && isPenetrating && severity >= WoundSeverity.Moderate && _random.Prob(0.2f))
                EntityManager.System<AdvancedDiseaseSystem>().ApplyCondition(ent.Owner, "ClinicalPneumothorax", 0.4f);
            if (slot == BodyPartSlot.Chest && internalBleeding > 0 && amount >= 15f && _random.Prob(0.15f))
                EntityManager.System<AdvancedDiseaseSystem>().ApplyCondition(ent.Owner, "ClinicalHemothorax", 0.3f);
        }

        var wound = new Wound
        {
            Type = type,
            Severity = severity,
            BodyPart = slot,
            ExternalBleedingRate = external,
            InternalBleedingRate = internalBleeding,
            Pain = ent.Comp.HasPain
                ? amount * ent.Comp.WoundPainValues.GetValueOrDefault(type, 0.7f) * severityScale * ent.Comp.PainModifier
                : 0f,
            Trauma = trauma,
            InfectionRisk = isPenetrating ? 0.15f * severityScale : 0.05f,
            IsDirty = foreignBody == ForeignBodyKind.Glass || type is WoundType.Gunshot or WoundType.Shrapnel,
            HasForeignBody = foreignBody == ForeignBodyKind.Glass || type is WoundType.Gunshot or WoundType.Shrapnel,
            ForeignBody = foreignBody == ForeignBodyKind.Unknown && type == WoundType.Shrapnel ? ForeignBodyKind.Fragment : foreignBody,
        };

        var mergeableWounds = part.Wounds.Where(w => !w.IsSurgicalIncision && w.Type != WoundType.Fracture
            && w.ForeignBody != ForeignBodyKind.Needle);
        var existing = mergeableWounds.FirstOrDefault(w => w.Type == type && w.Severity == severity);
        if (existing != null)
        {
            MergeWound(existing, wound);
        }
        else if (mergeableWounds.Count() >= MaxWoundsPerPart)
        {
            var target = mergeableWounds.FirstOrDefault(w => w.Type == type && w.ForeignBody == wound.ForeignBody)
                ?? mergeableWounds.FirstOrDefault(w => !w.HasForeignBody)
                ?? mergeableWounds.First();
            MergeWound(target, wound);
        }
        else
        {
            part.Wounds.Add(wound);
        }

        part.IsBleeding = part.Wounds.Any(w => w.ExternalBleedingRate + w.InternalBleedingRate > 0.01f);
        part.IsDestroyed = part.MuscleIntegrity <= 0 || slot.IsCore() && part.OrganIntegrity <= 0;
        part.RefreshBandageState();
        part.RefreshForeignBodyCount();
        ent.Comp.TraumaLoad += trauma;
        ent.Comp.Pain = Math.Min(100, ent.Comp.Pain + wound.Pain * 0.2f);
        Dirty(ent);
        EntityManager.System<SharedMedicalConditionSystem>().Refresh((ent.Owner, ent.Comp));
    }

    private static void ApplyBoneDamage(AdvancedHealthComponent health, BodyPartState part, WoundType type,
        float amount, float bluntDamage)
    {
        if (!health.CanFracture || part.MaxBoneIntegrity <= 0f)
            return;

        var limb = part.Slot.IsLimb();
        var impact = Math.Max(bluntDamage, type == WoundType.Gunshot ? amount * 0.75f : 0f);
        var baseBoneLoss = amount * (type == WoundType.Gunshot ? 0.75f : 0.15f);
        var boneLoss = limb ? Math.Max(impact, baseBoneLoss) : baseBoneLoss;
        part.BoneIntegrity = Math.Max(0f, part.BoneIntegrity - boneLoss);
        var strongImpact = impact >= part.MaxBoneIntegrity * 0.30f;
        var weakenedBone = impact >= 6f && part.BoneFraction <= 0.65f;
        if (!limb || !(strongImpact || weakenedBone))
            return;

        var severity = part.BoneFraction <= 0.1f || impact >= part.MaxBoneIntegrity * 0.65f ? WoundSeverity.Critical
            : impact >= part.MaxBoneIntegrity * 0.45f ? WoundSeverity.Severe : WoundSeverity.Moderate;
        var pain = health.HasPain ? impact * health.WoundPainValues.GetValueOrDefault(WoundType.Fracture, 1.1f) * health.PainModifier : 0f;
        var fracture = part.Wounds.FirstOrDefault(wound => wound.Type == WoundType.Fracture);
        if (fracture == null)
        {
            fracture = new Wound { Type = WoundType.Fracture, BodyPart = part.Slot };
            part.Wounds.Add(fracture);
        }

        fracture.Severity = (WoundSeverity) Math.Max((int) fracture.Severity, (int) severity);
        fracture.Pain = Math.Max(fracture.Pain, pain);
        fracture.IsBoneFixed = false;
        fracture.HealingProgress = 0f;
        part.IsSplinted = false;
    }

    private static void MergeWound(Wound into, Wound from)
    {
        into.StackCount = (byte) Math.Min(99, into.StackCount + from.StackCount);
        into.RemoveBandage();
        into.ExternalBleedingRate += from.ExternalBleedingRate;
        into.InternalBleedingRate += from.InternalBleedingRate;
        into.Pain += from.Pain;
        into.Trauma += from.Trauma;
        into.Severity = (WoundSeverity) Math.Max((int) into.Severity, (int) from.Severity);
        if (!into.HasForeignBody) into.ForeignBody = from.ForeignBody;
        into.HasForeignBody |= from.HasForeignBody;
        into.IsDirty |= from.IsDirty;
        into.IsSutured = false;
        into.IsBoneFixed = false;
        into.HealingProgress = 0f;
        into.InfectionRisk = Math.Max(into.InfectionRisk, from.InfectionRisk);
    }

    private static float GetTrauma(BodyPartSlot slot, WoundType type, float amount, WoundSeverity severity)
    {
        if (type != WoundType.Gunshot)
            return Math.Max(1, amount * (0.18f + (int) severity * 0.07f));

        var locationTrauma = slot switch
        {
            BodyPartSlot.Head => 42, BodyPartSlot.Neck => 36, BodyPartSlot.Chest => 22,
            BodyPartSlot.Abdomen => 17, BodyPartSlot.LeftUpperArm or BodyPartSlot.RightUpperArm
                or BodyPartSlot.LeftThigh or BodyPartSlot.RightThigh => 10,
            BodyPartSlot.LeftForearm or BodyPartSlot.RightForearm or BodyPartSlot.LeftShin
                or BodyPartSlot.RightShin => 7,
            BodyPartSlot.LeftHand or BodyPartSlot.RightHand or BodyPartSlot.LeftFoot
                or BodyPartSlot.RightFoot => 5,
            _ => 12,
        };
        // Scale the location's trauma by the impact that reached the body, including armor reduction.
        return locationTrauma * (amount / ReferenceGunshotDamage);
    }

    /// <summary>True for damage types AdvancedHealth already models, which must not become wounds.</summary>
    private static bool IsPhysiologicalDamage(string? id)
    {
        if (id == null)
            return false;

        return id.Contains("Bloodloss", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Asphyxiation", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Airloss", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Poison", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Radiation", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Cellular", StringComparison.OrdinalIgnoreCase);
    }

    private static WoundType GetWoundType(string? damageTypeId)
    {
        if (damageTypeId == null)
            return WoundType.OrganDamage;

        if (damageTypeId.Contains("Piercing", StringComparison.OrdinalIgnoreCase)) return WoundType.Gunshot;
        if (damageTypeId.Contains("Slash", StringComparison.OrdinalIgnoreCase)) return WoundType.Cut;
        if (damageTypeId is "Heat" or "Cold" or "Shock" or "Caustic") return WoundType.Burn;
        if (damageTypeId.Contains("Blunt", StringComparison.OrdinalIgnoreCase)) return WoundType.Bruise;
        return WoundType.OrganDamage;
    }

    public static BodyPartSlot[] GetAdjacent(BodyPartSlot slot) => slot switch
    {
        BodyPartSlot.Head => [BodyPartSlot.Neck, BodyPartSlot.Chest],
        BodyPartSlot.Neck => [BodyPartSlot.Head, BodyPartSlot.Chest],
        BodyPartSlot.Chest => [BodyPartSlot.Neck, BodyPartSlot.Abdomen, BodyPartSlot.LeftUpperArm, BodyPartSlot.RightUpperArm],
        BodyPartSlot.Abdomen => [BodyPartSlot.Chest, BodyPartSlot.Pelvis],
        BodyPartSlot.Pelvis => [BodyPartSlot.Abdomen, BodyPartSlot.LeftThigh, BodyPartSlot.RightThigh],
        BodyPartSlot.LeftUpperArm => [BodyPartSlot.Chest, BodyPartSlot.LeftForearm],
        BodyPartSlot.LeftForearm => [BodyPartSlot.LeftUpperArm, BodyPartSlot.LeftHand],
        BodyPartSlot.LeftHand => [BodyPartSlot.LeftForearm],
        BodyPartSlot.RightUpperArm => [BodyPartSlot.Chest, BodyPartSlot.RightForearm],
        BodyPartSlot.RightForearm => [BodyPartSlot.RightUpperArm, BodyPartSlot.RightHand],
        BodyPartSlot.RightHand => [BodyPartSlot.RightForearm],
        BodyPartSlot.LeftThigh => [BodyPartSlot.Pelvis, BodyPartSlot.LeftShin],
        BodyPartSlot.LeftShin => [BodyPartSlot.LeftThigh, BodyPartSlot.LeftFoot],
        BodyPartSlot.LeftFoot => [BodyPartSlot.LeftShin],
        BodyPartSlot.RightThigh => [BodyPartSlot.Pelvis, BodyPartSlot.RightShin],
        BodyPartSlot.RightShin => [BodyPartSlot.RightThigh, BodyPartSlot.RightFoot],
        BodyPartSlot.RightFoot => [BodyPartSlot.RightShin],
        _ => [BodyPartSlot.Chest],
    };
}

/// <summary>
/// Unified periodic update. Skips healthy mobs and only dirties when state changes.
/// </summary>
public sealed class AdvancedHealthTickSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _physiologyTime = default!;
    [Dependency] private readonly SharedAdvancedExertionSystem _exertion = default!;
    [Dependency] private readonly SharedMedicalConditionSystem _functions = default!;
    [Dependency] private readonly SharedBloodstreamSystem _bloodstream = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly AdvancedNutritionSystem _nutrition = default!;
    [Dependency] private readonly AdvancedOrganHealthSystem _organs = default!;
    [Dependency] private readonly AdvancedDiseaseSystem _clinical = default!;
    [Dependency] private readonly AdvancedHealthSystem _healthStatus = default!;
    [Dependency] private readonly RespiratorSystem _respiration = default!;

    private const float TickInterval = 1f;
    private float _accumulator;

    public override void Update(float frameTime)
    {
        _accumulator += frameTime;
        if (_accumulator < TickInterval)
            return;

        var elapsed = _accumulator;
        _accumulator = 0;

        var query = EntityQueryEnumerator<AdvancedHealthComponent>();
        while (query.MoveNext(out var uid, out var health))
        {
            // Hypoxia and circulatory failure can change mob state without applying damage.
            if (HasComp<GodmodeComponent>(uid))
                continue;

            var temperatureDirty = false;
            // TemperatureComponent represents gameplay heat and can change abruptly. The medical
            // reading is core temperature, which approaches it at a physiological rate. This runs
            // before the simulation gate so healthy bodies walking into heat or cold are tracked too.
            if (TryComp<TemperatureComponent>(uid, out var temperature))
            {
                var difference = temperature.CurrentTemperature + health.ClinicalFever - health.BodyTemperature;
                var maxChange = health.BodyTemperatureChangeRate * elapsed;
                var change = Math.Clamp(difference, -maxChange, maxChange);
                if (Math.Abs(change) > 0.001f)
                {
                    health.BodyTemperature += change;
                    temperatureDirty = true;
                }
            }


            if (_mobState.IsDead(uid))
            {
                if (!health.IsHeartStopped || !health.IsUnconscious || health.HeartRate != 0 || health.Consciousness != 0)
                {
                    _healthStatus.SetAbsentVitals((uid, health));
                }
                var bled = AdvancePostmortemBleeding(uid, health, elapsed);
                var supportChanged = AdvancePostmortemSupport(uid, health, elapsed);
                if (temperatureDirty || bled || supportChanged)
                    Dirty(uid, health);
                _exertion.PublishHeartRate(uid, 0);
                continue;
            }
            _clinical.Advance((uid, health), elapsed);
            var badnessDirty = temperatureDirty;

            badnessDirty |= AdvanceManualVentilation(uid, health, elapsed);
            var ventilated = health.IsManuallyVentilated;

            // RespiratorComponent is the authoritative result of atmos/lung gas exchange. Previously
            // AdvancedHealth never read it, so a healthy mob in vacuum hit the simulation early-out
            // with a permanent 100% SpO2. Once the breathing reserve crosses its suffocation
            // threshold, pulmonary oxygen supply stops until a viable breath restores it.
            var pulmonarySupply = 1f;
            var suffocating = false;
            if (health.NeedsOxygen && TryComp<RespiratorComponent>(uid, out var respirator))
            {
                suffocating = respirator.Saturation <= respirator.SuffocationThreshold;
                pulmonarySupply = suffocating ? 0f : 1f;
            }

            if (health.IsSuffocating != suffocating)
            {
                health.IsSuffocating = suffocating;
                badnessDirty = true;
            }

            TryComp<AdvancedExertionComponent>(uid, out var exertion);
            _nutrition.Advance((uid, health), elapsed);
            TryComp<AdvancedNutritionComponent>(uid, out var nutrition);
            var dehydrationStress = _nutrition.GetCirculatoryDehydration(uid, nutrition);
            var terminalDehydration = Math.Clamp((dehydrationStress - 0.65f) / 0.35f, 0, 1);
            var dehydrationPressureLoss = dehydrationStress * 0.25f + terminalDehydration * terminalDehydration * 0.72f;
            var effort = exertion?.Effort ?? 0f;
            var recoveryLoad = exertion?.RecoveryLoad ?? 0f;
            var pulseVariation = SharedAdvancedExertionSystem.RestingPulseVariation(_physiologyTime.CurTime.TotalSeconds, uid.GetHashCode());
            if (!NeedsSimulation(health) && effort < 0.01f && recoveryLoad < 0.01f && dehydrationStress < 0.01f)
            {
                var restPulse = health.RestingHeartRate + pulseVariation;
                var nextPulse = MoveTowards(health.HeartRate, restPulse, elapsed * 2f);
                if (Math.Abs(nextPulse - health.HeartRate) > 0.1f) health.HeartRate = nextPulse;
                _exertion.PublishHeartRate(uid, health.HeartRate);
                _healthStatus.RefreshConditionAlert((uid, health), elapsed);
                UpdateMobState(uid, health);
                if (badnessDirty) Dirty(uid, health);
                continue;
            }

            var dirty = badnessDirty;
            var loss = 0f;

            foreach (var part in health.BodyParts.Values)
            {
                dirty |= AdvancedTraumaRecovery.Advance(part, elapsed, health.Perfusion, health.FractureHealingTime);
                var partLoss = health.GetBloodLossRate(part);

                var bleeding = partLoss > 0.01f;
                if (part.IsBleeding != bleeding)
                {
                    part.IsBleeding = bleeding;
                    dirty = true;
                }

                loss += partLoss;
            }

            if (loss > 0f && health.HasBlood)
            {
                // The vanilla bloodstream is kept in step separately, in SyncBloodstream.
                var newBlood = Math.Max(0, health.BloodVolume - loss * elapsed);
                if (Math.Abs(newBlood - health.BloodVolume) > 0.01f)
                {
                    health.BloodVolume = newBlood;
                    dirty = true;
                }
            }

            if (health.HasPain)
            {
                var rawPain = health.BodyParts.Values.Sum(part =>
                    part.Wounds.Sum(wound => wound.Pain * (wound.IsBandaged ? 0.85f : 1f))
                    * (part.LocalAnesthesia > 0f ? 0.15f : 1f));
                var newPain = Math.Clamp((rawPain * 0.65f + health.ClinicalPain) * (1f - health.Analgesia), 0, 100);
                if (Math.Abs(newPain - health.Pain) > 0.05f)
                {
                    health.Pain = newPain;
                    dirty = true;
                }
            }

            var bloodShock = health.HasBlood
                ? (1f - health.BloodVolume / Math.Max(1, health.MaxBloodVolume)) * 85f
                : 0f;
            // Hypoxia adds cardiovascular shock even without a physical wound.
            var hypoxicShock = health.NeedsOxygen
                ? Math.Clamp((60f - health.Oxygenation) / 60f, 0f, 1f) * 35f
                : 0f;
            var newShock = Math.Clamp(
                health.Pain * 0.25f + bloodShock + health.TraumaLoad * 0.18f + hypoxicShock
                    + health.ToxinLoad * 0.35f + health.RadiationLoad * 0.2f + health.ClinicalShock
                    + dehydrationStress * 45f,
                0,
                100);

            var agonal = health.TraumaLoad >= health.LethalTraumaThreshold;
            if (agonal)
                newShock = Math.Max(newShock, 85f);

            if (Math.Abs(newShock - health.Shock) > 0.05f)
            {
                health.Shock = newShock;
                dirty = true;
            }

            if (health.IsInAgonalState != agonal)
            {
                health.IsInAgonalState = agonal;
                dirty = true;
            }

            var bloodRatio = health.HasBlood ? health.BloodVolume / Math.Max(1, health.MaxBloodVolume) : 1f;
            // Fractions are relative to each anatomy profile's own healthy maximum, so races whose
            // organs do not use a literal 100-point maximum still breathe normally when uninjured.
            var chestIntegrity = _organs.Function(uid, "Lungs", health.BodyParts[BodyPartSlot.Chest].OrganFraction)
                * (1f - health.ClinicalLungImpairment);
            var neckIntegrity = health.BodyParts[BodyPartSlot.Neck].OrganFraction;

            // --- Cardiovascular loop: sympathetic drive → heart rate & tone → pressure → perfusion ---

            // Adrenaline / inotropic drive from drugs decays over time.
            if (health.AdrenalineDrive > 0f)
                health.AdrenalineDrive = Math.Max(0f, health.AdrenalineDrive - elapsed * 0.15f);

            dirty |= AdvanceCompressionSupport(health, elapsed);

            // Marrow slowly regrows oxygen-carrying red cells.
            if (health.OxygenCarryingCapacity < 1f)
            {
                health.OxygenCarryingCapacity =
                    Math.Min(1f, health.OxygenCarryingCapacity + health.OxygenCarryingRegen * elapsed);
                dirty = true;
            }

            var hypovolemia = Math.Clamp(1f - bloodRatio, 0f, 1f);
            var painDrive = health.HasPain ? health.Pain / 100f : 0f;
            var hypoxiaDrive = Math.Clamp((90f - health.Oxygenation) / 90f, 0f, 1f);
            // Compensatory drive drives tachycardia and vasoconstriction to defend pressure.
            var sympathetic = hypovolemia * 1.1f + painDrive * 0.5f + hypoxiaDrive * 0.7f + health.AdrenalineDrive;
            // Decompensation: only past ~65% volume loss (or severe hypoxia) the heart can no longer keep up.
            var decompensation = Math.Clamp((0.35f - bloodRatio) / 0.35f, 0f, 1f);
            if (health.PostShockRhythmTime > 0f)
                health.PostShockRhythmTime = Math.Max(0f, health.PostShockRhythmTime - elapsed);
            else if (health.Oxygenation < 25f)
                decompensation = Math.Max(decompensation, (25f - health.Oxygenation) / 25f);

            var heartRateTarget = health.IsHeartStopped
                ? 0f
                : Math.Clamp((health.RestingHeartRate + pulseVariation + sympathetic * 55f + effort * 45f
                    + recoveryLoad * 15f + health.ClinicalPulseDrive * 25f) * (1f - decompensation), 0f, 220f);
            var newHeartRate = MoveTowards(health.HeartRate, heartRateTarget, elapsed * 35f);
            if (Math.Abs(newHeartRate - health.HeartRate) > 0.1f)
            {
                health.HeartRate = newHeartRate;
                dirty = true;
            }

            // Cardiac output ≈ preload (volume) × rate; bradycardia crushes output, CPR substitutes in arrest.
            var cardiacFactor = Math.Clamp(health.HeartRate / Math.Max(1f, health.RestingHeartRate), 0f, 1.5f);
            if (health.HeartRate < 40f)
                cardiacFactor *= Math.Clamp(health.HeartRate / 40f, 0f, 1f);

            var pressurePerTone = health.IsHeartStopped ? 0f : health.BaselinePressure * bloodRatio * cardiacFactor
                * _organs.Function(uid, "Heart") * (1f - health.ClinicalPressureLoss) * (1f - dehydrationPressureLoss);
            var toneTarget = (1f + sympathetic * 0.3f) * (1f - decompensation * 0.85f);
            if (!health.IsHeartStopped && health.ClinicalVascularSupport > 0f)
            {
                // Taper medication against the pressure this circulation can sustain without it.
                var pressureDeficit = Math.Clamp((health.AdequatePressure + 15f - pressurePerTone * toneTarget) / 30f, 0f, 1f);
                toneTarget += health.ClinicalVascularSupport * pressureDeficit * (1f - decompensation);
            }
            health.VascularTone = MoveTowards(health.VascularTone, Math.Clamp(toneTarget, 0.15f, 1.9f), elapsed * 0.8f);

            var mapTarget = health.IsHeartStopped
                ? CompressionPressure(health, bloodRatio)
                : Math.Clamp(pressurePerTone * health.VascularTone, 0f, 150f);
            var newMap = MoveTowards(health.MeanArterialPressure, mapTarget, elapsed * 30f);
            if (Math.Abs(newMap - health.MeanArterialPressure) > 0.1f)
            {
                health.MeanArterialPressure = newMap;
                dirty = true;
            }

            var perfusion = Math.Clamp(health.MeanArterialPressure / Math.Max(1f, health.AdequatePressure), 0f, 1f);
            if (Math.Abs(perfusion - health.Perfusion) > 0.002f)
            {
                health.Perfusion = perfusion;
                dirty = true;
            }

            // Arrest: shock/trauma triggers plus bradyasystolic arrest from a failing rate.
            if (!health.IsHeartStopped &&
                (health.Shock >= health.ShockHeartStopThreshold ||
                 health.TraumaLoad >= health.InstantDeathTraumaThreshold ||
                 health.HeartRate <= health.BradyArrestHeartRate))
            {
                health.ArrestTrigger = health.Shock >= health.ShockHeartStopThreshold ? CardiacArrestTrigger.Shock
                    : health.TraumaLoad >= health.InstantDeathTraumaThreshold ? CardiacArrestTrigger.Trauma
                    : health.Oxygenation < 25 ? CardiacArrestTrigger.Hypoxia : CardiacArrestTrigger.Bradycardia;
                health.IsHeartStopped = true;
                health.PostShockRhythmTime = 0f;
                dirty = true;
            }

            // Running and the recovery period raise pressure in a healthy body.
            var exerciseAllowance = Math.Min(30f, 34f * (effort + 0.4f * recoveryLoad));
            var lowPressure = Math.Clamp((70f - health.MeanArterialPressure) / 30f, 0f, 1f);
            var highPressure = Math.Clamp((health.MeanArterialPressure - 112f - exerciseAllowance) / 30f, 0f, 1f);
            var pressureTarget = health.IsHeartStopped ? 0f : highPressure - lowPressure;
            var pressureStrain = MoveTowards(health.ArterialPressureStrain, pressureTarget, elapsed * 0.20f);
            if (health.ArterialPressureStrain != pressureStrain)
            {
                health.ArterialPressureStrain = pressureStrain;
                dirty = true;
            }

            // Oxygenation: actual atmos/lung exchange, airway integrity, circulating volume,
            // red-cell carrying capacity and perfusion all have to work at the same time.
            var lungCapacity = Math.Min(chestIntegrity, neckIntegrity) / Math.Max(0.1f, health.OxygenationModifier);
            var oxygenTarget = health.NeedsOxygen
                ? CirculatingOxygen(health, bloodRatio, lungCapacity, pulmonarySupply)
                : 100f;
            var oxygenRate = oxygenTarget < health.Oxygenation
                ? health.OxygenDesaturationRate
                : health.OxygenRecoveryRate;
            var newOxygen = MoveTowards(health.Oxygenation, oxygenTarget, elapsed * oxygenRate);
            if (Math.Abs(newOxygen - health.Oxygenation) > 0.05f)
            {
                health.Oxygenation = newOxygen;
                dirty = true;
            }

            // The respiratory centre first compensates with tachypnoea. In terminal hypoxia and with
            // severe brain injury that drive fails, producing slow/agonal respiration before arrest.
            var oxygenDeficit = health.NeedsOxygen
                ? Math.Clamp((100f - health.Oxygenation) / 100f, 0f, 1f)
                : 0f;
            var respiratoryTarget = health.NeedsOxygen
                ? health.RestingRespiratoryRate
                  + oxygenDeficit * 22f
                  + (health.HasPain ? health.Pain * 0.04f : 0f)
                  + (1f - Math.Clamp(lungCapacity, 0f, 1f)) * 8f
                  + (health.IsSuffocating ? 8f : 0f) + effort * 18f + recoveryLoad * 12f
                : 0f;
            if (health.Oxygenation < 20f)
                respiratoryTarget *= 0.35f + 0.65f * Math.Clamp(health.Oxygenation / 20f, 0f, 1f);
            if (health.BodyParts.TryGetValue(BodyPartSlot.Head, out var respiratoryBrain))
                respiratoryTarget *= Math.Clamp(respiratoryBrain.OrganFraction * 1.5f, 0.15f, 1f);
            if (health.IsHeartStopped)
                respiratoryTarget = 0f;
            respiratoryTarget *= 1f - health.RespiratoryDepression;
            if (ventilated)
                respiratoryTarget = Math.Max(respiratoryTarget, health.RestingRespiratoryRate);
            respiratoryTarget = Math.Clamp(respiratoryTarget, 0f, health.MaxRespiratoryRate);
            var newRespiratoryRate = MoveTowards(health.RespiratoryRate, respiratoryTarget, elapsed * 6f);
            if (Math.Abs(newRespiratoryRate - health.RespiratoryRate) > 0.05f)
            {
                health.RespiratoryRate = newRespiratoryRate;
                dirty = true;
            }

            // Prolonged severe hypoxia irreversibly damages brain tissue. Oxygen restoration stops
            // further loss but does not regenerate it; RestoreBrainIntegrity medicine remains needed.
            var severeHypoxia = health.NeedsOxygen && health.Oxygenation < health.SevereHypoxiaThreshold;
            var hypoxiaExposure = severeHypoxia
                ? health.HypoxiaExposure + elapsed
                : Math.Max(0f, health.HypoxiaExposure - elapsed * 0.5f);
            if (Math.Abs(hypoxiaExposure - health.HypoxiaExposure) > 0.01f)
            {
                health.HypoxiaExposure = hypoxiaExposure;
                dirty = true;
            }

            if (severeHypoxia &&
                health.HypoxiaExposure > health.HypoxicBrainDamageDelay &&
                health.BodyParts.TryGetValue(BodyPartSlot.Head, out var hypoxicBrain))
            {
                var severity = Math.Clamp(
                    (health.SevereHypoxiaThreshold - health.Oxygenation) /
                    Math.Max(1f, health.SevereHypoxiaThreshold),
                    0f,
                    1f);
                var damage = health.HypoxicBrainDamageRate * severity * elapsed;
                var newIntegrity = Math.Max(0f, hypoxicBrain.OrganIntegrity - damage);
                if (Math.Abs(newIntegrity - hypoxicBrain.OrganIntegrity) > 0.001f)
                {
                    hypoxicBrain.OrganIntegrity = newIntegrity;
                    foreach (var organ in _organs.Organs(uid))
                        if (Comp<Content.Shared.Body.OrganComponent>(organ).Category?.Id == "Brain")
                            _organs.Damage(organ, damage * 100f / Math.Max(1f, hypoxicBrain.MaxOrganIntegrity));
                    hypoxicBrain.IsDestroyed = hypoxicBrain.OrganIntegrity <= 0f || hypoxicBrain.MuscleIntegrity <= 0f;
                    dirty = true;
                }
            }

            var belowLethalOxygen = health.NeedsOxygen && health.Oxygenation <= health.OxygenDeathThreshold;
            var newTimeBelow = belowLethalOxygen ? health.TimeBelowLethalOxygen + elapsed : 0f;
            if (Math.Abs(newTimeBelow - health.TimeBelowLethalOxygen) > 0.01f)
            {
                health.TimeBelowLethalOxygen = newTimeBelow;
                dirty = true;
            }

            // Consciousness from cerebral perfusion (pressure × oxygen), minus pain/trauma insult.
            // Consciousness requires pressure, oxygen and viable brain tissue simultaneously.
            var brainFunction = health.BodyParts.TryGetValue(BodyPartSlot.Head, out var brain)
                ? _organs.Function(uid, "Brain", brain.OrganFraction)
                : 1f;
            var cerebral = health.Perfusion * (health.Oxygenation / 100f) * brainFunction;
            var pressureConsciousnessLoss = health.ArterialPressureStrain < 0f
                ? -health.ArterialPressureStrain * 20f : health.ArterialPressureStrain * 15f;
            var consciousnessTarget = Math.Clamp(cerebral * 100f - health.Shock * 0.2f - pressureConsciousnessLoss -
                Math.Max(0, health.TraumaLoad - health.CriticalTraumaThreshold), 0, 100);
            consciousnessTarget *= 1f - health.Sedation;
            var newConsciousness = MoveTowards(health.Consciousness, consciousnessTarget, elapsed * 8f);
            if (Math.Abs(newConsciousness - health.Consciousness) > 0.05f)
            {
                health.Consciousness = newConsciousness;
                dirty = true;
            }

            // Hysteresis: pass out at <=20, but must recover past 26 to wake — stops flicker at the edge.
            var wakeThreshold = health.IsUnconscious ? 26f : 20f;
            var unconscious = health.Consciousness <= wakeThreshold || health.Shock >= health.ShockUnconsciousThreshold;
            if (health.IsUnconscious != unconscious)
            {
                var wasUnconscious = health.IsUnconscious;
                health.IsUnconscious = unconscious;
                dirty = true;

                if (!wasUnconscious && unconscious)
                    NotifyUnconscious(uid, health);
                else if (wasUnconscious && !unconscious)
                    _popup.PopupEntity(Loc.GetString("advanced-health-consciousness-returned"), uid, uid);
            }

            if (health.IsHeartStopped)
            {
                health.TimeSinceHeartStopped += elapsed * (1f - 0.65f * health.CprSupport);
                dirty = true;
            }
            else if (health.TimeSinceHeartStopped > 0f)
            {
                health.TimeSinceHeartStopped = 0f;
                dirty = true;
            }

            // Contamination is a wound risk, not a diagnosed systemic infection. Disease systems
            // may set InfectionLoad explicitly; an open gunshot no longer fabricates a disease.
            var immuneDelta = health.InfectionLoad > 1f
                ? -health.InfectionLoad * 0.01f * elapsed
                : health.ImmuneRegen * elapsed;
            var newImmune = Math.Clamp(health.ImmuneDefense + immuneDelta, 0f, 100f * (1f - (nutrition?.Malnutrition ?? 0f) * 0.4f));
            if (Math.Abs(newImmune - health.ImmuneDefense) > 0.02f)
            {
                health.ImmuneDefense = newImmune;
                dirty = true;
            }

            // AdvancedHealth is authoritative: drive the mob state and mirror the vanilla bloodstream.
            _exertion.PublishHeartRate(uid, health.HeartRate);
            _healthStatus.RefreshConditionAlert((uid, health), elapsed);
            UpdateMobState(uid, health);
            SyncBloodstream(uid, health, bloodRatio);

            _functions.Refresh((uid, health));
            if (dirty)
                Dirty(uid, health);
        }
    }

    /// <summary>Crit at/under 50% blood (or unconscious/hypoxic/arrested); death on lethal conditions.</summary>
    private void UpdateMobState(EntityUid uid, AdvancedHealthComponent health)
    {
        if (!TryComp<MobStateComponent>(uid, out var mobState))
            return;
        var desired = SharedMedicalConditionSystem.GetMobState(health, mobState.CurrentState);
        if (mobState.CurrentState != desired)
            _mobState.ChangeMobState(uid, desired, mobState);
    }

    private bool AdvancePostmortemBleeding(EntityUid uid, AdvancedHealthComponent health, float elapsed)
    {
        if (!health.HasBlood || health.BloodVolume <= 0f)
            return false;

        var lossRate = health.BodyParts.Values.Sum(part => health.GetBloodLossRate(part, postmortem: true));
        var remaining = Math.Max(0f, health.BloodVolume - lossRate * elapsed);
        if (remaining >= health.BloodVolume)
            return false;

        health.BloodVolume = remaining;
        SyncBloodstream(uid, health, remaining / Math.Max(1f, health.MaxBloodVolume));
        return true;
    }

    private bool AdvancePostmortemSupport(EntityUid uid, AdvancedHealthComponent health, float elapsed)
    {
        var previous = (health.MeanArterialPressure, health.Perfusion, health.RespiratoryRate,
            health.Oxygenation, health.IsSuffocating);
        var ventilationChanged = AdvanceManualVentilation(uid, health, elapsed);
        var compressionChanged = AdvanceCompressionSupport(health, elapsed);
        var bloodRatio = health.HasBlood ? health.BloodVolume / Math.Max(1f, health.MaxBloodVolume) : 1f;

        // External support can provide a little pressure and oxygen during arrest. The pulse stays absent.
        health.MeanArterialPressure = CompressionPressure(health, bloodRatio);
        health.Perfusion = Math.Clamp(health.MeanArterialPressure / Math.Max(1f, health.AdequatePressure), 0f, 1f);
        if (health.IsManuallyVentilated)
        {
            health.IsSuffocating = false;
            health.RespiratoryRate = Math.Clamp(health.RestingRespiratoryRate, 0f, health.MaxRespiratoryRate);
            var lungs = health.PulmonaryFunction * (1f - health.ClinicalLungImpairment);
            var airway = health.BodyParts[BodyPartSlot.Neck].OrganFraction;
            var lungCapacity = Math.Min(lungs, airway) / Math.Max(0.1f, health.OxygenationModifier);
            var target = CirculatingOxygen(health, bloodRatio, lungCapacity, 1f);
            var rate = target < health.Oxygenation ? health.OxygenDesaturationRate : health.OxygenRecoveryRate;
            health.Oxygenation = health.Perfusion > 0f ? MoveTowards(health.Oxygenation, target, elapsed * rate) : 0f;
        }
        else
        {
            health.RespiratoryRate = 0f;
            health.Oxygenation = 0f;
        }

        return ventilationChanged || compressionChanged || previous != (health.MeanArterialPressure,
            health.Perfusion, health.RespiratoryRate, health.Oxygenation, health.IsSuffocating);
    }

    private bool AdvanceManualVentilation(EntityUid uid, AdvancedHealthComponent health, float elapsed)
    {
        if (health.ManualVentilationTime > 0f)
            health.ManualVentilationTime = Math.Max(0f, health.ManualVentilationTime - elapsed);
        var ventilated = health.ManualVentilationTime > 0f && health.HasViableVentilationAirway
            && _respiration.HasManualVentilationGas(uid);
        if (health.IsManuallyVentilated == ventilated)
            return false;

        health.IsManuallyVentilated = ventilated;
        return true;
    }

    private static bool AdvanceCompressionSupport(AdvancedHealthComponent health, float elapsed)
    {
        if (health.CprSupport <= 0f)
            return false;

        health.CprSupport = health.IsHeartStopped ? Math.Max(0f, health.CprSupport - elapsed * 0.22f) : 0f;
        return true;
    }

    private static float CompressionPressure(AdvancedHealthComponent health, float bloodRatio)
        => health.BaselinePressure * 0.30f * health.CprSupport * Math.Clamp(bloodRatio, 0f, 1f);

    private static float CirculatingOxygen(AdvancedHealthComponent health, float bloodRatio, float lungCapacity, float pulmonarySupply)
    {
        var deliverable = Math.Clamp(health.Perfusion * 1.3f, 0f, 1f);
        var carrying = Math.Clamp(health.OxygenCarryingCapacity, 0f, 1f);
        // Low blood volume directly starves oxygen delivery: full above ~65%, gone near 15%.
        var volumeFactor = health.HasBlood ? Math.Clamp((bloodRatio - 0.15f) / 0.5f, 0f, 1f) : 1f;
        var respiratoryDepression = health.RespiratoryDepression * (health.IsManuallyVentilated ? 0.3f : 1f);
        return Math.Clamp(pulmonarySupply * lungCapacity * (1f - respiratoryDepression)
            * Math.Min(deliverable, volumeFactor) * carrying * 100f, 0f, 100f);
    }

    /// <summary>Keeps the vanilla bloodstream level in step with AdvancedHealth so all readers agree.</summary>
    private void SyncBloodstream(EntityUid uid, AdvancedHealthComponent health, float bloodRatio)
    {
        if (!health.HasBlood || !TryComp<BloodstreamComponent>(uid, out var bloodstream))
            return;

        // AdvancedHealth owns bleeding — cancel the vanilla bleed so it can't drain blood in parallel.
        if (bloodstream.BleedAmount > 0f)
            _bloodstream.TryModifyBleedAmount((uid, bloodstream), -bloodstream.BleedAmount);

        var current = _bloodstream.GetBloodLevel((uid, bloodstream));
        var delta = Math.Clamp(bloodRatio, 0f, 1f) - current;
        if (Math.Abs(delta) < 0.01f && (bloodRatio > 0f || current <= 0f))
            return;

        var reference = (float) bloodstream.BloodReferenceSolution.Volume;
        if (reference <= 0f)
            return;

        _bloodstream.TryModifyBloodLevel((uid, bloodstream), FixedPoint2.New(reference * delta));
    }

    private static bool NeedsSimulation(AdvancedHealthComponent health)
    {
        if (health.ClinicalPain > 0 || health.ClinicalShock > 0 || health.ClinicalLungImpairment > 0
            || health.ClinicalPressureLoss > 0 || health.ClinicalFever > 0 || health.Analgesia > 0
            || health.Sedation > 0 || health.RespiratoryDepression > 0 || health.ClinicalPulseDrive != 0
            || health.ClinicalVascularSupport > 0f
            || Math.Abs(health.BloodGlucose - 5f) > 0.01f) return true;
        if (health.HasOrganDysfunction) return true;
        if (health.TraumaLoad > 0.1f || health.Pain > 0.5f || health.Shock > 0.5f
            || health.ToxinLoad > 0.1f || health.RadiationLoad > 0.1f)
            return true;
        if (health.IsHeartStopped || health.IsUnconscious || health.IsInAgonalState)
            return true;
        if (health.IsSuffocating || health.IsManuallyVentilated || health.HypoxiaExposure > 0.01f)
            return true;
        if (health.TransfusionReaction > 0) return true;
        if (health.HasBlood && health.BloodVolume < health.MaxBloodVolume - 1f)
            return true;
        if (health.Oxygenation < 99.5f || health.Consciousness < 99.5f)
            return true;
        if (Math.Abs(health.RespiratoryRate - (health.NeedsOxygen ? health.RestingRespiratoryRate : 0f)) > 0.1f)
            return true;
        // Keep ticking until the cardiovascular loop settles back to rest.
        if (Math.Abs(health.HeartRate - health.RestingHeartRate) > 5.1f)
            return true;
        if (health.Perfusion < 0.995f || health.ArterialPressureStrain != 0f
            || Math.Abs(health.MeanArterialPressure - health.BaselinePressure) > 8f)
            return true;
        if (health.AdrenalineDrive > 0f || health.CprSupport > 0f || health.PostShockRhythmTime > 0f)
            return true;
        if (health.InfectionLoad > 0.5f || health.ImmuneDefense < 99.5f)
            return true;

        foreach (var part in health.BodyParts.Values)
        {
            if (part.Wounds.Count > 0 || part.IsBleeding || part.LocalAnesthesia > 0f || part.IsSurgicalOpen)
                return true;
        }

        return false;
    }

    private static float MoveTowards(float current, float target, float delta)
        => current < target ? Math.Min(current + delta, target) : Math.Max(current - delta, target);

    private void NotifyUnconscious(EntityUid uid, AdvancedHealthComponent health)
    {
        var consciousness = (int) MathF.Round(health.Consciousness);
        var shock = (int) MathF.Round(health.Shock);
        var threshold = (int) MathF.Round(health.ShockUnconsciousThreshold);

        var msgKey = health.Consciousness <= 20 && health.Shock >= health.ShockUnconsciousThreshold
            ? "advanced-health-unconscious-both"
            : health.Shock >= health.ShockUnconsciousThreshold
                ? "advanced-health-unconscious-shock"
                : "advanced-health-unconscious-consciousness";

        _popup.PopupEntity(
            Loc.GetString(msgKey, ("consciousness", consciousness), ("shock", shock), ("threshold", threshold)),
            uid,
            uid,
            PopupType.LargeCaution);
    }
}

public sealed class AimTargetSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly MovementSpeedModifierSystem _movement = default!;

    public override void Initialize()
    {
        SubscribeNetworkEvent<AdvancedHealthSetAimTargetEvent>(OnSetAimTarget);
        SubscribeLocalEvent<AimTargetComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshSpeed);
    }

    private const float AimSwitchCooldown = 1f;

    private void OnSetAimTarget(AdvancedHealthSetAimTargetEvent ev, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user || !TryComp<AimTargetComponent>(user, out var aim))
            return;

        if (!Enum.IsDefined(ev.Target) || !Enum.IsDefined(ev.Organ)
            || ev.Organ != SurgicalOrganTarget.None && AdvancedOrganAnatomy.Region(ev.Organ.ToString()) != ev.Target.ToSlot())
            return;

        var now = (float) _timing.CurTime.TotalSeconds;
        if (aim.LastTargetChangeTime > 0f && now - aim.LastTargetChangeTime < AimSwitchCooldown)
        {
            _popup.PopupEntity(Loc.GetString("advanced-health-aim-too-fast"), user, user);
            return;
        }

        aim.CurrentTarget = ev.Target;
        aim.SurgicalOrgan = ev.Organ;
        aim.AdvancedTargetingEnabled = ev.Target != BodyPartTarget.Auto;
        aim.LastTargetChangeTime = now;

        Dirty(user, aim);
        _movement.RefreshMovementSpeedModifiers(user);

        var targetName = ev.Organ == SurgicalOrganTarget.None
            ? Loc.GetString($"advanced-health-part-{ev.Target.ToString().ToLowerInvariant()}")
            : Loc.GetString($"organ-transplant-target-{ev.Organ.ToString().ToLowerInvariant()}");
        _popup.PopupEntity(Loc.GetString("advanced-health-target-selected", ("part", targetName)), user, user);
    }

    private void OnRefreshSpeed(EntityUid uid, AimTargetComponent aim, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (!aim.AdvancedTargetingEnabled)
            return;

        var slot = aim.CurrentTarget.ToSlot();
        if (slot is BodyPartSlot.Head or BodyPartSlot.Neck)
            args.ModifySpeed(aim.VitalAimSlowModifier, aim.VitalAimSlowModifier);
    }

    public static int GetDefaultPenalty(BodyPartSlot slot) => slot switch
    {
        BodyPartSlot.Chest => 0, BodyPartSlot.Abdomen => -12, BodyPartSlot.Pelvis => -18,
        BodyPartSlot.Head => -48, BodyPartSlot.Neck => -62,
        BodyPartSlot.LeftUpperArm or BodyPartSlot.RightUpperArm => -28,
        BodyPartSlot.LeftForearm or BodyPartSlot.RightForearm => -38,
        BodyPartSlot.LeftHand or BodyPartSlot.RightHand => -55,
        BodyPartSlot.LeftThigh or BodyPartSlot.RightThigh => -22,
        BodyPartSlot.LeftShin or BodyPartSlot.RightShin => -34,
        _ => -50,
    };
}

public sealed class AdvancedTreatmentSystem : EntitySystem
{
    [Dependency] private readonly Content.Shared.ActionBlocker.ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private readonly SharedMedicalConditionSystem _functions = default!;
    [Dependency] private readonly SharedDoAfterSystem _doAfter = default!;
    [Dependency] private readonly SharedStackSystem _stacks = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedInteractionSystem _interaction = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<AdvancedTreatmentComponent, AfterInteractEvent>(OnInteract);
        SubscribeLocalEvent<AdvancedTreatmentComponent, UseInHandEvent>(OnUseInHand);
        SubscribeLocalEvent<AdvancedBandageRollComponent, ExaminedEvent>(OnBandageExamined);
        SubscribeLocalEvent<AdvancedWoundIrrigationComponent, ExaminedEvent>(OnIrrigationExamined);
        SubscribeLocalEvent<AdvancedTreatmentComponent, AdvancedTreatmentDoAfterEvent>(OnDoAfter);
        SubscribeLocalEvent<AdvancedHealthComponent, AdvancedTargetedTreatmentDoAfterEvent>(OnTargetedDoAfter);
        SubscribeLocalEvent<AdvancedHealthComponent, GetVerbsEvent<Verb>>(OnTreatmentVerbs);
        SubscribeNetworkEvent<AdvancedHealthTreatmentCompleteEvent>(OnTreatmentComplete);
        SubscribeNetworkEvent<AdvancedHealthTransfusionEvent>(OnTransfusion);
        SubscribeNetworkEvent<AdvancedHealthUseItemOnPartEvent>(OnUseItemOnPart);
        SubscribeNetworkEvent<AdvancedHealthRemoveDressingEvent>(OnRemoveDressing);
        SubscribeLocalEvent<AfterInteractEvent>(OnAnyItemInteract);
    }

    private void OnTransfusion(AdvancedHealthTransfusionEvent ev, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user)
            return;

        EntityManager.System<AdvancedBloodSystem>().BeginTransfusion(user, GetEntity(ev.Pack), GetEntity(ev.Target));
    }

    private void OnBandageExamined(Entity<AdvancedBandageRollComponent> ent, ref ExaminedEvent args)
    {
        args.PushMarkup(Loc.GetString("advanced-health-bandage-durability",
            ("percent", (int) MathF.Round(ent.Comp.Durability))));
    }

    private void OnIrrigationExamined(Entity<AdvancedWoundIrrigationComponent> ent, ref ExaminedEvent args)
    {
        args.PushMarkup(Loc.GetString("advanced-health-irrigation-reserve", ("percent", ent.Comp.SolutionPercent)));
    }

    private void OnRemoveDressing(AdvancedHealthRemoveDressingEvent ev, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is { } user && TryGetEntity(ev.Target, out var target))
            BeginBandageRemoval(user, target.Value, ev.Slot);
    }

    private void OnTreatmentVerbs(Entity<AdvancedHealthComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        EntityManager.System<AdvancedCprSystem>().AddVerb(ent, ref args);
        EntityManager.System<IntegratedMedipenSystem>().AddAssistVerb(ent, ref args);
        if (!args.CanAccess || !args.CanInteract || !HasFreeTreatmentHand(args.User))
            return;

        var user = args.User;
        foreach (var (slot, part) in ent.Comp.BodyParts)
        {
            if (!part.HasBandage)
                continue;

            args.Verbs.Add(new Verb
            {
                Text = Loc.GetString(part.IsBandageDirty ? "advanced-health-remove-dirty-bandage" : "advanced-health-remove-bandage",
                    ("part", Loc.GetString($"advanced-health-part-{slot.ToString().ToLowerInvariant()}"))),
                Act = () => BeginBandageRemoval(user, ent, slot),
            });
        }
    }

    private bool BeginBandageRemoval(EntityUid user, EntityUid target, BodyPartSlot slot)
    {
        if (!TryComp<AdvancedHealthComponent>(target, out var health) || !CanRemoveBandage(user, (target, health), slot))
            return false;

        return _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, 2f,
            new AdvancedTargetedTreatmentDoAfterEvent { Slot = slot, Treatment = AdvancedTreatmentType.BandageRemoval },
            target, target: target)
        {
            NeedHand = true,
            BreakOnMove = true,
            BreakOnDamage = true,
        });
    }

    private bool CanRemoveBandage(EntityUid user, Entity<AdvancedHealthComponent> target, BodyPartSlot slot)
        => HasFreeTreatmentHand(user) && _actionBlocker.CanInteract(user, target)
            && (user == target.Owner || _interaction.InRangeUnobstructed(user, target.Owner))
            && target.Comp.BodyParts.TryGetValue(slot, out var part) && part.HasBandage;

    private bool HasFreeTreatmentHand(EntityUid user)
        => _actionBlocker.CanConsciouslyPerformAction(user) && _hands.EnumerateHands(user)
            .Any(hand => _hands.GetHeldItem(user, hand) == null && _functions.CanUseHand(user, hand));

    private static bool IsFirstAid(AdvancedTreatmentType treatment) => treatment is AdvancedTreatmentType.Bandage
        or AdvancedTreatmentType.PressureBandage or AdvancedTreatmentType.Tourniquet or AdvancedTreatmentType.Splint
        or AdvancedTreatmentType.BruiseCare or AdvancedTreatmentType.BurnCare or AdvancedTreatmentType.Suture
        or AdvancedTreatmentType.Hemostatic or AdvancedTreatmentType.WoundCleaning;

    private void OnUseInHand(Entity<AdvancedTreatmentComponent> ent, ref UseInHandEvent args)
    {
        if (args.Handled || !IsFirstAid(ent.Comp.Treatment) || !TryComp<AdvancedHealthComponent>(args.User, out var health))
            return;

        var slot = SelectTreatmentSlot(args.User, health, ent.Comp.Treatment);
        args.Handled = UseItemOnPart(args.User, args.User, ent, slot);
    }

    private void OnInteract(Entity<AdvancedTreatmentComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target ||
            !TryComp<AdvancedHealthComponent>(target, out var health))
            return;

        var slot = IsFirstAid(ent.Comp.Treatment) || ent.Comp.Treatment == AdvancedTreatmentType.LocalAnesthesia
            ? SelectTreatmentSlot(args.User, health, ent.Comp.Treatment)
            : TryComp<AimTargetComponent>(args.User, out var aim) && aim.CurrentTarget != BodyPartTarget.Auto
                ? aim.CurrentTarget.ToSlot() : BodyPartSlot.Chest;
        args.Handled = UseItemOnPart(args.User, target, ent, slot);
    }

    private void OnAnyItemInteract(AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target
            || HasComp<AdvancedTreatmentComponent>(args.Used) || HasComp<Content.Shared.Chemistry.Components.InjectorComponent>(args.Used)
            || !HasComp<AdvancedHealthComponent>(target)) return;
        var slot = TryComp<AimTargetComponent>(args.User, out var aim) && aim.CurrentTarget != BodyPartTarget.Auto
            ? aim.CurrentTarget.ToSlot() : BodyPartSlot.Chest;
        args.Handled = UseItemOnPart(args.User, target, args.Used, slot);
    }

    private void OnUseItemOnPart(AdvancedHealthUseItemOnPartEvent ev, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user) return;
        UseItemOnPart(user, GetEntity(ev.Target), GetEntity(ev.Tool), ev.Slot);
    }

    private bool UseItemOnPart(EntityUid user, EntityUid target, EntityUid tool, BodyPartSlot slot)
    {
        if (!Exists(target) || !Exists(tool) || !_hands.IsHolding(user, tool) || !CanTreat(user, tool)
            || !_actionBlocker.CanInteract(user, target) || user != target && !_interaction.InRangeUnobstructed(user, target)
            || !TryComp<AdvancedHealthComponent>(target, out var health) || !health.BodyParts.TryGetValue(slot, out var part)) return false;
        if (!CheckIrrigationReserve(tool, user, target, out _))
            return true;
        if (EntityManager.System<AdvancedOrganTransplantSystem>().TryUseTool(user, (target, health), tool, slot))
            return true;
        if (HasComp<Content.Shared.Chemistry.Components.InjectorComponent>(tool))
        {
            if (EntityManager.System<HardFullstackArmorSystem>().TryBlockNeedle(user, target, slot))
                return true;
            var injectors = EntityManager.System<InjectorSystem>();
            if (!injectors.TryGetInjectionVolume(tool, out _))
                return injectors.TryStartTreatmentBloodDraw(tool, user, target, slot);
            if (!AdvancedTreatmentRules.IsNeeded(part, AdvancedTreatmentType.Injection) || !TryComp<ActorComponent>(user, out var actor)) return false;
            RaiseNetworkEvent(new AdvancedHealthOpenTreatmentEvent(GetNetEntity(target), GetNetEntity(tool), slot), Filter.SinglePlayer(actor.PlayerSession));
            return true;
        }
        foreach (var treatment in Enum.GetValues<AdvancedTreatmentType>())
        {
            if (treatment == AdvancedTreatmentType.Injection || !MatchesTreatmentItem(tool, treatment))
                continue;
            if (part.IsBandageDirty && treatment is (AdvancedTreatmentType.Bandage or AdvancedTreatmentType.PressureBandage))
            {
                _popup.PopupEntity(Loc.GetString("advanced-health-remove-dirty-dressing-first"), target, user);
                return true;
            }
            if (!AdvancedTreatmentRules.IsNeeded(part, treatment, health.IsUnderGeneralAnesthesia))
            {
                if (treatment == AdvancedTreatmentType.LocalAnesthesia)
                {
                    var message = part.LocalAnesthesia > 0f || health.IsUnderGeneralAnesthesia
                        ? "advanced-health-local-anesthesia-already-active" : "advanced-health-local-anesthesia-no-indication";
                    _popup.PopupEntity(Loc.GetString(message), target, user);
                    return true;
                }
                var firstAidHint = treatment switch
                {
                    AdvancedTreatmentType.Suture => AdvancedTreatmentRules.GetSutureBlocker(part),
                    AdvancedTreatmentType.BruiseCare => "advanced-health-bruise-care-no-wound",
                    AdvancedTreatmentType.BurnCare when part.IsDestroyed => "advanced-health-burn-care-destroyed",
                    AdvancedTreatmentType.BurnCare when part.Wounds.Any(wound => wound.Type == WoundType.Burn && wound.IsDirty)
                        => "advanced-health-burn-care-clean-first",
                    AdvancedTreatmentType.BurnCare => "advanced-health-burn-care-no-wound",
                    _ => null,
                };
                if (firstAidHint != null)
                {
                    _popup.PopupEntity(Loc.GetString(firstAidHint), target, user);
                    return true;
                }
                continue;
            }
            if (AdvancedTreatmentRules.IsOperative(treatment) && !CheckSurgicalPosition(user, (target, health)))
                return false;
            if (treatment is AdvancedTreatmentType.Hemostatic or AdvancedTreatmentType.BloodTest
                or AdvancedTreatmentType.BruiseCare or AdvancedTreatmentType.BurnCare)
                return BeginTargetedTreatment(target, user, tool, slot, treatment,
                    TryComp<AdvancedTreatmentComponent>(tool, out var timedTool) ? timedTool.Effectiveness : 1f);
            if (TryComp<ActorComponent>(user, out var actor))
            {
                RaiseNetworkEvent(new AdvancedHealthOpenTreatmentEvent(GetNetEntity(target), GetNetEntity(tool), slot, treatment), Filter.SinglePlayer(actor.PlayerSession));
                return true;
            }
            return BeginTargetedTreatment(target, user, tool, slot, treatment, 1);
        }

        if (HasComp<SurgicalInstrumentComponent>(tool))
            _popup.PopupEntity(Loc.GetString("surgery-target-unready"), target, user);
        return false;
    }

    private bool CheckIrrigationReserve(EntityUid tool, EntityUid user, EntityUid target, out AdvancedWoundIrrigationComponent? irrigation)
    {
        if (!TryComp(tool, out irrigation) || irrigation.SolutionPercent >= AdvancedWoundIrrigationComponent.PercentPerTreatment)
            return true;

        _popup.PopupEntity(Loc.GetString("advanced-health-irrigation-insufficient"), target, user);
        return false;
    }

    private bool BeginTargetedTreatment(EntityUid target, EntityUid user, EntityUid tool,
        BodyPartSlot slot, AdvancedTreatmentType treatment, float effectiveness)
    {
        if (treatment == AdvancedTreatmentType.BloodTest && !EntityManager.System<AdvancedBloodSystem>().CanSample(target, user))
            return false;
        if (!TryComp<AdvancedHealthComponent>(target, out var health)
            || !health.BodyParts.TryGetValue(slot, out var part) || !AdvancedTreatmentRules.IsNeeded(part, treatment, health.IsUnderGeneralAnesthesia)
            || !CanTreat(user, tool) || !_actionBlocker.CanInteract(user, target)
            || !MatchesTreatmentItem(tool, treatment) || user != target && !_interaction.InRangeUnobstructed(user, target))
            return false;
        if (treatment == AdvancedTreatmentType.WoundCleaning && !CheckIrrigationReserve(tool, user, target, out _))
            return false;
        var operative = AdvancedTreatmentRules.IsOperative(treatment);
        if (operative && !CheckSurgicalPosition(user, (target, health)))
            return false;
        var delay = GetTreatmentDelay(tool, treatment);
        if (operative)
        {
            delay *= EntityManager.System<SharedSurgicalPositionSystem>().OperationDelayMultiplier(target);
            if (part.IsSurgicallyRetracted)
                delay *= 0.75f;
        }
        return _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user,
            delay, new AdvancedTargetedTreatmentDoAfterEvent
            {
                Slot = slot, Treatment = treatment, Effectiveness = effectiveness,
            }, target, target: target, used: tool)
        {
            NeedHand = true,
            BreakOnMove = true,
            BreakOnDamage = true,
            WorkClass = PhysicalWorkClass.Medium,
            WorkingHands = 1,
        });
    }

    private bool CheckSurgicalPosition(EntityUid user, Entity<AdvancedHealthComponent> patient)
    {
        if (EntityManager.System<SharedSurgicalPositionSystem>().CanOperateOn(patient, user))
            return true;

        _popup.PopupEntity(Loc.GetString(user == patient.Owner
            ? "advanced-health-surgery-needs-operator" : "advanced-health-surgery-patient-position"), patient, user);
        return false;
    }

    private void OnDoAfter(Entity<AdvancedTreatmentComponent> ent, ref AdvancedTreatmentDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || args.Target is not { } target ||
            !TryComp<AdvancedHealthComponent>(target, out var health))
            return;

        var slot = SelectTreatmentSlot(args.User, health, ent.Comp.Treatment);
        if (!TryApply(ent, (target, health), slot, args.User))
            return;
        args.Handled = true;
    }

    private void OnTargetedDoAfter(Entity<AdvancedHealthComponent> ent,
        ref AdvancedTargetedTreatmentDoAfterEvent args)
    {
        if (args.Handled || args.Target != ent.Owner)
            return;
        if (args.Cancelled)
        {
            if (args.Treatment == AdvancedTreatmentType.LocalAnesthesia)
                _popup.PopupEntity(Loc.GetString("advanced-health-local-anesthesia-interrupted"), ent, args.User);
            else if (args.Treatment == AdvancedTreatmentType.MicrobiologyTest)
                _popup.PopupEntity(Loc.GetString("advanced-health-microbiology-interrupted"), ent, args.User);
            return;
        }

        if (args.Treatment == AdvancedTreatmentType.BandageRemoval)
        {
            if (!CanRemoveBandage(args.User, ent, args.Slot))
                return;

            var part = ent.Comp.BodyParts[args.Slot];
            var removed = part.IsBandageDirty ? part.BandageMaterial switch
            {
                DressingMaterial.Pressure => "AdvancedDirtyPressureDressing",
                DressingMaterial.Cloth => "AdvancedDirtyClothDressing",
                DressingMaterial.Silk => "AdvancedDirtySilkDressing",
                _ => "AdvancedDirtyGauzeDressing",
            } : "AdvancedUsedDressing";
            foreach (var wound in part.Wounds.Where(wound => wound.IsBandaged))
                wound.RemoveBandage();

            part.RefreshBandageState();
            SpawnNextToOrDrop(removed, ent);
            part.IsBleeding = part.Wounds.Any(wound => wound.ExternalBleedingRate + wound.InternalBleedingRate > 0.01f);
            Dirty(ent);
            _functions.Refresh((ent.Owner, ent.Comp));
            _popup.PopupEntity(Loc.GetString("advanced-health-bandage-removed"), ent, args.User);
            args.Handled = true;
            return;
        }

        if (args.Used is not { } tool || !Exists(tool) || !_hands.IsHolding(args.User, tool)
            || !MatchesTreatmentItem(tool, args.Treatment))
            return;

        if (TryApplyTreatment(ent.Owner, args.User, tool, args.Slot, args.Treatment, args.Effectiveness, false))
            args.Handled = true;
    }

    private void OnTreatmentComplete(AdvancedHealthTreatmentCompleteEvent ev, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user)
            return;

        if (!float.IsFinite(ev.Quality))
            return;

        if (ev.Quality < 0.35f)
        {
            _popup.PopupEntity(Loc.GetString("advanced-health-minigame-fail-generic"), user, user);
            return;
        }

        var target = GetEntity(ev.Target);
        if (!Exists(target) || !TryComp<AdvancedHealthComponent>(target, out var health))
            return;

        if (ev.Treatment is AdvancedTreatmentType.OrganExtraction or AdvancedTreatmentType.OrganImplantation)
        {
            EntityManager.System<AdvancedOrganTransplantSystem>().CompleteMinigame(user, (target, health), ev);
            return;
        }

        if (user != target && !_interaction.InRangeUnobstructed(user, target))
        {
            _popup.PopupEntity(Loc.GetString("advanced-health-treatment-too-far"), target, user);
            return;
        }

        if (ev.Treatment == AdvancedTreatmentType.Tourniquet && !ev.Slot.IsLimb())
        {
            _popup.PopupEntity(Loc.GetString("advanced-health-treatment-tourniquet-invalid"), target, user);
            return;
        }

        EntityUid? tool = ev.Tool != null ? GetEntity(ev.Tool.Value) : null;
        if (tool != null && !Exists(tool.Value))
        {
            _popup.PopupEntity(Loc.GetString("advanced-health-treatment-no-item"), target, user);
            return;
        }

        if (!CanTreat(user, tool) || !_actionBlocker.CanInteract(user, target))
            return;

        if (tool != null)
        {
            if (!_hands.IsHolding(user, tool.Value) || !MatchesTreatmentItem(tool.Value, ev.Treatment))
            {
                _popup.PopupEntity(Loc.GetString("advanced-health-treatment-no-item"), target, user);
                return;
            }
        }
        else if (ev.Treatment != AdvancedTreatmentType.ForeignBodyRemoval)
        {
            _popup.PopupEntity(Loc.GetString("advanced-health-treatment-no-item"), target, user);
            return;
        }

        if (!health.BodyParts.TryGetValue(ev.Slot, out var part) || !AdvancedTreatmentRules.IsNeeded(part, ev.Treatment, health.IsUnderGeneralAnesthesia))
        {
            _popup.PopupEntity(Loc.GetString("advanced-health-treatment-not-needed"), target, user);
            return;
        }

        // Bandaging is durability-based, not quality-based: apply exactly the number of 1% segments the
        // player wound on in the minigame.
        if (ev.Treatment is AdvancedTreatmentType.Bandage or AdvancedTreatmentType.PressureBandage)
        {
            ApplyBandageSegments(target, user, tool, ev.Slot, part, ev.Treatment, ev.Segments);
            return;
        }

        if (ev.Treatment == AdvancedTreatmentType.Injection)
        {
            // Syringe doses are transferred continuously by AdvancedSyringeInjectionSystem.
            return;
        }

        if (ev.Treatment is AdvancedTreatmentType.Hemostatic or AdvancedTreatmentType.BloodTest
            or AdvancedTreatmentType.BruiseCare or AdvancedTreatmentType.BurnCare)
            return;

        var baseEffectiveness = tool != null && TryComp<AdvancedTreatmentComponent>(tool.Value, out var advanced)
            ? advanced.Effectiveness
            : ev.Treatment == AdvancedTreatmentType.ForeignBodyRemoval ? 0.55f : 1f;

        var effectiveness = baseEffectiveness * Math.Clamp(ev.Quality, 0.35f, 1f);
        // New clinical procedures always complete a server-timed, interruptible action. A client
        // claiming a perfect minigame cannot instantly perform or repeat an operation.
        if (ev.Treatment >= AdvancedTreatmentType.WoundCleaning)
        {
            if (tool is { } held)
                BeginTargetedTreatment(target, user, held, ev.Slot, ev.Treatment, effectiveness);
            return;
        }
        TryApplyTreatment(target, user, tool ?? EntityUid.Invalid, ev.Slot, ev.Treatment, effectiveness);
    }

    /// <summary>
    /// Winds a bandage on: each 1% segment removes 0.004 L/min of external bleeding and spends 1% of the
    /// roll. Clamped to the roll's remaining durability and to the wound's actual bleeding. The roll is
    /// consumed when depleted. Pressure dressings stop more bleeding per segment.
    /// </summary>
    private bool ApplyBandageSegments(EntityUid target, EntityUid user, EntityUid? tool, BodyPartSlot slot,
        BodyPartState part, AdvancedTreatmentType treatment, int requestedSegments, bool chargeCompletedWork = true)
    {
        if (tool is not { } toolUid || !TryComp<AdvancedBandageRollComponent>(toolUid, out var roll))
        {
            _popup.PopupEntity(Loc.GetString("advanced-health-treatment-no-item"), target, user);
            return false;
        }

        if (!TryComp<AdvancedHealthComponent>(target, out var health))
            return false;

        if (part.IsBandageDirty)
        {
            _popup.PopupEntity(Loc.GetString("advanced-health-remove-dirty-dressing-first"), target, user);
            return false;
        }

        var perSegment = roll.GetBleedPerPercent(treatment) / 0.06f;

        var bleedMls = part.Wounds.Sum(w => w.ExternalBleedingRate);
        var bleedSegs = (int) MathF.Ceiling(bleedMls / perSegment - 0.0001f);
        var available = (int) MathF.Floor(roll.Durability);
        var segments = Math.Clamp(requestedSegments, 0, Math.Max(0, Math.Min(available, bleedSegs)));

        if (segments <= 0)
        {
            _popup.PopupEntity(Loc.GetString("advanced-health-treatment-not-needed"), target, user);
            return false;
        }

        if (chargeCompletedWork && !EntityManager.System<SharedAdvancedExertionSystem>().SpendWork(user, PhysicalWorkClass.Medium,
                Math.Min(3f, segments * 0.1f), 1))
            return false;
        if (!part.HasBandage)
            part.BandageMaterial = treatment == AdvancedTreatmentType.PressureBandage ? DressingMaterial.Pressure : roll.Material;
        ApplyBandagePressure(part, segments * perSegment);
        part.RefreshBandageState();

        part.IsBleeding = part.Wounds.Any(wound => wound.ExternalBleedingRate + wound.InternalBleedingRate > 0.01f);

        roll.Durability = Math.Max(0f, roll.Durability - segments);
        Dirty(toolUid, roll);
        Dirty(target, health);

        _popup.PopupEntity(Loc.GetString("advanced-health-bandage-applied",
            ("part", Loc.GetString($"advanced-health-part-{slot.ToString().ToLowerInvariant()}")),
            ("percent", (int) MathF.Round(roll.Durability))), target, user);

        if (roll.Durability <= 0.5f)
            QueueDel(toolUid);

        return true;
    }

    private bool TryFindTreatmentTool(EntityUid user, AdvancedTreatmentType treatment, out EntityUid tool,
        out float delay, out float effectiveness)
    {
        tool = default;
        delay = 3f;
        effectiveness = 1f;

        foreach (var held in _hands.EnumerateHeld(user))
        {
            if (!MatchesTreatmentItem(held, treatment))
                continue;

            tool = held;
            delay = GetTreatmentDelay(held, treatment);
            if (TryComp<AdvancedTreatmentComponent>(held, out var advanced))
                effectiveness = advanced.Effectiveness;
            return true;
        }

        if (treatment == AdvancedTreatmentType.ForeignBodyRemoval)
        {
            tool = EntityUid.Invalid;
            delay = 0f;
            effectiveness = 0.55f;
            return true;
        }

        return false;
    }

    internal bool MatchesTreatmentItem(EntityUid item, AdvancedTreatmentType treatment)
    {
        if (treatment == AdvancedTreatmentType.XRay)
            return false;

        if (treatment == AdvancedTreatmentType.Injection)
            return EntityManager.System<InjectorSystem>().TryGetInjectionVolume(item, out _);

        return TryComp<AdvancedTreatmentComponent>(item, out var advanced) && advanced.Treatment == treatment;
    }

    private float GetTreatmentDelay(EntityUid item, AdvancedTreatmentType treatment)
    {
        if (TryComp<AdvancedTreatmentComponent>(item, out var advanced))
            return advanced.Delay;

        return treatment switch
        {
            AdvancedTreatmentType.Suture => 6f,
            AdvancedTreatmentType.Splint => 5f,
            AdvancedTreatmentType.PressureBandage => 4f,
            AdvancedTreatmentType.Tourniquet => 2f,
            AdvancedTreatmentType.Hemostatic => 2f,
            AdvancedTreatmentType.ForeignBodyRemoval => 7f,
            _ => 3f,
        };
    }

    private bool TryApplyTreatment(EntityUid target, EntityUid user, EntityUid tool, BodyPartSlot slot,
        AdvancedTreatmentType treatment, float effectiveness, bool chargeCompletedWork = true)
    {
        if (treatment == AdvancedTreatmentType.BloodTest && !EntityManager.System<AdvancedBloodSystem>().CanSample(target, user))
            return false;
        if (!TryComp<AdvancedHealthComponent>(target, out var health))
            return false;

        if (!float.IsFinite(effectiveness) || !CanTreat(user, tool == EntityUid.Invalid ? null : tool)
            || !_actionBlocker.CanInteract(user, target)
            || user != target && !_interaction.InRangeUnobstructed(user, target))
            return false;

        if (treatment == AdvancedTreatmentType.Tourniquet && !slot.IsLimb())
        {
            _popup.PopupEntity(Loc.GetString("advanced-health-treatment-tourniquet-invalid"), target, user);
            return false;
        }

        if (!health.BodyParts.TryGetValue(slot, out var part) || !AdvancedTreatmentRules.IsNeeded(part, treatment, health.IsUnderGeneralAnesthesia))
            return false;
        if (AdvancedTreatmentRules.IsOperative(treatment) && !CheckSurgicalPosition(user, (target, health)))
            return false;

        if (treatment == AdvancedTreatmentType.Electrocardiogram && !health.ExpectedInternalOrgans.Contains("Heart"))
            return false;

        // Direct in-world use has no wrap minigame, so wind on as much as the roll and wound allow.
        if (treatment is AdvancedTreatmentType.Bandage or AdvancedTreatmentType.PressureBandage)
            return ApplyBandageSegments(target, user, tool == EntityUid.Invalid ? null : tool, slot, part,
                treatment, int.MaxValue, chargeCompletedWork);

        AdvancedWoundIrrigationComponent? irrigation = null;
        if (treatment == AdvancedTreatmentType.WoundCleaning && !CheckIrrigationReserve(tool, user, target, out irrigation))
            return false;

        if (chargeCompletedWork && !EntityManager.System<SharedAdvancedExertionSystem>().SpendWork(user, PhysicalWorkClass.Medium, 2f, 1))
            return false;
        if (treatment == AdvancedTreatmentType.BloodTest && EntityManager.System<AdvancedBloodSystem>().Sample(target) == null)
            return false;

        ApplyTreatment(health, part, treatment, effectiveness);
        if (irrigation != null)
        {
            irrigation.SolutionPercent = Math.Clamp(irrigation.SolutionPercent - AdvancedWoundIrrigationComponent.PercentPerTreatment,
                0, AdvancedWoundIrrigationComponent.FullReserve);
            Dirty(tool, irrigation);
            if (irrigation.SolutionPercent == 0)
                QueueDel(tool);
        }
        var diagnostics = EntityManager.System<MedicalDiagnosticsSystem>();
        if (treatment == AdvancedTreatmentType.MicrobiologyTest)
            diagnostics.RecordRapidMicrobiology(target, user);
        else
            diagnostics.RecordExamination(target, slot, treatment, user);
        EntityManager.System<SurgicalEquipmentSystem>().FinishProcedure(tool, target, part, treatment);
        var clinical = EntityManager.System<AdvancedDiseaseSystem>();
        var test = treatment switch
        {
            AdvancedTreatmentType.ClinicalExamination => ClinicalTest.Examination,
            AdvancedTreatmentType.MedicalImaging => ClinicalTest.Imaging,
            _ => (ClinicalTest?) null,
        };
        if (test is { } diagnostic) clinical.Diagnose(target, diagnostic);
        if (treatment is AdvancedTreatmentType.ThoracicDrain or AdvancedTreatmentType.SourceControl or AdvancedTreatmentType.OrganRepair)
            clinical.CompleteProcedure(target, slot, treatment);

        if (treatment == AdvancedTreatmentType.SurgicalAccess)
        {
            var organs = EntityManager.System<AdvancedOrganHealthSystem>();
            foreach (var organ in organs.Organs(target))
                if (organ.Comp.Region == slot) organs.Examine(organ, MedicalDetection.Surgery);
            clinical.RefreshIndications(target);
        }

        if (irrigation == null && tool != EntityUid.Invalid && treatment != AdvancedTreatmentType.ClinicalExamination
            && !(TryComp<AdvancedTreatmentComponent>(tool, out var reusable) && reusable.Reusable))
        {
            if (TryComp<StackComponent>(tool, out var stack))
                _stacks.ReduceCount((tool, stack), 1);
            else
                QueueDel(tool);
        }

        Dirty(target, health);

        _functions.Refresh((target, health));

        if (treatment == AdvancedTreatmentType.MicrobiologyTest)
            return true;

        var message = treatment == AdvancedTreatmentType.BloodTest
            ? Loc.GetString("clinical-sample-collected")
            : Loc.GetString("advanced-health-treatment-applied",
                ("part", Loc.GetString($"advanced-health-part-{slot.ToString().ToLowerInvariant()}")));
        _popup.PopupEntity(message, target, user);
        return true;
    }

    private bool TryApply(Entity<AdvancedTreatmentComponent> ent, Entity<AdvancedHealthComponent> target,
        BodyPartSlot slot, EntityUid user)
        => TryApplyTreatment(target, user, ent, slot, ent.Comp.Treatment, ent.Comp.Effectiveness, false);

    internal bool CanTreat(EntityUid user, EntityUid? tool)
    {
        if (!_actionBlocker.CanConsciouslyPerformAction(user)
            || TryComp<StackComponent>(tool, out var stack) && stack.Count <= 0)
            return false;
        foreach (var hand in _hands.EnumerateHands(user))
        {
            if (!_functions.CanUseHand(user, hand))
                continue;
            if (tool == null || _hands.GetHeldItem(user, hand) == tool)
                return tool == null || _actionBlocker.CanUseHeldEntity(user, tool.Value);
        }
        return false;
    }

    /// <summary>Subtracts a flat amount (ml/s) of external bleeding, spread across the part's wounds.</summary>
    private static void ApplyBandagePressure(BodyPartState part, float amountMls)
    {
        var remaining = amountMls;
        foreach (var wound in part.Wounds)
        {
            if (remaining <= 0f)
                break;
            var take = Math.Min(wound.ExternalBleedingRate, remaining);
            if (take <= 0)
                continue;

            wound.ApplyBandage(take);
            remaining -= take;
        }
    }

    private static void ApplyTreatment(AdvancedHealthComponent health, BodyPartState part,
        AdvancedTreatmentType treatment, float effectiveness)
    {
        switch (treatment)
        {
            // Bandage/PressureBandage are handled by ApplyBandageSegments (durability-based), never here.
            case AdvancedTreatmentType.Tourniquet:
                part.HasTourniquet = true;
                break;
            case AdvancedTreatmentType.Splint:
                part.IsSplinted = true;
                foreach (var wound in part.Wounds.Where(x => x.Type == WoundType.Fracture))
                    wound.Pain *= 0.35f;
                break;
            case AdvancedTreatmentType.Hemostatic:
                foreach (var wound in part.Wounds)
                    wound.ExternalBleedingRate *= 1f - health.HemostaticEffectiveness * effectiveness;
                break;
            case AdvancedTreatmentType.BruiseCare:
            case AdvancedTreatmentType.BurnCare:
            {
                var wound = part.Wounds.Where(wound => AdvancedTreatmentRules.CanTreatTopically(wound, treatment))
                    .MaxBy(wound => wound.Trauma)!;
                var burn = treatment == AdvancedTreatmentType.BurnCare;
                var reduction = Math.Min(wound.Trauma, (burn ? 20f : 18f) * effectiveness);
                var share = reduction / Math.Max(wound.Trauma, part.Wounds.Sum(entry => Math.Max(0f, entry.Trauma)));
                wound.Pain *= 1f - reduction / wound.Trauma;
                wound.Trauma -= reduction;
                health.TraumaLoad = Math.Max(0, health.TraumaLoad - reduction);
                part.SkinIntegrity += (part.MaxSkinIntegrity - part.SkinIntegrity) * share;
                part.MuscleIntegrity += (part.MaxMuscleIntegrity - part.MuscleIntegrity) * share;
                if (!burn && !part.Wounds.Any(entry => entry.Type == WoundType.Fracture))
                    part.BoneIntegrity += (part.MaxBoneIntegrity - part.BoneIntegrity) * share;
                if (wound.Trauma <= 0f)
                    part.Wounds.Remove(wound);
                break;
            }
            case AdvancedTreatmentType.Suture:
                foreach (var wound in part.Wounds.Where(AdvancedTreatmentRules.CanSuture))
                {
                    wound.IsSutured = true;
                    wound.ExternalBleedingRate = 0f;
                    wound.InfectionRisk *= 1f - 0.5f * effectiveness;
                    wound.Pain *= 1f - 0.2f * effectiveness;
                }
                break;
            case AdvancedTreatmentType.ForeignBodyRemoval:
            {
                foreach (var wound in part.Wounds)
                {
                    if (!wound.HasForeignBody)
                        continue;
                    wound.HasForeignBody = false;
                    wound.ForeignBody = ForeignBodyKind.Unknown;
                    wound.InfectionRisk *= 0.4f;
                    wound.Pain *= 0.85f;
                    break;
                }
                part.RefreshForeignBodyCount();
                break;
            }
            case AdvancedTreatmentType.WoundCleaning:
                foreach (var wound in part.Wounds)
                {
                    wound.IsDirty = false;
                    wound.InfectionRisk *= 0.1f;
                }
                part.DirtyExposure = 0;
                part.IsSurgicalSitePrepared = !part.IsDestroyed || AdvancedTreatmentRules.CanGraftChestBurn(part);
                part.OpenSurgicalExposure = 0;
                break;
            case AdvancedTreatmentType.LocalAnesthesia:
                part.LocalAnesthesia = 300f * effectiveness;
                break;
            case AdvancedTreatmentType.SurgicalAccess:
                part.IsSurgicalOpen = true;
                part.OrganTransplantPlanned = false;
                part.SkinIntegrity = Math.Max(0f, part.SkinIntegrity - 2f);
                part.Wounds.Add(new Wound
                {
                    Type = WoundType.Cut, Severity = WoundSeverity.Minor, BodyPart = part.Slot,
                    IsSurgicalIncision = true, ExternalBleedingRate = health.HasBlood ? 0.3f : 0f,
                    Pain = health.HasPain ? 4f : 0f,
                });
                break;
            case AdvancedTreatmentType.InternalHemostasis:
                foreach (var wound in part.Wounds)
                    wound.InternalBleedingRate = 0f;
                break;
            case AdvancedTreatmentType.SurgicalRetraction:
                part.IsSurgicallyRetracted = true;
                break;
            case AdvancedTreatmentType.BoneFixation:
                foreach (var wound in part.Wounds.Where(wound => wound.Type == WoundType.Fracture))
                    wound.IsBoneFixed = true;
                break;
            case AdvancedTreatmentType.ChestBurnGraft:
                part.SkinIntegrity = Math.Max(part.SkinIntegrity, part.MaxSkinIntegrity * 0.3f * effectiveness);
                part.MuscleIntegrity = Math.Max(part.MuscleIntegrity, part.MaxMuscleIntegrity * 0.3f * effectiveness);
                part.IsDestroyed = false;
                foreach (var wound in part.Wounds.Where(wound => wound.Type == WoundType.Burn && wound.Severity >= WoundSeverity.Severe))
                {
                    var removedTrauma = wound.Trauma * 0.75f * effectiveness;
                    wound.Trauma -= removedTrauma;
                    health.TraumaLoad = Math.Max(0f, health.TraumaLoad - removedTrauma);
                    wound.Pain *= 1f - 0.85f * effectiveness;
                }
                break;
            case AdvancedTreatmentType.SurgicalClosure:
                part.IsSurgicalOpen = part.IsSurgicallyRetracted = false;
                part.IsSurgicalSitePrepared = false;
                foreach (var wound in part.Wounds.Where(wound => wound.IsSurgicalIncision))
                {
                    wound.IsSutured = true;
                    wound.ExternalBleedingRate = 0f;
                }
                break;
            case AdvancedTreatmentType.TourniquetRemoval:
                part.HasTourniquet = false;
                break;
        }

        part.IsBleeding = part.Wounds.Sum(w => w.ExternalBleedingRate + w.InternalBleedingRate) > 0.01f;
    }

    private BodyPartSlot SelectTreatmentSlot(EntityUid user, AdvancedHealthComponent health,
        AdvancedTreatmentType treatment)
    {
        if (TryComp<AimTargetComponent>(user, out var aim) && aim.CurrentTarget != BodyPartTarget.Auto)
            return aim.CurrentTarget.ToSlot();

        var parts = health.BodyParts.Values
            .Where(part => treatment != AdvancedTreatmentType.Tourniquet || part.Slot.IsLimb())
            .OrderByDescending(part => part.Wounds.Sum(w => w.ExternalBleedingRate + w.InternalBleedingRate + w.Pain * 0.05f));
        if (parts.FirstOrDefault(part => AdvancedTreatmentRules.IsNeeded(part, treatment, health.IsUnderGeneralAnesthesia)) is { } indicated)
            return indicated.Slot;

        if (treatment == AdvancedTreatmentType.Suture
            && parts.FirstOrDefault(part => part.Wounds.Any(AdvancedTreatmentRules.IsSutureWound)) is { } blocked)
            return blocked.Slot;

        return BodyPartSlot.Chest;
    }
}
