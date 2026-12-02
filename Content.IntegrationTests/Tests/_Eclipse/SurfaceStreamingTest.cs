using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.Server.Decals;
using Content.Server.Parallax;
using Content.Shared._Eclipse.Industrial;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Stacks;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.UnitTesting;

namespace Content.IntegrationTests.Tests._Eclipse;

public sealed class SurfaceStreamingTest : GameTest
{
    [TestPrototypes]
    private const string Prototypes = """
        - type: biomeTemplate
          id: SurfaceStreamingTest
          layers:
          - !type:BiomeTileLayer
            tile: FloorSnow
            threshold: -1
        """;

    [Test]
    public async Task InactiveSurfaceChunkRestoresTerrainAndObjects()
    {
        var area = new Box2(-15.5f, -15.5f, -0.5f, -0.5f);
        var edited = new Vector2i(-5, -5);
        var removed = new Vector2i(-4, -4);
        var wallPosition = new Vector2i(-6, -6);
        var veinPosition = new Vector2i(-11, -11);
        var dropPosition = new Vector2(-7.5f, -7.5f);
        var decalPosition = new Vector2(-9f, -9f);
        var biome = SEntMan.System<BiomeSystem>();
        var mapSystem = SEntMan.System<SharedMapSystem>();
        EntityUid map = default, wall = default, drop = default, vein = default;
        MapGridComponent grid = default!;
        Tile replacement = default;

        await Server.WaitAssertion(() =>
        {
            map = mapSystem.CreateMap(out var mapId, runMapInit: false);
            biome.EnsurePlanet(map, SProtoMan.Index<BiomeTemplatePrototype>(nameof(SurfaceStreamingTest)), 17);
            biome.EnableSurfaceStreaming(map);
            mapSystem.InitializeMap(mapId);
            grid = SEntMan.GetComponent<MapGridComponent>(map);
            Assert.That(mapSystem.TryGetTile(grid, edited, out _), Is.False);
            biome.RequestSurfacePreload(map, area, TimeSpan.FromSeconds(1));
            Assert.That(biome.IsSurfacePreloaded(map, area), Is.False);
        });

        await Server.WaitRunTicks(3);
        await Server.WaitAssertion(() =>
        {
            Assert.That(biome.IsSurfacePreloaded(map, area), Is.True);
            Assert.That(mapSystem.TryGetTile(grid, edited, out var natural), Is.True);
            Assert.That(natural.IsEmpty, Is.False);
            replacement = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["FloorBasalt"].TileId);
            mapSystem.SetTile(map, grid, edited, replacement);
            mapSystem.SetTile(map, grid, removed, Tile.Empty);
            wall = SEntMan.SpawnEntity("WallSolid", mapSystem.GridTileToLocal(map, grid, wallPosition));
            drop = SEntMan.SpawnEntity("SheetSteel", new EntityCoordinates(map, dropPosition));
            SEntMan.System<SharedStackSystem>().SetCount(drop, 7);
            vein = SEntMan.SpawnEntity("IndustrialDepositIron", mapSystem.GridTileToLocal(map, grid, veinPosition));
            SEntMan.GetComponent<IndustrialResourceDepositComponent>(vein).Remaining = 31;
            Assert.That(SEntMan.System<DecalSystem>().TryAddDecal("Dirt", new EntityCoordinates(map, decalPosition), out _), Is.True);
        });

        await Server.WaitRunTicks(Pair.SecondsToTicks(12));
        await Server.WaitAssertion(() =>
        {
            Assert.That(biome.IsSurfacePreloaded(map, area), Is.False);
            Assert.That(mapSystem.TryGetTile(grid, edited, out _), Is.False);
            Assert.That(SEntMan.Deleted(wall), Is.True);
            Assert.That(SEntMan.Deleted(drop), Is.True);
            Assert.That(SEntMan.Deleted(vein), Is.True);
            biome.RequestSurfacePreload(map, area, TimeSpan.FromSeconds(1));
        });

        await Server.WaitRunTicks(3);
        await Server.WaitAssertion(() =>
        {
            Assert.That(biome.IsSurfacePreloaded(map, area), Is.True);
            Assert.That(mapSystem.TryGetTile(grid, edited, out var restoredTile), Is.True);
            Assert.That(restoredTile, Is.EqualTo(replacement));
            Assert.That(mapSystem.TryGetTile(grid, removed, out var empty), Is.True);
            Assert.That(empty.IsEmpty, Is.True);

            var restoredWall = mapSystem.GetAnchoredEntities(map, grid, wallPosition).Single();
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(restoredWall).EntityPrototype?.ID, Is.EqualTo("WallSolid"));
            var restoredVein = mapSystem.GetAnchoredEntities(map, grid, veinPosition).Single();
            Assert.That(SEntMan.GetComponent<IndustrialResourceDepositComponent>(restoredVein).Remaining, Is.EqualTo(31));
            var restoredDrop = SEntMan.System<EntityLookupSystem>()
                .GetEntitiesIntersecting(map, new Box2(dropPosition - new Vector2(0.1f), dropPosition + new Vector2(0.1f)))
                .Single(entity => SEntMan.HasComponent<StackComponent>(entity));
            Assert.That(SEntMan.GetComponent<StackComponent>(restoredDrop).Count, Is.EqualTo(7));
            Assert.That(SEntMan.System<DecalSystem>().GetDecalsIntersecting(map, area)
                .Any(decal => decal.Decal.Id == "Dirt" && decal.Decal.Coordinates == decalPosition), Is.True);
        });
    }
}
