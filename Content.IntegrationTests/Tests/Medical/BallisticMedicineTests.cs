using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Storage;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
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
            AimAt(target, BodyPartSlot.Chest);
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

    [TestCase(BodyPartSlot.Chest)]
    [TestCase(BodyPartSlot.Head)]
    public async Task OneAshLegionBuckshotLeavesAnUnarmoredPatientAlive(BodyPartSlot slot)
    {
        await AddAtmosphere();
        var target = await SpawnTarget("MobHuman");
        var patient = ToServer(target);
        await Server.WaitAssertion(() => AimAt(patient, slot));
        var gun = await ReadyGun("WeaponShotgunAshLegionBulldog");
        await FireOneRound(gun, target);

        await Server.WaitAssertion(() =>
        {
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var wounds = health.BodyParts[slot].Wounds;
            Assert.That(GetPiercingDamage(patient), Is.EqualTo(32f).Within(0.2f));
            Assert.That(wounds.Sum(wound => (int) wound.StackCount), Is.EqualTo(4));
            Assert.That(health.TraumaLoad, Is.LessThan(health.CriticalTraumaThreshold));
            Assert.That(SEntMan.GetComponent<MobStateComponent>(patient).CurrentState, Is.EqualTo(MobState.Alive));
        });
    }

    [TestCase("WeaponShotgunAshLegionBulldog", null, "ClothingOuterArmorBulletproof", 12.8f, false, false)]
    [TestCase("WeaponShotgunAshLegionBulldog", "MagazineShotgunSlug", "ClothingOuterArmorBulletproof", 12f, true, false)]
    [TestCase("WeaponRifleLecter", null, "ClothingOuterHardsuitAshLegion", 9.69f, true, true)]
    public async Task TwoShotsThroughArmorLeaveTimeForFirstAid(
        string weapon, string magazine, string armor, float damagePerShot, bool woundsExpected, bool deployHelmet)
    {
        await AddAtmosphere();
        var target = await SpawnTarget("MobHuman");
        var patient = ToServer(target);
        await Server.WaitAssertion(() =>
        {
            var vest = SEntMan.SpawnEntity(armor, SEntMan.GetCoordinates(TargetCoords));
            var inventory = SEntMan.System<InventorySystem>();
            Assert.That(inventory.TryEquip(patient, vest, "outerClothing"), Is.True);
            if (deployHelmet)
            {
                SEntMan.EventBus.RaiseLocalEvent(vest, new ToggleClothingEvent { Performer = patient });
                Assert.That(inventory.TryGetSlotEntity(patient, "head", out _), Is.True);
            }
            AimAt(patient, BodyPartSlot.Chest);
        });
        var gun = await ReadyGun(weapon, magazine);

        await FireOneRound(gun, target);
        await Server.WaitAssertion(() => Assert.That(GetPiercingDamage(patient), Is.EqualTo(damagePerShot).Within(0.2f)));
        await FireOneRound(gun, target);
        // Check damage before the observation period, since living humans passively heal Piercing damage.
        await Server.WaitAssertion(() => Assert.That(GetPiercingDamage(patient), Is.EqualTo(damagePerShot * 2f).Within(0.2f)));
        await RunSeconds(10f);

        await Server.WaitAssertion(() =>
        {
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            Assert.That(health.BodyParts[BodyPartSlot.Chest].Wounds.Any(), Is.EqualTo(woundsExpected));
            Assert.That(health.IsHeartStopped, Is.False);
            Assert.That(health.BloodVolume, Is.GreaterThan(health.CriticalBloodVolume));
            Assert.That(SEntMan.GetComponent<MobStateComponent>(patient).CurrentState, Is.EqualTo(MobState.Alive));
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
            AimAt(target, BodyPartSlot.Chest);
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
            var kit = SEntMan.SpawnEntity("MedkitFilled", location);
            var supplies = SEntMan.GetComponent<StorageComponent>(kit).Container.ContainedEntities;
            var dressing = supplies.First(item => SEntMan.GetComponent<MetaDataComponent>(item).EntityPrototype?.ID == "AdvancedPressureBandage");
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

    [TestCase("ClothingOuterArmorBasic", null, 26.6f)]
    [TestCase("ClothingOuterZeroPotentialRaven", null, 17.1f)]
    [TestCase("ClothingOuterZeroPotentialRaven", "ClothingHeadZeroPotentialRaven", 15.39f)]
    [TestCase("ClothingOuterZeroPotential", "ClothingHeadZeroPotential", 2.73f)]
    public async Task LimitSlugPenetratesAStandardVestButRespectsZeroShiftArmor(
        string armor, string helmet, float damagePerShot)
    {
        await AddAtmosphere();
        var target = await SpawnTarget("MobHuman");
        var patient = ToServer(target);
        var standardVest = armor == "ClothingOuterArmorBasic";
        var hitZone = standardVest ? BodyPartSlot.Chest : BodyPartSlot.Head;
        await Server.WaitAssertion(() =>
        {
            var coordinates = SEntMan.GetCoordinates(TargetCoords);
            var inventory = SEntMan.System<InventorySystem>();
            Assert.That(inventory.TryEquip(patient, SEntMan.SpawnEntity(armor, coordinates), "outerClothing"), Is.True);
            if (!standardVest)
                Assert.That(inventory.TryEquip(patient, SEntMan.SpawnEntity("ClothingMaskZeroPotential", coordinates), "mask"), Is.True);
            if (helmet != null)
                Assert.That(inventory.TryEquip(patient, SEntMan.SpawnEntity(helmet, coordinates), "head"), Is.True);
            AimAt(patient, hitZone);
        });

        var gun = await ReadyGun("WeaponShotgunZeroPotential");
        await FireOneRound(gun, target);
        await Server.WaitAssertion(() => Assert.That(GetPiercingDamage(patient), Is.EqualTo(damagePerShot).Within(0.2f)));

        if (standardVest)
        {
            await Server.WaitAssertion(() =>
            {
                var wounds = SEntMan.GetComponent<AdvancedHealthComponent>(patient).BodyParts[hitZone].Wounds;
                Assert.That(wounds.Any(wound => wound.Type is WoundType.Gunshot or WoundType.Puncture), Is.True);
            });
            return;
        }

        await FireOneRound(gun, target);
        await FireOneRound(gun, target);
        await Server.WaitAssertion(() => Assert.That(GetPiercingDamage(patient), Is.EqualTo(damagePerShot * 3f).Within(0.2f)));
        await RunSeconds(10f);
        await Server.WaitAssertion(() =>
        {
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            Assert.That(health.TraumaLoad, Is.LessThan(health.LethalTraumaThreshold));
            Assert.That(SEntMan.GetComponent<MobStateComponent>(patient).CurrentState, Is.Not.EqualTo(MobState.Dead));
        });
    }

    private void AimAt(EntityUid target, BodyPartSlot slot)
    {
        var health = SEntMan.GetComponent<AdvancedHealthComponent>(target);
        health.BodyPartHitWeights.Clear();
        health.BodyPartHitWeights[slot] = 1f;
    }

    private async Task<EntityUid> ReadyGun(string weapon, string magazine = null)
    {
        var gun = ToServer(await PlaceInHands(weapon));
        await Server.WaitAssertion(() =>
        {
            if (magazine != null)
            {
                var slots = SEntMan.System<ItemSlotsSystem>();
                Assert.That(slots.TryEject(gun, SharedGunSystem.MagazineSlot, null, out _), Is.True);
                var replacement = SEntMan.SpawnEntity(magazine, SEntMan.GetCoordinates(PlayerCoords));
                Assert.That(slots.TryInsert(gun, SharedGunSystem.MagazineSlot, replacement, null), Is.True);
            }

            if (SEntMan.TryGetComponent<ChamberMagazineAmmoProviderComponent>(gun, out var chamber))
                SGun.UseChambered(gun, chamber);
            if (SEntMan.TryGetComponent<WieldableComponent>(gun, out var wieldable))
                Assert.That(SEntMan.System<SharedWieldableSystem>().TryWield(gun, wieldable, SPlayer), Is.True);
        });
        await RunSeconds(1f);
        return gun;
    }

    private async Task FireOneRound(EntityUid gun, NetEntity target)
    {
        var ammoBefore = SGun.GetAmmoCount(gun);
        await AttemptShoot(target);
        await RunSeconds(1f);
        await Server.WaitAssertion(() => Assert.That(SGun.GetAmmoCount(gun), Is.EqualTo(ammoBefore - 1)));
    }

    private float GetPiercingDamage(EntityUid target)
        => SEntMan.System<DamageableSystem>().GetAllDamage(target).DamageDict["Piercing"].Float();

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
