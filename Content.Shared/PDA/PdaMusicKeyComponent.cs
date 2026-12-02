using Robust.Shared.GameStates;

namespace Content.Shared.PDA;

/// <summary>Lets a radio headset receive private PDA audio when this key is installed.</summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class PdaMusicKeyComponent : Component;
