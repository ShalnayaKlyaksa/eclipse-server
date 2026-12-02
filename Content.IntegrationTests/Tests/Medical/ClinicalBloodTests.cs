using System.Linq;
using System.Collections.Generic;
using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.AdvancedHealth;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared._Eclipse.MedicalChemistry;
using Content.Shared.Atmos;
using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared.Cargo.Prototypes;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Forensics.Components;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Rejuvenate;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Silicons.Bots;
using Content.Shared.Verbs;
using Content.Server._Eclipse.MedicalChemistry;
using Content.Server.Power.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Chemistry;
using Content.Shared.DragDrop;
using Content.Shared.Storage;
using Content.Shared.Storage.Components;
using Content.Shared.VendingMachines;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Medical;

public sealed class ClinicalBloodTests : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [Test]
    public async Task HardsuitBlocksNewVascularAccessIncludingAfterTreatmentStarts()
    {
        var map = await Pair.CreateTestMap();
        EntityUid stand = default, infusionPack = default, heldPack = default;
        await Server.WaitAssertion(() =>
        {
            var doctor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var assistant = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var suit = SEntMan.SpawnEntity("ClothingOuterHardsuitEngineering", map.MapCoords);
            var donorBag = SEntMan.SpawnEntity("AdvancedEmptyBloodBag", map.MapCoords);
            var medibot = SEntMan.SpawnEntity("MobMedibot", map.MapCoords);
            stand = SEntMan.SpawnEntity("AdvancedIntravenousStand", map.GridCoords);
            infusionPack = SEntMan.SpawnEntity("EclipseSalinePack", map.MapCoords);
            heldPack = SEntMan.SpawnEntity("EclipseSalinePack", map.MapCoords);

            var health = SComp<AdvancedHealthComponent>(patient);
            health.BloodVolume -= 400f;
            health.NeedsOxygen = false;
            SComp<AdvancedHealthComponent>(doctor).NeedsOxygen = false;
            SComp<AdvancedHealthComponent>(assistant).NeedsOxygen = false;
            var inventory = SEntMan.System<InventorySystem>();
            var blood = SEntMan.System<AdvancedBloodSystem>();
            var bots = SEntMan.System<MedibotSystem>();
            Assert.That(inventory.TryEquip(patient, suit, "outerClothing"), Is.True);
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(stand, "iv_bag", infusionPack, null), Is.True);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(assistant, heldPack), Is.True);

            Assert.That(blood.Sample(patient), Is.Null);
            Assert.That(blood.Collect(patient, donorBag), Is.False);
            Assert.That(blood.BeginTransfusion(assistant, heldPack, patient), Is.False);
            Assert.That(bots.TryInject(medibot, patient), Is.False);
            var blocked = new DragDropDraggedEvent(doctor, patient);
            SEntMan.EventBus.RaiseLocalEvent(stand, ref blocked);
            Assert.That(blocked.Handled, Is.False);

            Assert.That(inventory.TryUnequip(patient, "outerClothing", force: true), Is.True);
            Assert.That(bots.TryInject(medibot, patient), Is.True);
            SEntMan.DeleteEntity(medibot);
            Assert.That(blood.CanSample(patient), Is.True);
            Assert.That(blood.BeginTransfusion(assistant, heldPack, patient), Is.True);
            var allowed = new DragDropDraggedEvent(doctor, patient);
            SEntMan.EventBus.RaiseLocalEvent(stand, ref allowed);
            Assert.That(allowed.Handled, Is.True);
            Assert.That(inventory.TryEquip(patient, suit, "outerClothing"), Is.True);
        });

        await Pair.RunSeconds(7);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<IntravenousStandComponent>(stand).Patient, Is.Null);
            Assert.That(SComp<BloodProductComponent>(infusionPack).RemainingVolume, Is.Null);
            Assert.That(SComp<BloodProductComponent>(heldPack).Charges, Is.EqualTo(1));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task MedicalVendorsStockPackedCellsThatFitTheInfusionStand()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var prototypes = Server.ResolveDependency<IPrototypeManager>();
            var stand = SEntMan.SpawnEntity("AdvancedIntravenousStand", map.MapCoords);
            var slots = SEntMan.System<ItemSlotsSystem>();
            foreach (var stock in new[] { "NanoMedInventory", "NanoMedCivilianWallInventory", "NanoMedPlusInventory", "NanoMedCivilianInventory" })
            {
                var inventory = prototypes.Index<VendingMachineInventoryPrototype>(stock).StartingInventory;
                Assert.That(inventory.Keys, Does.Contain("EclipsePackedCellsONeg").And.Not.Contain("Bloodpack"));
                var pack = SEntMan.SpawnEntity("EclipsePackedCellsONeg", map.MapCoords);
                Assert.That(SComp<BloodProductComponent>(pack).ProductType, Is.EqualTo(BloodProductType.PackedCells));
                Assert.That(slots.TryInsert(stand, "iv_bag", pack, null), Is.True);
                Assert.That(slots.TryEject(stand, "iv_bag", null, out _), Is.True);
            }
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task CargoAndMedicalVendingCoverTheBloodGroupsOfEveryPlayableSpecies()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var prototypes = Server.ResolveDependency<IPrototypeManager>();
            var order = prototypes.Index(new ProtoId<CargoProductPrototype>("ClinicalBloodSupplies"));
            Assert.That(order.Product.Id, Is.EqualTo("CrateClinicalBloodSupplies"));
            var crate = SEntMan.SpawnEntity(order.Product, map.MapCoords);
            var delivery = SComp<EntityStorageComponent>(crate).Contents.ContainedEntities
                .Select(item => SEntMan.TryGetComponent<BloodProductComponent>(item, out var product) ? product : null)
                .OfType<BloodProductComponent>().Where(IsBloodStock).ToArray();

            var inventory = prototypes.Index(new ProtoId<VendingMachineInventoryPrototype>("NanoMedPlusInventory"));
            var emergency = inventory.StartingInventory.Where(stock => stock.Value > 0)
                .Select(stock => prototypes.Index<EntityPrototype>(stock.Key))
                .Select(item => item.TryGetComponent<BloodProductComponent>(out var product, SEntMan.ComponentFactory) ? product : null)
                .OfType<BloodProductComponent>().Where(IsBloodStock).ToArray();

            foreach (var species in prototypes.EnumeratePrototypes<SpeciesPrototype>().Where(species => species.RoundStart))
            {
                var anatomy = prototypes.Index<AdvancedHealthAnatomyPrototype>(species.ID);
                if (!anatomy.HasBlood)
                    continue;

                foreach (var group in anatomy.BloodTypes)
                {
                    float? OxygenFactor(BloodProductComponent product) =>
                        BloodCompatibility.OxygenFactor(prototypes, anatomy.BodyFluid, group, product);

                    Assert.That(delivery.Any(product => product.BloodType == group && OxygenFactor(product) == 1f),
                        Is.True, $"No exact cargo blood pack for {species.ID}: {anatomy.BodyFluid} {group}.");
                    Assert.That(emergency.Any(product => anatomy.BodyFluid == "Plasma"
                            ? OxygenFactor(product) is > 0f
                            : OxygenFactor(product) == 1f),
                        Is.True, $"No NanoMed Plus emergency blood pack for {species.ID}: {anatomy.BodyFluid} {group}.");
                }
            }

            SEntMan.DeleteEntity(map.MapUid);
        });

        static bool IsBloodStock(BloodProductComponent product)
            => product.Volume > 0 && product.ProductType is BloodProductType.WholeBlood or BloodProductType.PackedCells;
    }

    [TestCase("EclipseRingersPack")]
    [TestCase("EclipseSalinePack")]
    [TestCase("EclipsePackedCellsONeg")]
    public async Task InfusionStandFollowsPatientAndKeepsRemainingVolumeWhenLineDisconnects(string packPrototype)
    {
        var map = await Pair.CreateTestMap();
        EntityUid patient = default, stand = default, bag = default;
        var originalVolume = 0f;
        var bagVolume = 0f;

        void AssertStandStatus(IntravenousStandStatus expected)
        {
            var appearance = SEntMan.System<SharedAppearanceSystem>();
            Assert.That(appearance.TryGetData<IntravenousStandStatus>(stand, IntravenousStandVisuals.Status, out var status), Is.True);
            Assert.That(status, Is.EqualTo(expected));
        }

        await Server.WaitAssertion(() =>
        {
            var doctor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            stand = SEntMan.SpawnEntity("AdvancedIntravenousStand", map.GridCoords);
            Assert.That(SEntMan.System<SharedTransformSystem>().AnchorEntity(stand), Is.True);
            var physics = SEntMan.System<SharedPhysicsSystem>();
            var (standLayer, standMask) = physics.GetHardCollision(stand);
            var (patientLayer, patientMask) = physics.GetHardCollision(patient);
            Assert.That((standLayer & patientMask) | (standMask & patientLayer), Is.Zero, "Patients can walk through the IV stand.");
            bag = SEntMan.SpawnEntity(packPrototype, map.MapCoords);
            bagVolume = SComp<BloodProductComponent>(bag).Volume;
            SComp<AdvancedHealthComponent>(doctor).NeedsOxygen = false;
            var health = SComp<AdvancedHealthComponent>(patient);
            health.NeedsOxygen = false;
            health.BloodVolume -= 1000f;
            originalVolume = health.BloodVolume;
            AssertStandStatus(IntravenousStandStatus.Empty);
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(stand, "iv_bag", bag, null), Is.True);
            AssertStandStatus(IntravenousStandStatus.Loaded);
            var connect = new DragDropDraggedEvent(doctor, patient);
            SEntMan.EventBus.RaiseLocalEvent(stand, ref connect);
            Assert.That(connect.Handled, Is.True);
        });

        await Pair.RunSeconds(6);
        float? remaining = null;
        MapCoordinates originalStandPosition = default;
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<IntravenousStandComponent>(stand).Patient, Is.EqualTo(patient));
            AssertStandStatus(IntravenousStandStatus.Connected);
            remaining = SComp<BloodProductComponent>(bag).RemainingVolume;
            Assert.That(remaining, Is.GreaterThan(0f).And.LessThan(bagVolume));
            Assert.That(SComp<AdvancedHealthComponent>(patient).BloodVolume, Is.EqualTo(originalVolume + bagVolume - remaining.Value).Within(1f));
            Assert.That(SComp<TransformComponent>(stand).Anchored, Is.False);
            var transform = SEntMan.System<SharedTransformSystem>();
            originalStandPosition = transform.GetMapCoordinates(stand);
            transform.SetMapCoordinates(patient, new MapCoordinates(originalStandPosition.Position + new System.Numerics.Vector2(1.25f, 0), map.MapId));
        });

        await Pair.RunSeconds(2);
        await Server.WaitAssertion(() =>
        {
            var transform = SEntMan.System<SharedTransformSystem>();
            var standPosition = transform.GetMapCoordinates(stand);
            Assert.That(standPosition.Position, Is.Not.EqualTo(originalStandPosition.Position));
            Assert.That(standPosition.InRange(transform.GetMapCoordinates(patient), 1f), Is.True);
            Assert.That(SComp<IntravenousStandComponent>(stand).Patient, Is.EqualTo(patient));
            var remainingAfterMove = SComp<BloodProductComponent>(bag).RemainingVolume;
            Assert.That(remainingAfterMove, Is.LessThan(remaining));
            remaining = remainingAfterMove;
            transform.SetCoordinates(patient, new EntityCoordinates(map.MapUid, 5, 5));
        });

        await Pair.RunSeconds(2);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<IntravenousStandComponent>(stand).Patient, Is.Null);
            AssertStandStatus(IntravenousStandStatus.Loaded);
            Assert.That(SComp<BloodProductComponent>(bag).RemainingVolume, Is.EqualTo(remaining));
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryEject(stand, "iv_bag", null, out _), Is.True);
            AssertStandStatus(IntravenousStandStatus.Empty);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task FastSalinePausesAtFullVolumeAndCanOutpaceSevereBleeding()
    {
        var map = await Pair.CreateTestMap();
        EntityUid patient = default, stand = default, bag = default;
        const float InitialDeficit = 400f;
        const float RemainingAtFull = 600f;
        const float HemorrhageStartVolume = 3500f;
        await Server.WaitAssertion(() =>
        {
            var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            air.SetMoles(Gas.Oxygen, Atmospherics.OxygenMolesStandard);
            air.SetMoles(Gas.Nitrogen, Atmospherics.NitrogenMolesStandard);
            SEntMan.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, air);

            var location = new MapCoordinates(5, 5, map.MapId);
            var doctor = SEntMan.SpawnEntity("MobHuman", location);
            patient = SEntMan.SpawnEntity("MobHuman", location);
            stand = SEntMan.SpawnEntity("AdvancedIntravenousStand", location);
            bag = SEntMan.SpawnEntity("EclipseSalinePack", location);
            var health = SComp<AdvancedHealthComponent>(patient);
            health.BloodVolume = health.MaxBloodVolume - InitialDeficit;
            SComp<IntravenousStandComponent>(stand).Fast = true;
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(stand, "iv_bag", bag, null), Is.True);
            var connect = new DragDropDraggedEvent(doctor, patient);
            SEntMan.EventBus.RaiseLocalEvent(stand, ref connect);
            Assert.That(connect.Handled, Is.True);
        });

        await Pair.RunSeconds(9);
        await Server.WaitAssertion(() =>
        {
            var health = SComp<AdvancedHealthComponent>(patient);
            Assert.That(health.BloodVolume, Is.EqualTo(health.MaxBloodVolume));
            Assert.That(health.OxygenCarryingCapacity, Is.LessThan(1f));
            Assert.That(SComp<IntravenousStandComponent>(stand).Patient, Is.EqualTo(patient));
            Assert.That(SComp<BloodProductComponent>(bag).RemainingVolume, Is.EqualTo(RemainingAtFull));

            health.BloodVolume = HemorrhageStartVolume;
            health.BodyParts[BodyPartSlot.Chest].Wounds.Add(new Wound
            {
                BodyPart = BodyPartSlot.Chest,
                Type = WoundType.Cut,
                ExternalBleedingRate = 60f,
            });
        });

        await Pair.RunSeconds(4);
        await Server.WaitAssertion(() =>
        {
            var health = SComp<AdvancedHealthComponent>(patient);
            Assert.That(health.GetBloodLossRate(health.BodyParts[BodyPartSlot.Chest]), Is.GreaterThanOrEqualTo(59f));
            Assert.That(health.BloodVolume, Is.GreaterThan(HemorrhageStartVolume + 100f));
            Assert.That(SComp<BloodProductComponent>(bag).RemainingVolume, Is.LessThan(RemainingAtFull));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task SalineSyringeRestoresOnlyTheDeliveredVolume()
    {
        var map = await Pair.CreateTestMap();
        EntityUid patient = default;
        const float StartingVolume = 3300f;
        await Server.WaitAssertion(() =>
        {
            patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var syringe = SEntMan.SpawnEntity("SyringeSaline", map.MapCoords);
            var health = SComp<AdvancedHealthComponent>(patient);
            health.NeedsOxygen = false;
            health.BloodVolume = StartingVolume;

            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(syringe, "injector", out _, out var dose), Is.True);
            Assert.That(dose!.GetTotalPrototypeQuantity("Saline").Float(), Is.EqualTo(15f));
            Assert.That(SEntMan.System<SharedBloodstreamSystem>().TryAddToBloodstream(patient, dose.Clone()), Is.True);
        });

        await Pair.RunSeconds(36);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<AdvancedHealthComponent>(patient).BloodVolume, Is.EqualTo(StartingVolume + 15f).Within(0.1f));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task EmergencySalineKitContainsAnInfusionStandAndTwoFullBags()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var kit = SEntMan.SpawnEntity("AdvancedEmergencySalineKit", map.MapCoords);
            var supplies = SComp<StorageComponent>(kit).Container.ContainedEntities;
            var prototypes = supplies.Select(item => SComp<MetaDataComponent>(item).EntityPrototype?.ID);
            Assert.That(prototypes, Is.EquivalentTo(new[]
            {
                "AdvancedIntravenousStandFlatpack", "EclipseSalinePack", "EclipseSalinePack", "Gauze",
            }));
            var bagVolumes = supplies.Where(SEntMan.HasComponent<BloodProductComponent>)
                .Select(item => SComp<BloodProductComponent>(item).Volume);
            Assert.That(bagVolumes, Is.EquivalentTo(new[] { 1000f, 1000f }));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AnestheticInfusionEnablesSurgeryWithoutRegionalAnesthesia(bool fastFlow)
    {
        var map = await Pair.CreateTestMap();
        EntityUid patient = default;
        await Server.WaitAssertion(() =>
        {
            var doctor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var bedside = new MapCoordinates(map.MapCoords.Position + System.Numerics.Vector2.UnitX, map.MapId);
            patient = SEntMan.SpawnEntity("MobHuman", bedside);
            var stand = SEntMan.SpawnEntity("AdvancedIntravenousStand", map.MapCoords);
            var bag = SEntMan.SpawnEntity("AdvancedAnestheticBag", map.MapCoords);
            var appearance = SEntMan.System<SharedAppearanceSystem>();
            Assert.That(appearance.TryGetData<float>(bag, SolutionContainerVisuals.FillFraction, out var fill), Is.True);
            Assert.That(fill, Is.EqualTo(0.3f).Within(0.001f));
            SComp<AdvancedHealthComponent>(doctor).NeedsOxygen = false;
            SComp<AdvancedHealthComponent>(patient).NeedsOxygen = false;
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(stand, "iv_bag", bag, null), Is.True);
            if (fastFlow)
            {
                var verbs = SEntMan.System<SharedVerbSystem>();
                var fast = verbs.GetLocalVerbs(stand, doctor, typeof(Verb)).Single(verb => verb.Text == Loc.GetString("advanced-iv-set-fast"));
                verbs.ExecuteVerb(fast, doctor, stand);
            }
            var connect = new DragDropDraggedEvent(doctor, patient);
            SEntMan.EventBus.RaiseLocalEvent(stand, ref connect);
            Assert.That(connect.Handled, Is.True);
        });

        await Pair.RunSeconds(fastFlow ? 24 : 42);
        await Server.WaitAssertion(() =>
        {
            var health = SComp<AdvancedHealthComponent>(patient);
            var chest = health.BodyParts[BodyPartSlot.Chest];
            chest.OrganTransplantPlanned = true;
            chest.IsSurgicalSitePrepared = true;
            Assert.That(health.IsUnderGeneralAnesthesia, Is.True, $"Sedation {health.Sedation}, consciousness {health.Consciousness}");
            Assert.That(AdvancedTreatmentRules.IsNeeded(chest, AdvancedTreatmentType.SurgicalAccess), Is.False);
            Assert.That(AdvancedTreatmentRules.IsNeeded(chest, AdvancedTreatmentType.SurgicalAccess, health.IsUnderGeneralAnesthesia), Is.True);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task SterileCollectionKitIsConsumedOnlyAfterASuccessfulDraw()
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, patient = default, kit = default;
        float initialVolume = 0;

        void StartCollection()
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
            kit = SEntMan.SpawnEntity("AdvancedBloodTestKit", map.MapCoords);
            SEntMan.GetComponent<AdvancedTreatmentComponent>(kit).Delay = 0.15f;
            initialVolume = SEntMan.GetComponent<AdvancedHealthComponent>(patient).BloodVolume;
            var hands = SEntMan.System<SharedHandsSystem>();
            Assert.That(hands.TryPickupAnyHand(doctor, kit), Is.True);
            StartCollection();
            Assert.That(hands.TryDrop(doctor, kit), Is.True);
        });

        await Pair.RunTicksSync(25);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.Deleted(kit), Is.False);
            Assert.That(SEntMan.EntityQuery<ClinicalBloodSampleComponent>(), Is.Empty);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, kit), Is.True);
            StartCollection();
        });

        await Pair.RunTicksSync(25);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.Deleted(kit), Is.True);
            var sample = SEntMan.EntityQuery<ClinicalBloodSampleComponent>().Single();
            Assert.That(sample.Patient, Is.EqualTo(patient));
            Assert.That(SEntMan.System<AdvancedBloodSystem>().IsFresh(sample), Is.True);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            Assert.That(health.BloodVolume, Is.LessThan(initialVolume));
            Assert.That(health.BloodTypeConfirmed, Is.False);
            Assert.That(health.BodyParts.Values.SelectMany(part => part.Wounds).Any(wound => wound.IsDirty), Is.False);
            Assert.That(SEntMan.HasComponent<MedicalDiagnosticHistoryComponent>(patient), Is.False);

            Assert.That(SEntMan.System<MedicalDiagnosticsSystem>().AnalyzeSample(sample.Owner), Is.True);
            Assert.That(health.BloodTypeConfirmed, Is.True);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task CollectedBloodIsAcceptedByTheActualPharmaceuticalAnalyzer()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var tube = SEntMan.System<AdvancedBloodSystem>().Sample(patient)!.Value;
            var analyzer = SEntMan.SpawnEntity("PharmaceuticalAnalyzer", map.GridCoords);
            SEntMan.GetComponent<ApcPowerReceiverComponent>(analyzer).Powered = true;
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(analyzer, SharedChemMaster.InputSlotName, tube, null), Is.True);
            var system = SEntMan.System<MedicalSynthesizerSystem>();
            Entity<MedicalSynthesizerComponent> machine = (analyzer, SEntMan.GetComponent<MedicalSynthesizerComponent>(analyzer));
            Assert.That(system.TryAnalyze(machine), Is.True);
            system.Advance(machine, 10);
            Assert.That(SEntMan.System<SharedSolutionContainerSystem>().TryGetSolution(analyzer, SharedChemMaster.BufferSolutionName, out _, out var assayed), Is.True);
            Assert.That(MedicalBatch.GetSampleDna(assayed!, true), Is.EqualTo(SEntMan.GetComponent<DnaComponent>(patient).DNA));
            Assert.That(assayed!.Contents.SelectMany(reagent => reagent.Reagent.Data ?? []).OfType<ClinicalBloodData>()
                .All(data => data.PatientIdentity == SEntMan.GetComponent<AdvancedHealthComponent>(patient).MedicalIdentity), Is.True);
            Assert.That(SEntMan.System<AdvancedBloodSystem>().IsFresh(SEntMan.GetComponent<ClinicalBloodSampleComponent>(tube)), Is.False,
                "An emptied reference tube must not keep passing crossmatches after the laboratory consumes its contents.");
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task TransfusionRequiresTheHeldPackAndDoesNotConsumeAnInterruptedAction()
    {
        var map = await Pair.CreateTestMap();
        EntityUid doctor = default, patient = default, pack = default;
        await Server.WaitAssertion(() =>
        {
            // This test checks a dropped pack, independently of damage or suffocation in vacuum.
            var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            air.SetMoles(Gas.Oxygen, Atmospherics.MolesCellStandard * 0.21f);
            air.SetMoles(Gas.Nitrogen, Atmospherics.MolesCellStandard * 0.79f);
            SEntMan.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, air);
            var location = new MapCoordinates(5f, 5f, map.MapId);
            doctor = SEntMan.SpawnEntity("MobHuman", location);
            patient = SEntMan.SpawnEntity("MobHuman", location);
            pack = SEntMan.SpawnEntity("EclipsePackedCellsONeg", location);
            SEntMan.GetComponent<AdvancedHealthComponent>(patient).BloodVolume -= 1000;
            var system = SEntMan.System<AdvancedBloodSystem>();
            Assert.That(system.BeginTransfusion(doctor, pack, patient), Is.False);
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, pack), Is.True);
            Assert.That(system.BeginTransfusion(doctor, pack, patient), Is.True);
            Assert.That(SEntMan.GetComponent<BloodProductComponent>(pack).Charges, Is.EqualTo(1));
            Assert.That(SEntMan.System<SharedHandsSystem>().TryDrop(doctor, pack), Is.True);
        });
        await Pair.RunTicksSync(450);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.Deleted(pack), Is.False);
            Assert.That(SEntMan.GetComponent<BloodProductComponent>(pack).Charges, Is.EqualTo(1));
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(doctor, pack), Is.True);
            Assert.That(SEntMan.System<AdvancedBloodSystem>().BeginTransfusion(doctor, pack, patient), Is.True);
        });
        await Pair.RunTicksSync(450);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.Deleted(pack), Is.True);
            Assert.That(SEntMan.GetComponent<AdvancedHealthComponent>(patient).TransfusionReaction, Is.Zero);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task BloodTypeAndDnaRemainConsistentAcrossRealSamplingAndRejuvenation()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            Assert.That(BloodCompatibility.TryParse(health.BloodType, out var group, out var rh), Is.True);
            Assert.That(health.BloodGroup, Is.EqualTo(group));
            Assert.That(health.RhPositive, Is.EqualTo(rh));
            var id = health.MedicalIdentity;
            var type = health.BloodType;
            var stream = SEntMan.GetComponent<BloodstreamComponent>(patient);
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(patient, stream.BloodSolutionName, out _, out var blood), Is.True);
            var typing = blood!.Contents.SelectMany(reagent => reagent.Reagent.Data ?? []).OfType<ClinicalBloodData>().First();
            Assert.That(typing.PatientIdentity, Is.EqualTo(id));
            Assert.That(typing.BloodType, Is.EqualTo(type));
            var system = SEntMan.System<AdvancedBloodSystem>();
            var tube = system.Sample(patient)!.Value;
            Assert.That(health.BloodTypeConfirmed, Is.False);
            Assert.That(solutions.TryGetSolution(tube, "drink", out _, out var sample), Is.True);
            Assert.That(sample!.Volume.Float(), Is.EqualTo(5).Within(0.001));
            var dna = SEntMan.GetComponent<DnaComponent>(patient).DNA;
            Assert.That(MedicalBatch.GetSampleDna(sample, false), Is.EqualTo(dna));
            Assert.That(MedicalBatch.GetSampleDna(sample, true), Is.Null, "Collection does not bypass the pharmaceutical assay.");
            Assert.That(MedicalBatch.Assay(sample), Is.EqualTo(dna));
            Assert.That(MedicalBatch.GetSampleDna(sample, true), Is.EqualTo(dna));
            Assert.That(system.IsFresh(SEntMan.GetComponent<ClinicalBloodSampleComponent>(tube)), Is.True);
            var rejuvenate = new RejuvenateEvent();
            SEntMan.EventBus.RaiseLocalEvent(patient, rejuvenate);
            Assert.That(health.MedicalIdentity, Is.EqualTo(id));
            Assert.That(health.BloodType, Is.EqualTo(type));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task AllHumanGroupsDistinguishWholeBloodFromPackedCellsAndRejectForeignFluids()
    {
        await Server.WaitAssertion(() =>
        {
            var prototypes = Server.ResolveDependency<IPrototypeManager>();
            foreach (var anatomy in prototypes.EnumeratePrototypes<AdvancedHealthAnatomyPrototype>())
                if (anatomy.HasBlood)
                    foreach (var type in anatomy.BloodTypes)
                        Assert.That(prototypes.HasIndex<AdvancedHealthBloodCompatibilityPrototype>(type), Is.True,
                            $"Missing compatibility table for {anatomy.ID}: {type}");
            var choices = new Dictionary<string, string[]>
            {
                ["O-"] = ["O-"], ["O+"] = ["O-", "O+"],
                ["A-"] = ["O-", "A-"], ["A+"] = ["O-", "O+", "A-", "A+"],
                ["B-"] = ["O-", "B-"], ["B+"] = ["O-", "O+", "B-", "B+"],
                ["AB-"] = ["O-", "A-", "B-", "AB-"],
                ["AB+"] = ["O-", "O+", "A-", "A+", "B-", "B+", "AB-", "AB+"],
            };
            foreach (var (recipient, donors) in choices)
                foreach (var donor in choices.Keys)
                {
                    var product = new BloodProductComponent { BloodType = donor, ProductType = BloodProductType.PackedCells };
                    Assert.That(BloodCompatibility.OxygenFactor(prototypes, "Blood", recipient, product) != null,
                        Is.EqualTo(donors.Contains(donor)), $"Packed cells {donor} -> {recipient}");
                    product.ProductType = BloodProductType.WholeBlood;
                    Assert.That(BloodCompatibility.OxygenFactor(prototypes, "Blood", recipient, product) != null,
                        Is.EqualTo(donors.Contains(donor) && recipient[..^1] == donor[..^1]), $"Whole blood {donor} -> {recipient}");
                    Assert.That(BloodCompatibility.OxygenFactor(prototypes, "Hemolymph", recipient, product), Is.Null);
                }
            Assert.That(BloodCompatibility.TryParse("M-A", out _, out _), Is.False);
            Assert.That(BloodCompatibility.TryParse("A?", out _, out _), Is.False);
        });
    }

    [Test]
    public async Task DonationKeepsTheDonorsGroupAnemiaAndBloodborneInfection()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var donor = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var recipient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(donor);
            var receiver = SEntMan.GetComponent<AdvancedHealthComponent>(recipient);
            receiver.BloodType = health.BloodType;
            receiver.BloodVolume -= 500;
            health.OxygenCarryingCapacity = 0.4f;
            SEntMan.System<AdvancedDiseaseSystem>().ApplyCondition(donor, "ClinicalHepatitis");
            var bag = SEntMan.SpawnEntity("AdvancedEmptyBloodBag", map.MapCoords);
            var system = SEntMan.System<AdvancedBloodSystem>();
            Assert.That(system.Collect(donor, bag), Is.True);
            Assert.That(health.BloodVolume, Is.EqualTo(health.MaxBloodVolume - 250));
            var product = SEntMan.GetComponent<BloodProductComponent>(bag);
            Assert.That(product.BloodType, Is.EqualTo(health.BloodType));
            Assert.That(product.OxygenCarryFactor, Is.EqualTo(0.4f));
            Assert.That(product.BloodborneConditions, Does.Contain("ClinicalHepatitis"));
            var appearance = SEntMan.System<SharedAppearanceSystem>();
            Assert.That(appearance.TryGetData<float>(bag, SolutionContainerVisuals.FillFraction, out var fill), Is.True);
            Assert.That(fill, Is.EqualTo(1f));
            Assert.That(appearance.TryGetData<Color>(bag, SolutionContainerVisuals.Color, out var color), Is.True);
            Assert.That(color, Is.EqualTo(health.FluidColor));
            Assert.That(system.Collect(donor, bag), Is.False, "A filled bag cannot collect twice.");
            Assert.That(system.Transfuse(recipient, bag), Is.True);
            Assert.That(receiver.TransfusionReaction, Is.Zero);
            Assert.That(SEntMan.GetComponent<AdvancedDiseaseComponent>(recipient).Active, Does.ContainKey("ClinicalHepatitis"));
            Assert.That(receiver.OxygenCarryingCapacity, Is.LessThan(1));
            Assert.That(system.Transfuse(recipient, bag), Is.False, "A consumed pack cannot be replayed.");
            var empty = SEntMan.SpawnEntity("AdvancedEmptyBloodBag", map.MapCoords);
            health.BloodVolume = health.MaxBloodVolume * 0.7f;
            Assert.That(system.Collect(donor, empty), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task CrossmatchUsesAnIdentifiedFreshPhysicalSampleAndRejectsMixedOrEmptyTubes()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var other = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            var system = SEntMan.System<AdvancedBloodSystem>();
            var tube = system.Sample(patient)!.Value;
            var pack = SEntMan.SpawnEntity("EclipsePackedCellsONeg", map.MapCoords);
            Assert.That(system.Crossmatch(tube, pack), Is.True);
            var product = SEntMan.GetComponent<BloodProductComponent>(pack);
            Assert.That(product.CrossmatchedIdentity, Is.EqualTo(health.MedicalIdentity));
            Assert.That(product.CrossmatchedIdentity, Is.Not.EqualTo(SEntMan.GetComponent<AdvancedHealthComponent>(other).MedicalIdentity));
            Assert.That(product.CrossmatchCompatible, Is.True);
            var sample = SEntMan.GetComponent<ClinicalBloodSampleComponent>(tube);
            sample.CollectedAt -= TimeSpan.FromMinutes(31);
            Assert.That(system.Crossmatch(tube, pack), Is.False);
            sample.CollectedAt += TimeSpan.FromMinutes(31);
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            solutions.TryGetSolution(tube, "drink", out var contents, out _);
            solutions.TryAddSolution(contents!.Value, new Solution([new(new ReagentId("Blood",
                [new ClinicalBloodData { PatientIdentity = "somebody-else", BloodType = "O-", BodyFluid = "Blood" }]), 1)]));
            Assert.That(system.Crossmatch(tube, pack), Is.False);
            solutions.SplitSolution(contents.Value, 30);
            Assert.That(system.Crossmatch(tube, pack), Is.False);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task WrongFluidCausesAnOngoingReactionWhileSalineOnlyDilutesCarriers()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            health.BloodType = "A+";
            health.BloodVolume = 3000;
            var system = SEntMan.System<AdvancedBloodSystem>();
            var wrong = SEntMan.SpawnEntity("EclipseBloodPackAPos", map.MapCoords);
            SEntMan.GetComponent<BloodProductComponent>(wrong).BodyFluid = "Hemolymph";
            Assert.That(system.Transfuse(patient, wrong), Is.True);
            var carry = health.OxygenCarryingCapacity;
            Assert.That(health.TransfusionReaction, Is.GreaterThan(0));
            SEntMan.System<AdvancedDiseaseSystem>().Advance((patient, health), 10);
            Assert.That(health.ClinicalShock, Is.GreaterThan(0));
            Assert.That(health.ClinicalFever, Is.GreaterThan(0));
            Assert.That(health.OxygenCarryingCapacity, Is.LessThan(carry));
            var reaction = health.TransfusionReaction;
            carry = health.OxygenCarryingCapacity;
            Assert.That(system.Transfuse(patient, SEntMan.SpawnEntity("EclipseSalinePack", map.MapCoords)), Is.True);
            Assert.That(health.TransfusionReaction, Is.EqualTo(reaction));
            Assert.That(health.OxygenCarryingCapacity, Is.LessThan(carry));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task SyringeBloodKeepsTypingAndCannotBypassTransfusionCompatibility()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnEntity("MobHuman", map.MapCoords);
            var health = SEntMan.GetComponent<AdvancedHealthComponent>(patient);
            health.BloodType = "A-";
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            var stream = SEntMan.GetComponent<BloodstreamComponent>(patient);
            solutions.TryGetSolution(patient, stream.BloodSolutionName, out var reservoir, out _);
            var withdrawn = solutions.SplitSolution(reservoir!.Value, 5);
            var before = health.BloodVolume;
            var draw = new AdvancedBloodTransferEvent(withdrawn, true);
            SEntMan.EventBus.RaiseLocalEvent(patient, ref draw);
            Assert.That(health.BloodVolume, Is.LessThan(before));
            var injected = new Solution([new(new ReagentId("Blood", [new ClinicalBloodData
                { BodyFluid = "Blood", BloodType = "B+", PatientIdentity = "incompatible-donor" }]), 5)]);
            Assert.That(SEntMan.System<SharedBloodstreamSystem>().TryAddToBloodstream(patient, injected), Is.True);
            Assert.That(health.TransfusionReaction, Is.GreaterThan(0));
            Assert.That(solutions.TryGetSolution(patient, stream.BloodSolutionName, out _, out var contents), Is.True);
            Assert.That(contents!.Contents.SelectMany(reagent => reagent.Reagent.Data ?? []).OfType<ClinicalBloodData>()
                .Any(data => data.PatientIdentity == "incompatible-donor"), Is.False, "Foreign cells must not also run generic poison metabolism.");
            SEntMan.DeleteEntity(map.MapUid);
        });
    }
}
