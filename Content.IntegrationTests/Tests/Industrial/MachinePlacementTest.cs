using System.Collections.Generic;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.Nodes;
using Content.Shared.Atmos;
using Robust.Client.GameObjects;
using Robust.Client.Placement;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Industrial;

public sealed class MachinePlacementTest : GameTest
{
    [Test]
    public async Task EditorPlacesMachinesAtTheOrientationShownInThePreview()
    {
        var map = await Pair.CreateTestMap();
        const int spacing = 3;
        var cases = new (string Prototype, Direction Selected, Direction Placed)[]
        {
            ("GravityStaticChargeProjector", Direction.East, Direction.East),
            ("PowerPlantFieldStabilizer", Direction.North, Direction.North),
            ("GravitationalKineticGenerator", Direction.West, Direction.West),
            ("IndustrialMicroBlackHoleGenerator", Direction.East, Direction.East),
            ("GravityBlackHoleLure", Direction.North, Direction.North),
            ("GravitySuppressionEmitter", Direction.West, Direction.West),
            ("IndustrialFusionReactor", Direction.North, Direction.North),
            ("IndustrialCoalGenerator", Direction.West, Direction.West),
            ("Autolathe", Direction.East, Direction.South),
        };
        NetEntity grid = default;
        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            for (var x = -1; x < cases.Length * spacing; x++)
            {
                for (var y = -1; y <= 1; y++)
                    maps.SetTile(map.Grid, map.Tile.GridIndices + new Vector2i(x, y), map.Tile.Tile);
            }

            var viewer = SEntMan.SpawnEntity("MobObserver", map.GridCoords);
            Server.PlayerMan.SetAttachedEntity(ServerSession!, viewer);
            grid = SEntMan.GetNetEntity(map.Grid);
        });
        await Pair.RunTicksSync(20);

        await Client.WaitAssertion(() =>
        {
            var placement = (PlacementManager)Client.ResolveDependency<IPlacementManager>();
            var gridUid = CEntMan.GetEntity(grid);
            var direction = placement.Direction;
            try
            {
                for (var i = 0; i < cases.Length; i++)
                {
                    var (prototype, selected, expected) = cases[i];
                    placement.BeginPlacing(new PlacementInformation
                    {
                        EntityType = prototype,
                        PlacementOption = "SnapgridCenter",
                        UseEditorContext = false,
                    });
                    placement.Direction = selected;
                    Assert.That(placement.Direction, Is.EqualTo(expected), prototype);
                    if (expected != selected)
                    {
                        placement.Rotate();
                        Assert.That(placement.Direction, Is.EqualTo(expected), prototype);
                    }
                    else
                    {
                        var sprite = CEntMan.GetComponent<SpriteComponent>(placement.CurrentPlacementOverlayEntity!.Value);
                        Assert.That(sprite.NoRotation, Is.False, prototype);
                    }

                    placement.CurrentMode!.MouseCoords = new EntityCoordinates(gridUid, map.GridCoords.Position + new Vector2(i * spacing, 0));
                    placement.HandlePlacement();
                }
            }
            finally
            {
                placement.Clear();
                placement.Direction = direction;
            }
        });
        await Pair.RunTicksSync(20);

        await Server.WaitAssertion(() =>
        {
            var found = new Dictionary<string, Entity<TransformComponent>>();
            var query = SEntMan.EntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out var meta, out var transform))
            {
                if (transform.GridUid == map.Grid.Owner && meta.EntityPrototype is { } prototype)
                    found[prototype.ID] = (uid, transform);
            }

            var nodes = Server.System<NodeContainerSystem>();
            using var assertions = Assert.EnterMultipleScope();
            foreach (var (prototype, _, placed) in cases)
            {
                var exists = found.TryGetValue(prototype, out var machine);
                Assert.That(exists, Is.True, prototype);
                if (!exists)
                    continue;

                Assert.That(machine.Comp.LocalRotation.GetCardinalDir(), Is.EqualTo(placed), prototype);
                if (prototype is "IndustrialFusionReactor" or "IndustrialCoalGenerator")
                {
                    Assert.That(nodes.TryGetNode(machine.Owner, "coolant_in", out PipeNode inlet), Is.True, prototype);
                    Assert.That(inlet?.CurrentPipeDirection,
                        Is.EqualTo(PipeDirection.West.RotatePipeDirection(placed.ToAngle())), prototype);
                }
            }

            SEntMan.DeleteEntity(map.MapUid);
        });
    }
}
