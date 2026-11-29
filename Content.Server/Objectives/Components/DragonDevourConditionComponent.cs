using Content.Server.Objectives.Systems;

namespace Content.Server.Objectives.Components;

[RegisterComponent, Access(typeof(DragonDevourConditionSystem))]
public sealed partial class DragonDevourConditionComponent : Component
{
    [DataField]
    public HashSet<EntityUid> DevouredMinds = new();
}
