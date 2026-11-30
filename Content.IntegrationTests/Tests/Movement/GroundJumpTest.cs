using System.Numerics;
using Content.Client.Movement.Systems;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Climbing.Components;
using Content.Shared.Input;
using Content.Shared.Inventory;
using Content.Shared.Movement.Components;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.IntegrationTests.Tests.Movement;

public sealed class GroundJumpTest : MovementTest
{
    protected override int Tiles => 5;

    [TestCase(true)]
    [TestCase(false)]
    public async Task SprintAndPrimaryUseCanBeHeldTogether(bool shiftFirst)
    {
        await Server.WaitPost(() => SCombatMode.SetInCombatMode(SPlayer, true));
        await RunTicks(5);
        await Client.WaitAssertion(() =>
        {
            var shift = new KeyEventArgs(Keyboard.Key.Shift, false, false, false, true, false, 0);
            var click = new KeyEventArgs(Keyboard.Key.MouseLeft, false, false, false, true, false, 0);

            var first = shiftFirst ? shift : click;
            var second = shiftFirst ? click : shift;
            try
            {
                InputManager.KeyDown(first);
                InputManager.KeyDown(second);
                Assert.That(InputSystem.CmdStates.GetState(EngineKeyFunctions.Use), Is.EqualTo(BoundKeyState.Down));
                Assert.That(InputSystem.CmdStates.GetState(EngineKeyFunctions.Walk), Is.EqualTo(BoundKeyState.Down));

                InputManager.KeyUp(shift);
                Assert.That(InputSystem.CmdStates.GetState(EngineKeyFunctions.Use), Is.EqualTo(BoundKeyState.Down));
            }
            finally
            {
                InputManager.KeyUp(click);
                if (InputManager.IsKeyDown(Keyboard.Key.Shift))
                    InputManager.KeyUp(shift);
            }

            Assert.That(InputSystem.CmdStates.GetState(EngineKeyFunctions.Use), Is.EqualTo(BoundKeyState.Up));
        });
    }

    [TestCase("Table")]
    [TestCase("Rack")]
    public async Task JumpClearsLowObstacle(string obstacle)
    {
        await SpawnTarget(obstacle);
        await Move(DirectionFlag.East, 0.8f);
        Assert.That(Delta(), Is.Positive);
        var exertion = SEntMan.GetComponent<AdvancedExertionComponent>(SPlayer);
        var reserve = exertion.Reserve;

        await PressSpace();
        await RunSeconds(0.6f);

        Assert.That(Delta(), Is.Negative);
        Assert.That(exertion.Reserve, Is.EqualTo(reserve - SharedAdvancedExertionSystem.JumpCost).Within(0.2f));
        Assert.That(SEntMan.HasComponent<JumpFlightComponent>(SPlayer), Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task JumpTowardsWallKeepsThePlayerAndCameraOutside(bool againstWall)
    {
        await SpawnTarget("WallSolid");
        await SetMovementKey(DirectionFlag.East, BoundKeyState.Down);
        if (againstWall)
        {
            await Server.WaitPost(() => Server.CfgMan.SetCVar(Robust.Shared.CVars.TimeToSleep, 0.05f));
            await RunSeconds(0.8f);
        }

        var exertion = SEntMan.GetComponent<AdvancedExertionComponent>(SPlayer);
        var reserve = exertion.Reserve;
        var initialDistance = Delta();
        var groundOffset = CEntMan.GetComponent<SpriteComponent>(CPlayer).Offset;
        await PressSpace();
        Assert.That(SEntMan.HasComponent<JumpFlightComponent>(SPlayer), Is.True);

        await RunTicks(4);
        Assert.That(SEntMan.HasComponent<JumpFlightComponent>(SPlayer), Is.True);
        await Client.WaitAssertion(() =>
        {
            CEntMan.System<JumpFlightVisualsSystem>().FrameUpdate(0);
            Assert.That(CEntMan.GetComponent<SpriteComponent>(CPlayer).Offset.Y, Is.GreaterThan(groundOffset.Y + 0.1f));
        });

        for (var i = 0; i < 12; i++)
        {
            await RunTicks(2);
            Assert.That(Delta(), Is.GreaterThan(0.8f));
            if (againstWall)
                Assert.That(Delta(), Is.EqualTo(initialDistance).Within(0.02f));

            await Client.WaitAssertion(() =>
            {
                CEntMan.System<EyeSystem>().FrameUpdate(0);
                var eye = Client.ResolveDependency<IEyeManager>().CurrentEye.Position;
                var wall = CEntMan.System<SharedTransformSystem>().GetWorldPosition(CTarget!.Value);
                Assert.That(wall.X - eye.Position.X, Is.GreaterThan(0.8f));
            });
        }

        Assert.That(exertion.Reserve, Is.EqualTo(reserve - SharedAdvancedExertionSystem.JumpCost).Within(0.2f));
        Assert.That(SEntMan.HasComponent<JumpFlightComponent>(SPlayer), Is.False);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.HasComponent<JumpFlightComponent>(CPlayer), Is.False);
            Assert.That(Vector2.Distance(CEntMan.GetComponent<SpriteComponent>(CPlayer).Offset, groundOffset), Is.LessThan(0.15f));
        });
    }

    [Test]
    public async Task JumpClearsTableWithWallInsideNormalJumpRangeAndLiftsSprite()
    {
        await SpawnTarget("Table");
        var wall = await SpawnEntity("WallSolid", ToServer(TargetCoords).Offset(new Vector2(2, 0)));
        await Move(DirectionFlag.East, 0.8f);
        var groundOffset = Vector2.Zero;
        var groundColor = Color.White;
        await Client.WaitPost(() =>
        {
            var sprite = CEntMan.GetComponent<SpriteComponent>(CPlayer);
            groundOffset = sprite.Offset;
            groundColor = sprite.Color;
        });

        await PressSpace();
        await RunTicks(3);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.HasComponent<JumpFlightComponent>(CPlayer), Is.True);
            CEntMan.System<JumpFlightVisualsSystem>().FrameUpdate(0);
            var sprite = CEntMan.GetComponent<SpriteComponent>(CPlayer);
            Assert.That(sprite.Offset.Y, Is.GreaterThan(groundOffset.Y + 0.1f));
            Assert.That(sprite.Color.R, Is.LessThan(groundColor.R));
            Assert.That(sprite.Color.B, Is.EqualTo(groundColor.B));
            Assert.That(sprite.Color.A, Is.EqualTo(groundColor.A));
        });
        await RunSeconds(0.6f);

        Assert.That(Delta(), Is.Negative);
        Assert.That(Delta(SEntMan.GetNetEntity(wall)), Is.Positive);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.HasComponent<JumpFlightComponent>(CPlayer), Is.False);
            Assert.That(CEntMan.GetComponent<SpriteComponent>(CPlayer).Color, Is.EqualTo(groundColor));
            // The gravity visualizer can also animate the sprite independently of the jump.
            Assert.That(Vector2.Distance(CEntMan.GetComponent<SpriteComponent>(CPlayer).Offset, groundOffset), Is.LessThan(0.15f));
        });
    }

    [Test]
    public async Task JumpCanClearSuccessiveLowObstacles()
    {
        await SpawnTarget("Rack");
        var secondRack = await SpawnEntity("Rack", ToServer(TargetCoords).Offset(Vector2.UnitX));
        await Move(DirectionFlag.East, 0.8f);

        await PressSpace();
        await RunSeconds(0.6f);

        Assert.That(Delta(SEntMan.GetNetEntity(secondRack)), Is.Negative);
        Assert.That(SEntMan.HasComponent<JumpFlightComponent>(SPlayer), Is.False);
    }

    [Test]
    public async Task JumpLandsOnTableWhenTheWallLeavesNoRoomBeyondIt()
    {
        await SpawnTarget("Table");
        var wall = await SpawnEntity("WallSolid", ToServer(TargetCoords).Offset(Vector2.UnitX));
        await SetMovementKey(DirectionFlag.East, BoundKeyState.Down);
        await RunSeconds(0.8f);
        Assert.That(Delta(), Is.Positive);

        var groundOffset = CEntMan.GetComponent<SpriteComponent>(CPlayer).Offset;
        await PressSpace();
        await RunTicks(3);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.HasComponent<JumpFlightComponent>(CPlayer), Is.True);
            CEntMan.System<JumpFlightVisualsSystem>().FrameUpdate(0);
            Assert.That(CEntMan.GetComponent<SpriteComponent>(CPlayer).Offset.Y, Is.GreaterThan(groundOffset.Y + 0.1f));
        });
        await RunSeconds(0.6f);

        Assert.That(Delta(), Is.InRange(-0.35f, 0.35f));
        Assert.That(Delta(SEntMan.GetNetEntity(wall)), Is.GreaterThan(0.7f));
        Assert.That(SEntMan.GetComponent<ClimbingComponent>(SPlayer).IsClimbing, Is.True);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.GetComponent<ClimbingComponent>(CPlayer).IsClimbing, Is.True);
            Assert.That(CEntMan.HasComponent<JumpFlightComponent>(CPlayer), Is.False);
        });

        await SetMovementKey(DirectionFlag.East, BoundKeyState.Up);
        await Move(DirectionFlag.West, 0.5f);
        Assert.That(Delta(), Is.GreaterThan(0.8f));
        Assert.That(SEntMan.GetComponent<ClimbingComponent>(SPlayer).IsClimbing, Is.False);
    }

    [Test]
    public async Task JumpShatteringAGlassTableRestoresGroundCollision()
    {
        var table = ToServer(await SpawnTarget("TableGlass"));
        await SpawnEntity("WallSolid", ToServer(TargetCoords).Offset(Vector2.UnitX));
        await Move(DirectionFlag.East, 0.8f);

        await PressSpace();
        await RunSeconds(0.6f);

        Assert.That(SEntMan.EntityExists(table), Is.False);
        var climbing = SEntMan.GetComponent<ClimbingComponent>(SPlayer);
        Assert.That(climbing.IsClimbing, Is.False);
        Assert.That(climbing.DisabledFixtureMasks, Is.Empty);
    }

    [Test]
    public async Task LandingOnTableKeepsAdjacentMachineSolid()
    {
        await SpawnTarget("Table");
        var machine = await SpawnEntity("Autolathe", ToServer(TargetCoords).Offset(Vector2.UnitX));
        var machineNet = SEntMan.GetNetEntity(machine);
        await SpawnEntity("WallSolid", ToServer(TargetCoords).Offset(Vector2.UnitX * 2));
        await SetMovementKey(DirectionFlag.East, BoundKeyState.Down);
        await RunSeconds(0.8f);
        await PressSpace();

        float? previousEyeX = null;
        for (var i = 0; i < 20; i++)
        {
            await RunTicks(2);
            Assert.That(Delta(machineNet), Is.GreaterThan(0.7f));
            await Client.WaitAssertion(() =>
            {
                var transform = CEntMan.System<SharedTransformSystem>();
                CEntMan.System<EyeSystem>().FrameUpdate(0);
                var eyeX = Client.ResolveDependency<IEyeManager>().CurrentEye.Position.Position.X;
                var clientDistance = transform.GetWorldPosition(ToClient(machineNet)).X - eyeX;
                Assert.That(clientDistance, Is.GreaterThan(0.7f));
                if (previousEyeX is { } previous)
                    Assert.That(eyeX, Is.GreaterThanOrEqualTo(previous - 0.06f));
                previousEyeX = eyeX;
            });
        }

        Assert.That(Delta(), Is.InRange(-0.35f, 0.35f));
        await SetMovementKey(DirectionFlag.East, BoundKeyState.Up);
        await SetMovementKey(DirectionFlag.West, BoundKeyState.Down);
        await PressSpace();
        Assert.That(SEntMan.HasComponent<JumpFlightComponent>(SPlayer), Is.True);
        await RunSeconds(0.5f);
        Assert.That(Delta(), Is.GreaterThan(0.8f));
    }

    [TestCase(19f, false)]
    [TestCase(35f, true)]
    public async Task SpaceUsesJumpReserveWhenSprintingIsUnavailable(float reserve, bool jumps)
    {
        await Server.WaitPost(() =>
        {
            var exertion = SEntMan.GetComponent<AdvancedExertionComponent>(SPlayer);
            exertion.SleepDebt = 90f;
            exertion.Reserve = reserve;
            SEntMan.Dirty(SPlayer, exertion);
        });
        await RunTicks(5);

        await PressSpace();

        var body = SEntMan.GetComponent<PhysicsComponent>(SPlayer);
        Assert.That(body.BodyStatus, Is.EqualTo(jumps ? BodyStatus.InAir : BodyStatus.OnGround));
        var exertion = SEntMan.GetComponent<AdvancedExertionComponent>(SPlayer);
        Assert.That(exertion.Reserve, Is.EqualTo(reserve - (jumps ? SharedAdvancedExertionSystem.JumpCost : 0)).Within(0.4f));
    }

    [TestCase("ClothingShoesBootsJump", "shoes")]
    [TestCase("LavalandEquipmentExplorerSuitReinforcedHEV2", "outerClothing")]
    public async Task EquipmentReplacesOrdinaryJumpAndKeepsItsCooldown(string prototype, string slot)
    {
        await Server.WaitAssertion(() =>
        {
            var equipment = SEntMan.SpawnEntity(prototype, ToServer(PlayerCoords));
            Assert.That(SEntMan.System<InventorySystem>().TryEquip(SPlayer, equipment, slot, force: true), Is.True);
        });
        await RunTicks(5);
        var exertion = SEntMan.GetComponent<AdvancedExertionComponent>(SPlayer);
        var reserve = exertion.Reserve;
        var body = SEntMan.GetComponent<PhysicsComponent>(SPlayer);

        await SetMovementKey(DirectionFlag.East, BoundKeyState.Down);
        await RunTicks(3);
        await SetMovementKey(DirectionFlag.East, BoundKeyState.Up);
        await PressSpace();
        Assert.That(body.BodyStatus, Is.EqualTo(BodyStatus.InAir));

        await RunSeconds(0.8f);
        await PressSpace();
        Assert.That(body.BodyStatus, Is.EqualTo(BodyStatus.OnGround));
        Assert.That(exertion.Reserve, Is.EqualTo(reserve).Within(0.2f));
    }

    private async Task PressSpace()
    {
        var space = new KeyEventArgs(Keyboard.Key.Space, false, false, false, false, false, 0);
        try
        {
            await Client.WaitAssertion(() =>
            {
                InputManager.KeyDown(space);
                Assert.That(InputSystem.CmdStates.GetState(ContentKeyFunctions.GroundJump), Is.EqualTo(BoundKeyState.Down));
            });
            await RunTicks(1);
        }
        finally
        {
            await Client.WaitPost(() => InputManager.KeyUp(space));
        }

        await RunTicks(1);
    }
}
