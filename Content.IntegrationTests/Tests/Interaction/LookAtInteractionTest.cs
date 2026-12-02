#nullable enable
using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.Shared.Interaction;
using Content.Shared.InteractionVerbs;
using Content.Shared.Verbs;
using Robust.Shared.Audio.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Interaction;

public sealed class LookAtInteractionTest : GameTest
{
    [Test]
    public async Task NearbyHumanCanBeHuggedWithAnEmptyHand()
    {
        var map = await Pair.CreateTestMap();
        await RunSeconds(2);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SProtoMan.HasIndex(new ProtoId<InteractionVerbPrototype>("Hug")), Is.False);

            var maps = SEntMan.System<SharedMapSystem>();
            maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(1, 0), map.Tile.Tile);
            var user = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var targetCoords = new EntityCoordinates(map.Grid, 1.5f, 0.5f);
            var target = SEntMan.SpawnEntity("MobHuman", targetCoords);

            SEntMan.System<SharedInteractionSystem>().UserInteraction(user, targetCoords, target);

            Assert.That(SEntMan.EntityQuery<AudioComponent, TransformComponent>().Any(pair =>
                pair.Item2.ParentUid == target && pair.Item1.FileName == "/Audio/Effects/thudswoosh.ogg"), Is.True);
        });
    }

    [Test]
    public async Task LookAtExtendsBeyondTouchRangeAndRequiresVisibility()
    {
        var map = await Pair.CreateTestMap();
        var user = EntityUid.Invalid;
        var target = EntityUid.Invalid;
        var wall = EntityUid.Invalid;
        var verbs = SEntMan.System<SharedVerbSystem>();

        EntityCoordinates At(int x) => new(map.Grid, x + 0.5f, 0.5f);
        Verb? LookAt(EntityUid entity) => verbs.GetLocalVerbs(entity, user, typeof(InnateVerb))
            .SingleOrDefault(verb => verb.Text == Loc.GetString("interaction-LookAt-name"));

        await Server.WaitAssertion(() =>
        {
            var maps = SEntMan.System<SharedMapSystem>();
            for (var x = 0; x <= 8; x++)
                maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, 0), map.Tile.Tile);

            user = SEntMan.SpawnEntity("MobHuman", At(0));
            target = SEntMan.SpawnEntity("MobHuman", At(7));
            var farTarget = SEntMan.SpawnEntity("MobHuman", At(8));
            Assert.That(LookAt(target)?.Disabled, Is.False);
            Assert.That(LookAt(farTarget)?.Disabled, Is.True);
            wall = SEntMan.SpawnEntity("WallSolid", At(3));
        });

        await Pair.RunTicksSync(2);
        await Server.WaitAssertion(() =>
        {
            Assert.That(LookAt(target), Is.Null);
            SEntMan.DeleteEntity(wall);
            SEntMan.SpawnEntity("Window", At(3));
            Assert.That(LookAt(target)?.Disabled, Is.False);

            var box = SEntMan.SpawnEntity(null, At(7));
            var containers = SEntMan.System<SharedContainerSystem>();
            var storage = containers.EnsureContainer<Container>(box, "look-at-test");
            Assert.That(containers.Insert(target, storage), Is.True);
            Assert.That(LookAt(target), Is.Null);
        });
    }

    [Test]
    public async Task DirectedGesturesMatchWheelAvailabilityAndTurnUser()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var maps = SEntMan.System<SharedMapSystem>();
            for (var x = 0; x <= 5; x++)
                maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, 0), map.Tile.Tile);

            var user = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var nearby = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 1.5f, 0.5f));
            var distant = SEntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 5.5f, 0.5f));
            var verbs = SEntMan.System<SharedVerbSystem>();
            var transforms = SEntMan.System<SharedTransformSystem>();

            InnateVerb[] WheelGestures(EntityUid target) => verbs.GetLocalVerbs(target, user, typeof(InnateVerb))
                .OfType<InnateVerb>()
                .Where(verb => verb.ShowInEmoteMenu && !verb.Disabled)
                .ToArray();

            var nod = Loc.GetString("interaction-NodTo-name");
            var gestures = WheelGestures(distant);
            Assert.That(gestures.Select(verb => verb.Text), Is.EquivalentTo(new[]
            {
                Loc.GetString("interaction-WaveAt-name"),
                nod,
                Loc.GetString("interaction-BeckonTo-name"),
                Loc.GetString("interaction-SaluteTo-name"),
            }));
            Assert.That(WheelGestures(nearby).Select(verb => verb.Text),
                Does.Contain(Loc.GetString("interaction-OfferHighFive-name")));
            Assert.That(WheelGestures(user), Is.Empty);

            var targetRotation = transforms.GetWorldRotation(distant);
            var userPosition = transforms.GetMapCoordinates(user).Position;
            var targetPosition = transforms.GetMapCoordinates(distant).Position;
            verbs.ExecuteVerb(gestures.Single(verb => verb.Text == nod), user, distant);
            Assert.That(transforms.GetWorldRotation(user).EqualsApprox(Angle.FromWorldVec(targetPosition - userPosition)));
            Assert.That(transforms.GetWorldRotation(distant).EqualsApprox(targetRotation));
        });
    }
}
