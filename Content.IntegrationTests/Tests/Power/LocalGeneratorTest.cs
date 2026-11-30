using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.Server.Materials;
using Content.Server.Power.Components;
using Content.Server.Power.Generator;
using Content.Server.Power.Nodes;
using Content.Shared.NodeContainer;
using Content.Shared.NodeContainer.NodeGroups;
using Content.Shared.Power;
using Content.Shared.Power.Generator;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Power;

public sealed class LocalGeneratorTest : GameTest
{
    [TestPrototypes]
    private const string Prototype = """
        - type: entity
          id: LocalGeneratorTestLoad
          components:
          - type: Transform
            anchored: true
          - type: ExtensionCableReceiver
          - type: ApcPowerReceiver
            powerLoad: 200
        """;

    [Test]
    public async Task SmallGeneratorsSupplyOnlyTheLowVoltageNetwork()
    {
        string[] prototypes =
        [
            "IndustrialCoalGenerator",
            "IndustrialLiquidFuelGenerator",
            "IndustrialGasGenerator",
            "IndustrialFuelCellGenerator",
            "IndustrialGeothermalGenerator",
            "PortableGeneratorJrPacman",
            "PortableGeneratorPacman",
            "PortableGeneratorSuperPacman",
        ];

        var map = await Pair.CreateTestMap();
        var circuits = new (EntityUid Generator, EntityUid Low, EntityUid Medium, EntityUid High)[prototypes.Length];
        EntityUid load = default;
        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            var transforms = Server.System<SharedTransformSystem>();
            for (var i = 0; i < prototypes.Length; i++)
            {
                var tile = map.Tile.GridIndices + new Vector2i(i, 0);
                maps.SetTile(map.Grid, tile, map.Tile.Tile);
                var coords = maps.GridTileToLocal(map.Grid.Owner, map.Grid.Comp, tile);
                var low = SEntMan.SpawnEntity("CableApcExtension", coords);
                var medium = SEntMan.SpawnEntity("CableMV", coords);
                var high = SEntMan.SpawnEntity("CableHV", coords);
                var generator = SEntMan.SpawnEntity(prototypes[i], coords);
                Assert.That(transforms.AnchorEntity(generator), Is.True);
                circuits[i] = (generator, low, medium, high);
            }

            load = SEntMan.SpawnEntity("LocalGeneratorTestLoad", map.GridCoords);
            var coal = circuits[0].Generator;
            Assert.That(Server.System<MaterialStorageSystem>().TryChangeMaterialAmount(coal, "Coal", 1000), Is.True);
            Server.System<GeneratorSystem>().SetFuelGeneratorOn(coal, true);
        });

        await RunSeconds(4);
        await Server.WaitAssertion(() =>
        {
            foreach (var (generator, low, medium, high) in circuits)
            {
                var supplier = SEntMan.GetComponent<PowerSupplierComponent>(generator);
                var electricalNodes = SEntMan.GetComponent<NodeContainerComponent>(generator).Nodes.Values.OfType<CableDeviceNode>();
                Assert.That(electricalNodes.Select(node => node.NodeGroupID), Is.EqualTo(new[] { NodeGroupID.Apc }));
                Assert.That(supplier.Voltage, Is.EqualTo(Voltage.Apc));
                Assert.That(supplier.Net, Is.Not.Null);
                Assert.That(supplier.Net, Is.SameAs(SEntMan.GetComponent<NodeContainerComponent>(low).Nodes["power"].NodeGroup));
                Assert.That(supplier.Net, Is.Not.SameAs(SEntMan.GetComponent<NodeContainerComponent>(medium).Nodes["power"].NodeGroup));
                Assert.That(supplier.Net, Is.Not.SameAs(SEntMan.GetComponent<NodeContainerComponent>(high).Nodes["power"].NodeGroup));
                Assert.That(SEntMan.HasComponent<PowerSwitchableComponent>(generator), Is.False);
            }

            var receiver = SEntMan.GetComponent<ApcPowerReceiverComponent>(load);
            Assert.That(receiver.PowerReceived, Is.EqualTo(receiver.Load).Within(0.01f));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }
}
