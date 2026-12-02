using Content.Server._Lavaland.Procedural.Components;
using Content.Server._Lavaland.Procedural.Systems;
using Content.Server.Power.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Events;
using Content.Shared._Lavaland.Procedural;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Events;
using Content.Shared.Station.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Server.Shuttles.Systems;

public sealed partial class ShuttleConsoleSystem
{
    [Dependency] private readonly LavalandSystem _lavaland = default!;

    private void OnPlanetFTLMessage(Entity<ShuttleConsoleComponent> ent, ref ShuttleConsoleFTLPlanetMessage args)
    {
        var console = ent.Owner;
        if (string.IsNullOrEmpty(args.PlanetId) || !PlanetSectors.IsSelectable(args.Sector) ||
            !TryComp<PilotComponent>(args.Actor, out var pilot) || pilot.Console != console ||
            !_ui.IsUiOpen(console, ShuttleConsoleUiKey.Key, args.Actor) ||
            !_blocker.CanInteract(args.Actor, console))
            return;

        var controlledConsole = GetDroneConsole(console);
        if (!TryGetPlanetLandingShuttle(console, controlledConsole, out var shuttle))
            return;

        // A direct helm must have its pilot aboard. A drone console uses its existing station-owned target.
        if (controlledConsole == console && Transform(args.Actor).GridUid != shuttle.Owner)
            return;

        if (!_shuttle.CanFTL(shuttle, out var reason))
        {
            _popup.PopupEntity(reason, console, args.Actor);
            return;
        }

        if (!_lavaland.TryGetOrCreateMiningPlanetForLanding(args.PlanetId, args.Sector, out var planet) ||
            !TryComp<FTLDestinationComponent>(planet, out var destination) ||
            !destination.Enabled ||
            (destination.RequireCoordinateDisk && !_shuttle.CanFTLTo(shuttle, Transform(planet).MapID, console)))
            return;

        // Raw coordinate jumps still use the destination whitelist. This route validates the sector
        // and checks the actual surface before a shuttle can arrive.
        var tag = new FTLTagEvent();
        RaiseLocalEvent(shuttle, ref tag);
        _shuttle.FTLToMiningSector(shuttle, planet, PlanetSectors.GetCenter(args.Sector), args.Actor);
        if (HasComp<FTLComponent>(shuttle))
        {
            var ev = new ShuttleConsoleFTLTravelStartEvent(console);
            RaiseLocalEvent(ref ev);
        }
    }

    private bool TryGetPlanetLandingShuttle(
        EntityUid console,
        EntityUid? controlledConsole,
        out Entity<ShuttleComponent> shuttle)
    {
        shuttle = default;
        if (!_xformQuery.TryGetComponent(console, out var helm) || !helm.Anchored ||
            !this.IsPowered(console, EntityManager) ||
            !_xformQuery.TryGetComponent(controlledConsole, out var controlled) ||
            !controlled.Anchored || controlled.GridUid is not { } grid ||
            !TryComp<ShuttleComponent>(grid, out var craft) || !craft.Enabled ||
            !TryComp<PhysicsComponent>(grid, out var physics) ||
            HasComp<MapComponent>(grid))
            return false;

        // The FTL system sets a landed shuttle's physics static while leaving it independently pilotable.
        if (physics.BodyType != BodyType.Dynamic &&
            (!TryComp<LavalandMapComponent>(controlled.MapUid, out var surface) || surface.SpawnedGrids.Contains(grid)))
            return false;

        // Loaded game maps can have a ShuttleComponent even on the main station grid.
        if (TryComp<StationMemberComponent>(grid, out var member) &&
            TryComp<StationDataComponent>(member.Station, out var station) && station.StationConfig != null &&
            _station.GetLargestGrid((member.Station, station)) == grid)
            return false;

        shuttle = (grid, craft);
        return true;
    }
}
