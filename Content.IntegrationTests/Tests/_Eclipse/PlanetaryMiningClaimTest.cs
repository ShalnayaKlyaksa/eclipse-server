using System.Collections.Generic;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.Industrial;
using Content.Server._Eclipse.PlanetaryMining;
using Content.Server._Lavaland.Procedural.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Destructible;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Server.Power.Components;
using Content.Server.Power.Generator;
using Content.Shared._Eclipse.Industrial;
using Content.Shared._Lavaland.Procedural;
using Content.Shared.Atmos;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Damage.Systems;
using Content.Shared.FixedPoint;
using Content.Shared.Mind;
using Content.Shared.Roles;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Player;

namespace Content.IntegrationTests.Tests._Eclipse;

public sealed class PlanetaryMiningClaimTest : GameTest
{
    [Test]
    public async Task ClaimExtractsAndSpawnsDefenseWaveOnlyWithLocalSalvageSpecialist()
    {
        EntityUid planet = default;
        EntityUid machine = default;
        EntityUid miner = default;
        EntityUid turret = default;
        EntityUid generator = default;
        EntityUid[] attackers = [];
        var raidDamage = FixedPoint2.Zero;
        var damage = Server.System<DamageableSystem>();
        IndustrialResourceDepositComponent deposit = default!;
        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            planet = maps.CreateMap(out var mapId, runMapInit: false);
            var grid = SEntMan.AddComponent<MapGridComponent>(planet);
            SEntMan.AddComponent<LavalandMapComponent>(planet).PrototypeId = "Lavaland";
            var tile = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["FloorSteel"].TileId);
            var tiles = new List<(Vector2i, Tile)>();
            for (var x = -24; x <= 24; x++)
            for (var y = -24; y <= 24; y++)
                tiles.Add((new Vector2i(x, y), tile));
            maps.SetTiles(planet, grid, tiles);
            maps.InitializeMap(mapId);
            MakeBreathable(planet);

            var coordinates = new EntityCoordinates(planet, 0.5f, 0.5f);
            var vein = SEntMan.SpawnEntity("IndustrialDepositIron", coordinates);
            deposit = SEntMan.GetComponent<IndustrialResourceDepositComponent>(vein);
            machine = SEntMan.SpawnEntity("EclipsePlanetaryClaimDrill", coordinates);
            SEntMan.RemoveComponent<DestructibleComponent>(machine);
            Server.System<SharedTransformSystem>().AnchorEntity(machine);
            Assert.That(SEntMan.GetComponent<TransformComponent>(machine).Anchored, Is.True);
            SEntMan.GetComponent<IndustrialProcessorComponent>(machine).Enabled = true;

            var generatorPosition = new EntityCoordinates(planet, 0.5f, -0.5f);
            generator = SEntMan.SpawnEntity("PortableGeneratorJrPacman", generatorPosition);
            Assert.That(Server.System<SharedTransformSystem>().AnchorEntity(generator), Is.True);
            SEntMan.SpawnEntity("CableApcExtension", coordinates);
            SEntMan.SpawnEntity("CableApcExtension", generatorPosition);
            var solutions = Server.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(generator, "tank", out var tank, out _), Is.True);
            Assert.That(solutions.TryAddReagent(tank!.Value, "WeldingFuel", FixedPoint2.New(50)), Is.True);
            Server.System<GeneratorSystem>().SetFuelGeneratorOn(generator, true);

            var turretPosition = new EntityCoordinates(planet, 0.5f, 1.5f);
            turret = SEntMan.SpawnEntity("EclipsePlanetaryDefenseTurret", turretPosition);
            Assert.That(Server.System<SharedTransformSystem>().AnchorEntity(turret), Is.True);
            SEntMan.SpawnEntity("CableApcExtension", turretPosition);
            Assert.That(SEntMan.GetComponent<HTNComponent>(turret).Enabled, Is.False);

            var kit = SEntMan.SpawnEntity("EclipseCratePlanetaryClaim", new EntityCoordinates(planet, -2.5f, -2.5f));
            var storage = Server.System<SharedContainerSystem>().GetContainer(kit, "entity_storage");
            Assert.That(storage.Count, Is.EqualTo(10));

            var extraction = Server.System<IndustrialExtractionSystem>();
            extraction.Update(6);
            Assert.That(deposit.Remaining, Is.EqualTo(120));
            Assert.That(SEntMan.GetComponent<IndustrialExtractorComponent>(machine).State, Is.EqualTo(IndustrialProcessorState.Idle));

            var actors = Server.System<SharedMindSystem>();
            miner = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(planet, 3.5f, 0.5f));
            var mind = actors.CreateMind(ServerSession!.UserId);
            actors.TransferTo(mind, miner);
            Server.System<SharedRoleSystem>().MindAddJobRole(mind, jobPrototype: "SalvageSpecialist");
            Server.PlayerMan.SetAttachedEntity(ServerSession!, miner);
        });

        await RunSeconds(4);
        await Server.WaitAssertion(() =>
        {
            var claim = SEntMan.GetComponent<PlanetaryMiningClaimComponent>(machine);
            Assert.That(claim.CanOperate, Is.True);
            var supplier = SEntMan.GetComponent<PowerSupplierComponent>(generator);
            var receiver = SEntMan.GetComponent<ApcPowerReceiverComponent>(machine);
            Assert.That(supplier.MaxSupply, Is.GreaterThanOrEqualTo(receiver.Load));
            Assert.That(SEntMan.GetComponent<ExtensionCableReceiverComponent>(machine).Provider, Is.Not.Null);
            Assert.That(receiver.Powered, Is.True, $"The drill requested {receiver.Load} W and received {receiver.PowerReceived} W.");
            Assert.That(SEntMan.GetComponent<HTNComponent>(turret).Enabled, Is.True);
            var stock = deposit.Remaining;
            Server.System<IndustrialExtractionSystem>().Update(6);
            Assert.That(deposit.Remaining, Is.EqualTo(stock - 1));
            claim.Threat = 90;
        });

        await RunSeconds(4.5f);
        await Server.WaitAssertion(() =>
        {
            var claim = SEntMan.GetComponent<PlanetaryMiningClaimComponent>(machine);
            Assert.That(claim.Attackers, Has.Count.EqualTo(12));
            attackers = claim.Attackers.ToArray();
            foreach (var attacker in attackers)
            {
                Assert.That(SEntMan.GetComponent<MetaDataComponent>(attacker).EntityPrototype?.ID, Is.EqualTo("EclipseClaimRaiderGoliath"));
                Assert.That(SEntMan.GetComponent<HTNComponent>(attacker).Blackboard.GetValue<EntityUid>("ClaimTarget"), Is.EqualTo(machine));
            }

            var target = SEntMan.SpawnEntity("EclipseClaimRaiderGoliath", new EntityCoordinates(planet, 2.5f, 1.5f));
            SEntMan.AddComponent<PlanetaryMiningRaiderComponent>(miner);
            var turretAi = SEntMan.GetComponent<HTNComponent>(turret);
            var targets = Server.System<NPCUtilitySystem>().GetEntities(turretAi.Blackboard, "EclipsePlanetaryDefenseTargets", bestOnly: false).Entities;
            Assert.That(targets.ContainsKey(target), Is.True);
            Assert.That(targets.ContainsKey(miner), Is.False);
            SEntMan.DeleteEntity(target);
            Server.System<SharedTransformSystem>().Unanchor(turret);
            Assert.That(turretAi.Enabled, Is.False);
            raidDamage = damage.GetTotalDamage(machine);
        });

        for (var attempt = 0; attempt < 10 && raidDamage == FixedPoint2.Zero; attempt++)
        {
            await RunSeconds(2);
            await Server.WaitAssertion(() => raidDamage = damage.GetTotalDamage(machine));
        }

        await Server.WaitAssertion(() =>
        {
            Assert.That(raidDamage, Is.GreaterThan(FixedPoint2.Zero), "The spawned raiders must reach and damage the claim.");
            Server.System<SharedTransformSystem>().SetCoordinates(miner, new EntityCoordinates(planet, 23.5f, 0.5f));
        });

        await RunSeconds(2);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<PlanetaryMiningClaimComponent>(machine).CanOperate, Is.False);
            var stock = deposit.Remaining;
            Server.System<IndustrialExtractionSystem>().Update(6);
            Assert.That(deposit.Remaining, Is.EqualTo(stock));
            Server.PlayerMan.SetAttachedEntity(ServerSession!, null);
        });

        await RunSeconds(2);
        await Server.WaitAssertion(() =>
        {
            foreach (var attacker in attackers)
                Assert.That(SEntMan.GetComponent<HTNComponent>(attacker).Enabled, Is.False);
            Assert.That(Server.PlayerMan.SetAttachedEntity(ServerSession!, miner), Is.True);
        });

        await RunSeconds(2);
        await Server.WaitAssertion(() =>
        {
            foreach (var attacker in attackers)
                Assert.That(SEntMan.GetComponent<HTNComponent>(attacker).Enabled, Is.True);
            Server.PlayerMan.SetAttachedEntity(ServerSession!, null);
            SEntMan.DeleteEntity(planet);
        });
    }

    [Test]
    public async Task NearbyDrillsIncreaseHordeSizeAndNearbySpecialistsAdvanceTheWave()
    {
        var target = PlanetSectors.GetCenter(Vector2i.Zero) + new Vector2(0.5f);
        var adjacent = PlanetSectors.GetCenter(new Vector2i(1, 0)) + new Vector2(0.5f);
        var distant = PlanetSectors.GetCenter(new Vector2i(2, 0)) + new Vector2(0.5f);
        var secondPlayer = await Server.AddDummySession();
        var transforms = Server.System<SharedTransformSystem>();
        var planet = EntityUid.Invalid;
        var drill = EntityUid.Invalid;
        var secondMiner = EntityUid.Invalid;
        PlanetaryMiningClaimComponent claim = default!;

        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            planet = maps.CreateMap(out var mapId, runMapInit: false);
            var grid = SEntMan.AddComponent<MapGridComponent>(planet);
            SEntMan.AddComponent<LavalandMapComponent>(planet).PrototypeId = "EclipseIceMoon";
            var tile = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["FloorSteel"].TileId);
            var tiles = new List<(Vector2i, Tile)>();
            AddGround(target, 12);
            AddGround(adjacent, 2);
            AddGround(distant, 2);
            maps.SetTiles(planet, grid, tiles);
            maps.InitializeMap(mapId);

            MakeBreathable(planet);

            var position = new EntityCoordinates(planet, target);
            SEntMan.SpawnEntity("IndustrialDepositIron", position);
            drill = SEntMan.SpawnEntity("EclipsePlanetaryClaimDrill", position);
            Assert.That(transforms.AnchorEntity(drill), Is.True);
            // Power wiring is exercised by the other test. Keep this drill working while the miners move.
            SEntMan.RemoveComponent<ApcPowerReceiverComponent>(drill);
            SEntMan.RemoveComponent<DestructibleComponent>(drill);
            SEntMan.GetComponent<IndustrialProcessorComponent>(drill).Enabled = true;
            claim = SEntMan.GetComponent<PlanetaryMiningClaimComponent>(drill);
            InstallIdleDrill(distant - new Vector2(1f, 0f));

            SpawnMiner(ServerSession!, target + new Vector2(3f, 0f));
            secondMiner = SpawnMiner(secondPlayer, distant);

            void AddGround(Vector2 center, int radius)
            {
                for (var x = -radius; x <= radius; x++)
                for (var y = -radius; y <= radius; y++)
                    tiles.Add((new Vector2i((int) center.X + x, (int) center.Y + y), tile));
            }
        });

        await RunSeconds(3);
        await Server.WaitAssertion(() =>
        {
            Assert.That(claim.CanOperate, Is.True);
            Assert.That(SEntMan.GetComponent<IndustrialExtractorComponent>(drill).State, Is.EqualTo(IndustrialProcessorState.Working));
        });

        await RunWithOrePickup(80);
        await Server.WaitAssertion(() =>
        {
            Assert.That(claim.CanOperate, Is.True, "The local specialist must still be able to work.");
            Assert.That(claim.Warned, Is.True, $"An active drill warns before a raid. Threat was {claim.Threat}.");
            Assert.That(claim.Attackers, Is.Empty, "A distant specialist should not accelerate the wave.");
        });

        await RunWithOrePickup(15);
        await Server.WaitAssertion(() =>
        {
            Assert.That(claim.Attackers, Has.Count.EqualTo(12), "The distant drill does not contribute to this horde.");
            foreach (var attacker in claim.Attackers)
                SEntMan.DeleteEntity(attacker);

            InstallIdleDrill(adjacent - new Vector2(1f, 0f));
            transforms.SetCoordinates(secondMiner, new EntityCoordinates(planet, adjacent));
        });

        await RunWithOrePickup(80);
        await Server.WaitAssertion(() =>
        {
            Assert.That(claim.Attackers, Has.Count.EqualTo(16),
                "The installed drill increases horde size, and the adjacent specialist advances the wave.");
            foreach (var attacker in claim.Attackers)
                Assert.That(SEntMan.EntityExists(attacker), Is.True);
            Assert.That(claim.Warned, Is.False, "The warning clears when a wave starts.");
            Server.PlayerMan.SetAttachedEntity(ServerSession!, null);
        });

        await Server.RemoveDummySession(secondPlayer, removeUser: true);
        await Server.WaitPost(() => SEntMan.DeleteEntity(planet));

        void InstallIdleDrill(Vector2 position)
        {
            var machine = SEntMan.SpawnEntity("EclipsePlanetaryClaimDrill", new EntityCoordinates(planet, position));
            Assert.That(transforms.AnchorEntity(machine), Is.True);
            SEntMan.GetComponent<IndustrialProcessorComponent>(machine).Enabled = false;
        }

        async Task RunWithOrePickup(float seconds)
        {
            // Mining stops when the output fills up. Simulate regular pickup using the actual output container.
            while (seconds > 0)
            {
                var interval = Math.Min(seconds, 25f);
                await RunSeconds(interval);
                await Server.WaitAssertion(() =>
                {
                    var processor = SEntMan.GetComponent<IndustrialProcessorComponent>(drill);
                    var output = Server.System<SharedContainerSystem>().GetContainer(drill, processor.OutputContainerId);
                    for (var i = output.Count - 1; i >= 0; i--)
                        SEntMan.DeleteEntity(output.ContainedEntities[i]);
                });
                seconds -= interval;
            }
        }

        EntityUid SpawnMiner(ICommonSession session, Vector2 position)
        {
            var actor = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(planet, position));
            var minds = Server.System<SharedMindSystem>();
            var mind = minds.CreateMind(session.UserId);
            minds.TransferTo(mind, actor);
            Server.System<SharedRoleSystem>().MindAddJobRole(mind, jobPrototype: "SalvageSpecialist");
            Assert.That(Server.PlayerMan.SetAttachedEntity(session, actor), Is.True);
            return actor;
        }
    }

    private void MakeBreathable(EntityUid planet)
    {
        var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
        air.SetMoles(Gas.Oxygen, Atmospherics.MolesCellStandard * 0.21f);
        air.SetMoles(Gas.Nitrogen, Atmospherics.MolesCellStandard * 0.79f);
        Server.System<AtmosphereSystem>().SetMapAtmosphere(planet, false, air);
    }
}
