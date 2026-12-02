#nullable enable annotations

using System.Linq;
using System.Reflection;
using Content.Client._Eclipse.AdvancedHealth;
using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.AdvancedHealth;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared._Eclipse.Industrial;
using Content.Shared.Body.Systems;
using Content.Shared.Body;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chat;
using Content.Shared.Damage;
using Content.Shared.Rejuvenate;
using Content.Shared.Chemistry.Reagent;
using Content.Shared._Eclipse.MedicalChemistry;
using Content.Shared.Forensics.Components;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Localization;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests.Medical;

public sealed class ClinicalMedicineTests : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };
    private void Dose(EntityUid patient, string reagent, int amount = 5)
        => Assert.That(SEntMan.System<SharedBloodstreamSystem>().TryAddToBloodstream(patient, new Solution(reagent, amount)), Is.True);

    [Test]
    public async Task EpinephrineRelievesAnaphylacticPressureLossAndCanOverdose()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SComp<AdvancedHealthComponent>(patient);
            var clinical = SEntMan.System<AdvancedDiseaseSystem>();
            Assert.That(clinical.ApplyCondition(patient, "ClinicalAnaphylaxis", 0.8f), Is.True);
            clinical.Advance((patient, health), 1f);
            var pressureLoss = health.ClinicalPressureLoss;
            var lungImpairment = health.ClinicalLungImpairment;

            Dose(patient, "Epinephrine", 15);
            clinical.Advance((patient, health), 1f);
            Assert.That(health.ClinicalPressureLoss, Is.LessThan(pressureLoss * 0.25f));
            Assert.That(health.ClinicalLungImpairment, Is.LessThan(lungImpairment * 0.25f));
            Assert.That(health.ToxinLoad, Is.Zero);

            Dose(patient, "Epinephrine", 9);
            clinical.Advance((patient, health), 1f);
            Assert.That(health.ToxinLoad, Is.Positive);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task RespiratoryExposureIsRareAndSanitationFurthersProtection()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            SEntMan.GetComponent<AdvancedHealthComponent>(patient).ImmuneDefense = 100f;
            var room = SEntMan.GetComponent<RoomSanitationComponent>(patient);
            var random = Server.ResolveDependency<IRobustRandom>();
            var disease = SEntMan.System<AdvancedDiseaseSystem>();

            room.Grade = 0;
            random.SetSeed(14); // 4.02%, below the old 5.5% rate for a healthy host.
            Assert.That(disease.TryInfect(patient, "SpaceFlu", airborne: true), Is.False);

            room.Grade = 2;
            random.SetSeed(35); // 1.11%, above the sterile room's 0.275% rate.
            Assert.That(disease.TryInfect(patient, "SpaceFlu", airborne: true), Is.False);

            room.Grade = 0;
            random.SetSeed(35);
            Assert.That(disease.TryInfect(patient, "SpaceFlu", airborne: true), Is.True);
            Assert.That(SEntMan.GetComponent<AdvancedDiseaseComponent>(patient).Active, Does.ContainKey("SpaceFlu"));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task SpeciesVariantRespiratoryDiseaseRequiresTheCorrectLaboratorySnapshot()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobTherianCanine", map.MapCoords);
            var otherSpecies = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var clinical = SEntMan.System<AdvancedDiseaseSystem>();
            var blood = SEntMan.System<AdvancedBloodSystem>();
            var diagnostics = SEntMan.System<MedicalDiagnosticsSystem>();
            var earlierSample = blood.Sample(patient)!.Value;

            Assert.That(clinical.ApplyCondition(otherSpecies, "TherianRhinitis"), Is.False);
            Assert.That(clinical.ApplyCondition(patient, "TherianRhinitis"), Is.True);
            clinical.Advance((patient, SEntMan.GetComponent<AdvancedHealthComponent>(patient)), 1);
            var disease = SEntMan.GetComponent<AdvancedDiseaseComponent>(patient);
            Assert.That(disease.Symptoms.HasFlag(ClinicalSymptoms.Rhinitis | ClinicalSymptoms.Cough), Is.True);
            Assert.That(disease.LastRespiratorySymptom, Is.EqualTo(ClinicalSymptoms.Cough));
            disease.RespiratorySymptomCooldown = 0;
            clinical.Advance((patient, SComp<AdvancedHealthComponent>(patient)), 1);
            Assert.That(disease.LastRespiratorySymptom, Is.EqualTo(ClinicalSymptoms.Rhinitis));
            var speech = new TransformSpeakerNameEvent(patient, "Patient");
            SEntMan.EventBus.RaiseLocalEvent(patient, speech);
            Assert.That(speech.SpeechVerb?.Id, Is.EqualTo("ClinicalNasalVoice"));

            clinical.Diagnose(patient, ClinicalTest.Microbiology);
            Assert.That(disease.Known, Is.Empty, "Bedside swabs do not detect this species-specific marker.");
            Assert.That(diagnostics.AnalyzeSample(earlierSample, method: ClinicalTest.Microbiology), Is.True);
            Assert.That(disease.Known, Is.Empty, "A sample collected before infection cannot diagnose it.");

            var sample = blood.Sample(patient)!.Value;
            Assert.That(diagnostics.AnalyzeSample(sample), Is.True);
            Assert.That(disease.Known, Is.Empty, "Only microbiology identifies respiratory markers.");
            Assert.That(diagnostics.AnalyzeSample(sample, method: ClinicalTest.Microbiology), Is.True);
            Assert.That(disease.Known.Keys, Does.Contain("TherianRhinitis"));
            var reports = SEntMan.GetComponent<MedicalDiagnosticHistoryComponent>(patient).Reports;
            Assert.That(reports.Count, Is.EqualTo(2));
            Assert.That(reports.Single(report => report.Kind == MedicalDiagnosticKind.Microbiology).DetectedConditions,
                Is.EqualTo(new[] { "TherianRhinitis" }));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task FieldExaminationShowsSymptomsWithoutDiagnosingThePatient()
    {
        var map = await Pair.CreateTestMap();
        NetEntity patientNet = default, observerNet = default;
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobTherianCanine", map.MapCoords);
            var observer = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            patientNet = SEntMan.GetNetEntity(patient);
            observerNet = SEntMan.GetNetEntity(observer);
            Server.PlayerMan.SetAttachedEntity(Server.PlayerMan.Sessions.Single(), observer);
            var clinical = SEntMan.System<AdvancedDiseaseSystem>();
            Assert.That(clinical.ApplyCondition(patient, "TherianRhinitis"), Is.True);
            Assert.That(clinical.ApplyCondition(patient, "ClinicalGastroenteritis"), Is.True);
            clinical.Advance((patient, SComp<AdvancedHealthComponent>(patient)), 1f);
        });
        await Pair.RunTicksSync(10);
        await Client.WaitAssertion(() =>
        {
            var patient = CEntMan.GetEntity(patientNet);
            using var otherExam = new AdvancedHealthFieldWindow(patient, CEntMan.GetEntity(observerNet));
            using var selfExam = new AdvancedHealthFieldWindow(patient, patient);
            var observed = Signs(otherExam);
            Assert.That(observed, Does.Contain(Loc.GetString("clinical-cough")));
            Assert.That(observed, Does.Not.Contain(Loc.GetString("clinical-nausea")));
            Assert.That(observed, Does.Not.Contain(Loc.GetString("clinical-therian-rhinitis")));
            Assert.That(Signs(selfExam), Does.Contain(Loc.GetString("clinical-nausea")));

            static string? Signs(Control window)
                => Descendants(window).OfType<RichTextLabel>().Single(label => label.Name == "MedicalObservedSymptoms").Text;

            static System.Collections.Generic.IEnumerable<Control> Descendants(Control control)
                => control.Children.SelectMany(child => new[] { child }.Concat(Descendants(child)));
        });
        await Server.WaitAssertion(() =>
        {
            Server.PlayerMan.SetAttachedEntity(Server.PlayerMan.Sessions.Single(), null);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task RealPatientProfileAndBatchPurityAffectClinicalDrugActivity()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            float Response(int purity, bool matched)
            {
                var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
                var dna = SEntMan.GetComponent<DnaComponent>(patient).DNA;
                var drug = new ReagentId("ClinicalInsulin", [new MedicalBatchData { Purity = purity, PatientDna = matched ? dna : "another-patient" }]);
                Assert.That(SEntMan.System<SharedBloodstreamSystem>().TryAddToBloodstream(patient, new Solution([new(drug, 1)])), Is.True);
                var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
                SEntMan.System<AdvancedDiseaseSystem>().Advance((patient, health), 10);
                return 5 - health.BloodGlucose;
            }
            var matched = Response(100, true);
            var mismatched = Response(100, false);
            var impure = Response(50, true);
            Assert.That(matched, Is.GreaterThan(mismatched));
            Assert.That(impure, Is.EqualTo(matched * 0.5f).Within(0.001));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task AppendectomyRemovesTheRealOrganAndPreventsTheSameConditionRecurring()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var system = SEntMan.System<AdvancedDiseaseSystem>();
            var organs = SEntMan.System<AdvancedOrganHealthSystem>();
            Assert.That(system.ApplyCondition(patient, "ClinicalAppendicitis"), Is.True);
            system.Diagnose(patient, ClinicalTest.Imaging);
            system.CompleteProcedure(patient, BodyPartSlot.Abdomen, AdvancedTreatmentType.SourceControl);
            Assert.That(organs.Organs(patient).Any(organ => SEntMan.GetComponent<OrganComponent>(organ).Category?.Id == "Appendix"), Is.False);
            Dose(patient, "ClinicalAntibiotic");
            system.Advance((patient, SEntMan.GetComponent<AdvancedHealthComponent>(patient)), 120);
            Assert.That(SEntMan.GetComponent<AdvancedDiseaseComponent>(patient).Active.ContainsKey("ClinicalAppendicitis"), Is.False);
            Assert.That(system.ApplyCondition(patient, "ClinicalAppendicitis"), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task OrganRepairNeedsClosedAccessForRecoveryAndBrainRepairAffectsTheActualBrain()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var system = SEntMan.System<AdvancedDiseaseSystem>();
            var organs = SEntMan.System<AdvancedOrganHealthSystem>();
            var heart = organs.Organs(patient).Single(organ => SEntMan.GetComponent<OrganComponent>(organ).Category?.Id == "Heart");
            var brain = organs.Organs(patient).Single(organ => SEntMan.GetComponent<OrganComponent>(organ).Category?.Id == "Brain");
            organs.Damage(heart, 50);
            var chest = health.BodyParts[BodyPartSlot.Chest];
            chest.IsSurgicalOpen = true;
            chest.LocalAnesthesia = 100;
            organs.Examine(heart, MedicalDetection.Surgery);
            system.RefreshIndications(patient);
            Assert.That(AdvancedTreatmentRules.IsNeeded(chest, AdvancedTreatmentType.OrganRepair), Is.True);
            Assert.That(AdvancedTreatmentRules.IsNeeded(chest, AdvancedTreatmentType.SurgicalClosure), Is.True,
                "A pending organ repair alone must allow closing the incision once bleeding is controlled.");
            system.CompleteProcedure(patient, BodyPartSlot.Chest, AdvancedTreatmentType.OrganRepair);
            Assert.That(heart.Comp.Integrity, Is.EqualTo(80));
            system.Advance((patient, health), 100);
            Assert.That(heart.Comp.Integrity, Is.EqualTo(80));
            chest.IsSurgicalOpen = false;
            health.Perfusion = 1;
            system.Advance((patient, health), 100);
            Assert.That(heart.Comp.Integrity, Is.GreaterThan(80));
            organs.Damage(brain, 40);
            var repair = new AdvancedBrainRepairEvent(5);
            SEntMan.EventBus.RaiseLocalEvent(patient, ref repair);
            Assert.That(brain.Comp.Integrity, Is.EqualTo(65));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task DiagnosesRequireTheMatchingTestAndHiddenStateIsNotReplicated()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var system = SEntMan.System<AdvancedDiseaseSystem>();
            Assert.That(system.ApplyCondition(patient, "ClinicalBacterialPneumonia"), Is.True);
            var state = SEntMan.GetComponent<AdvancedDiseaseComponent>(patient);
            Assert.That(state.Known, Is.Empty);
            system.Diagnose(patient, ClinicalTest.Blood);
            Assert.That(state.Known, Is.Empty);
            system.Diagnose(patient, ClinicalTest.Microbiology);
            Assert.That(state.Known.ContainsKey("ClinicalBacterialPneumonia"), Is.True);
            var ev = new ComponentGetState(null, GameTick.Zero);
            SEntMan.EventBus.RaiseComponentEvent(patient, state, ref ev);
            var fields = ev.State!.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(fields.Any(field => field.Name is "Active" or "Severity" or "Locations" or "SourceControlled"), Is.False);
            Assert.That(system.ApplyCondition(patient, "ClinicalPneumothorax", float.NaN), Is.False);
            Assert.That(system.TryInfect(patient, "ClinicalHemothorax", airborne: true), Is.False);
            var slime = SEntMan.SpawnEntity("MobSlimePerson", map.MapCoords);
            Assert.That(system.ApplyCondition(slime, "ClinicalPyelonephritis"), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task ActualBloodstreamAntibioticTreatsBacteriaButNotViralInfection()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var system = SEntMan.System<AdvancedDiseaseSystem>();
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            system.ApplyCondition(patient, "ClinicalBacterialPneumonia", 0.3f);
            system.ApplyCondition(patient, "ClinicalViralBronchitis", 0.6f);
            Dose(patient, "ClinicalAntibiotic");
            system.Advance((patient, health), 40);
            var state = SEntMan.GetComponent<AdvancedDiseaseComponent>(patient);
            Assert.That(state.Active.ContainsKey("ClinicalBacterialPneumonia"), Is.False);
            Assert.That(state.Active.ContainsKey("ClinicalViralBronchitis"), Is.True);
            Assert.That(state.Severity["ClinicalViralBronchitis"], Is.GreaterThan(0.4f));
            Assert.That(health.ToxinLoad, Is.Zero, "A normal exposure must not cause overdose toxicity.");
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task AbscessNeedsBothSourceControlAndCauseSpecificMedication()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var system = SEntMan.System<AdvancedDiseaseSystem>();
            system.ApplyCondition(patient, "ClinicalAbscess", 0.6f, BodyPartSlot.LeftForearm);
            var part = health.BodyParts[BodyPartSlot.LeftForearm];
            Assert.That(part.ClinicalProcedures, Is.Empty);
            Dose(patient, "ClinicalAntibiotic");
            system.Advance((patient, health), 120);
            var state = SEntMan.GetComponent<AdvancedDiseaseComponent>(patient);
            Assert.That(state.Active.ContainsKey("ClinicalAbscess"), Is.True);
            Assert.That(state.Severity["ClinicalAbscess"], Is.EqualTo(0.25f));
            system.Diagnose(patient, ClinicalTest.Examination);
            Assert.That(part.ClinicalProcedures.Contains(AdvancedTreatmentType.SourceControl), Is.True);
            Assert.That(AdvancedTreatmentRules.IsNeeded(part, AdvancedTreatmentType.SourceControl), Is.False);
            part.IsSurgicalOpen = true; part.LocalAnesthesia = 100;
            Assert.That(AdvancedTreatmentRules.IsNeeded(part, AdvancedTreatmentType.SourceControl), Is.True);
            system.CompleteProcedure(patient, part.Slot, AdvancedTreatmentType.SourceControl);
            system.Advance((patient, health), 45);
            Assert.That(state.Active.ContainsKey("ClinicalAbscess"), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AMinorCutStaysFreeOfWoundFeverForTheFirstFiveMinutes(bool initiallyDirty)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var room = SEntMan.GetComponent<RoomSanitationComponent>(patient);
            room.Cleanliness = 0f;
            room.Grade = 0;
            var part = health.BodyParts[BodyPartSlot.LeftForearm];
            var wound = new Wound
            {
                Type = WoundType.Cut,
                ExternalBleedingRate = 1.5f,
                InfectionRisk = 0.05f,
                IsDirty = initiallyDirty,
            };
            part.Wounds.Add(wound);

            SEntMan.System<AdvancedDiseaseSystem>().Advance((patient, health), 300f);

            Assert.That(wound.IsDirty, Is.EqualTo(initiallyDirty));
            Assert.That(part.HasInfectionWarning, Is.EqualTo(initiallyDirty));
            Assert.That(SEntMan.TryGetComponent<AdvancedDiseaseComponent>(patient, out var state)
                && state.Active.ContainsKey("WoundFever"), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task WoundFeverClearsOnlyAfterTheLastInfectedWoundHeals(bool secondFocus)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var disease = SEntMan.System<AdvancedDiseaseSystem>();
            var medicine = SEntMan.System<SharedAdvancedMedicineSystem>();
            var first = health.BodyParts[BodyPartSlot.LeftForearm];
            var second = health.BodyParts[BodyPartSlot.RightForearm];
            var firstWound = MakeTreatedCut(first);
            Assert.That(disease.ApplyCondition(patient, "WoundFever", 0.6f, first.Slot), Is.True);
            Wound? secondWound = null;
            if (secondFocus)
            {
                secondWound = MakeTreatedCut(second);
                disease.ApplyCondition(patient, "WoundFever", 0.6f, second.Slot);
            }
            Assert.That(disease.ApplyCondition(patient, "ClinicalSepsis", 0.4f), Is.True);
            disease.Diagnose(patient, ClinicalTest.Microbiology);
            disease.Diagnose(patient, ClinicalTest.Blood);
            var state = SEntMan.GetComponent<AdvancedDiseaseComponent>(patient);
            disease.Advance((patient, health), 1f);
            Assert.That(state.Known.Keys, Does.Contain("WoundFever"));

            var heal = new DamageSpecifier { DamageDict = new() { ["Slash"] = -2 } };
            medicine.ApplyDose((patient, health), heal, true);
            Assert.That(first.Wounds, Does.Not.Contain(firstWound));
            first.Wounds.Add(new Wound { Type = WoundType.Bruise, BodyPart = first.Slot });
            disease.Advance((patient, health), 1f);
            Assert.That(state.Known.ContainsKey("WoundFever"), Is.EqualTo(secondFocus));
            if (secondWound != null)
            {
                Assert.That(state.Locations["WoundFever"], Is.EqualTo(second.Slot));
                medicine.ApplyDose((patient, health), heal, true);
                Assert.That(second.Wounds, Does.Not.Contain(secondWound));
                disease.Advance((patient, health), 1f);
            }

            Assert.That(state.Active.Keys, Does.Not.Contain("WoundFever"));
            Assert.That(state.Known.Keys, Does.Not.Contain("WoundFever"));
            Assert.That(state.WoundFeverFoci, Is.Empty);
            Assert.That(state.Known.Keys, Does.Contain("ClinicalSepsis"));
            Assert.That(health.ClinicalFever, Is.GreaterThan(0f));
            SEntMan.DeleteEntity(map.MapUid);

            static Wound MakeTreatedCut(BodyPartState part)
            {
                part.SkinIntegrity -= 2f;
                var wound = new Wound { Type = WoundType.Cut, BodyPart = part.Slot, IsSutured = true };
                part.Wounds.Add(wound);
                return wound;
            }
        });
    }

    [Test]
    public async Task AbscessWithNoImmuneDefenseTakesMoreThanFiveMinutesToBecomeSystemic()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            health.ImmuneDefense = 0f;
            var system = SEntMan.System<AdvancedDiseaseSystem>();
            Assert.That(system.ApplyCondition(patient, "ClinicalAbscess", 0.3f, BodyPartSlot.LeftForearm), Is.True);
            var state = SEntMan.GetComponent<AdvancedDiseaseComponent>(patient);

            system.Advance((patient, health), 300f);
            Assert.That(state.Severity["ClinicalAbscess"], Is.GreaterThan(0.3f));
            Assert.That(state.Active.ContainsKey("ClinicalSepsis"), Is.False);

            system.Advance((patient, health), 90f);
            Assert.That(state.Active.ContainsKey("ClinicalSepsis"), Is.True);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task PleuralDrainDoesNotStopTheInternalSourceOfBloodLoss()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var chest = health.BodyParts[BodyPartSlot.Chest];
            chest.Wounds.Add(new Wound { Type = WoundType.Gunshot, InternalBleedingRate = 2 });
            var system = SEntMan.System<AdvancedDiseaseSystem>();
            system.ApplyCondition(patient, "ClinicalHemothorax", 0.7f);
            system.Diagnose(patient, ClinicalTest.Imaging);
            system.CompleteProcedure(patient, BodyPartSlot.Chest, AdvancedTreatmentType.ThoracicDrain);
            Assert.That(chest.Wounds.Single().InternalBleedingRate, Is.EqualTo(2));
            system.Advance((patient, health), 1);
            Assert.That(chest.ClinicalProcedures.Contains(AdvancedTreatmentType.ThoracicDrain), Is.True);
            chest.Wounds.Single().InternalBleedingRate = 0;
            system.Advance((patient, health), 120);
            Assert.That(SEntMan.GetComponent<AdvancedDiseaseComponent>(patient).Active.ContainsKey("ClinicalHemothorax"), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task InsulinCanCauseHypoglycemiaAndGlucoseCorrectionDoesNotHealWounds()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var system = SEntMan.System<AdvancedDiseaseSystem>();
            Dose(patient, "ClinicalInsulin");
            system.Advance((patient, health), 40);
            Assert.That(health.BloodGlucose, Is.LessThan(3));
            Assert.That(health.Sedation, Is.GreaterThan(0));
            SEntMan.System<SharedBloodstreamSystem>().FlushChemicals(patient, 100);
            health.BodyParts[BodyPartSlot.LeftForearm].SkinIntegrity = 50;
            Dose(patient, "ClinicalGlucose");
            system.Advance((patient, health), 20);
            Assert.That(health.BloodGlucose, Is.GreaterThan(3));
            Assert.That(health.BodyParts[BodyPartSlot.LeftForearm].SkinIntegrity, Is.EqualTo(50));
            var rejuvenate = new RejuvenateEvent();
            SEntMan.EventBus.RaiseLocalEvent(patient, rejuvenate);
            Assert.That(health.BloodGlucose, Is.EqualTo(5));
            Assert.That(SEntMan.GetComponent<AdvancedDiseaseComponent>(patient).Known, Is.Empty);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }
}
