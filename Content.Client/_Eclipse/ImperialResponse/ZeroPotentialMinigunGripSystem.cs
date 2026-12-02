using System.Numerics;
using Content.Shared.Hands;
using Content.Shared.Hands.Components;
using Content.Shared.Humanoid;
using Content.Shared.Inventory.Events;
using Content.Shared.Item;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Serialization.TypeSerializers.Implementations;
using Robust.Shared.Utility;

namespace Content.Client._Eclipse.ImperialResponse;

/// <summary>Draws the minigun behind the north-facing holder and poses the supporting arm in side views.</summary>
public sealed partial class ZeroPotentialMinigunGripSystem : EntitySystem
{
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private IUserInterfaceManager _ui = default!;

    private const string Minigun = "WeaponMinigunZeroPotential";
    private static readonly ResPath MinigunRsi = new("_Eclipse/Objects/ImperialResponse/zero_potential_minigun.rsi");
    private static readonly Vector2i BodySize = new(32, 32);
    // Inside edges of the near arm, from shoulder to fingertips in the east-facing body frame.
    private static readonly (int Left, int Right)[] ArmRows =
        [(14, 15), (12, 15), (11, 15), (11, 15), (11, 15), (12, 15), (12, 15), (12, 15), (13, 14)];

    private readonly Dictionary<EntityUid, Grip> _grips = new();
    private GripDrawControl _control = default!;
    private IRenderTexture? _body;

    public override void Initialize()
    {
        SubscribeLocalEvent<ItemComponent, HeldVisualsUpdatedEvent>(OnHeldVisuals);
        SubscribeLocalEvent<ItemComponent, ComponentShutdown>(OnItemShutdown);
        SubscribeLocalEvent<HumanoidProfileComponent, DidEquipEvent>(OnEquipped);
        SubscribeLocalEvent<HumanoidProfileComponent, DidUnequipEvent>(OnUnequipped);
        SubscribeLocalEvent<HumanoidProfileComponent, VisualsChangedEvent>(OnEquipmentVisualsChanged);
        SubscribeLocalEvent<HumanoidProfileComponent, AppearanceChangeEvent>(OnAppearanceChanged);

        _control = new GripDrawControl(this);
        _ui.RootControl.AddChild(_control);
    }

    public override void Shutdown()
    {
        _ui.RootControl.RemoveChild(_control);
        foreach (var item in _grips.Keys)
            Release(item);
        _body?.Dispose();
    }

    private void OnHeldVisuals(EntityUid item, ItemComponent component, HeldVisualsUpdatedEvent args)
    {
        if (MetaData(item).EntityPrototype?.ID != Minigun)
            return;

        Release(item);
        if (args.RevealedLayers.Count == 0 ||
            !TryComp(args.User, out SpriteComponent? sprite))
            return;

        var side = args.RevealedLayers.Contains("inhand-left") ? "left" : "right";
        Entity<SpriteComponent> holder = (args.User, sprite);
        var rearKey = $"zero-potential-minigun-rear-{side}";
        var rear = _sprites.AddRsiLayer(holder.AsNullable(), $"inhand-rear-{side}", MinigunRsi, index: 0);
        _sprites.LayerMapSet(holder.AsNullable(), rearKey, rear);
        args.RevealedLayers.Add(rearKey);

        string? armKey = null;
        if (HasComp<HumanoidProfileComponent>(args.User))
        {
            armKey = $"zero-potential-support-arm-{side}";
            args.RevealedLayers.Add(armKey);
            var index = _sprites.LayerMapReserve(holder.AsNullable(), armKey);
            _sprites.LayerSetTexture(holder.AsNullable(), index, Texture.Transparent);
        }

        _grips.Add(item, new Grip(args.User, rearKey, armKey));
    }

    private void OnItemShutdown(EntityUid item, ItemComponent component, ComponentShutdown args) => Release(item);

    private void Release(EntityUid item)
    {
        if (!_grips.Remove(item, out var grip))
            return;

        if (TryComp(grip.Holder, out SpriteComponent? sprite))
        {
            _sprites.RemoveLayer((grip.Holder, sprite), grip.RearLayerKey, false);
            if (grip.ArmLayerKey != null)
                _sprites.RemoveLayer((grip.Holder, sprite), grip.ArmLayerKey, false);
        }

        grip.Dispose();
    }

    private void OnEquipped(EntityUid uid, HumanoidProfileComponent component, DidEquipEvent args) => Invalidate(uid);

    private void OnUnequipped(EntityUid uid, HumanoidProfileComponent component, DidUnequipEvent args) => Invalidate(uid);

    private void OnEquipmentVisualsChanged(EntityUid uid, HumanoidProfileComponent component, VisualsChangedEvent args) => Invalidate(uid);

    private void OnAppearanceChanged(EntityUid uid, HumanoidProfileComponent component, ref AppearanceChangeEvent args) => Invalidate(uid);

    private void Invalidate(EntityUid holder)
    {
        foreach (var grip in _grips.Values)
        {
            if (grip.Holder == holder)
                grip.Dirty = true;
        }
    }

    private void DrawPending(DrawingHandleScreen handle)
    {
        foreach (var (item, grip) in _grips)
        {
            if (!TryComp(grip.Holder, out SpriteComponent? sprite) ||
                !TryComp(grip.Holder, out HandsComponent? hands) ||
                !_sprites.LayerExists((grip.Holder, sprite), grip.RearLayerKey))
            {
                Release(item);
                continue;
            }

            if (!grip.Dirty || grip.ArmLayerKey == null)
                continue;

            if (!_sprites.LayerMapTryGet((grip.Holder, sprite), grip.ArmLayerKey, out var index, false))
            {
                Release(item);
                continue;
            }

            grip.Dirty = false;
            var holder = (grip.Holder, sprite);
            DrawGrip(handle, holder, hands, grip);
            _sprites.LayerSetRsi(holder, index, grip.Rsi, "inhand-right");
        }
    }

    private void DrawGrip(DrawingHandleScreen handle, Entity<SpriteComponent> holder, HandsComponent hands, Grip grip)
    {
        _body ??= _clyde.CreateRenderTarget(BodySize,
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb, hasDepthStencil: true),
            name: "Minigun grip body");
        // Load a private copy so only this holder's directional textures are replaced.
        if (grip.Rsi == null)
        {
            var resource = new RSIResource();
            resource.Load(IoCManager.Instance!, SpriteSpecifierSerializer.TextureRoot / MinigunRsi);
            var rsi = resource.RSI;
            grip.Rsi = rsi;
            grip.East = _clyde.CreateRenderTarget(rsi.Size, RenderTargetColorFormat.Rgba8Srgb, name: "Minigun grip east");
            grip.West = _clyde.CreateRenderTarget(rsi.Size, RenderTargetColorFormat.Rgba8Srgb, name: "Minigun grip west");
            var frames = rsi["inhand-right"].Icons;
            frames[(int) RsiDirection.South][0] = Texture.Transparent;
            frames[(int) RsiDirection.North][0] = Texture.Transparent;
            frames[(int) RsiDirection.East][0] = grip.East.Texture;
            frames[(int) RsiDirection.West][0] = grip.West.Texture;
        }

        // Preserve the actual skin, markings and clothing. Only held items are hidden during the capture.
        var hidden = new List<int>();
        foreach (var keys in hands.RevealedLayers.Values)
        {
            foreach (var key in keys)
            {
                if (!_sprites.LayerMapTryGet(holder.AsNullable(), key, out var index, false) || !holder.Comp[index].Visible)
                    continue;

                _sprites.LayerSetVisible(holder.AsNullable(), index, false);
                hidden.Add(index);
            }
        }

        var transform = handle.GetTransform();
        var shader = handle.GetShader();
        var color = holder.Comp.Color;
        try
        {
            // The final sprite applies its overall tint to the pasted arm.
            _sprites.SetColor(holder.AsNullable(), Color.White);
            handle.SetTransform(Matrix3x2.Identity);
            handle.UseShader(null);
            DrawSide(handle, holder, Direction.East, grip.East!, false);
            DrawSide(handle, holder, Direction.West, grip.West!, true);
        }
        finally
        {
            _sprites.SetColor(holder.AsNullable(), color);
            handle.SetTransform(transform);
            handle.UseShader(shader);
            foreach (var index in hidden)
                _sprites.LayerSetVisible(holder.AsNullable(), index, true);
        }
    }

    private void DrawSide(DrawingHandleScreen handle, Entity<SpriteComponent> holder, Direction direction, IRenderTexture target, bool mirror)
    {
        var body = _body!;
        // The crop is in the body's native frame. The final overlay follows the wearer's scale and offset.
        var scale = Vector2.One / holder.Comp.Scale;
        var offset = holder.Comp.Offset * scale * EyeManager.PixelsPerMeter;
        var center = (Vector2) (BodySize / 2) + new Vector2(-offset.X, offset.Y);
        handle.RenderInRenderTarget(body, () =>
        {
            handle.DrawEntity(holder, center, scale, Angle.Zero, overrideDirection: direction);
        }, Color.Transparent);

        handle.RenderInRenderTarget(target, () =>
        {
            handle.UseShader(null);
            // Rotate the narrow crop toward the foregrip at native pixel resolution.
            for (var row = 0; row < ArmRows.Length; row++)
            {
                var (left, right) = ArmRows[row];
                for (var column = left; column <= right; column++)
                {
                    var sx = mirror ? BodySize.X - 1 - column : column;
                    var sy = 13 + row;
                    var dx = 34 + row;
                    if (mirror)
                        dx = target.Size.X - 1 - dx;
                    var dy = 14 + row / 2 + 15 - column;
                    handle.DrawTextureRectRegion(body.Texture, new UIBox2(dx, dy, dx + 1, dy + 1),
                        new UIBox2(sx, sy, sx + 1, sy + 1));
                }
            }
        }, Color.Transparent);
    }

    private sealed class Grip(EntityUid holder, string rearLayerKey, string? armLayerKey) : IDisposable
    {
        public readonly EntityUid Holder = holder;
        public readonly string RearLayerKey = rearLayerKey;
        public readonly string? ArmLayerKey = armLayerKey;
        public bool Dirty = true;
        public RSI? Rsi;
        public IRenderTexture? East;
        public IRenderTexture? West;

        public void Dispose()
        {
            East?.Dispose();
            West?.Dispose();
        }
    }

    private sealed class GripDrawControl(ZeroPotentialMinigunGripSystem system) : Control
    {
        protected override void Draw(DrawingHandleScreen handle) => system.DrawPending(handle);
    }
}
