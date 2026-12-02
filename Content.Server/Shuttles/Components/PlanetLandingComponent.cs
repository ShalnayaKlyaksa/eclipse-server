using System.Numerics;
using Robust.Shared.Map;

namespace Content.Server.Shuttles.Components;

[RegisterComponent]
public sealed partial class PlanetLandingComponent : Component
{
    public EntityUid Planet;
    public EntityUid Requester;
    public Vector2 Center;
    public Box2 LoadArea;
    public int SearchWindow;
    public int NextCandidate;
    public bool HasLandingSite;
    public EntityCoordinates ReturnCoordinates;
    public Angle ReturnAngle;
    public TimeSpan Deadline;
}
