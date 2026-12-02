using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.Server._Lavaland.Procedural.Components;
using Content.Server._Lavaland.Procedural.Systems;
using Content.Server.GameTicking;
using Content.Server.Parallax;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._Lavaland.Procedural;
using Content.Shared.Maps;
using Content.Shared.Shuttles.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Eclipse;

[TestFixture]
public sealed class PlanetaryTravelTest : GameTest
{
    [Test]
    public async Task RoundOnlyCreatesPlanetOnDemand()
    {
        var server = Pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        var planets = entities.System<LavalandSystem>();
        var biomes = entities.System<BiomeSystem>();
        var center = PlanetSectors.GetCenter(Vector2i.Zero);
        var area = new Box2(center, center + Vector2.One);
        EntityUid planet = default;

        await server.WaitPost(() =>
        {
            var station = prototypes.Index(new ProtoId<GameMapPrototype>("Box"));
            var mapsBeforeRoundLoad = planets.GetLavalands().Count;
            entities.EventBus.RaiseEvent(EventSource.Local, new LoadingMapsEvent([station]));

            Assert.That(planets.GetPlanetDestinations().Select(destination => destination.Id), Does.Contain("EclipseIceMoon"));
            Assert.That(planets.GetLavalands(), Has.Count.EqualTo(mapsBeforeRoundLoad));
            Assert.That(planets.TryGetOrCreateMiningPlanet("EclipseIceMoon", out planet), Is.True);
            Assert.That(planets.TryGetOrCreateMiningPlanet("EclipseIceMoon", out var secondFlight), Is.True);
            Assert.That(secondFlight, Is.EqualTo(planet));
            Assert.That(biomes.IsSurfacePreloaded(planet, area), Is.False);
        });

        await Pair.RunTicksSync(3);
        await server.WaitPost(() =>
        {
            Assert.That(biomes.IsSurfacePreloaded(planet, area), Is.False, "An empty planet must not generate terrain.");
            biomes.RequestSurfacePreload(planet, area, TimeSpan.FromSeconds(15));
        });

        await Pair.RunTicksSync(12);
        await server.WaitAssertion(() => Assert.That(biomes.IsSurfacePreloaded(planet, area), Is.True));
        await server.WaitPost(() => entities.DeleteEntity(planet));
    }

    [TestCase("Lavaland")]
    [TestCase("EclipseIceMoon")]
    [TestCase("EclipseAshDunes")]
    public async Task JumpWaitsForTerrainAndLandsInTheSelectedSector(string destination)
    {
        var source = await Pair.CreateTestMap();
        var server = Pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var planets = entities.System<LavalandSystem>();
        var transforms = entities.System<SharedTransformSystem>();
        var sector = new Vector2i(-1, 1);
        EntityUid planet = default;

        await server.WaitPost(() =>
        {
            Assert.That(planets.SetupLavalandPlanet(destination, out var created, 731, withStructures: false), Is.True);
            planet = created!.Value.Owner;
            StartPlanetaryJump(entities, source.Grid, planet, PlanetSectors.GetCenter(sector));
            Assert.That(entities.HasComponent<FTLComponent>(source.Grid), Is.True);
            Assert.That(planets.GetPlanetDestinations().Single(entry => entry.Id == destination).VisitedSectors, Is.Null);
        });

        await Pair.RunTicksSync(360);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<TransformComponent>(source.Grid).MapUid, Is.EqualTo(planet));
            Assert.That(PlanetSectors.GetSector(transforms.GetWorldPosition(source.Grid)), Is.EqualTo(sector));
            Assert.That(entities.HasComponent<PlanetLandingComponent>(source.Grid), Is.False);
            Assert.That(planets.GetPlanetDestinations().Single(entry => entry.Id == destination).VisitedSectors,
                Is.EqualTo(new[] { sector }));
        });
        await server.WaitPost(() => entities.DeleteEntity(planet));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task JumpSkipsLavaAndUsesOnlyClearingsWithinTheSelectedSector(bool hasClearing)
    {
        const string destination = "EclipseIceMoon";
        var source = await Pair.CreateTestMap();
        var server = Pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var planets = entities.System<LavalandSystem>();
        var maps = entities.System<SharedMapSystem>();
        var transforms = entities.System<SharedTransformSystem>();
        var sector = new Vector2i(-2, 1);
        var center = PlanetSectors.GetCenter(sector);
        var clearing = center + new Vector2(48, 0);
        EntityUid planet = default;
        Vector2i[] visitsBeforeJump = [];

        await server.WaitPost(() =>
        {
            planet = maps.CreateMap(out var mapId, runMapInit: false);
            var grid = entities.AddComponent<MapGridComponent>(planet);
            entities.AddComponent<LavalandMapComponent>(planet).PrototypeId = destination;
            var tile = new Tile(server.ResolveDependency<ITileDefinitionManager>()["FloorSteel"].TileId);
            var tiles = new List<(Vector2i, Tile)>();
            AddPad(center, 2);
            if (hasClearing)
                AddPad(clearing, 6);

            // This pad is past the eastern border of the selected sector.
            AddPad(center + new Vector2(84, 0), 6);
            maps.SetTiles(planet, grid, tiles);
            maps.InitializeMap(mapId);
            entities.SpawnEntity("FloorLavaEntity", new EntityCoordinates(planet, center + new Vector2(0.5f)));

            visitsBeforeJump = planets.GetPlanetDestinations().Single(entry => entry.Id == destination).VisitedSectors ?? [];
            StartPlanetaryJump(entities, source.Grid, planet, center);
            Assert.That(entities.HasComponent<PlanetLandingComponent>(source.Grid), Is.True);

            void AddPad(Vector2 location, int halfSize)
            {
                var middle = location.Floored();
                for (var x = -halfSize; x <= halfSize; x++)
                {
                    for (var y = -halfSize; y <= halfSize; y++)
                        tiles.Add((middle + new Vector2i(x, y), tile));
                }
            }
        });

        await Pair.RunTicksSync(360);
        await server.WaitAssertion(() =>
        {
            var transform = entities.GetComponent<TransformComponent>(source.Grid);
            Assert.That(entities.HasComponent<PlanetLandingComponent>(source.Grid), Is.False);
            Assert.That(transform.MapUid, Is.EqualTo(hasClearing ? planet : source.MapUid));
            var visited = planets.GetPlanetDestinations().Single(entry => entry.Id == destination).VisitedSectors;
            if (!hasClearing)
            {
                Assert.That(visited ?? [], Is.EqualTo(visitsBeforeJump));
                return;
            }

            Assert.That(visited, Does.Contain(sector));
            var position = transforms.GetWorldPosition(transform);
            Assert.That(PlanetSectors.GetSector(position), Is.EqualTo(sector));
            Assert.That(position.X, Is.InRange(clearing.X - 6, clearing.X + 6));
            Assert.That(position.Y, Is.InRange(clearing.Y - 6, clearing.Y + 6));
        });
        await server.WaitPost(() => entities.DeleteEntity(planet));
    }

    private static void StartPlanetaryJump(IEntityManager entities, EntityUid shuttle, EntityUid planet, Vector2 center)
    {
        var shuttles = entities.System<ShuttleSystem>();
        var originalTimings = (shuttles.DefaultStartupTime, shuttles.DefaultTravelTime);
        try
        {
            shuttles.DefaultStartupTime = 0.1f;
            shuttles.DefaultTravelTime = shuttles.DefaultArrivalTime + 0.1f;
            shuttles.FTLToMiningSector((shuttle, entities.GetComponent<ShuttleComponent>(shuttle)), planet, center,
                EntityUid.Invalid);
        }
        finally
        {
            (shuttles.DefaultStartupTime, shuttles.DefaultTravelTime) = originalTimings;
        }
    }

    [TestCase(0, 0)]
    [TestCase(0, -2)]
    [TestCase(-2, 1)]
    [TestCase(2, 0)]
    public void SectorContainsNineByNineAlignedChunks(int q, int r)
    {
        var sector = new Vector2i(q, r);
        var center = PlanetSectors.GetCenter(sector);
        var min = center - new Vector2(72, 72);
        var max = center + new Vector2(71, 71);
        Assert.That(PlanetSectors.IsSelectable(sector), Is.True);
        Assert.That(PlanetSectors.GetSector(min), Is.EqualTo(sector));
        Assert.That(PlanetSectors.GetSector(max), Is.EqualTo(sector));
        Assert.That(((int) min.X % 16, (int) min.Y % 16), Is.EqualTo((0, 0)));
    }
}
