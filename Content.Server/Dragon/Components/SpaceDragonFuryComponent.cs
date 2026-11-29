namespace Content.Server.Dragon;

[RegisterComponent, Access(typeof(SpaceDragonCombatSystem))]
public sealed partial class SpaceDragonFuryComponent : Component
{
    [DataField]
    public int Stacks;
}
