using Content.IntegrationTests.Fixtures;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared.NodeContainer;
using Content.Shared.Power;
using Content.Shared.Power.Components;
using Content.Shared.Wires;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Power;

public sealed class ProtoCorePowerTest : GameTest
{
    [TestPrototypes]
    private const string Prototypes = """
        - type: entity
          id: ProtoCoreTestGenerator
          components:
          - type: Transform
            anchored: true
          - type: NodeContainer
            nodes:
              output:
                !type:CableDeviceNode
                nodeGroupID: HVPower
          - type: PowerSupplier
            voltage: High
            node: output
            supplyRate: 200000
            supplyRampTolerance: 200000

        - type: entity
          id: ProtoCoreTestLoad
          components:
          - type: Transform
            anchored: true
          - type: NodeContainer
            nodes:
              input:
                !type:CableDeviceNode
                nodeGroupID: MVPower
          - type: PowerConsumer
            voltage: Medium
            node: input
            drawRate: 20000
        """;

    [Test]
    public async Task ChargingCableJoinsAndDrawsBranchesOnlyOnItsOwnLayer()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            var groups = Server.System<NodeGroupSystem>();
            var appearance = Server.System<SharedAppearanceSystem>();
            var center = map.Tile.GridIndices;
            var north = center + new Vector2i(0, 1);
            var east = center + new Vector2i(1, 0);
            maps.SetTile(map.Grid, north, map.Tile.Tile);
            maps.SetTile(map.Grid, east, map.Tile.Tile);

            EntityUid Spawn(string id, Vector2i tile) =>
                SEntMan.SpawnEntity(id, maps.GridTileToLocal(map.Grid.Owner, map.Grid.Comp, tile));

            var cable = Spawn("CableSmesCharging", center);
            foreach (var prototype in new[] { "CableHV", "CableMV", "CableApcExtension", "ProtoCoreCable" })
            {
                Spawn(prototype, center);
                Spawn(prototype, north);
                Spawn(prototype, east);
            }

            groups.ForceUpdate();
            var node = SEntMan.GetComponent<NodeContainerComponent>(cable).Nodes["power"];
            using var assertions = Assert.EnterMultipleScope();
            Assert.That(node.ReachableNodes, Is.Empty);
            Assert.That(appearance.TryGetData<WireVisDirFlags>(cable, WireVisVisuals.ConnectedMask, out var mask), Is.True);
            Assert.That(mask, Is.EqualTo(WireVisDirFlags.None));

            var other = Spawn("CableSmesCharging", east);
            groups.ForceUpdate();
            var otherNode = SEntMan.GetComponent<NodeContainerComponent>(other).Nodes["power"];
            Assert.That(node.ReachableNodes, Is.EquivalentTo(new[] { otherNode }));
            Assert.That(otherNode.ReachableNodes, Is.EquivalentTo(new[] { node }));
            Assert.That(appearance.TryGetData<WireVisDirFlags>(cable, WireVisVisuals.ConnectedMask, out mask), Is.True);
            Assert.That(mask, Is.EqualTo(WireVisDirFlags.East));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task ChargesNearbyAndWiredStorageAndSwitchesToIsolatedReserve()
    {
        var map = await Pair.CreateTestMap();
        EntityUid generator = default, transfer = default, reserve = default, load = default;
        EntityUid nearby = default, wired = default, unconnected = default;
        EntityUid mainCable = default, reserveCable = default, chargingCable = default, legacySmes = default;
        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            for (var x = 0; x <= 4; x++)
            for (var y = 0; y <= 6; y++)
                maps.SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);

            EntityUid Spawn(string id, int x, int y) =>
                SEntMan.SpawnEntity(id, maps.GridTileToLocal(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y)));

            generator = Spawn("ProtoCoreTestGenerator", 0, 0);
            for (var y = 0; y <= 5; y++)
                Spawn("CableHV", 0, y);
            mainCable = Spawn("CableHV", 1, 0);
            Spawn("CableHV", 2, 0);
            transfer = Spawn("AutomaticTransferSubstation", 1, 0);
            reserveCable = Spawn("ProtoCoreCable", 1, 0);
            Spawn("ProtoCoreCable", 2, 0);
            reserve = Spawn("ProtoCoreSMES", 2, 0);
            Spawn("CableMV", 1, 0);
            load = Spawn("ProtoCoreTestLoad", 1, 0);

            Spawn("SmesCharger", 0, 2);
            nearby = Spawn("SMESBasicEmpty", 0, 3);
            chargingCable = Spawn("CableSmesCharging", 0, 2);
            Spawn("CableSmesCharging", 1, 2);
            Spawn("CableSmesCharging", 2, 2);
            wired = Spawn("SMESBasicEmpty", 2, 2);
            Spawn("CableHV", 1, 1);
            unconnected = Spawn("SMESBasicEmpty", 1, 1);

            // The old directional terminal splits the wires under it and the SMES to its north.
            var terminal = Spawn("CableTerminal", 0, 4);
            Server.System<SharedTransformSystem>().SetLocalRotation(terminal, Angle.FromDegrees(180));
            legacySmes = Spawn("SMESBasicEmpty", 0, 5);
        });

        await RunSeconds(4);
        await Server.WaitAssertion(() =>
        {
            using var assertions = Assert.EnterMultipleScope();
            var charger = SEntMan.GetComponent<BatteryChargerComponent>(transfer);
            Assert.That(charger.Voltage, Is.EqualTo(Voltage.High));
            Assert.That(SEntMan.GetComponent<PowerConsumerComponent>(load).ReceivedPower, Is.EqualTo(20000).Within(1));
            Assert.That(SEntMan.GetComponent<PowerNetworkBatteryComponent>(reserve).CurrentSupply, Is.Zero);
            Assert.That(SEntMan.GetComponent<BatteryComponent>(nearby).LastCharge, Is.GreaterThan(0), "Adjacent storage");
            Assert.That(SEntMan.GetComponent<BatteryComponent>(wired).LastCharge, Is.GreaterThan(0), "Wired storage");
            Assert.That(SEntMan.GetComponent<BatteryComponent>(legacySmes).LastCharge, Is.GreaterThan(0), "Legacy terminal");
            Assert.That(SEntMan.GetComponent<BatteryComponent>(unconnected).LastCharge, Is.Zero, "Unconnected storage");
            Assert.That(charger.Net, Is.SameAs(SEntMan.GetComponent<NodeContainerComponent>(mainCable).Nodes["power"].NodeGroup));
            Assert.That(charger.Net, Is.Not.SameAs(SEntMan.GetComponent<NodeContainerComponent>(reserveCable).Nodes["power"].NodeGroup));
            Assert.That(charger.Net, Is.Not.SameAs(SEntMan.GetComponent<NodeContainerComponent>(chargingCable).Nodes["power"].NodeGroup));
            SEntMan.GetComponent<PowerSupplierComponent>(generator).MaxSupply = 500;
        });

        await RunSeconds(3);
        await Server.WaitAssertion(() =>
        {
            using var assertions = Assert.EnterMultipleScope();
            Assert.That(SEntMan.GetComponent<BatteryChargerComponent>(transfer).Voltage, Is.EqualTo(Voltage.ProtoCore));
            Assert.That(SEntMan.GetComponent<PowerNetworkBatteryComponent>(reserve).CurrentSupply, Is.GreaterThan(0));
            Assert.That(SEntMan.GetComponent<PowerConsumerComponent>(load).ReceivedPower, Is.EqualTo(20000).Within(1));
            SEntMan.GetComponent<PowerSupplierComponent>(generator).MaxSupply = 200000;
        });

        await RunSeconds(3);
        await Server.WaitAssertion(() =>
        {
            using var assertions = Assert.EnterMultipleScope();
            Assert.That(SEntMan.GetComponent<BatteryChargerComponent>(transfer).Voltage, Is.EqualTo(Voltage.High));
            Assert.That(SEntMan.GetComponent<PowerNetworkBatteryComponent>(reserve).CurrentSupply, Is.Zero);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }
}
