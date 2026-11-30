using Content.IntegrationTests.Fixtures;
using Content.Shared.Stacks;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Weapons;

public sealed class BallisticAmmoLoadingTests : GameTest
{
    [Test]
    public async Task RejectedItemKeepsItsStackAndDoesNotLoadAmmo()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var box = SEntMan.SpawnEntity("WeaponTileGunEmpty", map.MapCoords);
            var item = SEntMan.SpawnEntity("Ointment", map.MapCoords);
            var provider = SEntMan.GetComponent<BallisticAmmoProviderComponent>(box);
            var stack = SEntMan.GetComponent<StackComponent>(item);
            var originalCount = stack.Count;

            Assert.That(SEntMan.System<SharedGunSystem>().TryBallisticInsert((box, provider), item, null), Is.False);
            Assert.That(provider.Count, Is.Zero);
            Assert.That(stack.Count, Is.EqualTo(originalCount));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task LoadingFromAStackTransfersExactlyOneItem()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var gun = SEntMan.SpawnEntity("WeaponTileGunEmpty", map.MapCoords);
            var tiles = SEntMan.SpawnEntity("FloorTileItemSteel", map.MapCoords);
            var provider = SEntMan.GetComponent<BallisticAmmoProviderComponent>(gun);
            var stacks = SEntMan.System<SharedStackSystem>();
            stacks.SetCount((tiles, null), 3);

            Assert.That(SEntMan.System<SharedGunSystem>().TryBallisticInsert((gun, provider), tiles, null), Is.True);
            Assert.That(stacks.GetCount(tiles), Is.EqualTo(2));
            Assert.That(provider.Count, Is.EqualTo(1));
            Assert.That(stacks.GetCount(provider.Container.ContainedEntities[0]), Is.EqualTo(1));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }
}
