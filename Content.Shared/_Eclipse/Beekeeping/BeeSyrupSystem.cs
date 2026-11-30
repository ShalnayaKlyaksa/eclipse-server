using System.Linq;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reaction;

namespace Content.Shared._Eclipse.Beekeeping;

public sealed class BeeSyrupSystem : EntitySystem
{
    public const string Reagent = "EclipseBeeSyrup";

    public override void Initialize()
    {
        SubscribeLocalEvent<SolutionComponent, ReactionAttemptEvent>(OnReactionAttempt);
    }

    private void OnReactionAttempt(Entity<SolutionComponent> ent, ref ReactionAttemptEvent args)
    {
        var reaction = args.Reaction;
        if (!reaction.Products.ContainsKey(Reagent))
            return;

        // Preserve other drinks that use sugar or honey and water.
        if (ent.Comp.Solution.Contents.Any(reagent => reagent.Reagent.Prototype != Reagent
            && !reaction.Reactants.ContainsKey(reagent.Reagent.Prototype)))
            args.Cancelled = true;
    }
}
