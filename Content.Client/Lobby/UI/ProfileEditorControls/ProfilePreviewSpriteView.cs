using System.Numerics;
using Content.Client.Clickable;
using Content.Shared.Humanoid;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;
using Robust.Client.Utility;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Client.Lobby.UI.ProfileEditorControls;

public sealed partial class ProfilePreviewSpriteView : SpriteView
{
    public enum FramingMode
    {
        Default,
        Front,
        Rotating,
    }

    private static readonly Direction[] CardinalDirections =
        [Direction.South, Direction.North, Direction.East, Direction.West];

    [Dependency] private readonly IClickMapManager _clickMap = default!;
    [Dependency] private readonly IPrototypeManager _prototypeManager = default!;
    [Dependency] private readonly ISharedPlayerManager _playerManager = default!;

    private bool _isShadowkin;
    private Vector2 _framedSize;

    private bool UsesCustomFraming => _isShadowkin && Framing != FramingMode.Default;

    public FramingMode Framing { get; set; }

    /// <summary>
    /// Entity used for the profile editor preview
    /// </summary>
    public EntityUid PreviewDummy;

    public ProfilePreviewSpriteView()
    {
        IoCManager.InjectDependencies(this);
    }

    /// <summary>
    /// Reloads the entire dummy entity for preview.
    /// </summary>
    /// <remarks>
    /// This is expensive so not recommended to run if you have a slider.
    /// </remarks>
    public void LoadPreview(HumanoidCharacterProfile profile, JobPrototype? jobOverride = null, bool showClothes = true, bool showUnderwear = true)
    {
        EntMan.DeleteEntity(PreviewDummy);
        PreviewDummy = EntityUid.Invalid;

        LoadHumanoidEntity(profile, jobOverride, showClothes, showUnderwear);

        _isShadowkin = profile.Species == "Shadowkin" && EntMan.HasComponent<HumanoidProfileComponent>(PreviewDummy);
        SetEntity(PreviewDummy);
        SetName(profile.Name);
    }

    /// <summary>
    /// Sets the preview entity's name without reloading anything else.
    /// </summary>
    public void SetName(string newName)
    {
        EntMan.System<MetaDataSystem>().SetEntityName(PreviewDummy, newName);
    }

    /// <summary>
    /// A slim reload that only updates the entity itself and not any of the job entities, etc.
    /// </summary>
    public void ReloadProfilePreview(HumanoidCharacterProfile profile)
    {
        ReloadHumanoidEntity(profile);
        if (UsesCustomFraming)
            InvalidateMeasure();
    }

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        if (!UsesCustomFraming)
            return base.MeasureOverride(availableSize);

        if (Entity is not { } entity || EntMan.Deleted(entity.Owner))
            return Vector2.Zero;

        var bounds = GetFramedBounds(entity.Comp1);
        if (!SpriteOffset)
            bounds = bounds.Translated(-bounds.Center);

        var scale = Scale * EyeManager.PixelsPerMeter;
        var halfSize = Vector2.Max(-bounds.BottomLeft * scale, bounds.TopRight * scale);
        var size = 2 * Vector2.Max(halfSize, Vector2.Zero);
        if (WorldRotation == null || EyeRotation != Angle.Zero)
        {
            var longestSide = MathF.Max(size.X, size.Y);
            size = new Vector2(MathF.Max(longestSide, (size.X + size.Y) / MathF.Sqrt(2)));
        }

        _framedSize = size;
        return size;
    }

    protected override void Draw(IRenderHandle renderHandle)
    {
        if (!UsesCustomFraming)
        {
            base.Draw(renderHandle);
            return;
        }

        if (Entity is not { } entity || EntMan.Deleted(entity.Owner))
            return;

        var (uid, sprite, transform) = entity;
        SpriteSystem ??= EntMan.System<SpriteSystem>();
        SpriteSystem.ForceUpdate(uid);

        var stretch = Stretch switch
        {
            StretchMode.Fit => MathF.Min(1, MathF.Min(Size.X / _framedSize.X, Size.Y / _framedSize.Y)),
            StretchMode.Fill => MathF.Min(Size.X / _framedSize.X, Size.Y / _framedSize.Y),
            _ => 1f,
        };
        var offset = SpriteOffset
            ? Vector2.Zero
            : -(-EyeRotation).RotateVec(sprite.Offset * Scale) * new Vector2(1, -1) * EyeManager.PixelsPerMeter;
        var position = PixelSize / 2 + offset * stretch * UIScale;
        var scale = Scale * UIScale * stretch;

        var world = renderHandle.DrawingHandleWorld;
        var oldModulate = world.Modulate;
        world.Modulate *= Modulate * ActualModulateSelf;
        renderHandle.DrawEntity(uid, position, scale, WorldRotation, EyeRotation, OverrideDirection, sprite, transform);
        world.Modulate = oldModulate;
    }

    private Box2 GetFramedBounds(SpriteComponent sprite)
    {
        SpriteSystem ??= EntMan.System<SpriteSystem>();
        // Keep a full body frame even when the visible layers occupy fewer pixels.
        var bounds = Box2.CenteredAround(Vector2.Zero, Vector2.One);
        ReadOnlySpan<Direction> directions = Framing == FramingMode.Rotating ? CardinalDirections : [Direction.South];
        foreach (var spriteLayer in sprite.AllLayers)
        {
            if (spriteLayer is not SpriteComponent.Layer layer || !SpriteSystem.IsVisible(layer))
                continue;

            // These previews have no world or eye rotation. Only the displayed RSI direction changes.
            layer.GetLayerDrawMatrix(RsiDirection.South, out var matrix);
            var halfFrame = spriteLayer.PixelSize / 2f;
            var halfFrameInMeters = halfFrame / EyeManager.PixelsPerMeter;
            var frame = new Box2(-halfFrameInMeters, halfFrameInMeters);
            if (layer.ActualRsi is not { } rsi || !rsi.TryGetState(spriteLayer.RsiState, out var state))
            {
                bounds = bounds.Union(matrix.TransformBox(frame));
                continue;
            }

            foreach (var direction in directions)
            {
                var rsiDirection = direction.Convert(state.RsiDirections).OffsetRsiDir(layer.DirOffset);
                var layerBounds = frame;
                if (_clickMap.TryGetRsiBounds(state, rsiDirection, out var visible))
                {
                    if (visible.Size == Vector2i.Zero)
                        continue;

                    var min = new Vector2(visible.Left - halfFrame.X, halfFrame.Y - visible.Bottom);
                    var max = new Vector2(visible.Right - halfFrame.X, halfFrame.Y - visible.Top);
                    layerBounds = new Box2(min / EyeManager.PixelsPerMeter, max / EyeManager.PixelsPerMeter);
                }

                bounds = bounds.Union(matrix.TransformBox(layerBounds));
            }
        }

        // SpriteView draws around the entity origin, so include asymmetric side tails on both sides.
        var halfSize = Vector2.Max(-bounds.BottomLeft, bounds.TopRight);
        return new Box2(-halfSize, halfSize).Scale(sprite.Scale).Translated(sprite.Offset);
    }

    public void ClearPreview()
    {
        EntMan.DeleteEntity(PreviewDummy);
        PreviewDummy = EntityUid.Invalid;
    }

    protected override void ExitedTree()
    {
        base.ExitedTree();
        ClearPreview();
    }
}
