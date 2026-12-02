using Content.Server.NodeContainer.Nodes;
using Content.Shared.NodeContainer;
using Robust.Shared.Map.Components;

namespace Content.Server.Power.Nodes;

[DataDefinition]
public sealed partial class SmesChargingNode : CableDeviceNode
{
    [DataField]
    public bool Charger;

    // Old maps have a directional connection across the input/output break in the HV cable.
    [DataField]
    public bool LegacyTerminal;

    public override IEnumerable<Node> GetReachableNodes(
        Entity<TransformComponent> xform,
        EntityQuery<NodeContainerComponent> nodeQuery,
        EntityQuery<TransformComponent> xformQuery,
        Entity<MapGridComponent>? grid,
        IEntityManager entMan)
    {
        if (!xform.Comp.Anchored || grid is not { } gridEnt)
            yield break;

        var map = entMan.System<SharedMapSystem>();
        var tile = map.TileIndicesFor(gridEnt, xform.Comp.Coordinates);
        foreach (var (direction, node) in NodeHelpers.GetCardinalNeighborNodes(nodeQuery, gridEnt, tile, map))
        {
            if (node is CableNode && direction == Direction.Invalid)
                yield return node;

            if (direction == Direction.Invalid || node is not SmesChargingNode other || other.Charger == Charger)
                continue;

            var charger = Charger ? this : other;
            if (!charger.LegacyTerminal ||
                (Charger ? direction : direction.GetOpposite()) ==
                xformQuery.GetComponent(charger.Owner).LocalRotation.GetCardinalDir())
                yield return node;
        }
    }
}
