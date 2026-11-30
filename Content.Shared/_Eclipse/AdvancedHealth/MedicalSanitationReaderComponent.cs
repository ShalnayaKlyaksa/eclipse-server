using Robust.Shared.Serialization;

namespace Content.Shared._Eclipse.AdvancedHealth;

[RegisterComponent]
public sealed partial class MedicalSanitationReaderComponent : Component
{
    [DataField] public bool RequiresPower;
}

[Serializable, NetSerializable]
public enum MedicalSanitationVisuals : byte
{
    Grade,
}
