using System.Numerics;
using Content.Shared.Eclipse.Botany;
using Robust.Client.GameObjects;
using Robust.Shared.Utility;

namespace Content.Client.Eclipse.Botany;

public sealed class GardenTrellisVisualizer : VisualizerSystem<GardenTrellisComponent>
{
    private static readonly SpriteSpecifier.Rsi Stake = new(new ResPath("/Textures/Objects/Misc/chopstick.rsi"), "icon");

    protected override void OnAppearanceChange(EntityUid uid, GardenTrellisComponent component, ref AppearanceChangeEvent args)
    {
        if (args.Sprite == null ||
            !AppearanceSystem.TryGetData<int>(uid, GardenTrellisVisuals.Stakes, out var stakes, args.Component))
            return;

        var sprite = (uid, args.Sprite);
        DrawStake(sprite, "garden_stake_left", -0.24f, stakes > 0);
        DrawStake(sprite, "garden_stake_right", 0.24f, stakes > 1);
    }

    private void DrawStake(Entity<SpriteComponent?> sprite, string layer, float x, bool visible)
    {
        if (!SpriteSystem.LayerMapTryGet(sprite, layer, out var index, false))
        {
            if (!visible)
                return;

            index = SpriteSystem.LayerMapReserve(sprite, layer);
            SpriteSystem.LayerSetSprite(sprite, index, Stake);
            SpriteSystem.LayerSetRotation(sprite, index, Angle.FromDegrees(45));
            SpriteSystem.LayerSetOffset(sprite, index, new Vector2(x, 0));
        }

        SpriteSystem.LayerSetVisible(sprite, index, visible);
    }
}
