using Robust.Shared.GameStates;

namespace Content.Shared.Silicons.StationAi;

/// <summary>
/// Handles the static overlay for station AI.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class StationAiOverlayComponent : Component
{
    /// <summary>A console operator gets the remote grid's overlay and retains normal physical interaction range.</summary>
    [DataField, AutoNetworkedField]
    public bool UseEyeGrid;
}
