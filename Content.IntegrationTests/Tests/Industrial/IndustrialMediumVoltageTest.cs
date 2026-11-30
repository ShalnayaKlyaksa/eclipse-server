using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.Industrial;
using Content.Server.Power.Components;
using Content.Server.Stack;
using Content.Shared._Eclipse.Industrial;
using Content.Shared._Eclipse.Industrial.Prototypes;
using Content.Shared.Stacks;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Industrial;

public sealed class IndustrialMediumVoltageTest : GameTest
{
    [TestPrototypes]
    private const string Prototypes = """
        - type: entity
          id: EclipseTestFactorySupply
          components:
          - type: Transform
            anchored: true
          - type: PowerSupplier
            voltage: Medium
            node: output
            supplyRate: 2000
            supplyRampTolerance: 60000
          - type: NodeContainer
            nodes:
              output: !type:CableDeviceNode
                nodeGroupID: MVPower
        """;

    [Test]
    public async Task FactoryDrawsFromMediumVoltageAndWaitsThroughBrownout()
    {
        var map = await Pair.CreateTestMap();
        EntityUid machine = default;
        IndustrialProcessorComponent processor = default!;
        PowerConsumerComponent consumer = default!;
        PowerSupplierComponent source = default!;

        await Server.WaitAssertion(() =>
        {
            machine = SEntMan.SpawnEntity("IndustrialVacuumFurnace", map.GridCoords);
            processor = SEntMan.GetComponent<IndustrialProcessorComponent>(machine);
            consumer = SEntMan.GetComponent<PowerConsumerComponent>(machine);
            var apc = SEntMan.GetComponent<ApcPowerReceiverComponent>(machine);
            apc.Powered = true;
            Assert.That(apc.Load, Is.Zero, "The factory puts no load on its room APC.");
            Assert.That(consumer.DrawRate, Is.EqualTo(50));

            processor.SelectedRecipe = new ProtoId<IndustrialRecipePrototype>("Advanced14ZoneRefining");
            SEntMan.GetComponent<IndustrialMachineKnowledgeComponent>(machine).Technologies.Add("IndustrialVacuumProcessing");
            var input = Server.System<SharedContainerSystem>().GetContainer(machine, processor.InputContainerId);
            var silicon = SEntMan.SpawnEntity("IndustrialPolySilicon", map.GridCoords);
            var stack = SEntMan.GetComponent<StackComponent>(silicon);
            Server.System<StackSystem>().SetCount((silicon, stack), 2);
            Assert.That(Server.System<SharedContainerSystem>().Insert(silicon, input), Is.True);
            Assert.That(processor.IsWorking, Is.False, "A powered room APC does not start an MV machine.");

            var maps = Server.System<SharedMapSystem>();
            var supplyTile = map.Tile.GridIndices + new Vector2i(1, 0);
            maps.SetTile(map.Grid.Owner, map.Grid.Comp, supplyTile, map.Tile.Tile);
            var supplyCoords = maps.GridTileToLocal(map.Grid.Owner, map.Grid.Comp, supplyTile);
            SEntMan.SpawnEntity("CableMV", map.GridCoords);
            SEntMan.SpawnEntity("CableMV", supplyCoords);
            var generator = SEntMan.SpawnEntity("EclipseTestFactorySupply", supplyCoords);
            source = SEntMan.GetComponent<PowerSupplierComponent>(generator);
        });

        Server.RunTicks(6);
        await Server.WaitAssertion(() =>
        {
            Assert.That(processor.IsWorking, Is.True, "Standby power lets the machine request its full processing load.");
            Assert.That(consumer.DrawRate, Is.EqualTo(24000).Within(0.1));
            Assert.That(consumer.ReceivedPower, Is.EqualTo(2000).Within(0.1));
            Assert.That(processor.ProcessingAccumulator, Is.Zero);
            source.MaxSupply = 60000;
        });

        Server.RunTicks(6);
        await Server.WaitAssertion(() =>
        {
            Assert.That(consumer.ReceivedPower, Is.EqualTo(24000).Within(0.1));
            Assert.That(processor.ProcessingAccumulator, Is.Positive);
            Server.System<IndustrialProcessorSystem>().UpgradeMachine((machine, processor), MachineTier.Perfect, "PerfectIndustrialVacuumFurnace");
            Assert.That(consumer.DrawRate, Is.EqualTo(37500).Within(0.1));
        });

        Server.RunTicks(6);
        await Server.WaitAssertion(() =>
        {
            Assert.That(consumer.ReceivedPower, Is.EqualTo(37500).Within(0.1));
            Server.System<IndustrialProcessorSystem>().Update(12);
            Assert.That(processor.IsWorking, Is.False);
            Assert.That(consumer.DrawRate, Is.EqualTo(50));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }
}
