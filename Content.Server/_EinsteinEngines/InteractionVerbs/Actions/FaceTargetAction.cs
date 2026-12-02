using Content.Shared.Interaction;
using Content.Shared.InteractionVerbs;

namespace Content.Server.InteractionVerbs.Actions;

/// <summary>
/// Turns the user toward the recipient of a gesture when the user can turn.
/// </summary>
[Serializable]
public sealed partial class FaceTargetAction : InteractionAction
{
    public override bool CanPerform(InteractionArgs args, InteractionVerbPrototype proto, bool beforeDelay, VerbDependencies deps)
    {
        return true;
    }

    public override bool Perform(InteractionArgs args, InteractionVerbPrototype proto, VerbDependencies deps)
    {
        var target = deps.EntMan.System<SharedTransformSystem>().GetMapCoordinates(args.Target);
        deps.EntMan.System<RotateToFaceSystem>().TryFaceCoordinates(args.User, target.Position);
        return true;
    }
}
