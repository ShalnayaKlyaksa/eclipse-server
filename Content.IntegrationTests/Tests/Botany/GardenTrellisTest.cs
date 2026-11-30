using Content.IntegrationTests.Fixtures;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.Eclipse.Botany.Systems;
using Content.Shared.Eclipse.Botany;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.IntegrationTests.Tests.Botany;

public sealed class GardenTrellisTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [TestCase(1, 0)]
    [TestCase(0, 1)]
    public async Task WateredParentsGrowHybridOnlyInCleanDoubleStakeBed(int x, int y)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            var plants = Server.System<PlantHolderSystem>();
            var trellises = Server.System<GardenTrellisSystem>();
            var interaction = Server.System<SharedInteractionSystem>();
            var random = Server.ResolveDependency<IRobustRandom>();

            EntityUid SpawnBed(int tileX, int tileY)
            {
                var tile = new Vector2i(tileX, tileY);
                maps.SetTile(map.Grid.Owner, map.Grid.Comp, tile, map.Tile.Tile);
                return SEntMan.SpawnEntity("hydroponicsSoil", maps.GridTileToLocal(map.Grid.Owner, map.Grid.Comp, tile));
            }

            var center = SpawnBed(0, 0);
            var first = SpawnBed(-x, -y);
            var second = SpawnBed(x, y);
            var gardener = SEntMan.SpawnEntity(null, SEntMan.GetComponent<TransformComponent>(center).Coordinates);
            var cradle = SEntMan.GetComponent<PlantHolderComponent>(center);

            void SetStake(EntityUid bed)
            {
                var coords = SEntMan.GetComponent<TransformComponent>(bed).Coordinates;
                var stake = SEntMan.SpawnEntity("GardenCropStake", coords);
                Assert.That(interaction.InteractUsing(gardener, stake, bed, coords), Is.True);
            }

            void SetMatureCrop(EntityUid bed, ProtoId<SeedPrototype> id)
            {
                var seed = SProtoMan.Index(id).Clone();
                Assert.That(plants.TryPlantSeed(bed, seed), Is.True);
                SEntMan.GetComponent<PlantHolderComponent>(bed).Age = (int)Math.Ceiling(seed.Maturation);
            }

            SetMatureCrop(first, "gardenMint");
            SetMatureCrop(second, "berries");
            SetStake(first);
            SetStake(second);
            SetStake(center);

            random.SetSeed(14);
            trellises.TryGrowHybrids();
            Assert.That(cradle.Seed, Is.Null, "One stake is for a parent bed.");

            SetStake(center);
            SetStake(center);
            Assert.That(SEntMan.GetComponent<GardenTrellisComponent>(center).Stakes, Is.EqualTo(2));

            cradle.WaterLevel = 0;
            random.SetSeed(14);
            trellises.TryGrowHybrids();
            Assert.That(cradle.Seed, Is.Null, "A dry bed does not receive a hybrid.");
            cradle.WaterLevel = 100;

            random.SetSeed(11);
            trellises.TryGrowHybrids();
            Assert.That(cradle.WeedLevel, Is.GreaterThanOrEqualTo(5));

            random.SetSeed(14);
            trellises.TryGrowHybrids();
            Assert.That(cradle.Seed, Is.Null, "Weeds block a roll that otherwise succeeds.");

            var centerCoords = SEntMan.GetComponent<TransformComponent>(center).Coordinates;
            var hoe = SEntMan.SpawnEntity("HydroponicsToolMiniHoe", centerCoords);
            Assert.That(interaction.InteractUsing(gardener, hoe, center, centerCoords), Is.True);
            Assert.That(cradle.WeedLevel, Is.Zero);

            plants.RemovePlant(second);
            SetMatureCrop(second, "tomato");
            random.SetSeed(14);
            trellises.TryGrowHybrids();
            Assert.That(cradle.Seed, Is.Null, "An incompatible pair cannot grow a hybrid.");
            Assert.That(cradle.WeedLevel, Is.GreaterThanOrEqualTo(5), "A ready but incompatible pair can still grow weeds.");
            Assert.That(interaction.InteractUsing(gardener, hoe, center, centerCoords), Is.True);

            plants.RemovePlant(second);
            SetMatureCrop(second, "berries");
            random.SetSeed(14);
            trellises.TryGrowHybrids();
            Assert.That(cradle.Seed?.PacketPrototype, Is.EqualTo("NectarBerrySeeds"));
            Assert.That(cradle.Age, Is.EqualTo(1));
            Assert.That(SEntMan.GetComponent<PlantHolderComponent>(first).Seed?.PacketPrototype, Is.EqualTo("GardenMintSeeds"));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }
}
