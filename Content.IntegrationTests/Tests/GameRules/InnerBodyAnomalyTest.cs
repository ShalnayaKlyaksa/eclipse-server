using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.Server.Anomaly;
using Content.Server.Mind;
using Content.Shared.Actions;
using Content.Shared.Anomaly.Components;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.GameRules;

public sealed class InnerBodyAnomalyTest : GameTest
{
    [Test]
    public async Task AnomalyCleanupPreservesTheDwarfsOriginalAction()
    {
        var map = await Pair.CreateTestMap();
        EntityUid dwarf = default, brace = default;
        await Server.WaitAssertion(() =>
        {
            dwarf = SEntMan.SpawnEntity("MobDwarf", map.GridCoords);
            var minds = SEntMan.System<MindSystem>();
            minds.TransferTo(minds.CreateMind(null), dwarf);
            brace = FindAction(dwarf, "ActionDwarfBrace");
            SEntMan.SpawnEntity("AnomalyTrapPyroclastic", map.GridCoords);
        });

        await Pair.RunTicksSync(5);
        EntityUid pulse = default;
        await Server.WaitAssertion(() =>
        {
            pulse = FindAction(dwarf, "ActionAnomalyPulse");
            Assert.That(FindAction(dwarf, "ActionDwarfBrace"), Is.EqualTo(brace));
            SEntMan.System<AnomalySystem>().ChangeAnomalyHealth(dwarf, -2);
        });

        await Pair.RunTicksSync(5);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.Deleted(pulse), Is.True);
            Assert.That(SEntMan.HasComponent<InnerBodyAnomalyComponent>(dwarf), Is.False);
            Assert.That(FindAction(dwarf, "ActionDwarfBrace"), Is.EqualTo(brace));
            SEntMan.DeleteEntity(map.MapUid);
        });
    }

    private EntityUid FindAction(EntityUid entity, string prototype)
        => SEntMan.System<SharedActionsSystem>().GetActions(entity)
            .Single(action => SEntMan.GetComponent<MetaDataComponent>(action).EntityPrototype?.ID == prototype);
}
