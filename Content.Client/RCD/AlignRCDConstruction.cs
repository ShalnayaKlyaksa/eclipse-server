using Content.Client.Gameplay;
using Content.Client.Hands.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Interaction;
using Content.Shared.RCD.Components;
using Content.Shared.RCD.Systems;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Placement;
using Robust.Client.Player;
using Robust.Client.State;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Client.RCD;

public sealed class AlignRCDConstruction : PlacementMode
{
    [Dependency] private readonly IEntityManager _entityManager = default!;
    [Dependency] private readonly IMapManager _mapManager = default!;
    private readonly SharedMapSystem _mapSystem;
    private readonly HandsSystem _handsSystem;
    private readonly RCDSystem _rcdSystem;
    private readonly SharedTransformSystem _transformSystem;
    [Dependency] private readonly IPlayerManager _playerManager = default!;
    [Dependency] private readonly IStateManager _stateManager = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;

    private const float SearchBoxSize = 2f;
    private const float PlaceColorBaseAlpha = 0.5f;

    private EntityCoordinates _unalignedMouseCoords = default;
    private bool _showPipeLayerGuides;

    /// <summary>
    /// This placement mode is not on the engine because it is content specific (i.e., for the RCD)
    /// </summary>
    public AlignRCDConstruction(PlacementManager pMan) : base(pMan)
    {
        IoCManager.InjectDependencies(this);
        _mapSystem = _entityManager.System<SharedMapSystem>();
        _handsSystem = _entityManager.System<HandsSystem>();
        _rcdSystem = _entityManager.System<RCDSystem>();
        _transformSystem = _entityManager.System<SharedTransformSystem>();

        ValidPlaceColor = ValidPlaceColor.WithAlpha(PlaceColorBaseAlpha);
    }

    public override void AlignPlacementMode(ScreenCoordinates mouseScreen)
    {
        _showPipeLayerGuides = false;
        _unalignedMouseCoords = ScreenToCursorGrid(mouseScreen);
        MouseCoords = _unalignedMouseCoords.AlignWithClosestGridTile(SearchBoxSize, _entityManager, _mapManager);

        var gridId = _transformSystem.GetGrid(MouseCoords);

        if (!_entityManager.TryGetComponent<MapGridComponent>(gridId, out var mapGrid))
            return;

        CurrentTile = _mapSystem.GetTileRef(gridId.Value, mapGrid, MouseCoords);

        float tileSize = mapGrid.TileSize;
        GridDistancing = tileSize;

        MouseCoords = _mapSystem.GridTileToLocal(gridId.Value, mapGrid, CurrentTile.GridIndices);
        if (!pManager.CurrentPermission!.IsTile)
            MouseCoords = MouseCoords.Offset(pManager.PlacementOffset);

        if (!_entityManager.TryGetComponent<RCDComponent>(pManager.CurrentPermission.MobUid, out var rcd) ||
            !rcd.IsPipingDevice || !_prototypes.TryIndex(rcd.ProtoId, out var recipe) ||
            pManager.CurrentPlacementOverlayEntity is not { } ghost)
            return;

        if (_rcdSystem.SupportsPipeLayers(recipe))
        {
            _showPipeLayerGuides = rcd.PipeLayerMode == RcdPipeLayerMode.Free;
            var layer = _rcdSystem.GetPipeLayer(rcd, gridId.Value, mapGrid, CurrentTile.GridIndices, _unalignedMouseCoords);
            var preview = _rcdSystem.GetConstructionPrototype(recipe, layer);
            if (preview != null && _entityManager.GetComponent<MetaDataComponent>(ghost).EntityPrototype?.ID != preview)
            {
                var previousGhost = ghost;
                ghost = _entityManager.SpawnEntity(preview, MapCoordinates.Nullspace);
                _entityManager.RunMapInit(ghost, _entityManager.GetComponent<MetaDataComponent>(ghost));
                pManager.CurrentPlacementOverlayEntity = ghost;
                _entityManager.DeleteEntity(previousGhost);
            }
        }

        if (_entityManager.TryGetComponent<SpriteComponent>(ghost, out var sprite) && !sprite.Visible)
            _entityManager.System<SpriteSystem>().SetVisible((ghost, sprite), true);
    }

    public override void Render(in OverlayDrawArgs args)
    {
        base.Render(args);

        if (!_showPipeLayerGuides || !_entityManager.TryGetComponent<MapGridComponent>(MouseCoords.EntityId, out var grid))
            return;

        var center = _mapSystem.GridTileToWorld(MouseCoords.EntityId, grid, CurrentTile.GridIndices).Position;
        var offset = _transformSystem.GetWorldRotation(MouseCoords.EntityId).RotateVec(RCDSystem.PipeLayerGuideOffset * grid.TileSize);
        var color = Color.Cyan.WithAlpha(0.65f);
        var radius = 0.075f * grid.TileSize;
        args.WorldHandle.DrawCircle(center, radius, color, false);
        args.WorldHandle.DrawCircle(center + offset, radius, color, false);
        args.WorldHandle.DrawCircle(center - offset, radius, color, false);
    }

    public override bool IsValidPosition(EntityCoordinates position)
    {
        var player = _playerManager.LocalSession?.AttachedEntity;

        // If the destination is out of interaction range, set the placer alpha to zero
        if (!_entityManager.TryGetComponent<TransformComponent>(player, out var xform))
            return false;

        if (!_transformSystem.InRange(xform.Coordinates, position, SharedInteractionSystem.InteractionRange))
        {
            InvalidPlaceColor = InvalidPlaceColor.WithAlpha(0);
            return false;
        }

        // Otherwise restore the alpha value
        else
        {
            InvalidPlaceColor = InvalidPlaceColor.WithAlpha(PlaceColorBaseAlpha);
        }

        // Determine if player is carrying an RCD in their active hand
        if (!_handsSystem.TryGetActiveItem(player.Value, out var heldEntity))
            return false;

        if (!_entityManager.TryGetComponent<RCDComponent>(heldEntity, out var rcd))
            return false;

        var gridUid = _transformSystem.GetGrid(position);
        if (!_entityManager.TryGetComponent<MapGridComponent>(gridUid, out var mapGrid))
            return false;
        var tile = _mapSystem.GetTileRef(gridUid.Value, mapGrid, position);
        var posVector = _mapSystem.TileIndicesFor(gridUid.Value, mapGrid, position);

        // Determine if the user is hovering over a target
        var currentState = _stateManager.CurrentState;

        if (currentState is not GameplayStateBase screen)
            return false;

        var target = screen.GetClickedEntity(_transformSystem.ToMapCoordinates(_unalignedMouseCoords));

        // Determine if the RCD operation is valid or not
        var layer = _rcdSystem.GetPipeLayer(rcd, gridUid.Value, mapGrid, posVector, _unalignedMouseCoords);
        return _rcdSystem.IsRCDOperationStillValid(heldEntity.Value, rcd, gridUid.Value, mapGrid, tile, posVector, target, player.Value, false, layer);
    }
}
