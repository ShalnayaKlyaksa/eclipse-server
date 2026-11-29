using Content.Server.Objectives.Components;
using Content.Shared.Devour.Components;
using Content.Shared.Humanoid;
using Content.Shared.Mind;
using Content.Shared.Objectives.Components;
using Content.Shared.Roles.Jobs;
using Robust.Shared.Containers;

namespace Content.Server.Objectives.Systems;

public sealed partial class DragonDevourConditionSystem : EntitySystem
{
    [Dependency] private SharedMindSystem _mind = default!;
    [Dependency] private SharedJobSystem _jobs = default!;
    [Dependency] private NumberObjectiveSystem _number = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DevourerComponent, EntInsertedIntoContainerMessage>(OnSwallowed);
        SubscribeLocalEvent<DragonDevourConditionComponent, ObjectiveGetProgressEvent>(OnGetProgress);
    }

    private void OnSwallowed(Entity<DevourerComponent> ent, ref EntInsertedIntoContainerMessage args)
    {
        if (args.Container.ID != DevourerComponent.StomachContainerId
            || !_mind.TryGetMind(ent, out _, out var dragonMind)
            || !HasComp<HumanoidProfileComponent>(args.Entity)
            || !_mind.TryGetMind(args.Entity, out var preyMind, out _)
            || !_jobs.MindTryGetJob(preyMind, out _))
            return;

        foreach (var objective in dragonMind.Objectives)
        {
            if (TryComp<DragonDevourConditionComponent>(objective, out var condition))
                condition.DevouredMinds.Add(preyMind);
        }
    }

    private void OnGetProgress(Entity<DragonDevourConditionComponent> ent, ref ObjectiveGetProgressEvent args)
    {
        var target = _number.GetTarget(ent);
        args.Progress = target <= 0 ? 1f : Math.Min(1f, (float) ent.Comp.DevouredMinds.Count / target);
    }
}
