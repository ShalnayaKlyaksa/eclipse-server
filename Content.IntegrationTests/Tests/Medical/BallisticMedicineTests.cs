using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Medical;

public sealed class BallisticMedicineTests : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task OrdinaryProjectileCreatesAGunshotWound()
    {
        await AddAtmosphere();
        var target = ToServer(await SpawnTarget("MobHuman"));
        await Server.WaitAssertion(() =>
        {
            AimAtChest(target);
            Shoot("WeaponPistolMk58", "BulletPistol", 1);
        });
        await RunSeconds(0.5f);
        await Server.WaitAssertion(() =>
        {
            var chest = SEntMan.GetComponent<AdvancedHealthComponent>(target).BodyParts[BodyPartSlot.Chest];
            var wound = chest.Wounds.Single();
            Assert.That(wound.Type, Is.EqualTo(WoundType.Gunshot));
            Assert.That(wound.ForeignBody, Is.EqualTo(ForeignBodyKind.Bullet));
        });
    }

    [TestCase("WeaponPistolMk58", "BulletPistol", 16f, false)]
    [TestCase("WeaponRevolverMateba", "BulletMagnum", 35f, true)]
    public async Task SixHitsThroughAVestLeaveTimeForFirstAidWithOrdinaryPistolAmmo(
        string weapon, string projectile, float rawPiercingDamage, bool heavy)
    {
        await AddAtmosphere();
        var target = ToServer(await SpawnTarget("MobHuman"));
        await Server.WaitAssertion(() =>
        {
            var coordinates = SEntMan.GetCoordinates(TargetCoords);
            var vest = SEntMan.SpawnEntity("ClothingOuterArmorBasic", coordinates);
            Assert.That(SEntMan.System<InventorySystem>().TryEquip(target, vest, "outerClothing"), Is.True);
            AimAtChest(target);
            Shoot(weapon, projectile, 6);
        });
        await RunSeconds(0.5f);

        await Server.WaitAssertion(() =>
        {
            var applied = SEntMan.System<DamageableSystem>().GetAllDamage(target);
            Assert.That(applied.DamageDict["Piercing"].Float(), Is.EqualTo(rawPiercingDamage * 0.7f * 6).Within(0.2f));

            var health = SEntMan.GetComponent<AdvancedHealthComponent>(target);
            var chest = health.BodyParts[BodyPartSlot.Chest];
            Assert.That(chest.Wounds.Sum(wound => (int) wound.StackCount), Is.EqualTo(6));
            Assert.That(chest.Wounds.All(wound => wound.ExternalBleedingRate > 0f), Is.True);
            Assert.That(health.TraumaLoad, heavy
                ? Is.GreaterThanOrEqualTo(health.CriticalTraumaThreshold)
                : Is.LessThan(health.LethalTraumaThreshold));
        });
        if (heavy)
            return;

        await RunSeconds(15f);
        float externalBleeding = 0f;
        await Server.WaitAssertion(() =>
        {
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(target);
            Assert.That(SEntMan.GetComponent<MobStateComponent>(target).CurrentState, Is.Not.EqualTo(MobState.Dead));
            Assert.That(health.IsHeartStopped, Is.False);
            Assert.That(health.ClinicalLungImpairment, Is.Zero, "Minor penetrations through this vest must leave room for first aid without an emergency chest drain.");
            externalBleeding = health.BodyParts[BodyPartSlot.Chest].Wounds.Sum(wound => wound.ExternalBleedingRate);
            Assert.That(externalBleeding, Is.Positive);

            var location = SEntMan.GetCoordinates(TargetCoords);
            var medic = SEntMan.SpawnEntity("MobHuman", location);
            var dressing = SEntMan.SpawnEntity("AdvancedPressureBandage", location);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(medic, dressing), Is.True);
            var use = new AfterInteractEvent(medic, dressing, target, location, true);
            SEntMan.EventBus.RaiseLocalEvent(dressing, use);
            Assert.That(use.Handled, Is.True);
        });
        await RunSeconds(6f);
        await Server.WaitAssertion(() =>
        {
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(target);
            var chest = health.BodyParts[BodyPartSlot.Chest];
            Assert.That(chest.HasBandage, Is.True);
            Assert.That(chest.Wounds.Sum(wound => wound.ExternalBleedingRate), Is.LessThan(externalBleeding * 0.25f));
            Assert.That(chest.Wounds.Sum(wound => wound.InternalBleedingRate), Is.Positive);
            Assert.That(health.BloodVolume, Is.GreaterThan(health.CriticalBloodVolume));
            Assert.That(health.IsHeartStopped, Is.False);
        });
    }

    private void AimAtChest(EntityUid target)
    {
        var health = SEntMan.GetComponent<AdvancedHealthComponent>(target);
        health.BodyPartHitWeights.Clear();
        health.BodyPartHitWeights[BodyPartSlot.Chest] = 1f;
    }

    private void Shoot(string weapon, string projectile, int count)
    {
        var origin = SEntMan.GetCoordinates(PlayerCoords);
        var gun = SEntMan.SpawnEntity(weapon, origin);
        for (var i = 0; i < count; i++)
        {
            var shot = SEntMan.SpawnEntity(projectile, origin);
            SGun.ShootProjectile(shot, Vector2.UnitX, Vector2.Zero, gun, SPlayer);
        }
    }
}
