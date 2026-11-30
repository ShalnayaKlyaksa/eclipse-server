using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.Server.Ame;
using Content.Server.Ame.Components;
using Content.Server.Ame.EntitySystems;
using Content.Server.GameTicking;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Power.NodeGroups;
using Content.Server.Power.Pow3r;
using Content.Shared.Maps;
using Content.Shared.Ame.Components;
using Content.Shared.Power.Components;
using Content.Shared.NodeContainer;
using Robust.Server.GameObjects;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Power;

public sealed class StationPowerTests : GameTest
{
    /// <summary>
    /// How long the station should be able to survive on stored power if nothing is changed from round start.
    /// </summary>
    private const float MinimumPowerDurationSeconds = 10 * 60;

    private static readonly string[] GameMaps =
    [
        "Bagel",
        "Box",
        "Elkridge",
        "Fland",
        "Marathon",
        "Oasis",
        "Packed",
        "Plasma",
        "Relic",
        "Snowball",
        "Reach",
        "Exo",
    ];

    public override PoolSettings PoolSettings => new ()
    {
        Dirty = true,
    };

    [Test]
    public async Task BoxStartsWithAWorkingStationEngine()
    {
        EntityUid controller = default;
        await Server.WaitAssertion(() =>
        {
            // Game map prototypes are registered only on the server.
            ProtoId<GameMapPrototype> box = "Box";
            var map = SProtoMan.Index(box);
            Server.System<GameTicker>().LoadGameMap(map, out _, DeserializationOptions.Default with { InitializeMaps = true });
        });
        await Server.WaitRunTicks(2);

        await Server.WaitAssertion(() =>
        {
            var furnaces = SEntMan.EntityQueryEnumerator<PowerConsumerComponent, MetaDataComponent>();
            var controllers = SEntMan.EntityQueryEnumerator<AmeControllerComponent>();
            Assert.That(controllers.MoveNext(out controller, out _), Is.True);
            Assert.That(controllers.MoveNext(out _, out _), Is.False);
            var nodes = SEntMan.GetComponent<NodeContainerComponent>(controller);
            Assert.That(nodes.Nodes["ame"].NodeGroup, Is.TypeOf<AmeNodeGroup>());
            Assert.That(((AmeNodeGroup) nodes.Nodes["ame"].NodeGroup).CoreCount, Is.EqualTo(4));

            var supplier = SEntMan.GetComponent<PowerSupplierComponent>(controller);
            Assert.That(supplier.Net, Is.TypeOf<PowerNet>());
            Assert.That(((PowerNet) supplier.Net).Chargers, Is.Not.Empty);
            var containers = Server.System<SharedContainerSystem>();
            var fuel = containers.GetContainer(controller, SharedAmeControllerComponent.FuelSlotId)
                .ContainedEntities.Single();
            Assert.That(SEntMan.GetComponent<AmeFuelContainerComponent>(fuel).FuelAmount, Is.Positive);

            PowerConsumerComponent furnace = null;
            while (furnaces.MoveNext(out var consumer, out var metadata))
            {
                if (metadata.EntityPrototype?.ID == "IndustrialBlastFurnace")
                    furnace = consumer;
            }
            Assert.That((furnace?.Net as PowerNet)?.Dischargers, Is.Not.Empty, "The mapped furnace needs an active MV feed.");

            Server.System<AmeControllerSystem>().SetInjecting(controller, true);
        });
        await RunSeconds(11);

        await Server.WaitAssertion(() =>
        {
            var supplier = SEntMan.GetComponent<PowerSupplierComponent>(controller);
            Assert.That(supplier.MaxSupply, Is.EqualTo(180618f).Within(1));
        });
    }

    [Explicit]
    [Test, TestCaseSource(nameof(GameMaps))]
    public async Task TestStationStartingPowerWindow(string mapProtoId)
    {
        var pair = Pair;
        var server = pair.Server;

        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;
        var ticker = entMan.System<GameTicker>();
        var batterySys = entMan.System<BatterySystem>();

        // Load the map
        await server.WaitAssertion(() =>
        {
            Assert.That(protoMan.TryIndex<GameMapPrototype>(mapProtoId, out var mapProto));
            var opts = DeserializationOptions.Default with { InitializeMaps = true };
            ticker.LoadGameMap(mapProto, out var mapId, opts);
        });

        // Let powernet set up
        await server.WaitRunTicks(1);

        // Find the power network with the greatest stored charge in its batteries.
        // This keeps backup SMESes out of the calculation.
        var networks = new Dictionary<PowerState.Network, float>();
        var batteryQuery = entMan.EntityQueryEnumerator<PowerNetworkBatteryComponent, BatteryComponent, NodeContainerComponent>();
        while (batteryQuery.MoveNext(out var uid, out _, out var battery, out var nodeContainer))
        {
            if (!nodeContainer.Nodes.TryGetValue("output", out var node))
                continue;
            if (node.NodeGroup is not IBasePowerNet group)
                continue;
            networks.TryGetValue(group.NetworkNode, out var charge);
            var currentCharge = batterySys.GetCharge((uid, battery));
            networks[group.NetworkNode] = charge + currentCharge;
        }
        var totalStartingCharge = networks.MaxBy(n => n.Value).Value;

        // Find how much charge all the APC-connected devices would like to use per second.
        var totalAPCLoad = 0f;
        var receiverQuery = entMan.EntityQueryEnumerator<ApcPowerReceiverComponent>();
        while (receiverQuery.MoveNext(out _, out var receiver))
        {
            totalAPCLoad += receiver.Load;
        }

        var estimatedDuration = totalStartingCharge / totalAPCLoad;
        var requiredStoredPower = totalAPCLoad * MinimumPowerDurationSeconds;
        Assert.Multiple(() =>
        {
            Assert.That(estimatedDuration, Is.GreaterThanOrEqualTo(MinimumPowerDurationSeconds),
                $"Initial power for {mapProtoId} does not last long enough! Needs at least {MinimumPowerDurationSeconds}s " +
                $"but estimated to last only {estimatedDuration}s!");
            Assert.That(totalStartingCharge, Is.GreaterThanOrEqualTo(requiredStoredPower),
                $"Needs at least {requiredStoredPower - totalStartingCharge} more stored power!");
        });
    }

    [Test, TestCaseSource(nameof(GameMaps))]
    public async Task TestApcLoad(string mapProtoId)
    {
        var pair = Pair;
        var server = pair.Server;

        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;
        var ticker = entMan.System<GameTicker>();
        var xform = entMan.System<TransformSystem>();

        // Load the map
        await server.WaitAssertion(() =>
        {
            Assert.That(protoMan.TryIndex<GameMapPrototype>(mapProtoId, out var mapProto));
            var opts = DeserializationOptions.Default with { InitializeMaps = true };
            ticker.LoadGameMap(mapProto, out var mapId, opts);
        });

        // Wait long enough for power to ramp up, but before anything can trip
        await pair.RunSeconds(2);

        // Check that no APCs start overloaded
        var apcQuery = entMan.EntityQueryEnumerator<ApcComponent, PowerNetworkBatteryComponent>();
        Assert.Multiple(() =>
        {
            while (apcQuery.MoveNext(out var uid, out var apc, out var battery))
            {
                // Uncomment the following line to log starting APC load to the console
                //Console.WriteLine($"ApcLoad:{mapProtoId}:{uid}:{battery.CurrentSupply}");
                if (xform.TryGetMapOrGridCoordinates(uid, out var coord))
                {
                    Assert.That(apc.MaxLoad, Is.GreaterThanOrEqualTo(battery.CurrentSupply),
                            $"APC {uid} on {mapProtoId} ({coord.Value.X}, {coord.Value.Y}) is overloaded {battery.CurrentSupply} / {apc.MaxLoad}");
                }
                else
                {
                    Assert.That(apc.MaxLoad, Is.GreaterThanOrEqualTo(battery.CurrentSupply),
                            $"APC {uid} on {mapProtoId} is overloaded {battery.CurrentSupply} / {apc.MaxLoad}");
                }
            }
        });
    }
}
