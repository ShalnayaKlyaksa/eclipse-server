using System.Reflection;
using System.Linq;
using Content.Client._Eclipse.AdvancedHealth;
using Content.Shared._Eclipse.Industrial;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.AdvancedHealth;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Atmos;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Stacks;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests.Medical;

public sealed class AdvancedBandageAccountingTests : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [Test]
    public async Task LegacyGauzeStackBecomesSeparateRollsWithTheSameRemainingMaterial()
    {
        var map = await Pair.CreateTestMap();
        EntityUid legacy = default;
        await Server.WaitAssertion(() =>
        {
            legacy = SEntMan.SpawnEntity("LegacyGauzeStack", map.MapCoords);
            SEntMan.System<SharedStackSystem>().SetCount(legacy, 3);
            SComp<AdvancedBandageRollComponent>(legacy).Durability = 37f;
        });

        await Pair.RunTicksSync(3);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<StackComponent>(legacy), Is.False);
            var rolls = SEntMan.EntityQuery<AdvancedBandageRollComponent>().ToArray();
            Assert.That(rolls.Select(roll => roll.Durability), Is.EquivalentTo(new[] { 37f, 100f, 100f }));
            Assert.That(rolls.Any(roll => SEntMan.HasComponent<StackComponent>(roll.Owner)), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task HemostaticPowderReducesExternalBleedingOnTheSelectedPart()
    {
        var map = await Pair.CreateTestMap();
        EntityUid powder = default;
        var wound = new Wound { ExternalBleedingRate = 2, InternalBleedingRate = 1 };
        await Server.WaitAssertion(() =>
        {
            var medic = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            powder = SEntMan.SpawnEntity("AdvancedHemostaticPowder", map.MapCoords);
            SEntMan.GetComponent<AimTargetComponent>(medic).CurrentTarget = BodyPartTarget.LeftForearm;
            SEntMan.GetComponent<AdvancedHealthComponent>(patient).BodyParts[BodyPartSlot.LeftForearm].Wounds.Add(wound);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(medic, powder), Is.True);
            var use = new AfterInteractEvent(medic, powder, patient, map.GridCoords, true);
            SEntMan.EventBus.RaiseLocalEvent(powder, use);
            Assert.That(use.Handled, Is.True);
            Assert.That(wound.ExternalBleedingRate, Is.EqualTo(2));
        });

        await Pair.RunTicksSync(180);
        await Server.WaitAssertion(() =>
        {
            Assert.That(wound.ExternalBleedingRate, Is.EqualTo(.6f).Within(.001f));
            Assert.That(wound.InternalBleedingRate, Is.EqualTo(1));
            Assert.That(SEntMan.Deleted(powder), Is.True);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task ContaminatedDressingCanBeRemovedFromThePatientMenu()
    {
        var map = await Pair.CreateTestMap();
        EntityUid patient = default;
        var wound = new Wound { ExternalBleedingRate = 2f, InternalBleedingRate = 0.1f };
        await Server.WaitAssertion(() =>
        {
            var doctor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var part = health.BodyParts[BodyPartSlot.LeftForearm];
            part.Wounds.Add(wound);
            wound.ApplyBandage(2f);
            part.RefreshBandageState();

            var disease = SEntMan.System<AdvancedDiseaseSystem>();
            var room = SEntMan.GetComponent<RoomSanitationComponent>(patient);
            room.Grade = 2;
            disease.Advance((patient, health), 90);
            Assert.That(part.IsBandageDirty, Is.False);
            room.Grade = 0;
            room.Cleanliness = 0f;
            part.BandageExposure = 239f;
            disease.Advance((patient, health), 1f);
            Assert.That(part.IsBandageDirty, Is.True);
            Assert.That(wound.IsDirty, Is.True);
            Assert.That(AdvancedTreatmentRules.IsNeeded(part, AdvancedTreatmentType.WoundCleaning), Is.False);
            Assert.That(AdvancedTreatmentRules.IsNeeded(part, AdvancedTreatmentType.Bandage), Is.False);

            var verbs = SEntMan.System<SharedVerbSystem>();
            var label = Loc.GetString("advanced-health-remove-dirty-bandage",
                ("part", Loc.GetString("advanced-health-part-leftforearm")));
            var remove = verbs.GetLocalVerbs(patient, doctor, typeof(Verb)).Single(verb => verb.Text == label);
            verbs.ExecuteVerb(remove, doctor, patient);
        });

        await Pair.RunTicksSync(150);
        await Server.WaitAssertion(() =>
        {
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var part = health.BodyParts[BodyPartSlot.LeftForearm];
            Assert.That(part.HasBandage, Is.False);
            Assert.That(part.IsBandageDirty, Is.False);
            Assert.That(part.BandageExposure, Is.Zero);
            Assert.That(wound.ExternalBleedingRate, Is.GreaterThan(0));
            Assert.That(wound.InternalBleedingRate, Is.EqualTo(0.1f));
            Assert.That(AdvancedTreatmentRules.IsNeeded(part, AdvancedTreatmentType.WoundCleaning), Is.True);

            var fresh = SEntMan.SpawnEntity("Gauze1", map.MapCoords);
            Assert.That(ApplyWrap(patient, patient, fresh, part, AdvancedTreatmentType.Bandage, 1), Is.True);
            SEntMan.System<AdvancedDiseaseSystem>().Advance((patient, health), 1);
            Assert.That(part.HasBandage, Is.True);
            Assert.That(part.IsBandageDirty, Is.False, "A new dressing needs its own contamination time.");
            Assert.That(wound.IsDirty, Is.True, "A fresh dressing does not clean a contaminated wound.");
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase("Brutepack1", WoundType.Bruise, WoundType.Burn)]
    [TestCase("Ointment1", WoundType.Burn, WoundType.Bruise)]
    public async Task TopicalsTreatOnlyTheirIndicatedWound(string item, WoundType indicated, WoundType other)
    {
        var map = await Pair.CreateTestMap();
        EntityUid medicine = default;
        var treated = new Wound { Type = indicated, Trauma = 5, Pain = 5 };
        var untouched = new Wound { Type = other, Trauma = 5, Pain = 5 };
        var dressedCut = new Wound { Type = WoundType.Cut, IsBandaged = true };
        BodyPartState part = default!;
        await Server.WaitAssertion(() =>
        {
            var medic = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            medicine = SEntMan.SpawnEntity(item, map.MapCoords);
            part = SEntMan.GetComponent<AdvancedHealthComponent>(patient).BodyParts[BodyPartSlot.LeftForearm];
            part.SkinIntegrity = 90f;
            part.Wounds.AddRange([treated, untouched, dressedCut]);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(medic, medicine), Is.True);
            var use = new AfterInteractEvent(medic, medicine, patient, map.GridCoords, true);
            SEntMan.EventBus.RaiseLocalEvent(medicine, use);
            Assert.That(use.Handled, Is.True);
            Assert.That(part.Wounds, Has.Count.EqualTo(3));
        });

        await Pair.RunTicksSync(210);
        await Server.WaitAssertion(() =>
        {
            Assert.That(part.Wounds, Is.EqualTo(new[] { untouched, dressedCut }));
            Assert.That(untouched.Pain, Is.EqualTo(5f));
            Assert.That(part.SkinIntegrity, Is.GreaterThan(90f));
            Assert.That(SEntMan.Deleted(medicine), Is.True);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task FieldSuturesExplainBlockersAndStopCleanExternalBleeding()
    {
        var map = await Pair.CreateTestMap();
        var wound = new Wound { Type = WoundType.Gunshot, ExternalBleedingRate = 8f };
        EntityUid thread = default;
        var initialStack = 0;
        await Server.WaitAssertion(() =>
        {
            var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            air.SetMoles(Gas.Oxygen, Atmospherics.MolesCellStandard * 0.21f);
            air.SetMoles(Gas.Nitrogen, Atmospherics.MolesCellStandard * 0.79f);
            SEntMan.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, air);
            var location = new MapCoordinates(5f, 5f, map.MapId);
            var medic = SEntMan.SpawnEntity("MobHuman", location);
            var patient = SEntMan.SpawnEntity("MobHuman", location);
            thread = SEntMan.SpawnEntity("MedicatedSuture", location);
            initialStack = SComp<StackComponent>(thread).Count;
            var part = SComp<AdvancedHealthComponent>(patient).BodyParts[BodyPartSlot.LeftForearm];
            part.Wounds.Add(wound);
            wound.ApplyBandage(5f);
            part.RefreshBandageState();
            Assert.That(AdvancedTreatmentRules.IsNeeded(part, AdvancedTreatmentType.Suture), Is.False);
            Assert.That(AdvancedTreatmentRules.GetSutureBlocker(part), Is.EqualTo("advanced-health-suture-remove-dressing"));
            wound.RemoveBandage();
            part.RefreshBandageState();
            wound.HasForeignBody = true;
            Assert.That(AdvancedTreatmentRules.GetSutureBlocker(part), Is.EqualTo("advanced-health-suture-remove-fragment"));
            wound.HasForeignBody = false;
            wound.IsDirty = true;
            Assert.That(AdvancedTreatmentRules.GetSutureBlocker(part), Is.EqualTo("advanced-health-suture-clean-first"));
            wound.IsDirty = false;
            wound.InternalBleedingRate = 1f;
            Assert.That(AdvancedTreatmentRules.GetSutureBlocker(part), Is.EqualTo("advanced-health-suture-internal-bleeding"));
            wound.InternalBleedingRate = 0f;
            Assert.That(AdvancedTreatmentRules.GetSutureBlocker(part), Is.Null);

            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(medic, thread), Is.True);
            var use = new AfterInteractEvent(medic, thread, patient, map.GridCoords, true);
            SEntMan.EventBus.RaiseLocalEvent(thread, use);
            Assert.That(use.Handled, Is.True);
        });

        await Pair.RunSeconds(8);
        await Server.WaitAssertion(() =>
        {
            Assert.That(wound.IsSutured, Is.True);
            Assert.That(wound.ExternalBleedingRate, Is.Zero);
            Assert.That(SComp<StackComponent>(thread).Count, Is.EqualTo(initialStack - 1));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task ForcepsClearAnEntireMergedWoundAndKeepSeparateObjects()
    {
        var map = await Pair.CreateTestMap();
        BodyPartState part = default!;
        Wound gunshot = default!;
        NetEntity patientNet = default;
        NetEntity forcepsNet = default;
        var needle = new Wound { Type = WoundType.Puncture, ForeignBody = ForeignBodyKind.Needle, HasForeignBody = true };
        await Server.WaitAssertion(() =>
        {
            var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            air.SetMoles(Gas.Oxygen, Atmospherics.MolesCellStandard * 0.21f);
            air.SetMoles(Gas.Nitrogen, Atmospherics.MolesCellStandard * 0.79f);
            SEntMan.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, air);
            var location = new MapCoordinates(5f, 5f, map.MapId);
            var medic = SEntMan.SpawnEntity("MobHuman", location);
            var patient = SEntMan.SpawnEntity("MobHuman", location);
            Server.PlayerMan.SetAttachedEntity(Server.PlayerMan.Sessions.Single(), medic);
            patientNet = SEntMan.GetNetEntity(patient);
            var health = SComp<AdvancedHealthComponent>(patient);
            health.BodyPartHitWeights.Clear();
            health.BodyPartHitWeights[BodyPartSlot.LeftForearm] = 1f;
            part = health.BodyParts[BodyPartSlot.LeftForearm];

            var projectile = SEntMan.SpawnEntity("BulletPistol", location);
            var damage = new DamageSpecifier();
            damage.DamageDict["Piercing"] = 6;
            var damageable = SEntMan.System<DamageableSystem>();
            for (var hit = 0; hit < 5; hit++)
                damageable.TryChangeDamage(patient, damage, origin: projectile);

            gunshot = part.Wounds.Single();
            Assert.That(gunshot.StackCount, Is.EqualTo(5));
            Assert.That(gunshot.ForeignBody, Is.EqualTo(ForeignBodyKind.Bullet));
            Assert.That(part.ForeignBodyCount, Is.EqualTo(1));
            part.Wounds.Add(needle);
            damageable.TryChangeDamage(patient, damage);
            Assert.That(part.Wounds, Has.Count.EqualTo(3), "An ordinary puncture must remain separate from an embedded needle.");
            Assert.That(part.ForeignBodyCount, Is.EqualTo(2));

            // Older live wounds can still carry the previous tally until the next extraction.
            part.ForeignBodyCount = 6;
            var forceps = SEntMan.SpawnEntity("AdvancedForcepsPack", location);
            forcepsNet = SEntMan.GetNetEntity(forceps);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(medic, forceps), Is.True);
        });

        await Pair.RunTicksSync(10);
        await Client.WaitAssertion(() => CEntMan.System<AdvancedHealthClientSystem>().CompleteTreatment(
            CEntMan.GetEntity(patientNet), BodyPartSlot.LeftForearm, AdvancedTreatmentType.ForeignBodyRemoval,
            1f, CEntMan.GetEntity(forcepsNet)));
        await Pair.RunTicksSync(10);
        await Server.WaitAssertion(() =>
        {
            Assert.That(gunshot.HasForeignBody, Is.False);
            Assert.That(needle.HasForeignBody, Is.True);
            Assert.That(part.ForeignBodyCount, Is.EqualTo(1));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task NeglectedDressingCanCauseWoundFeverAtItsOwnLocation()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var part = health.BodyParts[BodyPartSlot.RightForearm];
            var wound = new Wound { ExternalBleedingRate = 2 };
            part.Wounds.Add(wound);
            wound.ApplyBandage(0.5f);
            part.RefreshBandageState();
            var room = SEntMan.GetComponent<RoomSanitationComponent>(patient);
            room.Grade = 0;
            room.Cleanliness = 65f;
            var disease = SEntMan.System<AdvancedDiseaseSystem>();
            disease.Advance((patient, health), 180f);
            Assert.That(part.IsBandageDirty, Is.False, "A partially soaked dressing should still buy time in an ordinary room.");
            disease.Advance((patient, health), 90f);
            Assert.That(part.IsBandageDirty, Is.True);
            Assert.That(SEntMan.TryGetComponent<AdvancedDiseaseComponent>(patient, out var state)
                && state.Active.ContainsKey("WoundFever"), Is.False);
            disease.Advance((patient, health), 170);
            Assert.That(part.HasInfectionWarning, Is.True);
            Assert.That(SEntMan.TryGetComponent<AdvancedDiseaseComponent>(patient, out state)
                && state.Active.ContainsKey("WoundFever"), Is.False);
            disease.Advance((patient, health), 160);
            state = SEntMan.GetComponent<AdvancedDiseaseComponent>(patient);
            Assert.That(state.Active.ContainsKey("WoundFever"), Is.True);
            Assert.That(state.Locations["WoundFever"], Is.EqualTo(part.Slot));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(AdvancedTreatmentType.Bandage, AdvancedBandageRollComponent.BleedPerPercent)]
    [TestCase(AdvancedTreatmentType.PressureBandage, AdvancedBandageRollComponent.PressureBleedPerPercent)]
    public async Task PartialWrapSpendsOnlyAppliedPercentAndClampsToRollAndBleeding(
        AdvancedTreatmentType treatment, float litresPerPercent)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var part = health.BodyParts[BodyPartSlot.LeftForearm];
            part.Wounds.Clear();
            var wound = new Wound { ExternalBleedingRate = 0.5f / 0.06f, InternalBleedingRate = 2 };
            part.Wounds.Add(wound);
            var tool = SEntMan.SpawnEntity(null, map.MapCoords);
            var roll = SEntMan.EnsureComponent<AdvancedBandageRollComponent>(tool);
            roll.Durability = 12;
            bool Apply(int percent) => ApplyWrap(patient, patient, tool, part, treatment, percent);

            Assert.That(Apply(7), Is.True);
            Assert.That(roll.Durability, Is.EqualTo(5));
            Assert.That(wound.ExternalBleedingRate * 0.06f, Is.EqualTo(0.5f - 7 * litresPerPercent).Within(0.0001f));
            Assert.That(wound.InternalBleedingRate, Is.EqualTo(2), "Wrapping cannot treat internal bleeding.");
            Assert.That(Apply(100), Is.True);
            Assert.That(roll.Durability, Is.Zero, "A client cannot apply more than the remaining roll.");
            Assert.That(wound.ExternalBleedingRate * 0.06f, Is.EqualTo(0.5f - 12 * litresPerPercent).Within(0.0001f));

            // A nearly closed wound must not consume a full roll, even if the client asks for one.
            tool = SEntMan.SpawnEntity(null, map.MapCoords);
            roll = SEntMan.EnsureComponent<AdvancedBandageRollComponent>(tool);
            roll.Durability = 100;
            wound.ExternalBleedingRate = litresPerPercent * 1.5f / 0.06f;
            Assert.That(Apply(100), Is.True);
            Assert.That(roll.Durability, Is.EqualTo(98));
            Assert.That(wound.ExternalBleedingRate, Is.Zero.Within(0.0001f));
            Assert.That(Apply(1), Is.False);
            Assert.That(roll.Durability, Is.EqualTo(98));
        });
    }

    [TestCase("Gauze1", AdvancedTreatmentType.Bandage)]
    [TestCase("AdvancedClothDressing", AdvancedTreatmentType.Bandage)]
    [TestCase("AdvancedSilkDressing", AdvancedTreatmentType.Bandage)]
    [TestCase("AdvancedPressureBandage", AdvancedTreatmentType.PressureBandage)]
    public async Task DressingRelievesPainAndItsSlipsCannotInjureThePatient(string item, AdvancedTreatmentType treatment)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var part = health.BodyParts[BodyPartSlot.LeftForearm];
            var wound = new Wound { Type = WoundType.Cut, ExternalBleedingRate = 2, Pain = 30 };
            part.Wounds.Add(wound);
            var dressing = SEntMan.SpawnEntity(item, map.MapCoords);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(patient, dressing), Is.True);

            var physiology = SEntMan.System<AdvancedHealthTickSystem>();
            physiology.Update(1);
            var patientPain = health.Pain;
            var woundPain = wound.Pain;
            var trauma = health.TraumaLoad;
            Assert.That(patientPain, Is.GreaterThan(0));

            var injuries = SEntMan.System<AdvancedTreatmentInjurySystem>();
            Assert.That(injuries.ApplyInjury(patient, patient, part.Slot, treatment, dressing, 1), Is.False);
            Assert.That(health.Pain, Is.EqualTo(patientPain));
            Assert.That(health.TraumaLoad, Is.EqualTo(trauma));

            Assert.That(ApplyWrap(patient, patient, dressing, part, treatment, 5), Is.True);
            Assert.That(wound.IsBandaged, Is.True);
            Assert.That(wound.Pain, Is.EqualTo(woundPain), "Covering a wound does not treat its underlying damage.");
            physiology.Update(1);
            Assert.That(health.Pain, Is.LessThan(patientPain * 0.9f));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    // Exercise the server accounting independently of the client's quality report and work cost.
    private bool ApplyWrap(EntityUid patient, EntityUid user, EntityUid tool, BodyPartState part,
        AdvancedTreatmentType treatment, int percent)
    {
        var apply = typeof(AdvancedTreatmentSystem).GetMethod("ApplyBandageSegments", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (bool) apply.Invoke(SEntMan.System<AdvancedTreatmentSystem>(),
            new object[] { patient, user, tool, part.Slot, part, treatment, percent, false })!;
    }
}
