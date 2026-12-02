using System.Linq;
using Content.Client._Eclipse.AdvancedHealth;
using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.AdvancedHealth;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Body.Components;
using Content.Server.Temperature.Systems;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Alert;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Bed.Sleep;
using Content.Shared.Body;
using Content.Shared.Body.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Metabolism;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Nutrition.Components;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared.Standing;
using Content.Shared.Temperature.Components;
using Content.Shared.Verbs;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests.Medical;

public sealed class PhysiologyProgressionTests : GameTest
{
    private static readonly ProtoId<ReagentPrototype> Water = "Water";
    private static readonly ProtoId<ReagentPrototype> Vitamin = "Vitamin";

    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [Test]
    public async Task CorpsesLoseBloodThroughOpenWounds()
    {
        var map = await Pair.CreateTestMap();
        EntityUid opened = default, closed = default;
        await Server.WaitAssertion(() =>
        {
            opened = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            closed = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var mobs = SEntMan.System<MobStateSystem>();
            mobs.ChangeMobState(opened, MobState.Dead);
            mobs.ChangeMobState(closed, MobState.Dead);
            var openHealth = SComp<AdvancedHealthComponent>(opened);
            var closedHealth = SComp<AdvancedHealthComponent>(closed);
            openHealth.BloodVolume = closedHealth.BloodVolume = 5000f;
            openHealth.BodyParts[BodyPartSlot.Chest].Wounds.Add(new Wound
            {
                ExternalBleedingRate = 4000f / 60f,
                InternalBleedingRate = 50f,
            });
            closedHealth.BodyParts[BodyPartSlot.Chest].Wounds.Add(new Wound { InternalBleedingRate = 50f });
        });

        await Pair.RunSeconds(3);
        await Server.WaitAssertion(() =>
        {
            var health = SComp<AdvancedHealthComponent>(opened);
            Assert.That(health.BloodVolume, Is.EqualTo(4800f).Within(35f));
            var mirrored = SEntMan.System<SharedBloodstreamSystem>().GetBloodLevel(opened);
            Assert.That(mirrored, Is.EqualTo(health.BloodVolume / health.MaxBloodVolume).Within(0.01f));
            Assert.That(SComp<AdvancedHealthComponent>(closed).BloodVolume, Is.EqualTo(5000f));
            health.BloodVolume = 25f;
        });

        await Pair.RunSeconds(2);
        await Server.WaitAssertion(() =>
        {
            var health = SComp<AdvancedHealthComponent>(opened);
            Assert.That(health.BloodVolume, Is.Zero);
            Assert.That(health.GetBloodLossRate(health.BodyParts[BodyPartSlot.Chest], postmortem: true), Is.Zero);
            Assert.That(SEntMan.System<SharedBloodstreamSystem>().GetBloodLevel(opened), Is.Zero.Within(0.001f));
            Assert.That(SComp<MobStateComponent>(opened).CurrentState, Is.EqualTo(MobState.Dead));
            Assert.That(health.HeartRate, Is.Zero);
            Assert.That(health.Perfusion, Is.Zero);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task VentilationBagNeedsBreathableGasAndDoesNotRestartHeart(bool breathable)
    {
        var map = await Pair.CreateTestMap();
        EntityUid patient = default;
        await Server.WaitAssertion(() =>
        {
            var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            if (breathable)
                air.SetMoles(Gas.Oxygen, Atmospherics.MolesCellStandard * 0.21f);
            air.SetMoles(Gas.Nitrogen, Atmospherics.MolesCellStandard * 0.79f);
            SEntMan.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, air);

            var location = new MapCoordinates(5, 5, map.MapId);
            var medic = SEntMan.SpawnEntity("MobHuman", location);
            patient = SEntMan.SpawnEntity("MobHuman", location);
            var bag = SEntMan.SpawnEntity("AdvancedManualVentilationBag", location);
            SComp<AdvancedHealthComponent>(medic).NeedsOxygen = false;
            var health = SComp<AdvancedHealthComponent>(patient);
            health.IsHeartStopped = true;
            health.RespiratoryRate = 0f;
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(medic, bag), Is.True);
            var use = new AfterInteractEvent(medic, bag, patient, SComp<TransformComponent>(patient).Coordinates, true);
            SEntMan.EventBus.RaiseLocalEvent(bag, use);
            Assert.That(use.Handled, Is.True);
        });

        await Pair.RunSeconds(6);
        await Server.WaitAssertion(() =>
        {
            var health = SComp<AdvancedHealthComponent>(patient);
            Assert.That(health.IsManuallyVentilated, Is.EqualTo(breathable));
            Assert.That(health.RespiratoryRate > 0f, Is.EqualTo(breathable));
            Assert.That(health.IsHeartStopped, Is.True);
        });

        if (breathable)
            await Pair.RunSeconds(13);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<AdvancedHealthComponent>(patient).IsManuallyVentilated, Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task DownedPatientShowsCprAndWhyItIsUnavailable()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var medic = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SComp<AdvancedHealthComponent>(patient);
            var verbs = SEntMan.System<SharedVerbSystem>();
            var hands = SEntMan.System<SharedHandsSystem>();
            var label = Loc.GetString("advanced-cpr-start");

            Assert.That(verbs.GetLocalVerbs(patient, medic, Verb.VerbTypes).Any(verb => verb.Text == label), Is.False);
            Assert.That(SEntMan.System<StandingStateSystem>().Down(patient, force: true), Is.True);
            AssertBlocked("advanced-cpr-blocked-pulse");

            health.IsUnconscious = true;
            Assert.That(FindCprVerb().Disabled, Is.False, "A pulse does not hide CPR for an unconscious patient.");
            health.IsUnconscious = false;

            health.IsHeartStopped = true;
            var ready = FindCprVerb();
            Assert.That(ready, Is.TypeOf<Verb>());
            Assert.That(ready.Category, Is.Null);
            Assert.That(ready.Disabled, Is.False);

            var bag = SEntMan.SpawnEntity("AdvancedManualVentilationBag", map.MapCoords);
            Assert.That(hands.TryPickupAnyHand(medic, bag), Is.True);
            AssertBlocked("advanced-cpr-blocked-hands");
            Assert.That(hands.TryDrop(medic, bag), Is.True);

            SEntMan.System<MobStateSystem>().ChangeMobState(patient, MobState.Dead);
            Assert.That(FindCprVerb().Disabled, Is.False);
            health.IsBrainDestroyed = true;
            AssertBlocked("advanced-cpr-blocked-dead");
            SEntMan.DeleteEntity(map.MapUid);

            Verb FindCprVerb() => verbs.GetLocalVerbs(patient, medic, Verb.VerbTypes).Single(verb => verb.Text == label);

            void AssertBlocked(string reason)
            {
                var action = FindCprVerb();
                Assert.That(action.Disabled, Is.True);
                Assert.That(action.Message, Is.EqualTo(Loc.GetString(reason)));
            }
        });
    }

    [TestCase(MobState.Dead, false, true, "advanced-cpr-restarted")]
    [TestCase(MobState.Dead, true, true, "advanced-cpr-no-pulse")]
    [TestCase(MobState.Dead, false, false, "advanced-cpr-stopped")]
    [TestCase(MobState.Critical, false, true, "advanced-cpr-pulse-present")]
    public async Task CprResuscitationRequiresACompleteRhythmAndViablePatient(
        MobState initialState, bool losesBlood, bool breathable, string outcome)
    {
        var map = await Pair.CreateTestMap();
        await Client.WaitAssertion(() =>
        {
            foreach (var oldWindow in Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children
                .OfType<BaseWindow>().Where(window => Descendants(window).OfType<CprMinigameControl>().Any()).ToArray())
                oldWindow.Close();
        });
        EntityUid medic = default, patient = default;
        await Server.WaitAssertion(() =>
        {
            var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            if (breathable)
            {
                air.SetMoles(Gas.Oxygen, Atmospherics.MolesCellStandard * 0.21f);
                air.SetMoles(Gas.Nitrogen, Atmospherics.MolesCellStandard * 0.79f);
            }
            SEntMan.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, air);
            medic = SEntMan.SpawnEntity("MobHuman", new MapCoordinates(5f, 5f, map.MapId));
            patient = SEntMan.SpawnEntity("MobHuman", new MapCoordinates(5.8f, 5f, map.MapId));
            SComp<AdvancedHealthComponent>(medic).NeedsOxygen = false;
            var health = SComp<AdvancedHealthComponent>(patient);
            if (initialState == MobState.Critical)
            {
                Assert.That(SEntMan.System<SharedBloodstreamSystem>()
                    .TryAddToBloodstream(patient, new Solution("ClinicalAnesthetic", 4)), Is.True);
                health.IsUnconscious = true;
                health.Consciousness = 10f;
            }
            SEntMan.System<MobStateSystem>().ChangeMobState(patient, initialState);
            Server.PlayerMan.SetAttachedEntity(ServerSession!, medic);
        });

        await Pair.RunTicksSync(10);
        await Server.WaitAssertion(() =>
        {
            var verbs = SEntMan.System<SharedVerbSystem>();
            var label = Loc.GetString("advanced-cpr-start");
            var start = verbs.GetLocalVerbs(patient, medic, Verb.VerbTypes).Single(verb => verb.Text == label);
            Assert.That(start.Disabled, Is.False, start.Message);
            verbs.ExecuteVerb(start, medic, patient);
        });

        await Pair.RunTicksSync(10);
        var sessionId = 0;
        BaseWindow window = default!;
        await Client.WaitAssertion(() =>
        {
            window = Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children
                .OfType<BaseWindow>().Single(control => Descendants(control).OfType<CprMinigameControl>().Any());
            sessionId = (int) window.GetType().GetField("Id")!.GetValue(window)!;
            Assert.That(Descendants(window).OfType<CprMinigameControl>().Single().Running, Is.True);
        });

        await Server.WaitAssertion(() =>
        {
            var cpr = SEntMan.System<AdvancedCprSystem>();
            var health = SComp<AdvancedHealthComponent>(patient);
            var state = SComp<MobStateComponent>(patient);
            var time = Server.Timing.RealTime;

            void Compress(int index)
            {
                var pressedAt = time + TimeSpan.FromSeconds(index * AdvancedCprRhythm.InitialPeriod);
                cpr.ProcessInput(medic, sessionId, AdvancedCprInput.Press, pressedAt);
                cpr.ProcessInput(medic, sessionId, AdvancedCprInput.Release, pressedAt + TimeSpan.FromSeconds(0.25));
            }

            for (var i = 0; i < AdvancedCprRhythm.TargetCompressions; i++)
                Compress(i);
            Assert.That(state.CurrentState, Is.EqualTo(initialState), "The first press establishes tempo, so one compression is still needed.");
            SEntMan.System<AdvancedHealthTickSystem>().Update(1f);
            if (initialState == MobState.Dead)
            {
                Assert.That(state.CurrentState, Is.EqualTo(MobState.Dead));
                Assert.That(health.HeartRate, Is.Zero, "Pressure from compressions does not count as a pulse.");
                Assert.That(health.RespiratoryRate > 0f, Is.EqualTo(breathable));
                Assert.That(health.Oxygenation > 0f, Is.EqualTo(breathable));
            }
            if (!breathable)
            {
                cpr.ProcessInput(medic, sessionId, AdvancedCprInput.Cancel,
                    time + TimeSpan.FromSeconds(AdvancedCprRhythm.TargetCompressions * AdvancedCprRhythm.InitialPeriod));
                return;
            }

            if (losesBlood)
                health.BloodVolume = health.BloodDeathThreshold;
            var pulseBeforeCompletion = health.HeartRate;
            Compress(AdvancedCprRhythm.TargetCompressions);

            Assert.That(state.CurrentState, Is.EqualTo(losesBlood ? MobState.Dead : MobState.Critical));
            Assert.That(health.IsHeartStopped, Is.EqualTo(losesBlood));
            if (initialState == MobState.Critical)
            {
                Assert.That(pulseBeforeCompletion, Is.GreaterThan(0f));
                Assert.That(health.HeartRate, Is.EqualTo(pulseBeforeCompletion));
                Assert.That(health.CprSupport, Is.Zero);
            }
            else if (!losesBlood)
                Assert.That(health.HeartRate, Is.GreaterThan(0f));
            else
            {
                SEntMan.System<AdvancedHealthTickSystem>().Update(5f);
                Assert.That(health.RespiratoryRate, Is.Zero);
                Assert.That(health.Oxygenation, Is.Zero);
                Assert.That(health.Perfusion, Is.Zero);
            }
        });

        await Pair.RunTicksSync(4);
        await Client.WaitAssertion(() =>
        {
            Assert.That(Descendants(window).OfType<CprMinigameControl>().Single().Running, Is.False);
            Assert.That(Descendants(window).OfType<Label>().Select(label => label.Text), Does.Contain(Loc.GetString(outcome)));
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
    public async Task CompressionSupportSlowsArrestProgressionAndWearsOff()
    {
        var map = await Pair.CreateTestMap();
        EntityUid assisted = default, unassisted = default;
        await Server.WaitAssertion(() =>
        {
            assisted = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            unassisted = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var first = SComp<AdvancedHealthComponent>(assisted);
            var second = SComp<AdvancedHealthComponent>(unassisted);
            first.NeedsOxygen = second.NeedsOxygen = false;
            first.IsHeartStopped = second.IsHeartStopped = true;
            first.CprSupport = 1f;
        });

        await Pair.RunSeconds(3);
        await Server.WaitAssertion(() =>
        {
            var first = SComp<AdvancedHealthComponent>(assisted);
            var second = SComp<AdvancedHealthComponent>(unassisted);
            Assert.That(first.MeanArterialPressure, Is.GreaterThan(second.MeanArterialPressure));
            Assert.That(first.TimeSinceHeartStopped, Is.LessThan(second.TimeSinceHeartStopped));
            Assert.That(first.IsHeartStopped, Is.True);
        });
        await Pair.RunSeconds(4);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<AdvancedHealthComponent>(assisted).CprSupport, Is.Zero);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(2f, false, MobState.Alive)]
    [TestCase(8f, true, MobState.Alive)]
    [TestCase(8f, false, MobState.Dead)]
    public async Task FireBurnsOutOrTurnsLethalUnlessExtinguished(float stacks, bool extinguish, MobState expected)
    {
        var map = await Pair.CreateTestMap();
        EntityUid patient = default;
        await Server.WaitAssertion(() =>
        {
            var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            air.SetMoles(Gas.Oxygen, Atmospherics.MolesCellStandard * 0.21f);
            air.SetMoles(Gas.Nitrogen, Atmospherics.MolesCellStandard * 0.79f);
            SEntMan.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, air);
            patient = SEntMan.SpawnEntity("MobHuman", new MapCoordinates(5, 5, map.MapId));
            var fire = SEntMan.System<FlammableSystem>();
            fire.SetFireStacks(patient, stacks);
            fire.Ignite(patient, patient);
        });

        await Pair.RunSeconds(4);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<FlammableComponent>(patient).OnFire, Is.True);
            Assert.That(SComp<AdvancedHealthComponent>(patient).BodyParts.Values
                .SelectMany(part => part.Wounds).Any(wound => wound.Type == WoundType.Burn), Is.True);
            if (extinguish)
                SEntMan.System<FlammableSystem>().Extinguish(patient);
        });

        await Pair.RunSeconds(stacks == 2f ? 8 : 21);
        await Server.WaitAssertion(() =>
        {
            var state = SComp<MobStateComponent>(patient).CurrentState;
            var trauma = SComp<AdvancedHealthComponent>(patient).TraumaLoad;
            Assert.That(state, Is.EqualTo(expected), $"Trauma after burning: {trauma:F1}");
            if (expected == MobState.Alive)
                Assert.That(SComp<FlammableComponent>(patient).OnFire, Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task OverheatingRespectsHeatArmorBeforeCreatingABurn()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var bare = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var protectedPatient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var suit = SEntMan.SpawnEntity("ClothingOuterHardsuitCBURNLeader", map.MapCoords);
            Assert.That(SEntMan.System<InventorySystem>().TryEquip(protectedPatient, suit, "outerClothing"), Is.True);

            var temperature = SEntMan.System<TemperatureSystem>();
            var lastUpdate = Server.ResolveDependency<IGameTiming>().CurTime - TimeSpan.FromSeconds(2);
            temperature.ForceChangeTemperature(bare, 1000f);
            temperature.ForceChangeTemperature(protectedPatient, 1000f);
            SComp<TemperatureDamageComponent>(bare).LastUpdate = lastUpdate;
            SComp<TemperatureDamageComponent>(protectedPatient).LastUpdate = lastUpdate;
            temperature.Update(0f);

            var damage = SEntMan.System<DamageableSystem>();
            damage.GetAllDamage(bare).DamageDict.TryGetValue("Heat", out var bareHeat);
            damage.GetAllDamage(protectedPatient).DamageDict.TryGetValue("Heat", out var protectedHeat);
            Assert.That(bareHeat.Float(), Is.GreaterThan(4f));
            Assert.That(protectedHeat.Float(), Is.EqualTo(bareHeat.Float() * 0.05f).Within(0.02f));
            Assert.That(SComp<AdvancedHealthComponent>(bare).BodyParts.Values
                .SelectMany(part => part.Wounds).Any(wound => wound.Type == WoundType.Burn), Is.True);
            Assert.That(SComp<AdvancedHealthComponent>(protectedPatient).BodyParts.Values
                .SelectMany(part => part.Wounds).Any(wound => wound.Type == WoundType.Burn), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task DebugGodmodeBlocksTraumaAndHypoxiaUntilDisabled()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var godmode = SEntMan.System<SharedGodmodeSystem>();
            var tick = SEntMan.System<AdvancedHealthTickSystem>();
            var damage = new DamageSpecifier { DamageDict = { ["Slash"] = 35 } };

            Assert.That(godmode.ToggleGodmode(patient), Is.True);
            Assert.That(SEntMan.System<DamageableSystem>().TryChangeDamage(patient, damage), Is.False);
            Assert.That(SEntMan.System<AdvancedDiseaseSystem>().ApplyCondition(patient, "ClinicalSepticShock"), Is.False);
            SEntMan.System<Content.Server.Body.Systems.RespiratorSystem>().UpdateSaturation(patient, -100);
            for (var i = 0; i < 12; i++)
                tick.Update(5);
            Assert.That(SEntMan.GetComponent<MobStateComponent>(patient).CurrentState, Is.EqualTo(MobState.Alive));
            Assert.That(health.Oxygenation, Is.EqualTo(100));
            Assert.That(health.BodyParts.Values.All(part => part.Wounds.Count == 0), Is.True);

            Assert.That(godmode.ToggleGodmode(patient), Is.False);
            tick.Update(5);
            Assert.That(health.Oxygenation, Is.LessThan(100));
        });
    }

    [Test]
    public async Task MixedAndSingleIngredientMealsEmptyAtTheSameTotalRateAndPublishFullness()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var nutrition = SEntMan.System<AdvancedNutritionSystem>();
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            var organs = SEntMan.System<AdvancedOrganHealthSystem>();
            var plain = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var mixed = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var stomachs = new[] { plain, mixed }.Select(body => organs.Organs(body)
                .Single(organ => SEntMan.GetComponent<OrganComponent>(organ).Category?.Id == "Stomach").Owner).ToArray();
            for (var i = 0; i < stomachs.Length; i++)
            {
                Assert.That(solutions.TryGetSolution(stomachs[i], StomachSystem.DefaultSolutionName, out var entity, out _), Is.True);
                var meal = i == 0 ? new Solution("Nutriment", 30) : new Solution("Nutriment", 10);
                if (i != 0) { meal.AddReagent(Water.Id, 10); meal.AddReagent(Vitamin.Id, 10); }
                Assert.That(SEntMan.System<StomachSystem>().TryTransferSolution(stomachs[i], meal), Is.True);
            }
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(mixed);
            nutrition.Advance((mixed, health), 1);
            Assert.That(health.StomachVolume, Is.EqualTo(30));
            Assert.That(health.StomachCapacity, Is.EqualTo(50));
            for (var step = 0; step < 40; step++)
            {
#pragma warning disable RA0002 // Set only these digestion clocks; the real metabolism system performs each transfer.
                foreach (var stomach in stomachs)
                    SEntMan.GetComponent<MetabolizerComponent>(stomach).NextUpdate = Server.ResolveDependency<IGameTiming>().CurTime;
#pragma warning restore RA0002
                SEntMan.System<MetabolizerSystem>().Update(1);
            }
            nutrition.Advance((mixed, health), 1);
            Assert.That(health.StomachVolume, Is.EqualTo(20).Within(0.01));
            nutrition.Advance((plain, SEntMan.GetComponent<AdvancedHealthComponent>(plain)), 1);
            Assert.That(SEntMan.GetComponent<AdvancedHealthComponent>(plain).StomachVolume, Is.EqualTo(health.StomachVolume).Within(0.01));
        });
    }

    [TestCase("starvation", 5200)]
    [TestCase("dehydration", 1500)]
    [TestCase("ClinicalSepticShock", 600)]
    [TestCase("ClinicalBacterialPneumonia", 1500)]
    public async Task UntreatedSevereIllnessAndDeficitsCanKillThroughActualPhysiology(string cause, int duration)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            // Isolate these causes from the test map's lack of breathable atmosphere.
            SEntMan.RemoveComponent<RespiratorComponent>(patient);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            if (cause == "starvation") SEntMan.System<HungerSystem>().SetHunger(patient, 0);
            else if (cause == "dehydration")
                SEntMan.System<ThirstSystem>().SetThirst(patient, SEntMan.GetComponent<ThirstComponent>(patient), 0);
            else Assert.That(SEntMan.System<AdvancedDiseaseSystem>().ApplyCondition(patient, cause, 0.9f), Is.True);
            var state = SEntMan.GetComponent<MobStateComponent>(patient);
            var tick = SEntMan.System<AdvancedHealthTickSystem>();
            for (var time = 0; time < duration && state.CurrentState != MobState.Dead; time += 5) tick.Update(5);
            Assert.That(state.CurrentState, Is.EqualTo(MobState.Dead), $"{cause}: oxygen={health.Oxygenation}, pressure={health.MeanArterialPressure}, shock={health.Shock}, heart stopped={health.IsHeartStopped}");
            Assert.That(health.BloodVolume, Is.EqualTo(health.MaxBloodVolume), "The isolated cause must kill without external blood loss.");
            Assert.That(health.BodyTemperature, Is.LessThan(health.NormalBodyTemperature + 5), "Hyperthermia must not be the cause of death.");
        });
    }

    [Test]
    public async Task MildIllnessDoesNotBecomeAnAutomaticDeathTimer()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            SEntMan.RemoveComponent<RespiratorComponent>(patient);
            Assert.That(SEntMan.System<AdvancedDiseaseSystem>().ApplyCondition(patient, "ClinicalViralBronchitis", 0.2f), Is.True);
            for (var time = 0; time < 600; time += 5) SEntMan.System<AdvancedHealthTickSystem>().Update(5);
            Assert.That(SEntMan.GetComponent<MobStateComponent>(patient).CurrentState, Is.EqualTo(MobState.Alive));
        });
    }

    [Test]
    public async Task SystemicDeficitsChangeTheLiveHealthAlertAndAffectTheWholeBody()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var alerts = SEntMan.System<AlertsSystem>();
            alerts.ShowAlert(patient, "HumanHealth", 0);
            SEntMan.System<HungerSystem>().SetHunger(patient, 0);
            SEntMan.System<AdvancedNutritionSystem>().Advance((patient, health), 1200);
            SEntMan.System<AdvancedHealthSystem>().RefreshConditionAlert((patient, health), 5);
            Assert.That(health.CachedAlertSeverity, Is.GreaterThanOrEqualTo(3));
            Assert.That(alerts.GetActiveAlerts(patient)!.Values.Single(alert => alert.Type.Id == "HumanHealth").Severity, Is.GreaterThanOrEqualTo(3));
            var functions = SEntMan.System<SharedMedicalConditionSystem>();
            Assert.That(functions.GetFunction(health, BodyPartSlot.Head), Is.LessThan(0.5));
            Assert.That(functions.GetFunction(health, BodyPartSlot.Chest), Is.LessThan(0.5));
            Assert.That(health.BodyParts[BodyPartSlot.Chest].MuscleFraction, Is.LessThan(1));
        });
    }

    [Test]
    public async Task RealSleepRecoversAllDebtAndUsesADistinctAlert()
    {
        await Server.WaitPost(() => Server.ResolveDependency<Robust.Shared.Configuration.IConfigurationManager>().SetCVar(Robust.Shared.CVars.NetTickrate, 60));
        await Pair.RunTicksSync(10);
        var map = await Pair.CreateTestMap();
        EntityUid patient = default;
        await Server.WaitAssertion(() =>
        {
            patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            // External injury should wake a sleeper; keep this test map's vacuum out of the test.
            SEntMan.RemoveComponent<RespiratorComponent>(patient);
            SEntMan.RemoveComponent<Content.Server.Atmos.Components.BarotraumaComponent>(patient);
            SEntMan.RemoveComponent<Content.Shared.Temperature.Components.TemperatureDamageComponent>(patient);
            SEntMan.System<HungerSystem>().SetHunger(patient, 150);
            SEntMan.System<ThirstSystem>().SetThirst(patient, SEntMan.GetComponent<ThirstComponent>(patient), 450);
            var exertion = SEntMan.GetComponent<AdvancedExertionComponent>(patient);
            exertion.SleepDebt = 65;
            Assert.That(SEntMan.System<SleepingSystem>().TrySleeping(patient), Is.True);
        });
        await Pair.RunSeconds(40);
        await Server.WaitAssertion(() =>
        {
            var exertion = SEntMan.GetComponent<AdvancedExertionComponent>(patient);
            Assert.That(exertion.SleepDebt, Is.LessThan(50), "Sleeping must carry recovery through the middle of the range.");
            Assert.That(SEntMan.HasComponent<SleepingComponent>(patient), Is.True);
            SEntMan.System<SharedAdvancedExertionSystem>().Advance((patient, exertion), 150, false, true);
            Assert.That(exertion.SleepDebt, Is.Zero);
            Assert.That(exertion.ReserveCapacity, Is.EqualTo(100));
            Assert.That(SEntMan.System<AlertsSystem>().IsShowingAlert(patient, "AdvancedSleepy"), Is.False);
            Assert.That(SEntMan.System<SleepingSystem>().TryWaking(patient), Is.True);
        });
        await Pair.RunTicksSync(10);
    }
}
