using Robust.Shared.Prototypes;

namespace Content.Shared.Construction.Components;

[RegisterComponent]
public sealed partial class RepackableStructureComponent : Component
{
    [DataField(required: true)]
    public EntProtoId Pack;
}
