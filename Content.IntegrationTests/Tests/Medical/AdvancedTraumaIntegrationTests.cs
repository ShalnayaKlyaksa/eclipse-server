using System.Linq;
using Content.Client._Eclipse.AdvancedHealth;
using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.AdvancedHealth;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Body;
using Content.Shared.Buckle;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.DoAfter;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Standing;
using Content.Shared.Storage;
using Robust.Client.UserInterface;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests.Medical;

public sealed class AdvancedTraumaIntegrationTests : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [Test]
    public async Task HeavyBluntImpactCreatesAClosedFractureThatXRayFinds()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            const BodyPartSlot slot = BodyPartSlot.LeftForearm;
            var bruised = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var fractured = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var boneless = SEntMan.SpawnEntity("MobSlimePerson", map.MapCoords);
            var bruisedPart = TargetLimb(bruised, slot);
            var fracturedPart = TargetLimb(fractured, slot);
            var bonelessPart = TargetLimb(boneless, slot);

            BluntHit(bruised, 10);
            Assert.That(bruisedPart.Wounds.Select(wound => wound.Type), Is.EqualTo(new[] { WoundType.Bruise }));

            BluntHit(fractured, 32);
            Assert.That(fracturedPart.Wounds.Any(wound => wound.Type == WoundType.Bruise), Is.True);
            var fracture = fracturedPart.Wounds.Single(wound => wound.Type == WoundType.Fracture);
            Assert.That(fracture.Severity, Is.EqualTo(WoundSeverity.Moderate));
            Assert.That(fracture.ExternalBleedingRate, Is.Zero);
            Assert.That(fracture.HasForeignBody || fracture.IsDirty, Is.False);
            Assert.That(AdvancedTreatmentRules.IsNeeded(fracturedPart, AdvancedTreatmentType.Splint), Is.True);

            SEntMan.System<MedicalDiagnosticsSystem>().RecordExamination(fractured, slot, AdvancedTreatmentType.XRay);
            var report = SEntMan.GetComponent<MedicalDiagnosticHistoryComponent>(fractured).Reports.Single();
            Assert.That(report.Kind, Is.EqualTo(MedicalDiagnosticKind.XRay));
            Assert.That(report.Slot, Is.EqualTo(slot));
            Assert.That(report.Findings, Does.Contain("diagnostic-fracture"));

            var boneBeforeFollowUp = fracturedPart.BoneIntegrity;
            BluntHit(fractured, 50);
            Assert.That(fracturedPart.BoneIntegrity, Is.LessThan(boneBeforeFollowUp));
            Assert.That(fracturedPart.Wounds.Single(wound => wound.Type == WoundType.Fracture).Severity,
                Is.EqualTo(WoundSeverity.Severe));

            Assert.That(SEntMan.GetComponent<AdvancedHealthComponent>(boneless).CanFracture, Is.False);
            BluntHit(boneless, 32);
            Assert.That(bonelessPart.Wounds.Any(wound => wound.Type == WoundType.Bruise), Is.True);
            Assert.That(bonelessPart.Wounds.Any(wound => wound.Type == WoundType.Fracture), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task RepeatedModerateImpactsCanFractureAWeakenedLimb()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var part = TargetLimb(patient, BodyPartSlot.LeftForearm);

            BluntHit(patient, 20);
            Assert.That(part.Wounds.Any(wound => wound.Type == WoundType.Fracture), Is.False);
            BluntHit(patient, 20);

            Assert.That(part.IsDestroyed, Is.False);
            Assert.That(part.Wounds.Count(wound => wound.Type == WoundType.Fracture), Is.EqualTo(1));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task BruteMedkitSplintStabilizesAFracture()
    {
        var map = await Pair.CreateTestMap();
        BodyPartState part = null;
        EntityUid splint = default;
        float painBefore = 0f;
        await Server.WaitAssertion(() =>
        {
            var doctor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var medkit = SEntMan.SpawnEntity("MedkitBruteFilled", map.MapCoords);
            var supplies = SEntMan.GetComponent<StorageComponent>(medkit).Container.ContainedEntities;
            splint = supplies.First(item => SEntMan.GetComponent<MetaDataComponent>(item).EntityPrototype?.ID == "AdvancedSplint");
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, splint), Is.True);

            part = TargetLimb(patient, BodyPartSlot.LeftForearm);
            BluntHit(patient, 32);
            painBefore = part.Wounds.Single(wound => wound.Type == WoundType.Fracture).Pain;
            Assert.That(part.IsSplinted, Is.False);

            var interaction = new AfterInteractEvent(doctor, splint, patient,
                SEntMan.GetComponent<TransformComponent>(patient).Coordinates, true);
            SEntMan.EventBus.RaiseLocalEvent(splint, interaction);
            Assert.That(interaction.Handled, Is.True);
            Assert.That(part.IsSplinted, Is.False);
        });
        await Pair.RunSeconds(7f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(part.IsSplinted, Is.True);
            Assert.That(part.Wounds.Single(wound => wound.Type == WoundType.Fracture).Pain, Is.LessThan(painBefore * 0.5f));
            Assert.That(SEntMan.Deleted(splint), Is.True);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task IncomingTraumaNeverMergesIntoTheSurgicalIncision(bool atWoundLimit)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            health.BodyPartHitWeights.Clear();
            health.BodyPartHitWeights[BodyPartSlot.LeftForearm] = 1;
            var part = health.BodyParts[BodyPartSlot.LeftForearm];
            part.IsSurgicalOpen = true;
            var incision = new Wound
            {
                Type = WoundType.Cut, Severity = WoundSeverity.Minor,
                IsSurgicalIncision = true, ExternalBleedingRate = 0.3f,
            };
            part.Wounds.Add(incision);
            if (atWoundLimit)
                for (var i = 0; i < 12; i++)
                    part.Wounds.Add(new Wound { Type = WoundType.Bruise });
            var slash = new DamageSpecifier();
            slash.DamageDict["Slash"] = FixedPoint2.New(8);
            SEntMan.System<DamageableSystem>().TryChangeDamage(patient, slash, ignoreResistances: true);
            Assert.That(incision.ExternalBleedingRate, Is.EqualTo(0.3f));
            Assert.That(incision.StackCount, Is.EqualTo(1));
            Assert.That(part.Wounds.Where(wound => !wound.IsSurgicalIncision)
                .Sum(wound => wound.ExternalBleedingRate), Is.GreaterThan(0));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task WoundIrrigationKitRetainsReserveUntilSuccessfulTreatment()
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, patient = default, kit = default;
        BodyPartState abdomen = null;
        AdvancedWoundIrrigationComponent reserve = null;
        var wound = new Wound { Type = WoundType.Cut, BodyPart = BodyPartSlot.Abdomen, IsDirty = true };

        void UseKit()
        {
            var interaction = new AfterInteractEvent(doctor, kit, patient,
                SEntMan.GetComponent<TransformComponent>(patient).Coordinates, true);
            SEntMan.EventBus.RaiseLocalEvent(kit, interaction);
            Assert.That(interaction.Handled, Is.True);
        }

        await Server.WaitAssertion(() =>
        {
            doctor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            kit = SEntMan.SpawnEntity("AdvancedWoundIrrigationKit", map.MapCoords);
            abdomen = SEntMan.GetComponent<AdvancedHealthComponent>(patient).BodyParts[BodyPartSlot.Abdomen];
            abdomen.Wounds.Add(wound);
            Assert.That(SEntMan.System<StandingStateSystem>().Down(patient, force: true), Is.True);
            var aim = SEntMan.EnsureComponent<AimTargetComponent>(doctor);
            aim.CurrentTarget = BodyPartTarget.Abdomen;
            aim.SurgicalOrgan = SurgicalOrganTarget.Liver;
            reserve = SEntMan.GetComponent<AdvancedWoundIrrigationComponent>(kit);
            Assert.That(reserve.SolutionPercent, Is.EqualTo(AdvancedWoundIrrigationComponent.FullReserve));
            var hands = SEntMan.System<SharedHandsSystem>();
            Assert.That(hands.TryPickupAnyHand(doctor, kit), Is.True);
            SEntMan.GetComponent<AdvancedTreatmentComponent>(kit).Delay = 0.1f;

            reserve.SolutionPercent = AdvancedWoundIrrigationComponent.PercentPerTreatment - 1;
            UseKit();
            Assert.That(abdomen.OrganTransplantPlanned, Is.False);
            Assert.That(SEntMan.GetComponent<DoAfterComponent>(doctor).DoAfters.Values.Any(action => !action.Cancelled), Is.False);
            reserve.SolutionPercent = AdvancedWoundIrrigationComponent.FullReserve;

            UseKit();
            Assert.That(hands.TryDrop(doctor, kit), Is.True);
        });
        await Pair.RunTicksSync(25);
        await Server.WaitAssertion(() =>
        {
            Assert.That(wound.IsDirty, Is.True);
            Assert.That(reserve.SolutionPercent, Is.EqualTo(AdvancedWoundIrrigationComponent.FullReserve));
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, kit), Is.True);
        });

        const int cost = AdvancedWoundIrrigationComponent.PercentPerTreatment;
        for (var expected = AdvancedWoundIrrigationComponent.FullReserve - cost; expected >= 0; expected -= cost)
        {
            await Server.WaitAssertion(() =>
            {
                wound.IsDirty = true;
                UseKit();
                Assert.That(reserve.SolutionPercent, Is.EqualTo(expected + cost));
            });
            await Pair.RunTicksSync(25);
            await Server.WaitAssertion(() =>
            {
                Assert.That(wound.IsDirty, Is.False);
                Assert.That(reserve.SolutionPercent, Is.EqualTo(expected));
                Assert.That(SEntMan.Deleted(kit), Is.EqualTo(expected == 0));
            });
        }
        await Server.WaitAssertion(() => SEntMan.DeleteEntity(map.MapUid));
    }

    [Test]
    public async Task TraumaCycleUsesAuthoritativeTimedActionsAndPreservesReusableTools()
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, patient = default;
        BodyPartState part = null;
        await Server.WaitAssertion(() =>
        {
            doctor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            part = SEntMan.GetComponent<AdvancedHealthComponent>(patient).BodyParts[BodyPartSlot.LeftForearm];
            part.BoneIntegrity = 30;
            part.Wounds.Add(new Wound { Type = WoundType.Fracture, Severity = WoundSeverity.Severe });
            part.Wounds.Add(new Wound { Type = WoundType.Cut, IsDirty = true, InternalBleedingRate = 0.2f });
        });

        Task Use(string prototype, bool starts = true, bool cancel = false)
            => UseTreatment(doctor, patient, map.MapCoords, BodyPartTarget.LeftForearm, prototype, starts, cancel);

        await Use("Scalpel", starts: false);
        await Use("AdvancedWoundIrrigationKit", cancel: true);
        await Server.WaitAssertion(() => Assert.That(part.IsSurgicalSitePrepared, Is.False));
        await Use("AdvancedWoundIrrigationKit");
        await Server.WaitAssertion(() =>
        {
            Assert.That(part.IsSurgicalSitePrepared, Is.True);
            Assert.That(part.Wounds.Any(wound => wound.IsDirty), Is.False);
            var right = SEntMan.GetComponent<AdvancedHealthComponent>(patient).BodyParts[BodyPartSlot.RightForearm];
            Assert.That(right.IsSurgicalSitePrepared, Is.False, "Changing aim during work must not retarget the procedure.");
        });
        await Use("AdvancedRegionalAnesthetic");
        await Use("Scalpel", starts: false);
        await Server.WaitAssertion(() => Assert.That(SEntMan.System<StandingStateSystem>().Down(patient, force: true), Is.True));
        await Use("Scalpel");
        await Server.WaitAssertion(() => Assert.That(part.IsSurgicalOpen, Is.True));
        await Use("AdvancedSurgicalClosureKit", starts: false);
        await Use("AdvancedBoneFixationKit", starts: false);
        await Use("Hemostat");
        await Server.WaitAssertion(() => Assert.That(part.Wounds.Sum(wound => wound.InternalBleedingRate), Is.Zero));
        await Use("AdvancedBoneFixationKit");
        await Server.WaitAssertion(() =>
        {
            Assert.That(part.Wounds.Single(wound => wound.Type == WoundType.Fracture).IsBoneFixed, Is.True);
            Assert.That(part.BoneIntegrity, Is.EqualTo(30), "Fixation is not instantaneous tissue regeneration.");
        });
        await Use("AdvancedSurgicalClosureKit");
        await Server.WaitAssertion(() =>
        {
            Assert.That(part.IsSurgicalOpen, Is.False);
            Assert.That(part.Wounds.Single(wound => wound.IsSurgicalIncision).IsSutured, Is.True);
            Assert.That(part.Wounds.Single(wound => wound.Type == WoundType.Fracture).HealingProgress, Is.LessThan(1));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task DestroyedChestBurnRequiresSurgeryAndLeavesOrganDamageForSeparateTreatment()
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, patient = default;
        AdvancedHealthComponent health = null;
        BodyPartState chest = null;
        float organBeforeGraft = 0, traumaBeforeGraft = 0;
        await Server.WaitAssertion(() =>
        {
            doctor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            chest = health.BodyParts[BodyPartSlot.Chest];
            health.BodyPartHitWeights.Clear();
            health.BodyPartHitWeights[BodyPartSlot.Chest] = 1;
            var burn = new DamageSpecifier();
            burn.DamageDict["Heat"] = FixedPoint2.New(200);
            SEntMan.System<DamageableSystem>().TryChangeDamage(patient, burn, ignoreResistances: true);
            Assert.That(SEntMan.System<StandingStateSystem>().Down(patient, force: true), Is.True);
            Assert.That(chest.IsDestroyed, Is.True);
            Assert.That(AdvancedTreatmentRules.CanGraftChestBurn(chest), Is.True);
            organBeforeGraft = chest.OrganIntegrity;
            traumaBeforeGraft = health.TraumaLoad;
        });

        Task Use(string prototype, bool starts = true, bool cancel = false, bool? expectedReusable = null)
            => UseTreatment(doctor, patient, map.MapCoords, BodyPartTarget.Chest, prototype, starts, cancel, expectedReusable);

        const string graftKit = "AdvancedChestBurnGraftKit";
        await Use(graftKit, starts: false);
        await Use("AdvancedWoundIrrigationKit");
        await Use("AdvancedRegionalAnesthetic");
        await Use("Scalpel");
        await Use("AdvancedSurgicalClosureKit", starts: false);
        await Use(graftKit, cancel: true);
        await Server.WaitAssertion(() => Assert.That(chest.IsDestroyed, Is.True));
        await Use(graftKit, expectedReusable: false);
        await Server.WaitAssertion(() =>
        {
            Assert.That(chest.IsDestroyed, Is.False);
            Assert.That(chest.IsSurgicalOpen, Is.True);
            Assert.That(chest.MuscleFraction, Is.EqualTo(0.3f).Within(0.001f));
            Assert.That(chest.OrganIntegrity, Is.EqualTo(organBeforeGraft));
            Assert.That(health.TraumaLoad, Is.LessThan(traumaBeforeGraft));
            Assert.That(chest.Wounds.Any(wound => wound.Type == WoundType.Burn), Is.True);
        });
        await Use(graftKit, starts: false);
        await Use("AdvancedOrganRepairKit");
        await Use("AdvancedSurgicalClosureKit");
        await Server.WaitAssertion(() =>
        {
            Assert.That(chest.IsSurgicalOpen, Is.False);
            Assert.That(chest.IsDestroyed, Is.False);
            Assert.That(chest.OrganIntegrity, Is.GreaterThan(organBeforeGraft));
            Assert.That(SharedAdvancedMedicineSystem.CanRepairSoftTissue(chest), Is.True);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(false, true)]
    public async Task TransplantMovesAnActualOrganThroughSurgicalPreparationAndRecovery(bool onTable, bool selfSurgery)
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, patient = default, clamp = default, donorLiver = default, oldLiver = default;
        BodyPartState abdomen = null;

        void UseDonorLiver()
        {
            var interaction = new AfterInteractEvent(doctor, donorLiver, patient,
                SEntMan.GetComponent<TransformComponent>(patient).Coordinates, true);
            SEntMan.EventBus.RaiseLocalEvent(donorLiver, interaction);
            Assert.That(interaction.Handled, Is.True);
        }

        await Server.WaitAssertion(() =>
        {
            patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            doctor = selfSurgery ? patient : SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var donor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            health.BloodType = "AB+";
            SEntMan.GetComponent<AdvancedHealthComponent>(donor).BloodType = "A-";
            SEntMan.GetComponent<AdvancedHealthComponent>(doctor).NeedsOxygen = false;
            health.NeedsOxygen = false;
            abdomen = health.BodyParts[BodyPartSlot.Abdomen];
            var organs = SEntMan.System<AdvancedOrganHealthSystem>();
            oldLiver = organs.Organs(patient).Single(organ => SEntMan.GetComponent<OrganComponent>(organ).Category?.Id == "Liver");
            donorLiver = organs.Organs(donor).Single(organ => SEntMan.GetComponent<OrganComponent>(organ).Category?.Id == "Liver");
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(donor, BodyComponent.ContainerID, out var donorBody), Is.True);
            Assert.That(containers.Remove(donorLiver, donorBody), Is.True);
            var graft = SEntMan.GetComponent<AdvancedOrganHealthComponent>(donorLiver);
            Assert.That(graft.DonorBloodType, Is.EqualTo("A-"));
            organs.Damage((donorLiver, graft), 10f);

            SEntMan.EnsureComponent<AimTargetComponent>(doctor).SurgicalOrgan = SurgicalOrganTarget.Liver;
            if (onTable)
            {
                var table = SEntMan.SpawnEntity("OperatingTable", map.MapCoords);
                Assert.That(SEntMan.System<SharedBuckleSystem>().TryBuckle(patient, doctor, table), Is.True);
            }
            else if (!selfSurgery)
                Assert.That(SEntMan.System<StandingStateSystem>().Down(patient, force: true), Is.True);

            var position = SEntMan.System<SharedSurgicalPositionSystem>();
            Assert.That(position.CanOperateOn((patient, health), doctor), Is.True);
            if (selfSurgery)
                Assert.That(position.CanOperateOn((patient, health), donor), Is.False);
            Assert.That(position.OperationDelayMultiplier(patient), Is.EqualTo(onTable ? 1f : 1.25f));
        });

        Task Use(string prototype) => UseTreatment(doctor, patient, map.MapCoords, BodyPartTarget.Abdomen, prototype, true, false);

        await Use("AdvancedWoundIrrigationKit");
        await Server.WaitAssertion(() => Assert.That(abdomen.OrganTransplantPlanned, Is.True));
        await Use("AdvancedRegionalAnesthetic");
        await Server.WaitAssertion(() => Assert.That(abdomen.LocalAnesthesia, Is.GreaterThan(280f).And.LessThanOrEqualTo(300f)));
        await Use("Scalpel");
        await Use("Retractor");
        await Server.WaitAssertion(() =>
        {
            Assert.That(abdomen.IsSurgicalOpen, Is.True);
            Assert.That(abdomen.IsSurgicallyRetracted, Is.True);
            Assert.That(abdomen.OrganTransplantPlanned, Is.False);
            clamp = SEntMan.SpawnEntity("Hemostat", map.MapCoords);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, clamp), Is.True);
            SEntMan.GetComponent<AimTargetComponent>(doctor).CurrentTarget = BodyPartTarget.Abdomen;
            var incision = abdomen.Wounds.Single(wound => wound.IsSurgicalIncision);
            incision.IsDirty = true;
            AssertExtractionBlocked("organ-transplant-blocked-contamination");
            incision.IsDirty = false;

            var activeAnesthesia = abdomen.LocalAnesthesia;
            abdomen.LocalAnesthesia = 0f;
            AssertExtractionBlocked("organ-transplant-blocked-anesthesia");
            abdomen.LocalAnesthesia = activeAnesthesia;

            UseClamp();
            Assert.That(SEntMan.GetComponent<OrganComponent>(oldLiver).Body, Is.EqualTo(patient));
            var extraction = SEntMan.GetComponent<DoAfterComponent>(doctor).DoAfters.Values
                .Single(action => action.Args.Event is OrganTransplantDoAfterEvent && !action.Cancelled);
            var work = SEntMan.System<SharedAdvancedExertionSystem>().WorkDurationMultiplier(doctor, PhysicalWorkClass.Medium);
            Assert.That(extraction.Args.Delay.TotalSeconds, Is.EqualTo(6f * 0.75f * (onTable ? 1f : 1.25f) * work).Within(0.001f));

            void AssertExtractionBlocked(string reason)
            {
                Assert.That(AdvancedTreatmentRules.GetOrganSurgeryBlocker(abdomen, false), Is.EqualTo(reason));
                UseClamp();
                Assert.That(SEntMan.GetComponent<DoAfterComponent>(doctor).DoAfters.Values
                    .Any(action => action.Args.Event is OrganTransplantDoAfterEvent && !action.Cancelled), Is.False);
            }

            void UseClamp()
            {
                var interaction = new AfterInteractEvent(doctor, clamp, patient,
                    SEntMan.GetComponent<TransformComponent>(patient).Coordinates, true);
                SEntMan.EventBus.RaiseLocalEvent(clamp, interaction);
                Assert.That(interaction.Handled, Is.True);
            }
        });
        await Pair.RunTicksSync(420);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<OrganComponent>(oldLiver).Body, Is.Null);
            Assert.That(SEntMan.System<AdvancedOrganHealthSystem>().Function(patient, "Liver"), Is.Zero);
            Assert.That(SEntMan.GetComponent<SurgicalInstrumentComponent>(clamp).Sterile, Is.False);
            Assert.That(abdomen.Wounds.Sum(wound => wound.InternalBleedingRate), Is.GreaterThan(0));
            var hands = SEntMan.System<SharedHandsSystem>();
            if (hands.IsHolding(doctor, oldLiver))
                Assert.That(hands.TryDrop(doctor, oldLiver), Is.True);
            SEntMan.DeleteEntity(clamp);
        });
        await Use("Hemostat");
        await Server.WaitAssertion(() =>
        {
            var hands = SEntMan.System<SharedHandsSystem>();
            Assert.That(abdomen.Wounds.Sum(wound => wound.InternalBleedingRate), Is.Zero);
            Assert.That(hands.TryPickupAnyHand(doctor, donorLiver), Is.True);
            Assert.That(hands.GetActiveItem(doctor), Is.EqualTo(donorLiver));
            UseDonorLiver();
            Assert.That(SEntMan.GetComponent<DoAfterComponent>(doctor).DoAfters.Values
                .Any(action => action.Args.Event is OrganTransplantDoAfterEvent && !action.Cancelled), Is.True,
                $"Open: {abdomen.IsSurgicalOpen}, prepared: {abdomen.IsSurgicalSitePrepared}, anesthesia: {abdomen.LocalAnesthesia}");
            Assert.That(SEntMan.GetComponent<OrganComponent>(donorLiver).Body, Is.Null);
        });
        await Pair.RunTicksSync(720);
        await Server.WaitAssertion(() =>
        {
            var medic = SEntMan.GetComponent<AdvancedHealthComponent>(doctor);
            Assert.That(SEntMan.GetComponent<OrganComponent>(donorLiver).Body, Is.EqualTo(patient),
                $"Open: {abdomen.IsSurgicalOpen}, prepared: {abdomen.IsSurgicalSitePrepared}, anesthesia: {abdomen.LocalAnesthesia}, medic oxygen: {medic.Oxygenation}");
            var donorHealth = SEntMan.GetComponent<AdvancedOrganHealthComponent>(donorLiver);
            Assert.That(donorHealth.Integrity, Is.EqualTo(90f));
            Assert.That(donorHealth.KnownConditions.Any(condition => condition.Prototype.Id == "AdvancedOrganTrauma"), Is.True);
            Assert.That(donorHealth.DonorBloodType, Is.EqualTo("A-"));
            Assert.That(donorHealth.RejectionDelay, Is.Zero);
            Assert.That(abdomen.PostoperativeRecovery, Is.True);
        });
        await Use("AdvancedSurgicalClosureKit");
        await Server.WaitAssertion(() =>
        {
            Assert.That(abdomen.IsSurgicalOpen, Is.False);
            Assert.That(abdomen.IsSurgicallyRetracted, Is.False);
            Assert.That(SEntMan.System<AdvancedOrganHealthSystem>().Function(patient, "Liver"), Is.GreaterThan(0f));
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(patient, BodyComponent.ContainerID, out var body), Is.True);
            Assert.That(containers.Remove(donorLiver, body), Is.True);
            Assert.That(SEntMan.GetComponent<AdvancedOrganHealthComponent>(donorLiver).DonorBloodType, Is.EqualTo("A-"));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase("Blood", "AB+", "Blood", "A-", 0f)]
    [TestCase("Blood", "O+", "Blood", "A-", 0.5f)]
    [TestCase("Blood", "A-", "Blood", "A+", 0.5f)]
    [TestCase("Blood", "A+", "OtherFluid", "A+", 0.7f)]
    [TestCase("Hemolymph", "M-A", "Hemolymph", "M-O", 0f)]
    [TestCase("Blood", "O-", null, null, 0f)]
    public async Task GraftRiskUsesRecipientBloodCompatibility(string recipientFluid, string recipientType,
        string donorFluid, string donorType, float expected)
    {
        await Server.WaitAssertion(() =>
        {
            var recipient = new AdvancedHealthComponent { HasBlood = true, BodyFluid = recipientFluid, BloodType = recipientType };
            var graft = new AdvancedOrganHealthComponent { DonorBodyFluid = donorFluid, DonorBloodType = donorType };
            Assert.That(SEntMan.System<AdvancedOrganTransplantSystem>().GetRejectionRisk(recipient, graft), Is.EqualTo(expected));
        });
    }

    [Test]
    public async Task GraftRejectionStartsAfterDelayAndReducesFunction()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var organs = SEntMan.System<AdvancedOrganHealthSystem>();
            var graft = organs.Organs(patient).Single(organ => SEntMan.GetComponent<OrganComponent>(organ).Category?.Id == "Liver");
            graft.Comp.GraftRecipientIdentity = health.MedicalIdentity;
            graft.Comp.RejectionDelay = 2f;
            var disease = SEntMan.System<AdvancedDiseaseSystem>();

            disease.Advance((patient, health), 1f);
            Assert.That(graft.Comp.KnownConditions.Any(condition => condition.Prototype.Id == "AdvancedGraftRejection"), Is.False);
            Assert.That(graft.Comp.Function, Is.EqualTo(1f));
            disease.Advance((patient, health), 1f);
            Assert.That(graft.Comp.KnownConditions.Any(condition => condition.Prototype.Id == "AdvancedGraftRejection"), Is.True);
            var onsetFunction = graft.Comp.Function;
            disease.Advance((patient, health), 8f);
            Assert.That(graft.Comp.Function, Is.LessThan(onsetFunction));
            Assert.That(health.ClinicalFever, Is.GreaterThan(0));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(BodyPartSlot.LeftForearm)]
    [TestCase(BodyPartSlot.Neck)]
    public async Task RegionalAnesthesiaTargetsTheDiagnosedAbscessInAutoMode(BodyPartSlot slot)
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, patient = default, anesthetic = default;
        await Server.WaitAssertion(() =>
        {
            doctor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            anesthetic = SEntMan.SpawnEntity("AdvancedRegionalAnesthetic", map.MapCoords);
            Server.PlayerMan.SetAttachedEntity(Server.PlayerMan.Sessions.Single(), doctor);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, anesthetic), Is.True);
            Assert.That(SEntMan.System<StandingStateSystem>().Down(patient, force: true), Is.True);
            var disease = SEntMan.System<AdvancedDiseaseSystem>();
            Assert.That(disease.ApplyCondition(patient, "ClinicalAbscess", region: slot), Is.True);
            disease.Diagnose(patient, ClinicalTest.Examination);
        });

        await Pair.RunTicksSync(10);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<AimTargetComponent>(doctor).CurrentTarget, Is.EqualTo(BodyPartTarget.Auto));
            var use = new AfterInteractEvent(doctor, anesthetic, patient, map.GridCoords, true);
            SEntMan.EventBus.RaiseLocalEvent(anesthetic, use);
            Assert.That(use.Handled, Is.True);
        });
        await Pair.RunTicksSync(12);
        await Client.WaitAssertion(() =>
        {
            var window = Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children
                .OfType<AdvancedHealthTreatmentMinigameWindow>().Single();
            var game = Descendants(window).OfType<TreatmentMinigameControl>().Single().State;
            Assert.That(game.Mode, Is.EqualTo(AdvancedTreatmentType.LocalAnesthesia));
            game.Press(game.HoldTarget);
            for (var i = 0; i < 240; i++)
                game.Update(1f / 60f);
            Assert.That(game.Success, Is.True);

            static System.Collections.Generic.IEnumerable<Control> Descendants(Control control)
                => control.Children.SelectMany(child => new[] { child }.Concat(Descendants(child)));
        });
        await Pair.RunSeconds(6);
        await Server.WaitAssertion(() =>
        {
            var parts = SEntMan.GetComponent<AdvancedHealthComponent>(patient).BodyParts;
            Assert.That(parts.Values.Where(part => part.LocalAnesthesia > 0f).Select(part => part.Slot),
                Is.EqualTo(new[] { slot }));
            Assert.That(SEntMan.Deleted(anesthetic), Is.True);
            Server.PlayerMan.SetAttachedEntity(Server.PlayerMan.Sessions.Single(), null);
        });

        Task Use(string prototype) => UseTreatment(doctor, patient, map.MapCoords, slot.ToTarget(), prototype, true, false);
        await Use("AdvancedWoundIrrigationKit");
        await Use("Scalpel");
        await Use("AdvancedSourceControlKit");
        await Use("AdvancedSurgicalClosureKit");
        await Server.WaitAssertion(() =>
        {
            var part = SEntMan.GetComponent<AdvancedHealthComponent>(patient).BodyParts[slot];
            Assert.That(part.IsSurgicalOpen, Is.False);
            Assert.That(SEntMan.GetComponent<AdvancedDiseaseComponent>(patient).SourceControlled, Does.Contain("ClinicalAbscess"));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    private BodyPartState TargetLimb(EntityUid patient, BodyPartSlot slot)
    {
        var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
        health.BodyPartHitWeights.Clear();
        health.BodyPartHitWeights[slot] = 1f;
        return health.BodyParts[slot];
    }

    private void BluntHit(EntityUid patient, int damage)
    {
        var impact = new DamageSpecifier();
        impact.DamageDict["Blunt"] = FixedPoint2.New(damage);
        SEntMan.System<DamageableSystem>().TryChangeDamage(patient, impact, ignoreResistances: true);
    }

    private async Task UseTreatment(EntityUid doctor, EntityUid patient, MapCoordinates coordinates, BodyPartTarget aim,
        string prototype, bool starts, bool cancel, bool? expectedReusable = null)
    {
        EntityUid tool = default;
        var reusable = false;
        await Server.WaitAssertion(() =>
        {
            tool = SEntMan.SpawnEntity(prototype, coordinates);
            var treatment = SEntMan.GetComponent<AdvancedTreatmentComponent>(tool);
            Assert.That(treatment.Delay, Is.GreaterThan(0), "Production prototypes must have a real server delay.");
            reusable = treatment.Reusable;
            if (expectedReusable is { } expected)
                Assert.That(reusable, Is.EqualTo(expected), prototype);
            treatment.Delay = 0.1f;
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, tool), Is.True);
            SEntMan.EnsureComponent<AimTargetComponent>(doctor).CurrentTarget = aim;
            var interaction = new AfterInteractEvent(doctor, tool, patient,
                SEntMan.GetComponent<TransformComponent>(patient).Coordinates, true);
            SEntMan.EventBus.RaiseLocalEvent(tool, interaction);
            Assert.That(interaction.Handled, Is.EqualTo(starts), prototype);
            Assert.That(SEntMan.Deleted(tool), Is.False, "Supplies cannot be consumed before the action completes.");
            SEntMan.GetComponent<AimTargetComponent>(doctor).CurrentTarget = BodyPartTarget.RightForearm;
            if (cancel)
                Assert.That(SEntMan.System<SharedHandsSystem>().TryDrop(doctor, tool), Is.True);
        });
        await Pair.RunTicksSync(25);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.Deleted(tool), Is.EqualTo(starts && !cancel && !reusable), prototype);
            if (!SEntMan.Deleted(tool))
                SEntMan.DeleteEntity(tool);
        });
    }
}
