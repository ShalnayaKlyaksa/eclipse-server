#nullable enable annotations

using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Body.Components;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Alert;
using Content.Shared.Atmos;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Damage.Systems;
using Content.Shared.Inventory;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests.Medical;

public sealed class AtmosphericBarotraumaTests : GameTest
{
    [TestCase(Atmospherics.OneAtmosphere, null, 0)]
    [TestCase(35f, "LowPressure", 1)]
    [TestCase(500f, "HighPressure", 1)]
    [TestCase(10f, "LowPressure", 2)]
    [TestCase(850f, "HighPressure", 2)]
    public async Task PressureCausesChestInjuryOnlyWhenHazardousAndUnprotected(float pressure, string? alertId, int severity)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var atmosphere = SEntMan.System<AtmosphereSystem>();
            var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            var moles = Atmospherics.MolesCellStandard * (pressure / Atmospherics.OneAtmosphere);
            air.SetMoles(Gas.Oxygen, moles * 0.21f);
            air.SetMoles(Gas.Nitrogen, moles * 0.79f);
            atmosphere.SetMapAtmosphere(map.MapUid, false, air);

            var location = new MapCoordinates(5, 5, map.MapId);
            var exposed = SEntMan.SpawnEntity("MobHuman", location);
            var protectedPatient = SEntMan.SpawnEntity("MobHuman", location);
            // Hold suffocation out of the scenario so pressure is the only source of injury.
            SEntMan.RemoveComponent<RespiratorComponent>(exposed);
            SEntMan.RemoveComponent<RespiratorComponent>(protectedPatient);
            Assert.That(atmosphere.GetContainingMixture(exposed)?.Pressure, Is.EqualTo(pressure).Within(0.01f));

            var inventory = SEntMan.System<InventorySystem>();
            var suit = SEntMan.SpawnEntity("ClothingOuterHardsuitAtmos", location);
            Assert.That(inventory.TryEquip(protectedPatient, suit, "outerClothing"), Is.True);
            SEntMan.EventBus.RaiseLocalEvent(suit, new ToggleClothingEvent { Performer = protectedPatient });
            Assert.That(inventory.TryGetSlotEntity(protectedPatient, "head", out _), Is.True);

            var barotrauma = SEntMan.System<BarotraumaSystem>();
            var damage = SEntMan.System<DamageableSystem>();
            var alerts = SEntMan.System<AlertsSystem>();
            var health = SComp<AdvancedHealthComponent>(exposed);
            var chest = health.BodyParts[BodyPartSlot.Chest];
            var initialLungFunction = health.PulmonaryFunction;
            var protectedChest = SComp<AdvancedHealthComponent>(protectedPatient).BodyParts[BodyPartSlot.Chest];
            var harmful = severity == 2;

            barotrauma.Update(1f);
            Assert.That(damage.GetAllDamage(exposed).GetTotal().Float() > 0f, Is.EqualTo(harmful));
            Assert.That(chest.Wounds, Is.Empty, "A single pressure tick must be below the wound threshold.");

            for (var second = 1; second < 16; second++)
                barotrauma.Update(1f);

            var pressureAlert = GetPressureAlert(exposed);
            Assert.That(pressureAlert.Type.Id, Is.EqualTo(alertId));
            Assert.That(pressureAlert.Severity ?? 0, Is.EqualTo(severity));
            Assert.That(damage.GetAllDamage(exposed).GetTotal().Float() > 0f, Is.EqualTo(harmful));
            Assert.That(chest.Wounds.Any(wound => wound.Type == WoundType.OrganDamage && wound.Pain > 0f), Is.EqualTo(harmful));
            Assert.That(health.PulmonaryFunction < initialLungFunction, Is.EqualTo(harmful));
            Assert.That(chest.Wounds.All(wound => wound.ExternalBleedingRate == 0f), Is.True);
            Assert.That(GetPressureAlert(protectedPatient).Type.Id, Is.Null);
            Assert.That(damage.GetAllDamage(protectedPatient).GetTotal().Float(), Is.Zero);
            Assert.That(protectedChest.Wounds, Is.Empty);
            SEntMan.DeleteEntity(map.MapUid);

            AlertState GetPressureAlert(EntityUid patient)
                => alerts.GetActiveAlerts(patient)!.Values
                    .SingleOrDefault(alert => alert.Type.Id is "LowPressure" or "HighPressure");
        });
    }
}
