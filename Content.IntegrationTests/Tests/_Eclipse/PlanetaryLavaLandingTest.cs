using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.Server._Lavaland.Procedural.Systems;
using Content.Server.Parallax;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._Lavaland.Procedural;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Shuttles.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Map.Components;

namespace Content.IntegrationTests.Tests._Eclipse;

public sealed class PlanetaryLavaLandingTest : GameTest
{
    [Test]
    public async Task LavaLakeProducesLavaAndRejectsSurfaceJump()
    {
        var source = await Pair.CreateTestMap();
        var entities = SEntMan;
        var planets = entities.System<LavalandSystem>();
        var biomes = entities.System<BiomeSystem>();
        var shuttles = entities.System<ShuttleSystem>();
        const string lava = PlanetSectors.LavaPlanetId;
        var lakes = PlanetGlobeMesh.Cells.Where(cell => PlanetSectors.IsLavaLake(lava, PlanetSectors.Radius, cell.Sector)).ToArray();
        Assert.That(lakes.Length, Is.InRange(10, 16));
        var lake = lakes[0];
        var center = PlanetSectors.GetCenter(lake.Sector);
        var area = new Box2(center - Vector2.One, center + Vector2.One);

        await Server.WaitAssertion(() =>
        {
            Assert.That(PlanetSectors.IsLavaLake("EclipseIceMoon", PlanetSectors.Radius, lake.Sector), Is.False);
            Assert.That(PlanetSectors.IsLavaLake(lava, PlanetSectors.Radius, Vector2i.Zero), Is.False);
            Assert.That(PlanetSectors.IntersectsLavaLake(lava, area), Is.True);
            Assert.That(planets.TryGetOrCreateMiningPlanetForLanding(lava, lake.Sector, out _), Is.False);
            Assert.That(planets.SetupLavalandPlanet(lava, out var created, 731, withStructures: false), Is.True);
            var map = created!.Value.Owner;
            shuttles.FTLToMiningSector((source.Grid, entities.GetComponent<ShuttleComponent>(source.Grid)),
                map, center, EntityUid.Invalid);
            Assert.That(entities.HasComponent<FTLComponent>(source.Grid), Is.False);

            var grid = entities.GetComponent<MapGridComponent>(map);
            var biome = entities.GetComponent<BiomeComponent>(map);
            var sampleOffsets = Enumerable.Range(0, PlanetSectors.SectorSize / 8)
                .Select(index => index * 8 + 4 - PlanetSectors.SectorSize / 2);
            Assert.That(sampleOffsets.Any(x => sampleOffsets.Any(y =>
            {
                var indices = (Vector2i) center + new Vector2i(x, y);
                return biomes.TryGetEntity(indices, biome, (map, grid), out var entity) && entity == "FloorLavaEntity";
            })), Is.True);
            entities.DeleteEntity(map);
        });
    }
}
