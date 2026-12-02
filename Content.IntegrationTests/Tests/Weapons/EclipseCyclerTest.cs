using Content.IntegrationTests.Fixtures;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Weapons;

public sealed class EclipseCyclerTest : GameTest
{
    [Test]
    public async Task SwitchesBetweenIndependentlyLoadedDrums()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var shotgun = SEntMan.SpawnEntity("WeaponEclipseShotgunCycler", map.GridCoords);
            var gun = SEntMan.System<SharedGunSystem>();
            var toggle = SEntMan.System<ItemToggleSystem>();

            Assert.That(gun.GetAmmoCount(shotgun), Is.EqualTo(8));
            AssertNextShell("ShellShotgun");
            Assert.That(gun.GetAmmoCount(shotgun), Is.EqualTo(7));

            Assert.That(toggle.TrySetActive(shotgun, true), Is.True);
            Assert.That(gun.GetAmmoCount(shotgun), Is.EqualTo(8));
            AssertNextShell("ShellShotgunBeanbag");

            Assert.That(toggle.TrySetActive(shotgun, false), Is.True);
            Assert.That(gun.GetAmmoCount(shotgun), Is.EqualTo(7));
            AssertNextShell("ShellShotgun");
            SEntMan.DeleteEntity(map.MapUid);

            void AssertNextShell(string expected)
            {
                var ammo = new TakeAmmoEvent(1, [], map.GridCoords, null);
                SEntMan.EventBus.RaiseLocalEvent(shotgun, ammo);
                Assert.That(ammo.Ammo, Has.Count.EqualTo(1));
                Assert.That(ammo.Ammo[0].Entity, Is.Not.Null);
                var entity = ammo.Ammo[0].Entity!.Value;
                Assert.That(SEntMan.GetComponent<MetaDataComponent>(entity).EntityPrototype?.ID, Is.EqualTo(expected));
            }
        });
    }
}
