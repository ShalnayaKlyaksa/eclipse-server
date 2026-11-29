using Robust.Shared.Serialization;

namespace Content.Shared._Eclipse.AdvancedHealth;

public enum SurgicalOrganTarget : byte { None, Heart, Lungs, Stomach, Liver, Kidneys, Intestines }

[Serializable, NetSerializable]
public sealed class AdvancedHealthSetAimTargetEvent : EntityEventArgs
{
    public BodyPartTarget Target;
    public SurgicalOrganTarget Organ;

    public AdvancedHealthSetAimTargetEvent(BodyPartTarget target, SurgicalOrganTarget organ = SurgicalOrganTarget.None)
    {
        Target = target;
        Organ = organ;
    }
}
