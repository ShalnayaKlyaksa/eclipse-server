using System.Linq;
using System.Numerics;
using Content.Client.Atmos.Components;
using Content.Client.Clickable;
using Content.IntegrationTests.Fixtures;
using Content.Server._Eclipse.AdvancedHealth;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Dragon;
using Content.Server.Gravity;
using Content.Server.NPC.Systems;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared._Lavaland.Megafauna.Components;
using Content.Shared.Actions;
using Content.Shared.Actions.Components;
using Content.Shared.Actions.Events;
using Content.Shared.Alert;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Systems;
using Content.Shared.Devour.Components;
using Content.Shared.Inventory;
using Content.Shared.Mind;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Objectives.Systems;
using Content.Shared.Projectiles;
using Content.Shared.Roles;
using Content.Shared.StatusEffectNew;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Client.GameObjects;
using Robust.Shared.Audio.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.IntegrationTests.Tests.GameRules;

public sealed class SpaceDragonTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [TestCase(false)]
    [TestCase(true)]
    public async Task DragonBitesCauseRapidTraumaAndArmorBuysTime(bool armored)
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var center = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            var dragon = SEntMan.SpawnEntity("MobDragon", center);
            var patient = SEntMan.SpawnEntity("MobHuman", center.Offset(Vector2.UnitX));
            if (armored)
            {
                var vest = SEntMan.SpawnEntity("ClothingOuterArmorBasic", center);
                Assert.That(Server.System<InventorySystem>().TryEquip(patient, vest, "outerClothing"), Is.True);
            }

            var health = SComp<AdvancedHealthComponent>(patient);
            // Isolate systemic trauma from the chance of destroying a vital organ.
            health.BodyPartHitWeights.Clear();
            health.BodyPartHitWeights[BodyPartSlot.LeftForearm] = 1f;
            var forearm = health.BodyParts[BodyPartSlot.LeftForearm];
            var weapon = SComp<MeleeWeaponComponent>(dragon);
            var melee = Server.System<SharedMeleeWeaponSystem>();
            var state = Server.System<MobStateSystem>();
            var physiology = Server.System<AdvancedHealthTickSystem>();
            Server.System<SharedCombatModeSystem>().SetInCombatMode(dragon, true);
            for (var hit = 1; hit <= 5; hit++)
            {
                weapon.NextAttack = SGameTiming.CurTime;
                Assert.That(melee.AttemptLightAttack(dragon, dragon, weapon, patient), Is.True);
                if (hit < 5)
                    physiology.Update(1f);
                if (hit == 1)
                {
                    Assert.That(forearm.Wounds.Single().Type, Is.EqualTo(WoundType.Cut));
                    Assert.That(state.IsAlive(patient), Is.True);
                }
                if (hit == 4 && !armored)
                    Assert.That(state.IsCritical(patient), Is.True);
            }

            Assert.That(state.IsDead(patient), Is.EqualTo(!armored));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    [Test]
    public async Task DragonWideAttackUsesAShorterForwardSector()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var center = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            var dragon = SEntMan.SpawnEntity("MobDragon", center);
            var ahead = SEntMan.SpawnEntity("MobHuman", center.Offset(new Vector2(1.7f, 0f)));
            var aside = SEntMan.SpawnEntity("MobHuman", center.Offset(new Vector2(0.7f, 1.6f)));
            var far = SEntMan.SpawnEntity("MobHuman", center.Offset(new Vector2(2.8f, 1f)));
            var weapon = SComp<MeleeWeaponComponent>(dragon);
            var transform = Server.System<SharedTransformSystem>();
            var aim = transform.ToMapCoordinates(center.Offset(new Vector2(5f, 0f)));
            var melee = Server.System<SharedMeleeWeaponSystem>();

            Assert.That(weapon.Range, Is.EqualTo(2.8f));
            Assert.That(weapon.EffectiveWideRange, Is.EqualTo(2.4f));
            Assert.That(weapon.Angle.Degrees, Is.EqualTo(75).Within(0.01));
            Assert.That(weapon.ShowWideAttackSector, Is.True);
            Assert.That(melee.GetWideAttackTargets(dragon, weapon, aim), Does.Contain(ahead));
            Assert.That(melee.GetWideAttackTargets(dragon, weapon, aim), Does.Not.Contain(aside));
            Assert.That(melee.GetWideAttackTargets(dragon, weapon, aim), Does.Not.Contain(far));

            var closeAim = transform.ToMapCoordinates(center.Offset(Vector2.UnitX));
            Assert.That(melee.GetWideAttackTargets(dragon, weapon, closeAim), Is.Empty);
        });
    }

    [Test]
    public async Task DragonBodyStaysAlignedThroughCombatToggleAndLunge()
    {
        var map = await Pair.CreateTestMap();
        EntityUid dragon = default;
        await Server.WaitAssertion(() =>
        {
            dragon = SEntMan.SpawnEntity("MobDragon", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            Server.System<NPCSystem>().SleepNPC(dragon);
            Server.PlayerMan.SetAttachedEntity(ServerSession, dragon);
            Server.System<SharedCombatModeSystem>().SetInCombatMode(dragon, true);
        });

        await RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var uid = ToClientUid(dragon);
            var sprite = CEntMan.GetComponent<SpriteComponent>(uid);
            var origin = CEntMan.System<SharedTransformSystem>().GetWorldPosition(uid);
            var clickable = CEntMan.System<ClickableSystem>();
            var eye = new Eye();
            bool ClickBody() => clickable.CheckClick((uid, null, sprite, null), origin, eye, false, out _, out _, out _);

            Assert.That(CEntMan.System<SharedCombatModeSystem>().IsInCombatMode(uid), Is.True);
            Assert.That(ClickBody(), Is.True);
            var animations = CEntMan.System<AnimationPlayerSystem>();
            CEntMan.System<SharedMeleeWeaponSystem>().DoLunge(uid, uid, Angle.Zero, Vector2.UnitX, null);
            Assert.That(animations.HasRunningAnimation(uid, "melee-lunge"), Is.True);
            animations.FrameUpdate(0.05f);
            Assert.That(ClickBody(), Is.True);
            animations.FrameUpdate(0.15f);
            Assert.That(animations.HasRunningAnimation(uid, "melee-lunge"), Is.False);
            Assert.That(ClickBody(), Is.True);
        });
    }

    [Test]
    public async Task DragonBreathesFireAndSwoopsToAnAccessibleTile()
    {
        var map = await Pair.CreateTestMap();
        var start = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
        var landing = new EntityCoordinates(map.Grid, 3.5f, 0.5f);
        EntityUid dragon = default;

        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            for (var x = 1; x <= 4; x++)
                maps.SetTile(map.Grid.Owner, map.Grid.Comp, new EntityCoordinates(map.Grid, x + 0.5f, 0.5f), map.Tile.Tile);

            dragon = SEntMan.SpawnEntity("MobDragon", start);
            Server.System<NPCSystem>().SleepNPC(dragon);
            Assert.That(SEntMan.HasComponent<DragonComponent>(dragon), Is.False);

            var actions = Server.System<SharedActionsSystem>();
            var breath = GetAction(dragon, "ActionDragonsBreath");
            Assert.That(Validate(dragon, breath, new RequestPerformActionEvent(SEntMan.GetNetEntity(breath),
                SEntMan.GetNetCoordinates(start.Offset(new Vector2(20, 0))))), Is.False);
            Assert.That(Validate(dragon, breath, new RequestPerformActionEvent(SEntMan.GetNetEntity(breath),
                SEntMan.GetNetCoordinates(landing))), Is.True);
            actions.PerformAction(dragon, breath);
            Assert.That(SEntMan.EntityQuery<ProjectileComponent, MetaDataComponent>()
                .Count(p => p.Item2.EntityPrototype?.ID == "ProjectileSpaceDragonFire"), Is.EqualTo(3));

            var swoop = GetAction(dragon, "ActionSpaceDragonSwoop");
            var request = new RequestPerformActionEvent(SEntMan.GetNetEntity(swoop), SEntMan.GetNetCoordinates(landing));
            var wall = SEntMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 2.5f, 0.5f));
            Assert.That(Validate(dragon, swoop, request), Is.False);
            SEntMan.DeleteEntity(wall);
            Assert.That(Validate(dragon, swoop, request), Is.True);
            actions.PerformAction(dragon, swoop);
            Assert.That(SComp<TransformComponent>(dragon).Coordinates, Is.EqualTo(start));
            Assert.That(SComp<MegafaunaActiveBlinkComponent>(dragon).Coordinates, Is.EqualTo(landing));
        });

        await Pair.RunSeconds(0.7f);
        await Server.WaitAssertion(() => Assert.That(SComp<TransformComponent>(dragon).Coordinates, Is.EqualTo(landing)));
    }

    [Test]
    public async Task RoarIsAudibleBehindWallsAndTailSweepStopsAtWalls()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            for (var x = 1; x <= 4; x++)
                maps.SetTile(map.Grid.Owner, map.Grid.Comp, new EntityCoordinates(map.Grid, x + 0.5f, 0.5f), map.Tile.Tile);

            var dragon = SEntMan.SpawnEntity("MobDragon", new EntityCoordinates(map.Grid, 0.8f, 0.5f));
            var viewer = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 1.5f, 0.5f));
            SEntMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 2.5f, 0.5f));
            var behindWall = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 3.4f, 0.5f));
            Server.PlayerMan.SetAttachedEntity(ServerSession, behindWall);

            var actions = Server.System<SharedActionsSystem>();
            var damage = Server.System<DamageableSystem>();
            var initialDamage = damage.GetAllDamage(viewer).GetTotal();
            actions.PerformAction(dragon, GetAction(dragon, "ActionSpaceDragonRoar"));
            Assert.That(damage.GetAllDamage(viewer).GetTotal(), Is.EqualTo(initialDamage));
            Assert.That(SEntMan.HasComponent<ThrownItemComponent>(viewer), Is.False);
            Assert.That(SEntMan.EntityQuery<AudioComponent>().Any(audio =>
                (audio.Flags & AudioFlags.NoOcclusion) != 0 && audio.IncludedEntities?.Contains(behindWall) == true), Is.True);

            actions.PerformAction(dragon, GetAction(dragon, "ActionSpaceDragonBattleRoar"));
            Assert.That(SEntMan.EntityQuery<AudioComponent>().Any(audio =>
                audio.Params.MaxDistance == 26f && (audio.Flags & AudioFlags.NoOcclusion) != 0
                && audio.IncludedEntities?.Contains(behindWall) == true), Is.True);

            var shieldedDamage = damage.GetAllDamage(behindWall).GetTotal();
            actions.PerformAction(dragon, GetAction(dragon, "ActionSpaceDragonTailSweep"));
            Assert.That(damage.GetAllDamage(viewer).GetTotal(), Is.GreaterThan(initialDamage));
            Assert.That(SEntMan.HasComponent<ThrownItemComponent>(viewer), Is.True);
            Assert.That(damage.GetAllDamage(behindWall).GetTotal(), Is.EqualTo(shieldedDamage));
            Assert.That(SEntMan.HasComponent<ThrownItemComponent>(behindWall), Is.False);
        });
    }

    [Test]
    public async Task BattleRoarBuildsFuryAndOrdinaryRoarDoesNotKeepItAlive()
    {
        const string fury = "StatusEffectSpaceDragonFury";
        var alert = new AlertKey("SpaceDragonFury", null);
        var map = await Pair.CreateTestMap();
        EntityUid dragon = default;
        float baseDamage = 0f;
        await Server.WaitAssertion(() =>
        {
            dragon = SEntMan.SpawnEntity("MobDragon", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            Server.System<NPCSystem>().SleepNPC(dragon);
            var actions = Server.System<SharedActionsSystem>();
            var status = Server.System<StatusEffectsSystem>();
            var alerts = Server.System<AlertsSystem>();
            var melee = Server.System<SharedMeleeWeaponSystem>();
            var ordinary = GetAction(dragon, "ActionSpaceDragonRoar");
            var battle = GetAction(dragon, "ActionSpaceDragonBattleRoar");
            baseDamage = melee.GetDamage(dragon, dragon).GetTotal().Float();

            actions.PerformAction(dragon, ordinary);
            Assert.That(status.HasStatusEffect(dragon, fury), Is.False);
            Assert.That(ordinary.Comp.UseDelay, Is.EqualTo(TimeSpan.FromSeconds(6)));
            Assert.That(battle.Comp.UseDelay, Is.EqualTo(TimeSpan.FromSeconds(25)));
            Assert.That(actions.IsCooldownActive(battle.Comp), Is.False);

            for (short use = 1; use <= 4; use++)
            {
                actions.RemoveCooldown(battle);
                actions.PerformAction(dragon, battle);
                var expectedStacks = Math.Min(use, (short) 3);
                Assert.That(actions.IsCooldownActive(battle.Comp), Is.True);
                Assert.That(alerts.TryGetAlertState(dragon, alert, out var alertState), Is.True);
                Assert.That(alertState.Severity, Is.EqualTo(expectedStacks));
                Assert.That(melee.GetDamage(dragon, dragon).GetTotal().Float(),
                    Is.EqualTo(baseDamage * (1f + 0.1f * expectedStacks)).Within(0.05f));
            }

            Assert.That(status.TrySetStatusEffectDuration(dragon, fury, TimeSpan.FromSeconds(0.1)), Is.True);
            actions.RemoveCooldown(battle);
            actions.PerformAction(dragon, battle);
            Assert.That(status.TryGetTime(dragon, fury, out var timer), Is.True);
            Assert.That(timer.EndEffectTime, Is.EqualTo(Server.Timing.CurTime + TimeSpan.FromSeconds(60)));

            Assert.That(status.TrySetStatusEffectDuration(dragon, fury, TimeSpan.FromSeconds(0.1)), Is.True);
            actions.RemoveCooldown(ordinary);
            actions.PerformAction(dragon, ordinary);
        });

        await Pair.RunSeconds(0.3f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.System<StatusEffectsSystem>().HasStatusEffect(dragon, fury), Is.False);
            Assert.That(Server.System<AlertsSystem>().TryGetAlertState(dragon, alert, out _), Is.False);
            Assert.That(Server.System<SharedMeleeWeaponSystem>().GetDamage(dragon, dragon).GetTotal().Float(), Is.EqualTo(baseDamage));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task LongLeapTravelsForwardAndStopsAtWalls(bool blocked)
    {
        var map = await Pair.CreateTestMap();
        EntityUid dragon = default;
        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            for (var x = 1; x <= 12; x++)
                maps.SetTile(map.Grid.Owner, map.Grid.Comp, new EntityCoordinates(map.Grid, x + 0.5f, 0.5f), map.Tile.Tile);
            Server.System<GravitySystem>().EnableGravity(map.Grid);
            dragon = SEntMan.SpawnEntity("MobDragon", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            Server.System<NPCSystem>().SleepNPC(dragon);
            if (blocked)
                SEntMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 4.5f, 0.5f));

            Assert.That(SComp<PhysicsComponent>(dragon).BodyStatus, Is.EqualTo(BodyStatus.InAir));
            Server.System<SharedTransformSystem>().SetLocalRotation(dragon, Vector2.UnitX.ToWorldAngle());
            Server.System<SharedActionsSystem>().PerformAction(dragon, GetAction(dragon, "ActionSpaceDragonLeap"));
            Assert.That(SEntMan.HasComponent<JumpFlightComponent>(dragon), Is.True);
        });

        await Pair.RunSeconds(1.4f);
        await Server.WaitAssertion(() =>
        {
            var x = SComp<TransformComponent>(dragon).Coordinates.X;
            Assert.That(x, blocked ? Is.InRange(2.5f, 4.0f) : Is.InRange(7f, 11.5f));
            Assert.That(SComp<PhysicsComponent>(dragon).BodyStatus, Is.EqualTo(BodyStatus.InAir));
        });
    }

    [Test]
    public async Task ProjectileHitsOutsideMovementColliderAndBurningEntityEntersClientView()
    {
        var map = await Pair.CreateTestMap();
        EntityUid dragon = default, burning = default;
        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            for (var x = 1; x <= 4; x++)
                maps.SetTile(map.Grid.Owner, map.Grid.Comp, new EntityCoordinates(map.Grid, x + 0.5f, 0.5f), map.Tile.Tile);
            dragon = SEntMan.SpawnEntity("MobDragon", new EntityCoordinates(map.Grid, 3.5f, 0.5f));
            Server.System<NPCSystem>().SleepNPC(dragon);
            Assert.That(SComp<MeleeWeaponComponent>(dragon).Range, Is.EqualTo(2.8f));
            var fire = SEntMan.SpawnEntity("ProjectileSpaceDragonFire", new EntityCoordinates(map.Grid, 0.5f, 1.18f));
            Server.System<SharedGunSystem>().ShootProjectile(fire, Vector2.UnitX, Vector2.Zero, null, speed: 12f);

            burning = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            Server.System<FlammableSystem>().SetFireStacks(burning, 5f, ignite: true);
            Server.PlayerMan.SetAttachedEntity(ServerSession, burning);
        });

        await Pair.RunSeconds(0.5f);
        await Server.WaitAssertion(() =>
            Assert.That(Server.System<DamageableSystem>().GetAllDamage(dragon).GetTotal().Float(), Is.GreaterThan(0f)));
        await RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            CEntMan.System<Robust.Client.GameObjects.AppearanceSystem>().FrameUpdate(0);
            Assert.That(CEntMan.GetComponent<FireVisualsComponent>(ToClientUid(burning)).LightEntity, Is.Not.Null);
        });
    }

    [Test]
    public async Task DevouringCrewAdvancesTheObjectiveOncePerMind()
    {
        var map = await Pair.CreateTestMap();
        EntityUid dragon = default, prey = default;
        Entity<MindComponent> dragonMind = default;

        await Server.WaitAssertion(() =>
        {
            var dragonPosition = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            var preyPosition = new EntityCoordinates(map.Grid, 2.75f, 0.5f);
            var maps = Server.System<SharedMapSystem>();
            maps.SetTile(map.Grid.Owner, map.Grid.Comp, new EntityCoordinates(map.Grid, 1.5f, 0.5f), map.Tile.Tile);
            maps.SetTile(map.Grid.Owner, map.Grid.Comp, preyPosition, map.Tile.Tile);
            dragon = SEntMan.SpawnEntity("MobDragon", dragonPosition);
            Server.System<NPCSystem>().SleepNPC(dragon);
            prey = SEntMan.SpawnEntity("MobHuman", preyPosition);

            var minds = Server.System<SharedMindSystem>();
            var roles = Server.System<SharedRoleSystem>();
            dragonMind = minds.CreateMind(null, "Dragon");
            minds.TransferTo(dragonMind, dragon);
            roles.MindAddRole(dragonMind, "MindRoleDragon");
            Assert.That(minds.TryAddObjective(dragonMind, dragonMind.Comp, "DragonDevourObjective"), Is.True);

            var crewMind = minds.CreateMind(null, "Crew");
            minds.TransferTo(crewMind, prey);
            roles.MindAddJobRole(crewMind, jobPrototype: "Passenger");
            Server.System<MobStateSystem>().ChangeMobState(prey, MobState.Dead);

            var action = GetAction(dragon, "ActionSpaceDragonDevour");
            var request = new RequestPerformActionEvent(SEntMan.GetNetEntity(action), SEntMan.GetNetEntity(prey));
            Assert.That(Validate(dragon, action, request), Is.True);
            Server.System<SharedActionsSystem>().PerformAction(dragon, action);
        });

        await Pair.RunSeconds(3.5f);
        await Server.WaitAssertion(() =>
        {
            var objectives = Server.System<SharedObjectivesSystem>();
            var objective = dragonMind.Comp.Objectives.Single();
            var containers = Server.System<SharedContainerSystem>();
            var stomach = containers.GetContainer(dragon, DevourerComponent.StomachContainerId);
            Assert.That(stomach.Contains(prey), Is.True);
            Assert.That(objectives.GetProgress(objective, dragonMind), Is.EqualTo(1f / 3f));

            Assert.That(containers.Remove(prey, stomach, force: true), Is.True);
            Assert.That(containers.Insert(prey, stomach), Is.True);
            Assert.That(objectives.GetProgress(objective, dragonMind), Is.EqualTo(1f / 3f));
        });
    }

    private Entity<ActionComponent> GetAction(EntityUid user, string prototype)
        => Server.System<SharedActionsSystem>().GetActions(user)
            .Single(action => SComp<MetaDataComponent>(action).EntityPrototype?.ID == prototype);

    private bool Validate(EntityUid user, EntityUid action, RequestPerformActionEvent request)
    {
        var ev = new ActionValidateEvent { User = user, Provider = user, Input = request };
        SEntMan.EventBus.RaiseLocalEvent(action, ref ev);
        return !ev.Invalid;
    }
}
