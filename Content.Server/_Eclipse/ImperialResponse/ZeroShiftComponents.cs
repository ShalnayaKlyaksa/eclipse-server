using Robust.Shared.Map;

namespace Content.Server._Eclipse.ImperialResponse;

[RegisterComponent, Access(typeof(ZeroShiftConsoleSystem), typeof(ImperialDispatchSystem))]
public sealed partial class ZeroShiftConsoleComponent : Component
{
    public EntityUid? StationGrid;
    public EntityUid? Operator;
}

[RegisterComponent, Access(typeof(ZeroShiftConsoleSystem))]
public sealed partial class ZeroShiftOperatorComponent : Component
{
    public EntityUid? Console;
    public EntityUid? Eye;
    public bool PreviousDrawFov;
    public EntityCoordinates LastEyePosition;
    public EntityUid? LeaveAction;
    public EntityUid? BoltAction;
    public EntityUid? FireAction;
}
