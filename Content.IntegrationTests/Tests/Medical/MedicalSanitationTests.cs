using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.AdvancedHealth;
using Content.Server._Eclipse.Industrial;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Fluids.EntitySystems;
using Content.Server.Power.Components;
using Content.Server.Storage.EntitySystems;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared._Eclipse.Industrial;
using Content.Shared.Atmos;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Power;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests.Medical;

public sealed class MedicalSanitationTests : GameTest
{
    private static readonly ProtoId<ReagentPrototype> Water = "Water";
    private static readonly ProtoId<ReagentPrototype> Blood = "Blood";
    private static readonly ProtoId<ReagentPrototype> Vomit = "Vomit";

    [Test]
    public async Task ReadersShareOrdinaryRoomAndHepaReadingsAndSpillsAffectWounds()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var atmosphere = SEntMan.System<AtmosphereSystem>();
            var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            air.SetMoles(Gas.Oxygen, Atmospherics.MolesCellStandard * 0.21f);
            air.SetMoles(Gas.Nitrogen, Atmospherics.MolesCellStandard * 0.79f);
            atmosphere.SetMapAtmosphere(map.MapUid, false, air);

            var maps = SEntMan.System<SharedMapSystem>();
            for (var x = 0; x < 5; x++)
            for (var y = 0; y < 5; y++)
            {
                var tile = new Vector2i(x, y);
                maps.SetTile(map.Grid, map.Grid.Comp, tile, map.Tile.Tile);
                if (x is 0 or 4 || y is 0 or 4)
                    SEntMan.SpawnEntity("WallSolid", maps.GridTileToLocal(map.Grid, map.Grid.Comp, tile));
            }

            var center = maps.GridTileToLocal(map.Grid, map.Grid.Comp, new Vector2i(2, 2));
            var patient = SEntMan.SpawnEntity("MobHuman", center);
            var portable = SEntMan.SpawnEntity("AdvancedSanitationMeter", center);
            var monitor = SEntMan.SpawnEntity("AdvancedSanitationMonitor", center);
            var rooms = SEntMan.System<RoomSanitationSystem>();
            var appearance = SEntMan.System<SharedAppearanceSystem>();
            var health = SComp<AdvancedHealthComponent>(patient);
            var sanitation = SComp<RoomSanitationComponent>(patient);
            var power = SComp<ApcPowerReceiverComponent>(monitor);

            string ExamineMonitor()
            {
                var examine = new ExaminedEvent(new FormattedMessage(), monitor, patient, true, false);
                SEntMan.EventBus.RaiseLocalEvent(monitor, examine);
                return examine.GetTotalMessage().ToString();
            }

            void CheckMonitor(int grade)
            {
                Assert.That(appearance.TryGetData<int>(monitor, MedicalSanitationVisuals.Grade, out var displayedGrade), Is.True);
                Assert.That(displayedGrade, Is.EqualTo(grade));
            }

            EntityUid Spill(EntityCoordinates coordinates, ProtoId<ReagentPrototype> reagent, int volume)
            {
                var solution = new Solution();
                solution.AddReagent(reagent, volume);
                Assert.That(SEntMan.System<PuddleSystem>().TrySpillAt(coordinates, solution, out var puddle, sound: false), Is.True);
                return puddle;
            }

            void CheckContamination(int cleanliness)
            {
                rooms.Update(2f);
                Assert.That(sanitation.Cleanliness, Is.EqualTo(cleanliness));
                Assert.That(sanitation.Grade, Is.Zero);
                Assert.That(rooms.GetReading(patient), Is.EqualTo(rooms.GetReading(monitor)));
                CheckMonitor(0);
                Assert.That(ExamineMonitor(), Does.Contain(Loc.GetString("medical-sanitation-reading", ("grade", 0), ("cleanliness", cleanliness))));
            }

            rooms.Update(2f);
            Assert.That(sanitation.Cleanliness, Is.EqualTo(65f));
            CheckMonitor(-1);
            Assert.That(ExamineMonitor(), Does.Contain(Loc.GetString("medical-sanitation-offline")));

            var readPortable = new UseInHandEvent(patient);
            SEntMan.EventBus.RaiseLocalEvent(portable, readPortable);
            Assert.That(readPortable.Handled, Is.True);
            Assert.That(rooms.GetReading(patient), Is.EqualTo(rooms.GetReading(monitor)));

            power.Powered = true;
            var powered = new PowerChangedEvent(true, 50f);
            SEntMan.EventBus.RaiseLocalEvent(monitor, ref powered);
            var readMonitor = new ActivateInWorldEvent(patient, monitor, true);
            SEntMan.EventBus.RaiseLocalEvent(monitor, readMonitor);
            Assert.That(readMonitor.Handled, Is.True);
            CheckMonitor(0);
            Assert.That(ExamineMonitor(), Does.Contain(Loc.GetString("medical-sanitation-reading", ("grade", 0), ("cleanliness", 65))));

            var controller = SEntMan.SpawnEntity("IndustrialAdvancedCleanroomController",
                maps.GridTileToLocal(map.Grid, map.Grid.Comp, new Vector2i(1, 1)));
            Assert.That(SEntMan.System<SharedTransformSystem>().AnchorEntity(controller), Is.True);
            SComp<ApcPowerReceiverComponent>(controller).Powered = true;
            SComp<CleanroomControllerComponent>(controller).Cleanliness = 95f;
            rooms.Update(2f);
            Assert.That(sanitation.Grade, Is.EqualTo(2));
            CheckMonitor(2);

            var area = health.BodyParts[BodyPartSlot.LeftForearm];
            var incision = new Wound { Type = WoundType.Cut, IsSurgicalIncision = true };
            area.IsSurgicalOpen = true;
            area.Wounds.Add(incision);
            var openWound = new Wound { Type = WoundType.Cut, ExternalBleedingRate = 1f, InfectionRisk = 0.2f };
            health.BodyParts[BodyPartSlot.RightForearm].Wounds.Add(openWound);
            var disease = SEntMan.System<AdvancedDiseaseSystem>();
            disease.Advance((patient, health), 150f);
            Assert.That(incision.IsDirty || openWound.IsDirty, Is.False);

            var water = Spill(center, Water, 20);
            CheckContamination(61);
            SEntMan.DeleteEntity(water);

            var blood = Spill(center, Blood, 20);
            CheckContamination(46);
            var debrisTile = maps.GridTileToLocal(map.Grid, map.Grid.Comp, new Vector2i(1, 3));
            var organ = SEntMan.SpawnEntity("OrganHumanHeart", debrisTile);
            CheckContamination(34);
            var backpack = SEntMan.SpawnEntity("ClothingBackpack", debrisTile);
            Assert.That(SEntMan.System<StorageSystem>().Insert(backpack, organ, out _, playSound: false), Is.True);
            CheckContamination(46);

            var corpse = SEntMan.SpawnEntity("MobHuman", debrisTile);
            SEntMan.System<MobStateSystem>().ChangeMobState(corpse, MobState.Dead);
            CheckContamination(28);
            SEntMan.DeleteEntity(blood);
            blood = Spill(center, Blood, 40);
            var vomitTile = maps.GridTileToLocal(map.Grid, map.Grid.Comp, new Vector2i(3, 3));
            var vomit = Spill(vomitTile, Vomit, 40);
            CheckContamination(0);

            disease.Advance((patient, health), 300f);
            Assert.That(incision.IsDirty && openWound.IsDirty, Is.True);

            SEntMan.DeleteEntity(blood);
            SEntMan.DeleteEntity(vomit);
            SEntMan.DeleteEntity(corpse);
            CheckContamination(65);
            SEntMan.DeleteEntity(map.MapUid);
        });
    }
}
