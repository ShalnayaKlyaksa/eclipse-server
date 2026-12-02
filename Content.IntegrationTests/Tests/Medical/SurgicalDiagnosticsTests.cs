#nullable enable annotations

using System.Linq;
using Content.Client._Eclipse.AdvancedHealth;
using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.AdvancedHealth;
using Content.Server.Medical;
using Content.Server.Medical.Components;
using Content.Server.Power.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Item;
using Content.Shared.Power;
using Robust.Shared.Map;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared._Eclipse.Industrial;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Paper;
using Content.Shared.PowerCell.Components;
using Content.Shared.Standing;
using Content.Shared.Verbs;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests.Medical;

public sealed class SurgicalDiagnosticsTests : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [TestCase(false)]
    [TestCase(true)]
    public async Task XRayRequiresAnOccupiedPoweredScannerAndKeepsItsOriginalRegion(bool cancel)
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, patient = default, scanner = default;
        await Server.WaitAssertion(() =>
        {
            doctor = SEntMan.SpawnEntity("MobHuman", map.GridCoords);
            patient = SEntMan.SpawnEntity("MobHuman", map.GridCoords);
            scanner = SEntMan.SpawnEntity("MedicalScanner", map.GridCoords);
            var component = SEntMan.GetComponent<MedicalScannerComponent>(scanner);
            var diagnostics = SEntMan.System<MedicalDiagnosticsSystem>();
            Assert.That(diagnostics.TryStartXRay((scanner, component), doctor, patient, BodyPartSlot.LeftForearm), Is.False);
            SEntMan.System<MedicalScannerSystem>().InsertBody(scanner, patient, component);
            var power = SEntMan.GetComponent<ApcPowerReceiverComponent>(scanner);
            power.NeedsPower = false;
            power.Powered = true;
            Assert.That(diagnostics.TryStartXRay((scanner, component), doctor, patient, BodyPartSlot.LeftForearm), Is.True);
            Assert.That(SEntMan.HasComponent<MedicalDiagnosticHistoryComponent>(patient), Is.False);
            SEntMan.GetComponent<AimTargetComponent>(doctor).CurrentTarget = BodyPartTarget.RightForearm;
            if (cancel)
                SEntMan.System<MedicalScannerSystem>().EjectBody(scanner, component);
        });
        await Pair.RunTicksSync(480);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<MedicalDiagnosticHistoryComponent>(patient), Is.EqualTo(!cancel));
            if (!cancel)
                Assert.That(SEntMan.GetComponent<MedicalDiagnosticHistoryComponent>(patient).Reports.Single().Slot,
                    Is.EqualTo(BodyPartSlot.LeftForearm));
            Assert.That(SEntMan.GetComponent<AdvancedHealthComponent>(patient).RadiationLoad, Is.EqualTo(cancel ? 0 : 0.5f));
            Assert.That(SEntMan.Deleted(scanner), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task PoweredBodyScannerOpensThePatientsChipAndEjectionClosesIt()
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, patient = default, scanner = default;
        var label = "";
        await Server.WaitAssertion(() =>
        {
            doctor = SEntMan.SpawnEntity("MobHuman", map.GridCoords);
            patient = SEntMan.SpawnEntity("MobHuman", map.GridCoords);
            scanner = SEntMan.SpawnEntity("MedicalScanner", map.GridCoords);
            Server.PlayerMan.SetAttachedEntity(Server.PlayerMan.Sessions.Single(), doctor);
            label = Loc.GetString("advanced-health-open-scanner-chip");
            var power = SEntMan.GetComponent<ApcPowerReceiverComponent>(scanner);
            power.NeedsPower = false;
            power.Powered = true;
            var verbs = SEntMan.System<SharedVerbSystem>();
            Assert.That(verbs.GetLocalVerbs(scanner, doctor, typeof(Verb)).Any(verb => verb.Text == label), Is.False);
            SEntMan.System<MedicalScannerSystem>().InsertBody(scanner, patient, SEntMan.GetComponent<MedicalScannerComponent>(scanner));
        });
        await Pair.RunTicksSync(15);
        await Server.WaitAssertion(() =>
        {
            var verbs = SEntMan.System<SharedVerbSystem>();
            var open = verbs.GetLocalVerbs(scanner, doctor, typeof(Verb)).Single(verb => verb.Text == label);
            verbs.ExecuteVerb(open, doctor, scanner);
        });
        await Pair.RunTicksSync(15);
        await Client.WaitAssertion(() => Assert.That(Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children
            .OfType<AdvancedHealthStatusWindow>().Count(), Is.EqualTo(1)));
        await Server.WaitAssertion(() => SEntMan.System<MedicalScannerSystem>().EjectBody(scanner, SEntMan.GetComponent<MedicalScannerComponent>(scanner)));
        await Pair.RunTicksSync(15);
        await Client.WaitAssertion(() => Assert.That(Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children
            .OfType<AdvancedHealthStatusWindow>().Count(), Is.Zero));
        await Server.WaitAssertion(() => SEntMan.DeleteEntity(map.MapUid));
    }

    [Test]
    public async Task HandheldAnalyzerCompletesRepeatedScanInputWithoutBattery()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var doctor = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.1f, 0.5f));
            var patient = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.9f, 0.5f));
            var analyzer = SEntMan.SpawnEntity("HandheldHealthAnalyzer", map.GridCoords);
            Server.PlayerMan.SetAttachedEntity(ServerSession!, doctor);
            Assert.That(SEntMan.HasComponent<PowerCellSlotComponent>(analyzer), Is.False);
            Assert.That(SEntMan.HasComponent<PowerCellDrawComponent>(analyzer), Is.False);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, analyzer), Is.True);

            SEntMan.EventBus.RaiseLocalEvent(analyzer, new AfterInteractEvent(doctor, analyzer, patient, map.GridCoords, true));
            SEntMan.EventBus.RaiseLocalEvent(analyzer, new AfterInteractEvent(doctor, analyzer, patient, map.GridCoords, true));
        });

        await Pair.RunSeconds(2);
        await Client.WaitAssertion(() => Assert.That(Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children
            .OfType<AdvancedHealthStatusWindow>().Count(), Is.EqualTo(1)));
        await Server.WaitAssertion(() =>
        {
            Server.PlayerMan.SetAttachedEntity(ServerSession!, null);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RapidSwabMinigameShowsItsResultAndKeepsLabOnlyMarkersHidden(bool hasCommonInfection)
    {
        var map = await Pair.CreateTestMap();
        EntityUid patient = default, kit = default;
        NetEntity doctorNet = default, patientNet = default, kitNet = default;
        const BodyPartSlot slot = BodyPartSlot.Chest;
        var resultKey = hasCommonInfection ? "diagnostic-rapidmicrobiology-detected" : "diagnostic-rapidmicrobiology-clear";
        await Server.WaitAssertion(() =>
        {
            var doctor = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.1f, 0.5f));
            patient = SEntMan.SpawnEntity("MobTherianCanine", new EntityCoordinates(map.Grid, 0.9f, 0.5f));
            kit = SEntMan.SpawnEntity("AdvancedCultureTestKit", map.GridCoords);
            doctorNet = SEntMan.GetNetEntity(doctor);
            patientNet = SEntMan.GetNetEntity(patient);
            kitNet = SEntMan.GetNetEntity(kit);
            Server.PlayerMan.SetAttachedEntity(ServerSession!, doctor);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, kit), Is.True);
            var diseases = SEntMan.System<AdvancedDiseaseSystem>();
            Assert.That(diseases.ApplyCondition(patient, "TherianRhinitis"), Is.True);
            if (hasCommonInfection)
                Assert.That(diseases.ApplyCondition(patient, "SpaceFlu"), Is.True);
        });

        await Pair.RunTicksSync(15);
        await Client.WaitAssertion(() =>
        {
            foreach (var oldReport in Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children
                .OfType<MedicalDiagnosticReportWindow>().ToArray())
                oldReport.Close();
            var doctor = CEntMan.GetEntity(doctorNet);
            var target = CEntMan.GetEntity(patientNet);
            var medical = CEntMan.System<AdvancedHealthClientSystem>();
            Assert.That(medical.TryGetPartAction(doctor, target, slot, out var selectedTool, out _), Is.True);
            Assert.That(selectedTool, Is.EqualTo(CEntMan.GetEntity(kitNet)));
            medical.UseHeldItemOnPart(doctor, target, slot);
        });

        await Pair.RunTicksSync(12);
        await Client.WaitAssertion(() =>
        {
            var window = Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children
                .OfType<AdvancedHealthTreatmentMinigameWindow>().Single();
            var game = Descendants(window).OfType<TreatmentMinigameControl>().Single().State;
            Assert.That(game.Treatment, Is.EqualTo(AdvancedTreatmentType.MicrobiologyTest));
            game.Press(game.HoldTarget);
            for (var i = 0; i < 240 && game.Running; i++)
                game.Update(1f / 60f);
            Assert.That(game.Success, Is.True);
        });

        await Pair.RunSeconds(12);
        await Server.WaitAssertion(() =>
        {
            var history = SEntMan.GetComponent<MedicalDiagnosticHistoryComponent>(patient);
            var report = history.Reports.Single(result => result.Kind == MedicalDiagnosticKind.RapidMicrobiology);
            var expected = hasCommonInfection ? new[] { "SpaceFlu" } : System.Array.Empty<string>();
            Assert.That(report.DetectedConditions, Is.EqualTo(expected));
            Assert.That(report.Findings, Is.EquivalentTo(new[] { resultKey, "diagnostic-rapidmicrobiology-limits" }));
            Assert.That(report.PatientIdentity, Is.EqualTo(SEntMan.GetComponent<AdvancedHealthComponent>(patient).MedicalIdentity));
            var diseases = SEntMan.GetComponent<AdvancedDiseaseComponent>(patient);
            Assert.That(diseases.Active, Does.ContainKey("TherianRhinitis"));
            Assert.That(diseases.Known.Keys, Is.EquivalentTo(expected));
            Assert.That(SEntMan.Deleted(kit), Is.True);
        });
        await Client.WaitAssertion(() =>
        {
            var window = Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children
                .OfType<MedicalDiagnosticReportWindow>().Single();
            Assert.That(Descendants(window).OfType<RichTextLabel>().Select(label => label.GetMessage()),
                Does.Contain(Loc.GetString(resultKey)));
            window.Close();
        });
        await Server.WaitAssertion(() =>
        {
            Server.PlayerMan.SetAttachedEntity(ServerSession!, null);
            SEntMan.DeleteEntity(map.MapUid);
        });

        static System.Collections.Generic.IEnumerable<Control> Descendants(Control control)
            => control.Children.SelectMany(child => new[] { child }.Concat(Descendants(child)));
    }

    [Test]
    public async Task AdminGhostMustRescanAfterReturningToThePatient()
    {
        var map = await Pair.CreateTestMap();
        EntityUid ghost = default, patient = default, analyzer = default;
        NetEntity ghostNet = default, patientNet = default, analyzerNet = default;
        await Server.WaitAssertion(() =>
        {
            ghost = SEntMan.SpawnEntity("AdminObserver", map.GridCoords);
            patient = SEntMan.SpawnEntity("MobHuman", map.GridCoords);
            analyzer = SEntMan.SpawnEntity("HandheldHealthAnalyzer", map.GridCoords);
            ghostNet = SEntMan.GetNetEntity(ghost);
            patientNet = SEntMan.GetNetEntity(patient);
            analyzerNet = SEntMan.GetNetEntity(analyzer);
            Server.PlayerMan.SetAttachedEntity(ServerSession!, ghost);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(ghost, analyzer), Is.True);
            Assert.That(SEntMan.System<AdvancedTreatmentSystem>().MatchesTreatmentItem(analyzer,
                AdvancedTreatmentType.ClinicalExamination), Is.False);
            Assert.That(SEntMan.System<AdvancedDiseaseSystem>().ApplyCondition(patient, "ClinicalAllergy"), Is.True);
        });

        Task Scan() => Server.WaitAssertion(() => SEntMan.EventBus.RaiseLocalEvent(analyzer,
            new AfterInteractEvent(ghost, analyzer, patient, map.GridCoords, true)));
        Task AssertWindow(bool open) => Client.WaitAssertion(() =>
            Assert.That(Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children
                .OfType<AdvancedHealthStatusWindow>().Any(), Is.EqualTo(open)));
        Task Move(EntityCoordinates coordinates) => Server.WaitAssertion(() =>
            SEntMan.System<SharedTransformSystem>().SetCoordinates(ghost, coordinates));

        await Pair.RunTicksSync(15);
        await Client.WaitAssertion(() =>
        {
            var user = CEntMan.GetEntity(ghostNet);
            Assert.That(CEntMan.System<SharedHandsSystem>().GetActiveItem(user), Is.EqualTo(CEntMan.GetEntity(analyzerNet)));
            Assert.That(CEntMan.System<AdvancedHealthClientSystem>().TryGetPartAction(user, CEntMan.GetEntity(patientNet),
                BodyPartSlot.Chest, out _, out _), Is.False);
        });
        await Scan();
        await Pair.RunTicksSync(15);
        await AssertWindow(true);
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<AdvancedDiseaseComponent>(patient).Known.Keys,
            Does.Contain("ClinicalAllergy")));
        await Move(new EntityCoordinates(map.Grid, 4.5f, 0.5f));
        await Pair.RunSeconds(2);
        await AssertWindow(false);
        await Move(map.GridCoords);
        await Pair.RunSeconds(2);
        await AssertWindow(false);
        await Scan();
        await Pair.RunTicksSync(15);
        await AssertWindow(true);

        await Server.WaitAssertion(() =>
        {
            Server.PlayerMan.SetAttachedEntity(ServerSession!, null);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task DiagnosticWindowsAndSurgicalControlsLoadOnTheClient()
    {
        await Client.WaitAssertion(() =>
        {
            foreach (var kind in Enum.GetValues<MedicalDiagnosticKind>())
            {
                using var window = new Content.Client._Eclipse.AdvancedHealth.MedicalDiagnosticReportWindow(
                    new MedicalDiagnosticReport { Kind = kind, PatientName = "Пациент", Readings = new() { ["heart-rate"] = 75 } });
                window.SetSize = new System.Numerics.Vector2(540, 480);
                window.Measure(new System.Numerics.Vector2(540, 480));
                window.Arrange(new Robust.Shared.Maths.UIBox2(0, 0, 540, 480));
                Assert.That(window.Size.X, Is.LessThanOrEqualTo(540));
            }
            foreach (var mode in new[] { AdvancedTreatmentType.SurgicalAccess, AdvancedTreatmentType.InternalHemostasis })
            {
                using var control = new Content.Client._Eclipse.AdvancedHealth.TreatmentMinigameControl(mode, 0, true, 0, 0, 0, 0);
                control.Measure(new System.Numerics.Vector2(640, 380));
                control.Arrange(new Robust.Shared.Maths.UIBox2(0, 0, 640, 380));
                Assert.That(control.State.Mode, Is.EqualTo(mode));
            }
        });
    }

    [Test]
    public async Task StationaryAnalyzerRequiresPowerAndAHeldTube()
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, patient = default, tube = default, analyzer = default;

        void UseAnalyzer(bool handled = true)
        {
            var interaction = new InteractUsingEvent(doctor, tube, analyzer, map.GridCoords);
            SEntMan.EventBus.RaiseLocalEvent(analyzer, interaction);
            Assert.That(interaction.Handled, Is.EqualTo(handled));
        }

        await Server.WaitAssertion(() =>
        {
            doctor = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, -0.8f, 0.5f));
            patient = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, -1.5f, 0.5f));
            analyzer = SEntMan.SpawnEntity("AdvancedClinicalBloodAnalyzer", map.GridCoords);
            tube = SEntMan.System<AdvancedBloodSystem>().Sample(patient)!.Value;
            var machine = SEntMan.GetComponent<ClinicalBloodAnalyzerComponent>(analyzer);
            machine.Delay = 0.15f;
            Assert.That(SEntMan.GetComponent<TransformComponent>(analyzer).Anchored, Is.True);
            Assert.That(SEntMan.HasComponent<ItemComponent>(analyzer), Is.False);
            UseAnalyzer(handled: false);

            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, tube), Is.True);
            var power = SEntMan.GetComponent<ApcPowerReceiverComponent>(analyzer);
            power.NeedsPower = false;
            power.Powered = false;
            UseAnalyzer();
            Assert.That(machine.Analysis, Is.Null);

            power.Powered = true;
            UseAnalyzer();
            Assert.That(machine.Analysis, Is.Not.Null);
            power.Powered = false;
            var outage = new PowerChangedEvent(false, 0);
            SEntMan.EventBus.RaiseLocalEvent(analyzer, ref outage);
        });

        await Pair.RunTicksSync(25);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<MedicalDiagnosticHistoryComponent>(patient), Is.False);
            SEntMan.GetComponent<ApcPowerReceiverComponent>(analyzer).Powered = true;
            UseAnalyzer();
        });

        await Pair.RunTicksSync(25);
        await Server.WaitAssertion(() =>
        {
            var report = SEntMan.GetComponent<MedicalDiagnosticHistoryComponent>(patient).Reports.Single();
            Assert.That(report.Kind, Is.EqualTo(MedicalDiagnosticKind.Blood));
            Assert.That(SEntMan.System<SharedHandsSystem>().IsHolding(doctor, tube), Is.True);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task MicrobiologyRequiresBothSelectedFieldsBeforeReporting()
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, patient = default, tube = default, analyzer = default;
        NetEntity analyzerNet = default;

        await Server.WaitAssertion(() =>
        {
            doctor = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, -0.8f, 0.5f));
            patient = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, -1.5f, 0.5f));
            SEntMan.System<AdvancedDiseaseSystem>().ApplyCondition(patient, "ClinicalBacterialPneumonia");
            tube = SEntMan.System<AdvancedBloodSystem>().Sample(patient)!.Value;
            analyzer = SEntMan.SpawnEntity("AdvancedClinicalMicrobiologyAnalyzer", map.GridCoords);
            analyzerNet = SEntMan.GetNetEntity(analyzer);
            SEntMan.GetComponent<ClinicalBloodAnalyzerComponent>(analyzer).Delay = 0.15f;
            var power = SEntMan.GetComponent<ApcPowerReceiverComponent>(analyzer);
            power.NeedsPower = false;
            power.Powered = true;
            Server.PlayerMan.SetAttachedEntity(ServerSession!, doctor);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, tube), Is.True);
        });

        await Pair.RunTicksSync(15);

        async Task<PendingClinicalAssay> PrepareAssay()
        {
            await Server.WaitAssertion(() =>
            {
                var interaction = new InteractUsingEvent(doctor, tube, analyzer, map.GridCoords);
                SEntMan.EventBus.RaiseLocalEvent(analyzer, interaction);
                Assert.That(interaction.Handled, Is.True);
            });
            await Pair.RunTicksSync(25);
            PendingClinicalAssay? pending = null;
            await Server.WaitAssertion(() =>
            {
                pending = SEntMan.GetComponent<ClinicalBloodAnalyzerComponent>(analyzer).Calibration;
                Assert.That(pending, Is.Not.Null);
            });
            await Client.WaitAssertion(() =>
            {
                var window = Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children
                    .OfType<ClinicalBloodAssayWindow>().Single();
                Assert.That(window.Title, Is.EqualTo(Loc.GetString("diagnostic-microscopy-title")));
            });
            return pending!;
        }

        var assay = await PrepareAssay();
        var channel = assay.Channels.FindIndex(reading => reading.Passes);
        await Client.WaitPost(() => CEntMan.EntityNetManager.SendSystemNetworkMessage(
            new ClinicalBloodAssaySubmittedEvent(analyzerNet, assay.Id, channel)));
        await Pair.RunTicksSync(15);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<ClinicalBloodAnalyzerComponent>(analyzer).Calibration, Is.Null);
            Assert.That(SEntMan.HasComponent<MedicalDiagnosticHistoryComponent>(patient), Is.False);
        });

        assay = await PrepareAssay();
        var reference = assay.Channels.FindIndex(reading => reading.Positive >= ClinicalAssayChannel.MinimumPositive && !reading.Passes);
        var background = assay.Channels.FindIndex(reading => reading.Blank <= ClinicalAssayChannel.MaximumBlank && !reading.Passes);
        Assert.That(reference, Is.GreaterThanOrEqualTo(0));
        Assert.That(background, Is.GreaterThanOrEqualTo(0).And.Not.EqualTo(reference));
        await Client.WaitPost(() => CEntMan.EntityNetManager.SendSystemNetworkMessage(
            new ClinicalBloodAssaySubmittedEvent(analyzerNet, assay.Id, reference, background)));
        await Pair.RunTicksSync(15);
        await Server.WaitAssertion(() =>
        {
            var report = SEntMan.GetComponent<MedicalDiagnosticHistoryComponent>(patient).Reports.Single();
            Assert.That(report.Kind, Is.EqualTo(MedicalDiagnosticKind.Microbiology));
            Assert.That(report.DetectedConditions, Does.Contain("ClinicalBacterialPneumonia"));
            Server.PlayerMan.SetAttachedEntity(ServerSession!, null);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task BloodAnalysisUsesThePhysicalSampleSnapshotAndRejectsAnExpiredTube()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            health.BloodGlucose = 12;
            health.OxygenCarryingCapacity = 0.5f;
            SEntMan.System<AdvancedDiseaseSystem>().ApplyCondition(patient, "ClinicalBacterialPneumonia", 0.8f);
            SEntMan.System<AdvancedDiseaseSystem>().ApplyCondition(patient, "ClinicalHepatitis", 0.8f);
            var tube = SEntMan.System<AdvancedBloodSystem>().Sample(patient)!.Value;
            var diseases = SEntMan.GetComponent<AdvancedDiseaseComponent>(patient);
            Assert.That(diseases.Known, Is.Empty);
            SEntMan.System<AdvancedDiseaseSystem>().ApplyCondition(patient, "ClinicalSepsis", 0.8f);
            health.BloodGlucose = 4;
            health.OxygenCarryingCapacity = 1;
            var diagnostics = SEntMan.System<MedicalDiagnosticsSystem>();
            Assert.That(diagnostics.AnalyzeSample(tube), Is.True);
            var report = SEntMan.GetComponent<MedicalDiagnosticHistoryComponent>(patient).Reports.Single();
            Assert.That(diseases.Known.ContainsKey("ClinicalHepatitis"), Is.True);
            Assert.That(diseases.Known.ContainsKey("ClinicalSepsis"), Is.False);
            Assert.That(report.Readings["glucose"], Is.EqualTo(12), "Old blood cannot show live glucose.");
            Assert.That(report.Readings["hemoglobin"], Is.EqualTo(75), "Cellular markers must preserve the sampled oxygen-carrying state.");
            Assert.That(report.Readings["mcv"], Is.EqualTo(90).Within(0.01));
            Assert.That(report.Readings["mch"], Is.EqualTo(30).Within(0.01));
            Assert.That(report.Readings["mchc"], Is.EqualTo(333.33).Within(0.01));
            Assert.That(report.Readings.ContainsKey("kidneys"), Is.False);
            Assert.That(report.Readings["leukocytes"], Is.GreaterThan(11), "Inflammatory markers must react to the sampled disease state.");
            Assert.That(report.PatientIdentity, Is.EqualTo(health.MedicalIdentity));
            var paper = SEntMan.EntityQuery<PaperComponent>().Single();
            Assert.That(paper.Content, Does.Contain("12"));
            Assert.That(paper.Content, Does.Contain("↑"));
            var sample = SEntMan.GetComponent<ClinicalBloodSampleComponent>(tube);
            var collectedAt = sample.CollectedAt;
            sample.CollectedAt = Server.ResolveDependency<IGameTiming>().CurTime - TimeSpan.FromMinutes(31);
            Assert.That(diagnostics.AnalyzeSample(tube), Is.False);

            sample.CollectedAt = collectedAt;
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(tube, "drink", out var contents, out _), Is.True);
            Assert.That(solutions.TryAddReagent(contents!.Value, "Water", 1), Is.True);
            Assert.That(diagnostics.AnalyzeSample(tube), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task XRayShowsOnlyTheExaminedRegionAndDoesNotDiscoverSoftTissueDiseases()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            health.BodyParts[BodyPartSlot.LeftForearm].Wounds.Add(new Wound { Type = WoundType.Fracture });
            health.BodyParts[BodyPartSlot.LeftForearm].ForeignBodyCount = 1;
            SEntMan.System<AdvancedDiseaseSystem>().ApplyCondition(patient, "ClinicalAppendicitis");
            var diagnostics = SEntMan.System<MedicalDiagnosticsSystem>();
            diagnostics.RecordExamination(patient, BodyPartSlot.RightForearm, AdvancedTreatmentType.XRay);
            diagnostics.RecordExamination(patient, BodyPartSlot.LeftForearm, AdvancedTreatmentType.XRay);
            var reports = SEntMan.GetComponent<MedicalDiagnosticHistoryComponent>(patient).Reports;
            Assert.That(reports.Single(r => r.Slot == BodyPartSlot.RightForearm).Findings, Does.Contain("diagnostic-xray-clear"));
            var left = reports.Single(r => r.Slot == BodyPartSlot.LeftForearm);
            Assert.That(left.Findings, Does.Contain("diagnostic-fracture"));
            Assert.That(left.Findings, Does.Contain("diagnostic-foreign-body"));
            Assert.That(SEntMan.GetComponent<AdvancedDiseaseComponent>(patient).Known, Is.Empty);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task EcgRecordsArrestAndDoesNotChangeAfterThePatientRecovers()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            health.IsHeartStopped = true;
            SEntMan.System<MedicalDiagnosticsSystem>().RecordExamination(patient, BodyPartSlot.Chest, AdvancedTreatmentType.Electrocardiogram);
            var report = SEntMan.GetComponent<MedicalDiagnosticHistoryComponent>(patient).Reports.Single();
            health.IsHeartStopped = false;
            health.HeartRate = 75;
            Assert.That(report.Readings["heart-rate"], Is.Zero);
            Assert.That(report.Findings, Does.Contain("diagnostic-cardiac-arrest"));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task InstrumentReprocessingIsTimedAndAnInterruptedPackIsPreserved(bool cancel)
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, scalpel = default, wrap = default;
        await Server.WaitAssertion(() =>
        {
            doctor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            scalpel = SEntMan.SpawnEntity("Scalpel", map.MapCoords);
            wrap = SEntMan.SpawnEntity("AdvancedInstrumentSterilizationKit", map.MapCoords);
            var hands = SEntMan.System<SharedHandsSystem>();
            Assert.That(hands.TryPickupAnyHand(doctor, scalpel), Is.True);
            Assert.That(hands.TryDrop(doctor, scalpel), Is.True);
            Assert.That(SEntMan.GetComponent<SurgicalInstrumentComponent>(scalpel).Sterile, Is.False);
            SEntMan.GetComponent<InstrumentSterilizationComponent>(wrap).Delay = 0.1f;
            Assert.That(hands.TryPickupAnyHand(doctor, wrap), Is.True);
            var interaction = new AfterInteractEvent(doctor, wrap, scalpel,
                SEntMan.GetComponent<TransformComponent>(scalpel).Coordinates, true);
            SEntMan.EventBus.RaiseLocalEvent(wrap, interaction);
            Assert.That(interaction.Handled, Is.True);
            Assert.That(SEntMan.GetComponent<SurgicalInstrumentComponent>(scalpel).Sterile, Is.False);
            if (cancel) Assert.That(hands.TryDrop(doctor, wrap), Is.True);
        });
        await Pair.RunTicksSync(25);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.Deleted(wrap), Is.EqualTo(!cancel));
            Assert.That(SEntMan.GetComponent<SurgicalInstrumentComponent>(scalpel).Sterile, Is.EqualTo(!cancel));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ScalpelSterilityChangesWoundRiskWithoutBlockingTheIncision(bool sterile)
    {
        var map = await Pair.CreateTestMap();
        EntityUid patient = default;
        await Server.WaitAssertion(() =>
        {
            var doctor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var part = SComp<AdvancedHealthComponent>(patient).BodyParts[BodyPartSlot.Chest];
            part.OrganTransplantPlanned = true;
            part.IsSurgicalSitePrepared = true;
            part.LocalAnesthesia = 100f;
            Assert.That(SEntMan.System<StandingStateSystem>().Down(patient, force: true), Is.True);
            var scalpel = SEntMan.SpawnEntity("Scalpel", map.MapCoords);
            SComp<SurgicalInstrumentComponent>(scalpel).Sterile = sterile;
            SComp<AdvancedTreatmentComponent>(scalpel).Delay = 0.1f;
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, scalpel), Is.True);
            var use = new AfterInteractEvent(doctor, scalpel, patient, map.GridCoords, true);
            SEntMan.EventBus.RaiseLocalEvent(scalpel, use);
            Assert.That(use.Handled, Is.True);
        });
        await Pair.RunTicksSync(25);
        await Server.WaitAssertion(() =>
        {
            var part = SComp<AdvancedHealthComponent>(patient).BodyParts[BodyPartSlot.Chest];
            Assert.That(part.IsSurgicalOpen, Is.True);
            Assert.That(part.Wounds.Single(wound => wound.IsSurgicalIncision).InfectionRisk,
                Is.EqualTo(sterile ? 0f : 0.25f));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task CleanroomProtectsAnOpenIncisionWithoutCreatingAnInstantInfection()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            bool Expose(int grade)
            {
                var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
                var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
                SEntMan.GetComponent<RoomSanitationComponent>(patient).Grade = grade;
                var part = health.BodyParts[BodyPartSlot.LeftForearm];
                part.IsSurgicalOpen = true;
                var wound = new Wound { Type = WoundType.Cut, IsSurgicalIncision = true };
                part.Wounds.Add(wound);
                SEntMan.System<AdvancedDiseaseSystem>().Advance((patient, health), 121);
                Assert.That(SEntMan.TryGetComponent<AdvancedDiseaseComponent>(patient, out var diseases)
                    && diseases.Active.ContainsKey("WoundFever"), Is.False);
                return wound.IsDirty;
            }
            Assert.That(Expose(0), Is.True);
            Assert.That(Expose(1), Is.False);
            Assert.That(Expose(2), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }
}
