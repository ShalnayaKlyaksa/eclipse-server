using System.Linq;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.FixedPoint;
using Content.Shared.Damage.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Shared._Eclipse.AdvancedHealth;

/// <summary>Adapts reagent effects to advanced physiology without healing a parallel HP pool.</summary>
public sealed class SharedAdvancedMedicineSystem : EntitySystem
{
    [Dependency] private readonly DamageableSystem _damage = default!;
    [Dependency] private readonly SharedMedicalConditionSystem _functions = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;

    public void ApplyGroupDose(Entity<AdvancedHealthComponent> ent, ProtoId<DamageGroupPrototype> group, FixedPoint2 amount)
    {
        if (amount >= FixedPoint2.Zero || !_prototypes.TryIndex(group, out var prototype) || prototype.DamageTypes.Count == 0)
            return;

        var budget = -amount.Float();
        var targets = TissueTarget.None;
        var toxin = 0f;
        var radiation = 0f;
        var oxygen = 0f;
        foreach (var type in prototype.DamageTypes)
        {
            targets |= GetTissueTarget(type.Id);
            switch (type.Id)
            {
                case "Poison": toxin = ent.Comp.ToxinLoad; break;
                case "Radiation": radiation = ent.Comp.RadiationLoad; break;
                case "Asphyxiation": oxygen = 100f - ent.Comp.Oxygenation; break;
            }
        }

        var physiologicalNeed = toxin + radiation + oxygen;
        if (physiologicalNeed > 0f)
        {
            var recovery = Math.Min(1f, budget / physiologicalNeed);
            ent.Comp.ToxinLoad -= toxin * recovery;
            ent.Comp.RadiationLoad -= radiation * recovery;
            ent.Comp.Oxygenation += oxygen * recovery;
            budget -= Math.Min(budget, physiologicalNeed);
            Dirty(ent);
        }

        ApplyTissueRepair(ent, targets, budget);
    }

    public void ApplyDose(Entity<AdvancedHealthComponent> ent, DamageSpecifier dose, bool ignoreResistances)
    {
        var positive = DamageSpecifier.GetPositive(dose);
        if (!positive.Empty)
            _damage.TryChangeDamage(ent.Owner, positive, ignoreResistances, interruptsDoAfters: false);

        var previousVitals = (ent.Comp.ToxinLoad, ent.Comp.RadiationLoad, ent.Comp.Oxygenation);
        var bruises = 0f;
        var cuts = 0f;
        var punctures = 0f;
        var burns = 0f;
        foreach (var (type, value) in dose.DamageDict)
        {
            if (value >= FixedPoint2.Zero)
                continue;
            var amount = -value.Float();
            switch (type)
            {
                case "Poison": ent.Comp.ToxinLoad = Math.Max(0f, ent.Comp.ToxinLoad - amount); break;
                case "Radiation": ent.Comp.RadiationLoad = Math.Max(0f, ent.Comp.RadiationLoad - amount); break;
                // Oxygen-support drugs buy time; they do not replace blood, reopen airways or repair lungs.
                case "Asphyxiation": ent.Comp.Oxygenation = Math.Min(100f, ent.Comp.Oxygenation + amount); break;
                case "Blunt": bruises += amount; break;
                case "Slash": cuts += amount; break;
                case "Piercing": punctures += amount; break;
                case "Heat": case "Cold": case "Shock": case "Caustic": burns += amount; break;
            }
        }

        if (previousVitals != (ent.Comp.ToxinLoad, ent.Comp.RadiationLoad, ent.Comp.Oxygenation))
            Dirty(ent);

        ApplyTissueRepair(ent, TissueTarget.Bruise, bruises);
        ApplyTissueRepair(ent, TissueTarget.Cut, cuts);
        ApplyTissueRepair(ent, TissueTarget.Puncture, punctures);
        ApplyTissueRepair(ent, TissueTarget.Burn, burns);
    }

    public void RepairSoftTissue(Entity<AdvancedHealthComponent> ent, float amount)
        => ApplyTissueRepair(ent, TissueTarget.All, amount);

    /// <summary>Emergency recovery can ease clean open wounds while leaving active bleeding for treatment.</summary>
    public void ApplyFieldRecovery(Entity<AdvancedHealthComponent> ent, float amount)
        => ApplyTissueRepair(ent, TissueTarget.All, amount, allowUnprotected: true);

    private void ApplyTissueRepair(Entity<AdvancedHealthComponent> ent, TissueTarget targets, float amount, bool allowUnprotected = false)
    {
        if (targets == TissueTarget.None || !float.IsFinite(amount) || amount <= 0f)
            return;

        var changed = false;
        foreach (var part in ent.Comp.BodyParts.Values)
        {
            if (amount <= 0f)
                break;
            if (!CanRepairSoftTissue(part, allowUnprotected))
                continue;

            // Share existing tissue loss between wounds on the same part. Restoring one family
            // must leave the loss attributable to injuries the medicine does not treat.
            var totalWeight = part.Wounds.Sum(wound => GetTissueTarget(wound.Type) == TissueTarget.None
                ? 0f : Math.Max(1f, wound.Trauma));
            if (totalWeight <= 0f)
                continue;

            var skinLoss = Math.Max(0f, part.MaxSkinIntegrity - part.SkinIntegrity);
            var muscleLoss = Math.Max(0f, part.MaxMuscleIntegrity - part.MuscleIntegrity);
            var removedWound = false;
            for (var index = part.Wounds.Count - 1; index >= 0 && amount > 0f; index--)
            {
                var wound = part.Wounds[index];
                if (wound.IsSurgicalIncision || (targets & GetTissueTarget(wound.Type)) == 0)
                    continue;

                var share = Math.Max(1f, wound.Trauma) / totalWeight;
                var needed = (skinLoss + muscleLoss) * share;
                var applied = Math.Min(amount, needed);
                var progress = needed > 0f ? applied / needed : 1f;
                amount -= applied;
                part.SkinIntegrity = Math.Min(part.MaxSkinIntegrity, part.SkinIntegrity + skinLoss * share * progress);
                part.MuscleIntegrity = Math.Min(part.MaxMuscleIntegrity, part.MuscleIntegrity + muscleLoss * share * progress);

                var pain = wound.Pain * progress;
                wound.Pain -= pain;
                changed |= applied > 0f || pain > 0f;
                if (allowUnprotected && NeedsProtection(wound) && wound.ExternalBleedingRate > 0.001f)
                    continue;

                var trauma = wound.Trauma * progress;
                wound.Trauma -= trauma;
                ent.Comp.TraumaLoad = Math.Max(0f, ent.Comp.TraumaLoad - trauma);
                changed |= trauma > 0f;
                if (progress >= 1f && wound.ExternalBleedingRate + wound.InternalBleedingRate <= 0.001f)
                {
                    part.Wounds.RemoveAt(index);
                    removedWound = true;
                }
            }

            if (removedWound)
            {
                changed = true;
                part.RefreshBandageState();
            }
        }

        // Old anatomy states can have soft tissue loss with no remaining wound description.
        foreach (var part in ent.Comp.BodyParts.Values)
        {
            if (amount <= 0f)
                break;
            if (part.Wounds.Count != 0 || !CanRepairSoftTissue(part, allowUnprotected))
                continue;

            var skin = Math.Min(amount, Math.Max(0f, part.MaxSkinIntegrity - part.SkinIntegrity));
            part.SkinIntegrity += skin;
            amount -= skin;
            var muscle = Math.Min(amount, Math.Max(0f, part.MaxMuscleIntegrity - part.MuscleIntegrity));
            part.MuscleIntegrity += muscle;
            amount -= muscle;
            changed |= skin + muscle > 0f;
        }

        if (!changed)
            return;

        Dirty(ent);
        _functions.Refresh((ent.Owner, ent.Comp));
    }

    public static bool CanRepairSoftTissue(BodyPartState part)
        => CanRepairSoftTissue(part, allowUnprotected: false);

    private static bool CanRepairSoftTissue(BodyPartState part, bool allowUnprotected)
    {
        if (part.IsDestroyed || part.IsSurgicalOpen || part.ForeignBodyCount > 0)
            return false;

        foreach (var wound in part.Wounds)
        {
            if (wound.IsSurgicalIncision && !wound.IsSutured || wound.HasForeignBody || wound.InternalBleedingRate > 0.001f
                || NeedsProtection(wound) && (!allowUnprotected || wound.IsDirty))
                return false;
        }

        return true;
    }

    private static bool NeedsProtection(Wound wound)
        => wound.Type is WoundType.Cut or WoundType.Puncture or WoundType.Gunshot or WoundType.Shrapnel
            && !wound.IsBandaged && !wound.IsSutured;

    private static TissueTarget GetTissueTarget(string damageType) => damageType switch
    {
        "Blunt" => TissueTarget.Bruise,
        "Slash" => TissueTarget.Cut,
        "Piercing" => TissueTarget.Puncture,
        "Heat" or "Cold" or "Shock" or "Caustic" => TissueTarget.Burn,
        _ => TissueTarget.None,
    };

    private static TissueTarget GetTissueTarget(WoundType wound) => wound switch
    {
        WoundType.Bruise => TissueTarget.Bruise,
        WoundType.Cut => TissueTarget.Cut,
        WoundType.Puncture or WoundType.Gunshot or WoundType.Shrapnel => TissueTarget.Puncture,
        WoundType.Burn => TissueTarget.Burn,
        _ => TissueTarget.None,
    };

    [Flags]
    private enum TissueTarget : byte
    {
        None = 0,
        Bruise = 1,
        Cut = 2,
        Puncture = 4,
        Burn = 8,
        All = Bruise | Cut | Puncture | Burn,
    }
}
