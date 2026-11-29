using Content.Shared.Actions;

namespace Content.Shared.Dragon;

public sealed partial class DragonDevourActionEvent : EntityTargetActionEvent
{
}

public sealed partial class DragonSpawnRiftActionEvent : InstantActionEvent
{
}

public sealed partial class SpaceDragonRoarActionEvent : InstantActionEvent;

public sealed partial class SpaceDragonBattleRoarActionEvent : InstantActionEvent;

public sealed partial class SpaceDragonTailSweepActionEvent : InstantActionEvent;
