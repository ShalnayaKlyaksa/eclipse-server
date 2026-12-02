using System.Numerics;
using Content.Shared._Eclipse.Industrial;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Content.Shared.Construction.Components;
using Content.Shared.Database;
using Content.Shared.RCD.Components;
using Content.Shared.Verbs;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Shared.RCD.Systems;

public sealed partial class RCDSystem
{
    [Dependency] private readonly SharedAtmosPipeLayersSystem _atmosPipeLayers = default!;

    public static readonly Vector2 PipeLayerGuideOffset = new(0.21875f, 0.21875f);
    private const float PipeLayerCenterRadius = 0.25f;

    private void OnGetPipeLayerVerb(Entity<RCDComponent> ent, ref GetVerbsEvent<UtilityVerb> args)
    {
        if (!ent.Comp.IsPipingDevice || !args.CanAccess || !args.CanInteract)
            return;

        var user = args.User;
        args.Verbs.Add(new UtilityVerb
        {
            Text = Loc.GetString("factory-rcd-switch-layer"),
            Icon = new SpriteSpecifier.Texture(new ResPath("/Textures/Interface/VerbIcons/settings.svg.192dpi.png")),
            Impact = LogImpact.Low,
            Act = () =>
            {
                ent.Comp.PipeLayerMode = ent.Comp.PipeLayerMode switch
                {
                    RcdPipeLayerMode.Free => RcdPipeLayerMode.Primary,
                    RcdPipeLayerMode.Primary => RcdPipeLayerMode.Secondary,
                    RcdPipeLayerMode.Secondary => RcdPipeLayerMode.Tertiary,
                    _ => RcdPipeLayerMode.Free,
                };
                Dirty(ent);
                var name = GetPipeLayerModeName(ent.Comp.PipeLayerMode);
                _popup.PopupEntity(Loc.GetString("factory-rcd-layer-changed", ("layer", name)), ent, user);
            },
        });
    }

    private string GetPipeLayerModeName(RcdPipeLayerMode mode)
    {
        return Loc.GetString(mode switch
        {
            RcdPipeLayerMode.Primary => "factory-rcd-layer-primary",
            RcdPipeLayerMode.Secondary => "factory-rcd-layer-secondary",
            RcdPipeLayerMode.Tertiary => "factory-rcd-layer-tertiary",
            _ => "factory-rcd-layer-free",
        });
    }

    public bool SupportsPipeLayers(RCDPrototype recipe)
    {
        return recipe.Prototype != null && _protoManager.TryIndex<EntityPrototype>(recipe.Prototype, out var prototype) &&
            (prototype.TryGetComponent<ItemPipeLayersComponent>(out _, EntityManager.ComponentFactory) ||
             prototype.TryGetComponent<AtmosPipeLayersComponent>(out var layers, EntityManager.ComponentFactory) &&
             _atmosPipeLayers.TryGetAlternativePrototype(layers, AtmosPipeLayer.Secondary, out _));
    }

    public AtmosPipeLayer GetPipeLayer(RCDComponent device, EntityUid grid, MapGridComponent mapGrid, Vector2i tile, EntityCoordinates pointer)
    {
        if (!device.IsPipingDevice)
            return AtmosPipeLayer.Primary;

        var local = _transform.WithEntityId(pointer, grid).Position;
        var offset = (local - _mapSystem.GridTileToLocal(grid, mapGrid, tile).Position) / mapGrid.TileSize;
        return device.PipeLayerMode switch
        {
            RcdPipeLayerMode.Primary => AtmosPipeLayer.Primary,
            RcdPipeLayerMode.Secondary => AtmosPipeLayer.Secondary,
            RcdPipeLayerMode.Tertiary => AtmosPipeLayer.Tertiary,
            _ when offset.LengthSquared() <= PipeLayerCenterRadius * PipeLayerCenterRadius => AtmosPipeLayer.Primary,
            _ => Vector2.Dot(offset, PipeLayerGuideOffset) >= 0 ? AtmosPipeLayer.Secondary : AtmosPipeLayer.Tertiary,
        };
    }

    public string? GetConstructionPrototype(RCDPrototype recipe, AtmosPipeLayer layer)
    {
        if (layer != AtmosPipeLayer.Primary && recipe.Prototype != null &&
            _protoManager.TryIndex<EntityPrototype>(recipe.Prototype, out var prototype) &&
            prototype.TryGetComponent<AtmosPipeLayersComponent>(out var layers, EntityManager.ComponentFactory) &&
            _atmosPipeLayers.TryGetAlternativePrototype(layers, layer, out var alternative))
        {
            return alternative.Id;
        }

        return recipe.Prototype;
    }

    private bool IsOnItemPipeLayer(EntityUid uid, AtmosPipeLayer layer)
    {
        return !HasComp<ItemPipeComponent>(uid) || (int) ItemPipeConnectionHelper.GetLayer(uid, EntityManager) == (int) layer;
    }

    private bool IsPipingLocationValid(string? id, AtmosPipeLayer layer, EntityUid gridUid, MapGridComponent grid, TileRef tile, Vector2i position)
    {
        if (id == null || !_protoManager.TryIndex<EntityPrototype>(id, out var prototype) || !_turf.GetContentTileDefinition(tile).Sturdy)
            return false;

        var itemPipe = prototype.TryGetComponent<ItemPipeComponent>(out _, EntityManager.ComponentFactory);
        var liquidPipe = prototype.TryGetComponent<LiquidPipeComponent>(out _, EntityManager.ComponentFactory);
        if (!itemPipe && !liquidPipe)
            return true;

        var occupants = _mapSystem.GetAnchoredEntitiesEnumerator(gridUid, grid, position);
        while (occupants.MoveNext(out var occupant) && occupant is { } anchored)
        {
            if (itemPipe && (!HasComp<ItemPipeComponent>(anchored) || IsOnItemPipeLayer(anchored, layer)))
                return false;

            if (liquidPipe && HasComp<LiquidPipeComponent>(anchored))
                return false;
        }

        return true;
    }

    private bool TryBuildPiping(EntityUid tool, RCDPrototype recipe, AtmosPipeLayer layer, Direction direction, EntityCoordinates coordinates, Vector2i position, EntityUid grid, EntityUid user)
    {
        var id = GetConstructionPrototype(recipe, layer);
        var rotation = recipe.Rotation == RcdRotation.User ? direction.ToAngle() : Angle.Zero;
        var built = EntityManager.CreateEntityUninitialized(id, coordinates, rotation: rotation);
        var shouldAnchor = Transform(built).Anchored;
        if (TryComp<ItemPipeLayersComponent>(built, out var layers))
            layers.CurrentPipeLayer = (ItemPipeLayer) layer;

        EntityManager.InitializeAndStartEntity(built, _transform.GetMapId(coordinates));
        if (shouldAnchor)
        {
            var attempt = new AnchorAttemptEvent(user, tool);
            RaiseLocalEvent(built, attempt);
            if (attempt.Cancelled || !Transform(built).Anchored)
            {
                Del(built);
                return false;
            }
        }

        _adminLogger.Add(LogType.RCD, LogImpact.High, $"{ToPrettyString(user):user} used RCD to spawn {ToPrettyString(built)} at {position} on grid {grid}");
        return true;
    }
}
