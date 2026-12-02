#nullable enable annotations

using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.Server._Lavaland.Procedural.Systems;
using Content.Shared._Lavaland.Procedural;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Eclipse;

public sealed class PlanetaryVisitsTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [Test]
    public async Task CrossingSectorBorderRecordsPlayerVisit()
    {
        const string destination = "EclipseIceMoon";
        var firstSector = Vector2i.Zero;
        var secondSector = new Vector2i(1, 0);
        var boundary = PlanetSectors.GetCenter(firstSector) + new Vector2(PlanetSectors.SectorSize / 2f, 0f);
        var crossingOffset = new Vector2(8f, 0f);
        var planets = SEntMan.System<LavalandSystem>();
        var transforms = SEntMan.System<SharedTransformSystem>();
        var player = ServerSession!;
        var map = EntityUid.Invalid;
        var explorer = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            Assert.That(planets.TryGetOrCreateMiningPlanet(destination, out map), Is.True);
            SEntMan.System<SharedMapSystem>().SetPaused(SEntMan.GetComponent<TransformComponent>(map).MapID, false);

            if (player.Status != SessionStatus.InGame)
                Server.PlayerMan.JoinGame(player);

            var observer = SEntMan.SpawnEntity("MobObserver", new EntityCoordinates(map, boundary + crossingOffset));
            Assert.That(Server.PlayerMan.SetAttachedEntity(player, observer), Is.True);
        });

        await Pair.RunSeconds(1);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Visited(), Is.Null, "A ghost must not uncover a sector.");
            explorer = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map, boundary - crossingOffset));
            Assert.That(Server.PlayerMan.SetAttachedEntity(player, explorer), Is.True);
        });

        await Pair.RunSeconds(1);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Visited(), Is.EqualTo(new[] { firstSector }));
            transforms.SetCoordinates(explorer, new EntityCoordinates(map, boundary + crossingOffset));
        });

        await Pair.RunSeconds(1);
        await Server.WaitAssertion(() => Assert.That(Visited(), Is.EqualTo(new[] { firstSector, secondSector })));

        Vector2i[]? Visited() => planets.GetPlanetDestinations().Single(entry => entry.Id == destination).VisitedSectors;
    }
}
