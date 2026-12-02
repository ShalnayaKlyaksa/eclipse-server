using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.Server._Lavaland.Procedural.Systems;
using Content.Server.GameTicking;
using Content.Server.Power.Components;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.Station.Systems;
using Content.Shared._Lavaland.Procedural;
using Content.Shared.Cargo.Components;
using Content.Shared.Maps;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Events;
using Content.Shared.Station.Components;
using Content.Shared.UserInterface;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Eclipse;

public sealed class ShuttlePlanetaryRoutingTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [TestCase(false)]
    [TestCase(true)]
    public async Task PlanetaryRouteUsesAuthorizedHelm(bool cargoProxy)
    {
        var craft = await Pair.CreateTestMap();
        var host = cargoProxy ? await Pair.CreateTestMap() : craft;
        var sector = new Vector2i(-1, 1);
        const string destination = "EclipseIceMoon";
        const ShuttleConsoleUiKey key = ShuttleConsoleUiKey.Key;

        await Server.WaitAssertion(() =>
        {
            var stationMap = SProtoMan.Index(new ProtoId<GameMapPrototype>("Box"));
            SEntMan.EventBus.RaiseEvent(EventSource.Local, new LoadingMapsEvent([stationMap]));
            var actualConsole = SEntMan.SpawnEntity("ComputerShuttle", craft.GridCoords);
            var helm = actualConsole;
            if (cargoProxy)
            {
                var station = SEntMan.SpawnEntity(null, host.MapCoords);
                SEntMan.AddComponent<StationDataComponent>(station);
                var stations = SEntMan.System<StationSystem>();
                stations.AddGridToStation(station, host.Grid);
                stations.AddGridToStation(station, craft.Grid);
                SEntMan.AddComponent<CargoShuttleComponent>(craft.Grid);
                helm = SEntMan.SpawnEntity("ComputerShuttleCargo", host.GridCoords);
            }

            SEntMan.RemoveComponent<ApcPowerReceiverComponent>(helm);
            var pilot = SEntMan.SpawnEntity("MobHuman", host.GridCoords);
            Server.PlayerMan.SetAttachedEntity(ServerSession!, pilot);

            var console = SEntMan.System<ShuttleConsoleSystem>();
            var ui = SEntMan.System<SharedUserInterfaceSystem>();
            Assert.That(console.GetDroneConsole(helm), Is.EqualTo(actualConsole));
            Assert.That(ui.TryOpenUi(helm, key, pilot), Is.True);

            // Merely opening the interface does not give a player control of the shuttle.
            Send(destination, sector);
            Assert.That(SEntMan.HasComponent<FTLComponent>(craft.Grid), Is.False);

            SEntMan.EventBus.RaiseLocalEvent(helm, new AfterActivatableUIOpenEvent(pilot));
            Assert.That(ui.TryGetUiState<ShuttleBoundUserInterfaceState>(helm, key, out var state), Is.True);
            Assert.That(state!.Planets.Select(planet => planet.Id), Does.Contain(destination));
            Assert.That(state.CanLandOnPlanets, Is.True);

            if (!cargoProxy)
            {
                var shuttleSystem = SEntMan.System<ShuttleSystem>();
                shuttleSystem.Disable(craft.Grid);
                console.RefreshShuttleConsoles(craft.Grid);
                Assert.That(ui.TryGetUiState<ShuttleBoundUserInterfaceState>(helm, key, out var fixedGridState), Is.True);
                Assert.That(fixedGridState!.Planets.Select(planet => planet.Id), Does.Contain(destination));
                Assert.That(fixedGridState.CanLandOnPlanets, Is.False);
                Send(destination, sector);
                Assert.That(SEntMan.HasComponent<FTLComponent>(craft.Grid), Is.False);
                shuttleSystem.Enable(craft.Grid);
            }

            var planets = SEntMan.System<LavalandSystem>();
            var unloadedCount = planets.GetLavalands().Count;
            var lake = PlanetGlobeMesh.Cells.First(cell =>
                PlanetSectors.IsLavaLake(PlanetSectors.LavaPlanetId, PlanetSectors.Radius, cell.Sector));
            Send(PlanetSectors.LavaPlanetId, lake.Sector);
            Assert.That(planets.GetLavalands(), Has.Count.EqualTo(unloadedCount));
            Assert.That(SEntMan.HasComponent<FTLComponent>(craft.Grid), Is.False);

            Send(destination, new Vector2i(int.MaxValue, 0));
            Assert.That(planets.GetLavalands(), Has.Count.EqualTo(unloadedCount));
            Assert.That(SEntMan.HasComponent<FTLComponent>(craft.Grid), Is.False);

            Send(destination, sector);
            Assert.That(SEntMan.HasComponent<FTLComponent>(craft.Grid), Is.True);
            var landing = SEntMan.GetComponent<PlanetLandingComponent>(craft.Grid);
            Assert.That(landing.Center, Is.EqualTo(PlanetSectors.GetCenter(sector)));
            if (cargoProxy)
                Assert.That(SEntMan.HasComponent<FTLComponent>(host.Grid), Is.False);

            void Send(string planet, Vector2i selected)
                => ui.RaiseUiMessage(helm, key, new ShuttleConsoleFTLPlanetMessage(planet, selected) { Actor = pilot });
        });
    }
}
