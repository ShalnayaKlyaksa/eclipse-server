using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.AdvancedHealth;
using Content.Server.Body.Systems;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Alert;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction.Events;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Nutrition.Components;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared.Standing;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests.Medical;

public sealed class MedicalConsequencesTests : GameTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: advancedDisease
  id: TestSprintBlockingCondition
  name: clinical-condition-unknown-desc
  description: clinical-condition-unknown-desc
  speedModifier: 0.5

- type: advancedDisease
  id: TestArterialPressureLoss
  name: clinical-condition-unknown-desc
  description: clinical-condition-unknown-desc
  pressureLoss: 0.65
  progression: 0
  naturalRecovery: 0
";
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [Test]
    public async Task OrdinaryCarpBiteCausesModerateTraumaAndArmorStillProtects()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var carp = SEntMan.SpawnEntity("MobCarp", map.MapCoords);
            var bite = SComp<MeleeWeaponComponent>(carp).Damage;
            Assert.That(bite.GetTotal().Float(), Is.EqualTo(18f));

            var naked = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var protectedPatient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var armor = SEntMan.SpawnEntity("ClothingOuterArmorBasic", map.MapCoords);
            Assert.That(SEntMan.System<InventorySystem>().TryEquip(protectedPatient, armor, "outerClothing"), Is.True);

            var nakedWound = BiteChest(naked);
            var protectedWound = BiteChest(protectedPatient);
            Assert.That(nakedWound.Severity, Is.EqualTo(WoundSeverity.Moderate));
            Assert.That(nakedWound.Trauma, Is.GreaterThanOrEqualTo(17f));
            Assert.That(protectedWound.Trauma, Is.LessThan(nakedWound.Trauma));
            Assert.That(protectedWound.ExternalBleedingRate, Is.LessThan(nakedWound.ExternalBleedingRate));
            SEntMan.DeleteEntity(map.MapUid);

            Wound BiteChest(EntityUid patient)
            {
                var health = SComp<AdvancedHealthComponent>(patient);
                health.BodyPartHitWeights.Clear();
                health.BodyPartHitWeights[BodyPartSlot.Chest] = 1;
                Assert.That(SEntMan.System<DamageableSystem>().TryChangeDamage(patient, bite, origin: carp), Is.True);
                return health.BodyParts[BodyPartSlot.Chest].Wounds.Single();
            }
        });
    }

    [Test]
    public async Task SlippingTearsTheActualWoundAndDoesNotRemoveItsForeignBody()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(uid);
            var part = health.BodyParts[BodyPartSlot.LeftForearm];
            var wound = new Wound { HasForeignBody = true, ForeignBody = ForeignBodyKind.Glass, ExternalBleedingRate = 1, Pain = 5 };
            part.Wounds.Add(wound);
            part.ForeignBodyCount = 1;
            var system = SEntMan.System<AdvancedTreatmentInjurySystem>();
            Assert.That(system.ApplyInjury(uid, uid, part.Slot, AdvancedTreatmentType.ForeignBodyRemoval, null, float.NaN), Is.False);
            Assert.That(system.ApplyInjury(uid, uid, part.Slot, AdvancedTreatmentType.ForeignBodyRemoval, null, 1), Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(wound.ExternalBleedingRate, Is.GreaterThan(1.5f));
                Assert.That(wound.Pain, Is.GreaterThan(15));
                Assert.That(part.SkinFraction, Is.LessThan(1));
                Assert.That(health.Pain, Is.GreaterThan(0));
                Assert.That(wound.HasForeignBody, Is.True);
                Assert.That(part.ForeignBodyCount, Is.EqualTo(1));
                Assert.That(wound.IsDirty, Is.True);
            });
            var bleeding = wound.ExternalBleedingRate;
            Assert.That(system.ApplyInjury(uid, uid, part.Slot, AdvancedTreatmentType.ForeignBodyRemoval, null, 1), Is.False,
                "Repeated packets in the same instant must not multiply the injury.");
            Assert.That(wound.ExternalBleedingRate, Is.EqualTo(bleeding));
        });
    }

    [Test]
    public async Task ExhaustionAndSleepDebtHaveTheirOwnAlertsAndDoNotChangeMedicalCondition()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var exertion = SEntMan.GetComponent<AdvancedExertionComponent>(patient);
            var alerts = SEntMan.System<AlertsSystem>();
            exertion.SleepDebt = 100;
            var exertionSystem = SEntMan.System<SharedAdvancedExertionSystem>();
            Assert.That(exertionSystem.TryDrainReserve((patient, exertion), 100), Is.True);
            exertionSystem.Advance((patient, exertion), 1, false, false);
            SEntMan.System<AdvancedHealthTickSystem>().Update(1);

            Assert.That(alerts.IsShowingAlert(patient, "AdvancedExhausted"), Is.True);
            Assert.That(alerts.IsShowingAlert(patient, "AdvancedSleepy"), Is.True);
            Assert.That(health.CachedAlertSeverity, Is.Zero);
            Assert.That(SEntMan.GetComponent<MobStateComponent>(patient).CurrentState, Is.EqualTo(MobState.Alive));
            Assert.That(SEntMan.System<StandingStateSystem>().IsDown(patient), Is.False);
        });
    }

    [Test]
    public async Task SuffocationWarnsBeforeCollapseAndPublishesCurrentVitals()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var tick = SEntMan.System<AdvancedHealthTickSystem>();
            var mobState = SEntMan.GetComponent<MobStateComponent>(patient);
            SEntMan.System<RespiratorSystem>().UpdateSaturation(patient, -100);

            tick.Update(1);
            Assert.That(health.IsSuffocating, Is.True);
            Assert.That(health.Oxygenation, Is.GreaterThan(95));
            Assert.That(health.CachedAlertSeverity, Is.GreaterThanOrEqualTo(2));
            Assert.That(mobState.CurrentState, Is.EqualTo(MobState.Alive));

            tick.Update(20);
            Assert.That(mobState.CurrentState, Is.EqualTo(MobState.Critical));
            Assert.That(health.SmoothedConditionBadness, Is.GreaterThanOrEqualTo(1f - health.Oxygenation / 100f));
            Assert.That(SEntMan.System<AlertsSystem>().IsShowingAlert(patient, "HumanCrit"), Is.True);
        });
    }

    [TestCase(0f)]
    [TestCase(0.30f)]
    [TestCase(0.65f)]
    public async Task AbnormalArterialPressureImpairsFunctionUntilRecovery(float pressureLoss)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SComp<AdvancedHealthComponent>(patient);
            var physiology = SEntMan.System<AdvancedHealthTickSystem>();
            var functions = SEntMan.System<SharedMedicalConditionSystem>();
            var diseases = SEntMan.System<AdvancedDiseaseSystem>();
            var highPressure = pressureLoss == 0f;
            var severe = highPressure || pressureLoss > 0.5f;
            var normalFunction = functions.GetFunction(health, BodyPartSlot.LeftForearm);
            var normalConsciousness = health.Consciousness;
            var normalOxygen = health.Oxygenation;

            // Hold the breathing reserve steady by stepping only the cardiovascular simulation.
            SEntMan.System<RespiratorSystem>().UpdateSaturation(patient, 100f);
            if (highPressure)
                health.AdrenalineDrive = 1.5f;
            else
                Assert.That(diseases.ApplyCondition(patient, "TestArterialPressureLoss", pressureLoss / 0.65f), Is.True);

            physiology.Update(1f);
            var firstStrain = Math.Abs(health.ArterialPressureStrain);
            for (var i = 0; i < 5; i++)
                physiology.Update(1f);

            Assert.That(health.MeanArterialPressure, highPressure ? Is.GreaterThan(125f) : Is.LessThan(70f));
            Assert.That(health.ArterialPressureStrain, highPressure ? Is.Positive : Is.Negative);
            if (severe)
                Assert.That(Math.Abs(health.ArterialPressureStrain), Is.GreaterThan(firstStrain));

            var impairedFunction = functions.GetFunction(health, BodyPartSlot.LeftForearm);
            Assert.That(impairedFunction, Is.LessThan(normalFunction));
            Assert.That(health.Consciousness, Is.LessThan(normalConsciousness));
            Assert.That(health.Oxygenation, !highPressure && severe ? Is.LessThan(normalOxygen) : Is.EqualTo(normalOxygen));

            var peakStrain = Math.Abs(health.ArterialPressureStrain);
            health.AdrenalineDrive = 0f;
            diseases.Rejuvenate((patient, health));
            physiology.Update(1f);
            if (severe)
                Assert.That(Math.Abs(health.ArterialPressureStrain), Is.GreaterThan(0f).And.LessThan(peakStrain));

            for (var i = 0; i < 15; i++)
                physiology.Update(1f);

            Assert.That(health.ArterialPressureStrain, Is.Zero.Within(0.01f));
            Assert.That(functions.GetFunction(health, BodyPartSlot.LeftForearm), Is.EqualTo(normalFunction).Within(0.01f));
            Assert.That(health.Consciousness, Is.EqualTo(normalConsciousness).Within(0.1f));
            Assert.That(health.Oxygenation, Is.EqualTo(normalOxygen).Within(0.1f));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task EmergencyMedipenSupportsPressureWithoutRestoringBloodOrRestartingTheHeart()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var untreated = SpawnPatient(lowBlood: true);
            var treated = SpawnPatient(lowBlood: true, medipen: true);
            var healthy = SpawnPatient(medipen: true);
            var arrested = SpawnPatient(medipen: true);
            arrested.IsHeartStopped = true;

            var physiology = SEntMan.System<AdvancedHealthTickSystem>();
            for (var i = 0; i < 5; i++)
                physiology.Update(1f);

            Assert.Multiple(() =>
            {
                Assert.That(untreated.HeartRate, Is.AtLeast(untreated.RestingHeartRate * 1.5f),
                    "Tachycardia already saturates the pressure model without treatment.");
                Assert.That(treated.MeanArterialPressure, Is.GreaterThan(untreated.MeanArterialPressure + 5f));
                Assert.That(treated.VascularTone, Is.GreaterThan(untreated.VascularTone));
                Assert.That(treated.BloodVolume, Is.EqualTo(untreated.BloodVolume).Within(1f));
                Assert.That(treated.ToxinLoad, Is.Zero);
                Assert.That(healthy.MeanArterialPressure, Is.LessThan(112f));
                Assert.That(healthy.ArterialPressureStrain, Is.Zero);
                Assert.That(arrested.IsHeartStopped, Is.True);
                Assert.That(arrested.HeartRate, Is.Zero);
                Assert.That(arrested.MeanArterialPressure, Is.Zero);
            });
            SEntMan.DeleteEntity(map.MapUid);

            AdvancedHealthComponent SpawnPatient(bool lowBlood = false, bool medipen = false)
            {
                var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
                var health = SComp<AdvancedHealthComponent>(patient);
                SEntMan.System<RespiratorSystem>().UpdateSaturation(patient, 100f);
                if (lowBlood)
                {
                    health.BloodVolume = health.MaxBloodVolume * 0.35f;
                    health.BodyParts[BodyPartSlot.Chest].Wounds.Add(new Wound { Pain = 80f });
                }
                if (medipen)
                {
                    var injector = SEntMan.SpawnEntity("EmergencyMedipen", map.MapCoords);
                    Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(patient, injector), Is.True);
                    var use = new UseInHandEvent(patient);
                    SEntMan.EventBus.RaiseLocalEvent(injector, use);
                    Assert.That(use.Handled, Is.True);
                }
                return health;
            }
        });
    }

    [Test]
    public async Task HealthyExerciseRaisesPressureWithoutStrain()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SComp<AdvancedHealthComponent>(patient);
            var exertion = SComp<AdvancedExertionComponent>(patient);
            var physiology = SEntMan.System<AdvancedHealthTickSystem>();
            var conditions = SEntMan.System<SharedMedicalConditionSystem>();
            var restingFunction = conditions.GetFunction(health, BodyPartSlot.LeftForearm);
            SEntMan.System<RespiratorSystem>().UpdateSaturation(patient, 100f);
            SEntMan.System<SharedAdvancedExertionSystem>().Advance((patient, exertion), 4f, true, false);

            for (var i = 0; i < 5; i++)
                physiology.Update(1f);

            Assert.That(health.MeanArterialPressure, Is.GreaterThan(112f));
            Assert.That(health.ArterialPressureStrain, Is.Zero.Within(0.01f));
            Assert.That(conditions.GetFunction(health, BodyPartSlot.LeftForearm), Is.EqualTo(restingFunction).Within(0.01f));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task EmptyFoodAndWaterForceSlowCrawlingAndPreventEnduranceRecovery()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(uid);
            SEntMan.System<HungerSystem>().SetHunger(uid, 0);
            SEntMan.System<ThirstSystem>().SetThirst(uid, SEntMan.GetComponent<ThirstComponent>(uid), 0);
            SEntMan.System<AdvancedHealthTickSystem>().Update(1);
            var nutrition = SEntMan.GetComponent<AdvancedNutritionComponent>(uid);
            Assert.That(nutrition.RequiresCrawling, Is.True);
            Assert.That(health.CachedAlertSeverity, Is.GreaterThanOrEqualTo(3));
            Assert.That(nutrition.MovementMultiplier, Is.LessThanOrEqualTo(0.2f));
            Assert.That(SEntMan.System<StandingStateSystem>().Stand(uid), Is.False);
            var exertion = SEntMan.GetComponent<AdvancedExertionComponent>(uid);
            exertion.Reserve = 50;
            SEntMan.System<SharedAdvancedExertionSystem>().Advance((uid, exertion), 10, false, false);
            Assert.That(exertion.Reserve, Is.LessThanOrEqualTo(5));
            Assert.That(exertion.Exhausted, Is.True);
            Assert.That(SEntMan.System<SharedMedicalConditionSystem>().CanSprint(uid), Is.False);
            var before = exertion.Reserve;
            SEntMan.System<SharedAdvancedExertionSystem>().Advance((uid, exertion), 10, false, true);
            Assert.That(exertion.Reserve, Is.LessThanOrEqualTo(before), "Sleep cannot replace food and water.");
        });
    }

    [Test]
    public async Task TogglingGaitDuringBlockedSprintDoesNotAccumulateEffort()
    {
        var map = await Pair.CreateTestMap();
        EntityUid pawn = default;
        await Server.WaitAssertion(() =>
        {
            var uid = pawn = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            SEntMan.GetComponent<AdvancedHealthComponent>(uid).NeedsOxygen = false;
            Assert.That(SEntMan.System<AdvancedDiseaseSystem>().ApplyCondition(uid, "TestSprintBlockingCondition"), Is.True);
            var input = SEntMan.System<SharedMoverController>();
            var system = SEntMan.System<SharedAdvancedExertionSystem>();
            var mover = SEntMan.GetComponent<InputMoverComponent>(uid);
            var exertion = SEntMan.GetComponent<AdvancedExertionComponent>(uid);
            SEntMan.System<SharedPhysicsSystem>().SetLinearVelocity(uid, new Vector2(3, 0));
            input.SetVelocityDirection((uid, mover), Robust.Shared.Maths.Direction.East, 0, true);
            for (var i = 0; i < 30; i++)
            {
                exertion.LastMotionSample = Server.ResolveDependency<IGameTiming>().CurTime - TimeSpan.FromSeconds(0.2);
                input.SetSprinting((uid, mover), 0, false);
                system.SetCalmWalking(uid, i % 2 == 0);
                system.RecordMotion(uid, mover);
                Assert.That(mover.Sprinting, Is.False);
            }
            Assert.That(exertion.RunningSeconds, Is.Zero);
            system.Advance((uid, exertion), 1, exertion.RunningSeconds > 0, false);
            Assert.That(exertion.Effort, Is.Zero);
            Assert.That(exertion.RecoveryLoad, Is.Zero);
        });
        await Pair.RunTicksSync(60);
        await Server.WaitAssertion(() =>
        {
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(pawn);
            var exertion = SEntMan.GetComponent<AdvancedExertionComponent>(pawn);
            Assert.That(exertion.Effort, Is.Zero);
            Assert.That(health.HeartRate, Is.LessThan(health.RestingHeartRate + 12));
            Assert.That(health.MeanArterialPressure, Is.LessThan(health.BaselinePressure + 8),
                "A blocked sprint must not create a cardiovascular workload.");
        });
    }
}
