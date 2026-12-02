using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.Server.Station.Systems;
using Content.Shared.Inventory;
using Content.Shared.Preferences;
using Content.Shared.Preferences.Loadouts;
using Content.Shared.Storage;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Roles;

[TestFixture]
public sealed class SalvageCrossbowLoadoutTest : GameTest
{
    [TestCase("SalvageSpecialistBackpack", "ClothingBackpackSalvage")]
    [TestCase("SalvageSpecialistSatchel", "ClothingBackpackSatchelSalvage")]
    [TestCase("SalvageSpecialistDuffel", "ClothingBackpackDuffelSalvage")]
    public async Task SalvageSpecialistSpawnsWithLoadedCrossbowAndSpareBolts(string loadoutId, string bagId)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var profile = new HumanoidCharacterProfile();
            var loadout = new RoleLoadout("JobSalvageSpecialist");
            loadout.SetDefault(profile, ServerSession, SProtoMan);
            loadout.SelectedLoadouts["SalvageSpecialistBackpack"] = [new Loadout { Prototype = loadoutId }];
            profile.SetLoadout(loadout);

            var specialist = Server.System<StationSpawningSystem>()
                .SpawnPlayerMob(map.GridCoords, "SalvageSpecialist", profile, station: null);
            Assert.That(Server.System<InventorySystem>().TryGetSlotEntity(specialist, "back", out var backpack), Is.True);
            Assert.That(PrototypeId(backpack.Value), Is.EqualTo(bagId));

            var storage = SComp<StorageComponent>(backpack.Value).Container.ContainedEntities;
            var crossbow = storage.Single(entity => PrototypeId(entity) == "WeaponCrossbowSalvage");
            var spares = storage.Single(entity => PrototypeId(entity) == "BoxSalvageCrossbowBolts");
            var chamber = Server.System<SharedContainerSystem>().GetContainer(crossbow, "projectiles");
            Assert.That(chamber.ContainedEntities.Select(PrototypeId), Is.EqualTo(new[] { "SalvageCrossbowBolt" }));
            var bolts = SComp<StorageComponent>(spares).Container.ContainedEntities;
            Assert.That(bolts.Select(PrototypeId), Is.EqualTo(Enumerable.Repeat("SalvageCrossbowBolt", 5)));

            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    private string PrototypeId(EntityUid entity) => SComp<MetaDataComponent>(entity).EntityPrototype.ID;
}
