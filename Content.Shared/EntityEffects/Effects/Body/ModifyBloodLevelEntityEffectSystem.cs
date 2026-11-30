using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.FixedPoint;
using Robust.Shared.Prototypes;

namespace Content.Shared.EntityEffects.Effects.Body;

/// <summary>
/// Modifies the amount of blood in this entity's bloodstream by a given amount multiplied by scale.
/// This effect can increase or decrease blood level.
/// </summary>
/// <inheritdoc cref="EntityEffectSystem{T,TEffect}"/>
public sealed partial class ModifyBloodLevelEntityEffectSystem : EntityEffectSystem<BloodstreamComponent, ModifyBloodLevel>
{
    [Dependency] private readonly SharedBloodstreamSystem _bloodstream = default!;

    protected override void Effect(Entity<BloodstreamComponent> entity, ref EntityEffectEvent<ModifyBloodLevel> args)
    {
        if (TryComp<AdvancedHealthComponent>(entity, out var advanced))
        {
            if (!advanced.HasBlood)
                return;
            var reference = Math.Max(1f, (float) entity.Comp.BloodReferenceSolution.Volume);
            var delta = args.Effect.AdvancedVolumePerUnit is { } perUnit
                ? perUnit * args.Scale
                : (args.Effect.Amount * args.Scale).Float() / reference * advanced.MaxBloodVolume;
            advanced.BloodVolume = Math.Clamp(advanced.BloodVolume + delta, 0f, advanced.MaxBloodVolume);
            Dirty(entity.Owner, advanced);
            return;
        }
        _bloodstream.TryModifyBloodLevel(entity.AsNullable(), args.Effect.Amount * args.Scale);
    }
}

/// <inheritdoc cref="EntityEffect"/>
public sealed partial class ModifyBloodLevel : EntityEffectBase<ModifyBloodLevel>
{
    /// <summary>
    /// Amount of bleed we're applying or removing if negative.
    /// </summary>
    [DataField]
    public FixedPoint2 Amount = 1.0f;

    /// <summary>Blood volume in millilitres changed per reagent unit for advanced patients.</summary>
    [DataField]
    public float? AdvancedVolumePerUnit;

    public override string? EntityEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys)
        => Loc.GetString("entity-effect-guidebook-modify-blood-level", ("chance", Probability), ("deltasign", MathF.Sign(Amount.Float())));
}
