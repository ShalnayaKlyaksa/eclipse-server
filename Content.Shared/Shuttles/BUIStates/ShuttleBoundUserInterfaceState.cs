using Content.Shared._Lavaland.Shuttles;
using Content.Shared.Shuttles.UI.MapObjects;
using Robust.Shared.Serialization;

namespace Content.Shared.Shuttles.BUIStates;

[Serializable, NetSerializable]
public sealed class ShuttleBoundUserInterfaceState : BoundUserInterfaceState
{
    public NavInterfaceState NavState;
    public ShuttleMapInterfaceState MapState;
    public DockingInterfaceState DockState;
    public List<PlanetDestination> Planets;
    public bool CanLandOnPlanets;

    public ShuttleBoundUserInterfaceState(
        NavInterfaceState navState,
        ShuttleMapInterfaceState mapState,
        DockingInterfaceState dockState,
        List<PlanetDestination>? planets = null,
        bool canLandOnPlanets = false)
    {
        NavState = navState;
        MapState = mapState;
        DockState = dockState;
        Planets = planets ?? new List<PlanetDestination>();
        CanLandOnPlanets = canLandOnPlanets;
    }
}
