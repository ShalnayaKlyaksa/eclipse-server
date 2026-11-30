using Robust.Shared.GameStates;

namespace Content.Shared._Eclipse.AdvancedHealth;

/// <summary>
/// A dressing with a per-unit durability pool, expressed as a percentage.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class AdvancedBandageRollComponent : Component
{
    /// <summary>Remaining durability, 0..100 (%).</summary>
    [DataField, AutoNetworkedField] public float Durability = 100f;

    [DataField] public float MaxDurability = 100f;

    [DataField] public DressingMaterial Material;

    /// <summary>Litres/min of bleeding removed per 1% of durability spent.</summary>
    public const float BleedPerPercent = 0.004f;

    public float GetBleedPerPercent(AdvancedTreatmentType treatment)
        => BleedPerPercent * (treatment == AdvancedTreatmentType.PressureBandage ? 1.6f
            : Material == DressingMaterial.Cloth ? 0.75f : 1f);
}
