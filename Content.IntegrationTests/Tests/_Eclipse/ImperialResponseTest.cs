#nullable enable
using System.Linq;
using Content.Client._Goobstation.SetSelector;
using Content.Goobstation.Shared.SetSelector;
using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.ImperialResponse;
using Content.Server._Eclipse.ProtoCore.Components;
using Content.Server.Ghost.Roles.Components;
using Content.Server.Humanoid.Systems;
using Content.Server.Station.Systems;
using Content.Shared._Eclipse.ImperialResponse;
using Content.Shared.Actions;
using Content.Shared.Doors.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Inventory;
using Content.Shared.Movement.Components;
using Content.Shared.Power.EntitySystems;
using Content.Shared.Projectiles;
using Content.Shared.Silicons.StationAi;
using Content.Shared.Station.Components;
using Content.Shared.StationAi;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._Eclipse;

public sealed class ImperialResponseTest : GameTest
{
    private static readonly ProtoId<ImperialDetachmentPrototype> ZeroShift = "ZeroShift";

    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [Test]
    public async Task ZeroShiftDeploysBothOperatorsAndRavenCanControlTheShuttleBattery()
    {
        var map = await Pair.CreateTestMap();
        EntityUid raven = default;
        EntityUid gun = default;
        EntityUid terminal = default;
        EntityUid airlock = default;
        await Server.WaitAssertion(() =>
        {
            var validation = SProtoMan.ValidateDirectory(new ResPath("/Prototypes"), out _);
            Assert.That(validation.Where(pair => pair.Key.Contains("/_Eclipse/ImperialResponse/"))
                // The inherited helmet animation field belongs to the client implementation.
                .Select(pair => (pair.Key, Value: pair.Value.Where(error =>
                    error.ErrorReason != "Field \"behaviours\" not found in \"Content.Server.Light.Components.LightBehaviourComponent\".")))
                .SelectMany(pair => pair.Value.Select(error => $"{pair.Key}: {error.ErrorReason}")), Is.Empty);

            var station = SEntMan.SpawnEntity(null, MapCoordinates.Nullspace);
            SEntMan.AddComponent<StationDataComponent>(station);
            Server.System<StationSystem>().AddGridToStation(station, map.Grid);

            var camera = SEntMan.SpawnEntity(null, map.GridCoords);
            SEntMan.AddComponent<StationAiVisionComponent>(camera);
            var maps = Server.System<SharedMapSystem>();
            var doorPosition = map.GridCoords.Offset(new(1, 0));
            var doorTile = maps.LocalToTile(map.Grid.Owner, map.Grid.Comp, doorPosition);
            maps.SetTile(map.Grid.Owner, map.Grid.Comp, doorTile, map.Tile.Tile);
            airlock = SEntMan.SpawnEntity("Airlock", doorPosition);
            Server.System<SharedPowerReceiverSystem>().SetNeedsPower(airlock, false);

            var zero = SProtoMan.Index(ZeroShift);
            Assert.That(Server.System<ImperialDispatchSystem>().TryDeploy(zero, station, out var shuttle), Is.True);
            var inventory = Server.System<InventorySystem>();
            var roles = SEntMan.EntityQueryEnumerator<GhostRoleComponent, TransformComponent>();
            var count = 0;
            while (roles.MoveNext(out var member, out _, out var xform))
            {
                if (xform.GridUid != shuttle)
                    continue;

                count++;
                Assert.That(inventory.TryGetSlotEntity(member, "ears", out var headset), Is.True);
                Assert.That(SEntMan.GetComponent<MetaDataComponent>(headset!.Value).EntityPrototype?.ID,
                    Is.EqualTo("ClothingHeadsetZeroPotential"));
                if (SEntMan.HasComponent<ZeroShiftOperatorComponent>(member))
                {
                    raven = member;
                    continue;
                }

                Assert.That(inventory.TryGetSlotEntity(member, "back", out var backpack), Is.True);
                Assert.That(inventory.TryGetSlotEntity(member, "pocket1", out var shield), Is.True);
                Assert.That(SEntMan.GetComponent<MetaDataComponent>(shield!.Value).EntityPrototype?.ID,
                    Is.EqualTo("EnergyShieldZeroPotential"));
                Assert.That(SEntMan.EntityQuery<MetaDataComponent, TransformComponent>().Any(pair =>
                    pair.Item1.EntityPrototype?.ID == "EnergySwordZeroPotential" && pair.Item2.ParentUid == backpack),
                    Is.True);
                var keys = SEntMan.EntityQueryEnumerator<ProtoCoreActivationKeyComponent, TransformComponent>();
                Assert.That(keys.MoveNext(out _, out var key, out var keyXform) && key.ZeroShift &&
                    keyXform.ParentUid == backpack, Is.True);
            }

            Assert.That(count, Is.EqualTo(2));
            Assert.That(raven.IsValid(), Is.True);
            var consoles = SEntMan.EntityQueryEnumerator<ZeroShiftConsoleComponent>();
            Assert.That(consoles.MoveNext(out terminal, out _), Is.True);
            gun = SEntMan.EntityQuery<MetaDataComponent>().Single(meta => meta.EntityPrototype?.ID == "ShuttleGunZeroPotential").Owner;
            Assert.That(SEntMan.GetComponent<TransformComponent>(gun).Anchored, Is.True);
            Server.PlayerMan.SetAttachedEntity(ServerSession!, raven);
        });

        await Pair.RunTicksSync(40);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.System<SharedPowerReceiverSystem>().IsPowered(terminal), Is.True);
            SEntMan.EventBus.RaiseLocalEvent(terminal, new InteractHandEvent(raven, terminal), true);
            Assert.That(SEntMan.GetComponent<EyeComponent>(raven).Target, Is.Not.Null);
            Assert.That(SEntMan.HasComponent<RelayInputMoverComponent>(raven), Is.True);
            Assert.That(SEntMan.HasComponent<StationAiOverlayComponent>(raven), Is.True);
        });

        await Pair.RunTicksSync(3);
        await Server.WaitAssertion(() =>
        {
            var battery = Server.System<SharedBatterySystem>();
            var before = battery.GetCharge(gun);
            var fire = new ZeroShiftFireEvent { Target = map.GridCoords };
            SEntMan.EventBus.RaiseLocalEvent(raven, fire, true);
            Assert.That(fire.Handled, Is.True);
            Assert.That(battery.GetCharge(gun), Is.LessThan(before));

            var bolt = new ZeroShiftBoltEvent { Target = airlock };
            Assert.That(Server.System<SharedPowerReceiverSystem>().IsPowered(airlock), Is.True);
            Assert.That(SEntMan.GetComponent<TransformComponent>(airlock).GridUid, Is.EqualTo(map.Grid.Owner));
            SEntMan.EventBus.RaiseLocalEvent(raven, bolt, true);
            Assert.That(bolt.Handled, Is.True);
            Assert.That(Server.System<SharedDoorSystem>().IsBolted(airlock), Is.True);

            var actions = Server.System<SharedActionsSystem>();
            var leave = actions.GetActions(raven).Single(action =>
                SEntMan.GetComponent<MetaDataComponent>(action).EntityPrototype?.ID == "ActionZeroShiftExit");
            actions.PerformAction(raven, leave, predicted: false);
            Assert.That(SEntMan.GetComponent<EyeComponent>(raven).Target, Is.Null);
            Assert.That(SEntMan.HasComponent<RelayInputMoverComponent>(raven), Is.False);
            Assert.That(SEntMan.HasComponent<StationAiOverlayComponent>(raven), Is.False);

            SEntMan.EventBus.RaiseLocalEvent(terminal, new InteractHandEvent(raven, terminal), true);
            Assert.That(SEntMan.GetComponent<EyeComponent>(raven).Target, Is.Not.Null);
            Assert.That(actions.GetActions(raven).Single(action =>
                SEntMan.GetComponent<MetaDataComponent>(action).EntityPrototype?.ID == "ActionZeroShiftExit").Owner,
                Is.EqualTo(leave.Owner));
            actions.PerformAction(raven, leave, predicted: false);
        });
    }

    [Test]
    public async Task ImperialDetachmentsLoadTheShuttleAndSpawnTheirAssignedRosters()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var station = SEntMan.SpawnEntity(null, MapCoordinates.Nullspace);
            SEntMan.AddComponent<StationDataComponent>(station);
            Server.System<StationSystem>().AddGridToStation(station, map.Grid);
            var dispatch = Server.System<ImperialDispatchSystem>();
            var detachments = SProtoMan.EnumeratePrototypes<ImperialDetachmentPrototype>()
                .Where(detachment => detachment.ID != ZeroShift.Id).ToArray();
            Assert.That(detachments.Select(detachment => detachment.ID),
                Is.EquivalentTo(new[] { "IKR", "IPK", "Helios", "Avalon", "Netos" }));
            Assert.That(detachments.Single(detachment => detachment.ID == "Netos").Announcement, Is.Null);
            var inventory = Server.System<InventorySystem>();
            var hands = Server.System<SharedHandsSystem>();
            foreach (var detachment in detachments)
            {
                Assert.That(dispatch.TryDeploy(detachment, station, out var shuttle), Is.True, detachment.ID);
                var ghosts = SEntMan.EntityQueryEnumerator<GhostRoleComponent, TransformComponent>();
                var count = 0;
                var laserMiniguns = 0;
                while (ghosts.MoveNext(out var ghost, out var role, out var transform))
                {
                    if (transform.GridUid != shuttle)
                        continue;

                    count++;
                    Assert.That(role.JobProto, Is.Not.Null, detachment.ID);
                    Assert.That(inventory.TryGetSlotEntity(ghost, "ears", out var headset), Is.True, detachment.ID);
                    Assert.That(SEntMan.GetComponent<MetaDataComponent>(headset!.Value).EntityPrototype?.ID,
                        Is.EqualTo($"ClothingHeadsetImperial{detachment.ID}"));
                    if (hands.GetActiveItem(ghost) is { } held &&
                        SEntMan.GetComponent<MetaDataComponent>(held).EntityPrototype?.ID == "WeaponMinigunImperialLaser")
                        laserMiniguns++;
                }
                Assert.That(count, Is.EqualTo(detachment.Members.Count), detachment.ID);
                Assert.That(laserMiniguns, Is.EqualTo(detachment.ID == "Netos" ? 0 : 1), detachment.ID);
            }
        });
    }

    [TestCase(0, "WeaponShotgunZeroPotential", "BoxShotgunZeroPotentialAP")]
    [TestCase(1, "WeaponMinigunZeroPotential", "MagazineBoxMinigunZeroPotential")]
    public async Task JuggernautClaimsOnlyTheSelectedPrimaryWeapon(int option, string weapon, string ammo)
    {
        var map = await Pair.CreateTestMap();
        EntityUid selector = default;
        NetEntity netSelector = default;
        await Server.WaitAssertion(() =>
        {
            var juggernaut = Server.System<RandomHumanoidSystem>()
                .SpawnRandomHumanoid("ZeroShiftJuggernaut", map.GridCoords, "Juggernaut");
            Server.PlayerMan.SetAttachedEntity(ServerSession!, juggernaut);
            var hands = Server.System<SharedHandsSystem>();
            selector = hands.GetActiveItem(juggernaut)!.Value;
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(selector).EntityPrototype?.ID,
                Is.EqualTo("ZeroShiftPrimarySelector"));
            netSelector = SEntMan.GetNetEntity(selector);
            var use = new UseInHandEvent(juggernaut);
            SEntMan.EventBus.RaiseLocalEvent(selector, use);
            Assert.That(use.Handled, Is.True);
        });

        await Pair.RunTicksSync(10);
        await Client.WaitAssertion(() =>
        {
            var ui = CEntMan.System<SharedUserInterfaceSystem>();
            Assert.That(ui.TryGetOpenUi<SetSelectorBoundUserInterface>(
                CEntMan.GetEntity(netSelector), SetSelectorUIKey.Key, out var bui), Is.True);
            bui!.SendMessage(new SetSelectorChangeSetMessage(option));
            bui.SendMessage(new SetSelectorApproveMessage());
        });

        await Pair.RunTicksSync(10);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(selector), Is.False);
            var gear = SEntMan.EntityQuery<BallisticAmmoProviderComponent, MetaDataComponent>()
                .Where(pair => pair.Item2.EntityPrototype?.ID is
                    "WeaponShotgunZeroPotential" or "WeaponMinigunZeroPotential" or
                    "BoxShotgunZeroPotentialAP" or "MagazineBoxMinigunZeroPotential")
                .ToArray();
            Assert.That(gear.Select(pair => pair.Item2.EntityPrototype!.ID),
                Is.EquivalentTo(new[] { weapon, ammo }));
            Assert.That(gear.All(pair => pair.Item1.Count > 0), Is.True);
            var slug = SEntMan.SpawnEntity("PelletShotgunZeroPotentialAP", MapCoordinates.Nullspace);
            Assert.That(SEntMan.GetComponent<ProjectileComponent>(slug).IgnoreResistances, Is.False);
        });
    }
}
