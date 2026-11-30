using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.Industrial;
using Content.Shared._Eclipse.Industrial;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Stacks;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Industrial;

public sealed class MilitaryAssemblyTest : GameTest
{
    [Test]
    public async Task OnlyMilitaryAssemblerCanSelectAmmunitionAndNeedsComponents()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            const string recipe = "IndustrialAssembleMagazineBoxPistol";
            var civilian = SEntMan.SpawnEntity("PerfectIndustrialAssembler", map.GridCoords);
            var military = SEntMan.SpawnEntity("MilitaryIndustrialAssembler", map.GridCoords);
            foreach (var machine in new[] { civilian, military })
            {
                SEntMan.GetComponent<IndustrialMachineKnowledgeComponent>(machine).Technologies.Add("LethalAmmunition");
                SEntMan.EventBus.RaiseLocalEvent(machine, new IndustrialProcessorRecipeMessage(recipe) { Actor = machine });
            }

            Assert.That(SEntMan.GetComponent<IndustrialProcessorComponent>(civilian).SelectedRecipe, Is.Null);
            var processor = SEntMan.GetComponent<IndustrialProcessorComponent>(military);
            Assert.That(processor.SelectedRecipe?.Id, Is.EqualTo(recipe));
            processor.CanWorkWithoutPower = true;

            var containers = SEntMan.System<SharedContainerSystem>();
            var input = containers.GetContainer(military, processor.InputContainerId);
            var stacks = SEntMan.System<SharedStackSystem>();
            var steel = SEntMan.SpawnEntity("SheetSteel1", map.GridCoords);
            stacks.SetCount((steel, null), 6);
            Assert.That(containers.Insert(steel, input), Is.True);
            Assert.That(processor.IsWorking, Is.False);

            var parts = SEntMan.SpawnEntity("IndustrialAmmunitionComponents", map.GridCoords);
            stacks.SetCount((parts, null), 3);
            Assert.That(containers.Insert(parts, input), Is.True);
            Assert.That(processor.IsWorking, Is.True);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task CivilianAssemblerCancelsAnArmsBatchSavedBeforeTheRecipeMoved()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var machine = SEntMan.SpawnEntity("PerfectIndustrialAssembler", map.GridCoords);
            var processor = SEntMan.GetComponent<IndustrialProcessorComponent>(machine);
            processor.CanWorkWithoutPower = true;
            processor.AutoStart = false;
            processor.CurrentRecipe = new("IndustrialAssembleMagazineBoxPistol");
            processor.IsWorking = true;
            processor.ProcessingTime = 10;

            var containers = SEntMan.System<SharedContainerSystem>();
            var input = containers.GetContainer(machine, processor.InputContainerId);
            var stacks = SEntMan.System<SharedStackSystem>();
            var steel = SEntMan.SpawnEntity("SheetSteel1", map.GridCoords);
            var parts = SEntMan.SpawnEntity("IndustrialAmmunitionComponents", map.GridCoords);
            stacks.SetCount((steel, null), 6);
            stacks.SetCount((parts, null), 3);
            Assert.That(containers.Insert(steel, input), Is.True);
            // A map can deserialize items in a machine from recipes it no longer supports.
            SEntMan.GetComponent<IndustrialMachineKnowledgeComponent>(machine).Technologies.Add("LethalAmmunition");
            Assert.That(containers.Insert(parts, input, force: true), Is.True);

            Server.System<IndustrialProcessorSystem>().Update(10);

            Assert.That(processor.IsWorking, Is.False);
            Assert.That(processor.CurrentRecipe, Is.Null);
            Assert.That(input.ContainedEntities, Has.Count.EqualTo(2));
            Assert.That(containers.GetContainer(machine, processor.OutputContainerId).ContainedEntities, Is.Empty);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task ManufacturedBallisticWeaponsStartUnloaded()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var slots = SEntMan.System<ItemSlotsSystem>();
            foreach (var prototype in new[] { "WeaponPistolMk58Unloaded", "WeaponSubMachineGunWt550Unloaded", "WeaponRifleLecterUnloaded" })
            {
                var gun = SEntMan.SpawnEntity(prototype, map.MapCoords);
                Assert.That(slots.TryGetSlot(gun, "gun_magazine", out var magazine), Is.True, prototype);
                Assert.That(slots.TryGetSlot(gun, "gun_chamber", out var chamber), Is.True, prototype);
                Assert.That(magazine?.Item, Is.Null, prototype);
                Assert.That(chamber?.Item, Is.Null, prototype);
            }

            var shotgun = SEntMan.SpawnEntity("WeaponShotgunEnforcerUnloaded", map.MapCoords);
            Assert.That(SEntMan.GetComponent<BallisticAmmoProviderComponent>(shotgun).Count, Is.Zero);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }
}
