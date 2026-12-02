using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.Shared.Inventory;
using Content.Shared.Roles;
using Content.Server.Storage.EntitySystems;
using Content.Shared.Station;
using Content.Shared.Storage;
using Robust.Shared.GameObjects;
using Robust.Shared.Collections;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Roles;

[TestFixture]
public sealed class StartingGearPrototypeStorageTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [TestCase("ClothingBeltMedicalFilled", new[]
    {
        "Brutepack", "Ointment", "Gauze", "AdvancedPressureBandage", "ChemistryBottleSaline",
        "ChemistryBottleBicaridine", "ChemistryBottleDexalin", "ChemistryBottleDylovene",
        "ChemistryBottleHyronalin", "ChemistryBottleKelotane", "ChemistryBottleEpinephrine", "PillCanisterTricordrazine",
    })]
    [TestCase("ClothingBeltMedicalEMTFilled", new[]
    {
        "EclipsePackedCellsONeg", "EclipseRingersPack", "AdvancedPressureBandage", "AdvancedSplint",
        "Tourniquet", "Brutepack", "Ointment", "ChemistryBottleInaprovaline", "ChemistryBottleCharcoal",
    })]
    public async Task FilledMedicalBeltFitsTraumaSuppliesAndMedicine(string prototype, string[] supplies)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var belt = SEntMan.SpawnEntity(prototype, map.GridCoords);
            var contents = SComp<StorageComponent>(belt).Container.ContainedEntities
                .Select(uid => SComp<MetaDataComponent>(uid).EntityPrototype?.ID);
            Assert.That(contents, Is.EquivalentTo(supplies));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase("BoxAshLegionPistolCommissar", 4)]
    [TestCase("CaseAshLegionAKM", 4)]
    [TestCase("CaseAshLegionSMG", 4)]
    [TestCase("CaseAshLegionBulldog", 4)]
    [TestCase("CaseAshLegionInfiltrator", 4)]
    [TestCase("ClothingBackpackDuffelAshLegionAmmoFilled", 8)]
    [TestCase("ClothingBackpackDuffelAshLegionMedical", 0)]
    [TestCase("ClothingBackpackDuffelAshLegionChemistryFilled", 8)]
    [TestCase("ClothingBackpackDuffelAshLegionMedicalBundleFilled", 8)]
    [TestCase("ClothingBackpackDuffelAshLegionFilledStarterKit", 11)]
    [TestCase("ClothingBeltAshLegionWebbingMedFilled", 6)]
    [TestCase("MedkitAshLegionFieldFilled", 7)]
    [TestCase("MedkitFilled", 5)]
    [TestCase("MedkitBurnFilled", 5)]
    [TestCase("MedkitBruteFilled", 7)]
    [TestCase("MedkitOxygenFilled", 5)]
    [TestCase("MedkitAdvancedFilled", 8)]
    [TestCase("MedkitCombatFilled", 8)]
    [TestCase("MedkitToxinFilled", 5)]
    [TestCase("MedkitRadiationFilled", 4)]
    public async Task FilledSupplyFitsItsContainer(string prototype, int count)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var kit = SEntMan.SpawnEntity(prototype, map.GridCoords);
            Assert.That(SComp<StorageComponent>(kit).Container.ContainedEntities, Has.Count.EqualTo(count));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase("AshLegionOperativeGearFull", "AdvancedPressureBandage")]
    [TestCase("AshLegionCommanderGearFull", "AdvancedPressureBandage")]
    [TestCase("AshLegionLoneOperativeGearFull", "AdvancedPressureBandage")]
    [TestCase("AshLegionMedicGearFull", "MedkitAshLegionFieldFilled")]
    public async Task AshLegionOperativeStartsWithMedicalSuppliesAndSpareAmmo(string loadout, string medicalSupply)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var operative = SEntMan.SpawnEntity("MobHuman", map.GridCoords);
            SEntMan.System<SharedStationSpawningSystem>().EquipStartingGear(operative, new ProtoId<StartingGearPrototype>(loadout));
            Assert.That(SEntMan.System<InventorySystem>().TryGetSlotEntity(operative, "back", out var backpack), Is.True);
            var contents = SComp<StorageComponent>(backpack.Value).Container.ContainedEntities
                .Select(uid => SComp<MetaDataComponent>(uid).EntityPrototype?.ID);
            Assert.That(contents, Is.SupersetOf(new[] { "MagazinePistol", medicalSupply }));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    /// <summary>
    /// Checks that a storage fill on a StartingGearPrototype will properly fill
    /// </summary>
    [Test]
    public async Task TestStartingGearStorage()
    {
        var pair = Pair;
        var server = pair.Server;
        var mapSystem = server.System<SharedMapSystem>();
        var storageSystem = server.System<StorageSystem>();

        var protos = server.ProtoMan
            .EnumeratePrototypes<StartingGearPrototype>()
            .Where(p => !p.Abstract)
            .ToList()
            .OrderBy(p => p.ID);

        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitAssertion(() =>
        {
            foreach (var gearProto in protos)
            {
                var ents = new ValueList<EntityUid>();

                foreach (var (slot, entProtos) in gearProto.Storage)
                {
                    ents.Clear();
                    var storageProto = ((IEquipmentLoadout)gearProto).GetGear(slot);
                    if (storageProto == string.Empty)
                        continue;

                    var bag = server.EntMan.SpawnEntity(storageProto, coords);
                    if (entProtos.Count == 0)
                        continue;

                    foreach (var ent in entProtos)
                    {
                        ents.Add(server.EntMan.SpawnEntity(ent, coords));
                    }

                    foreach (var ent in ents)
                    {
                        if (!storageSystem.CanInsert(bag, ent, out _))
                            Assert.Fail($"StartingGearPrototype {gearProto.ID} could not successfully put items into storage {bag.Id}");

                        server.EntMan.DeleteEntity(ent);
                    }
                    server.EntMan.DeleteEntity(bag);
                }
            }

            mapSystem.DeleteMap(testMap.MapId);
        });
    }
}
