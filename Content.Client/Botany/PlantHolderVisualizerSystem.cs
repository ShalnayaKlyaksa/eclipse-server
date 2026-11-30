using Content.Client.Botany.Components;
using Content.Shared.Botany;
using Robust.Client.GameObjects;
using Robust.Shared.Utility;

namespace Content.Client.Botany;

public sealed class PlantHolderVisualizerSystem : VisualizerSystem<PlantHolderVisualsComponent>
{
    private static readonly ResPath BedRsi = new("/Textures/_Eclipse/Structures/Botany/bed_conditions.rsi");

    private static readonly (PlantHolderLayers Layer, string State, PlantHolderVisuals Key)[] BedLayers =
    [
        (PlantHolderLayers.MoistSoil, "wet", PlantHolderVisuals.WaterLight),
        (PlantHolderLayers.DrySoil, "dry", PlantHolderVisuals.WaterLight),
        (PlantHolderLayers.Weeds, "weeds", PlantHolderVisuals.Weeds),
        (PlantHolderLayers.LowNutrition, "nutrition", PlantHolderVisuals.NutritionLight),
    ];

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantHolderVisualsComponent, ComponentInit>(OnComponentInit);
    }

    private void OnComponentInit(EntityUid uid, PlantHolderVisualsComponent component, ComponentInit args)
    {
        if (!TryComp<SpriteComponent>(uid, out var sprite))
            return;

        var ent = (uid, sprite);
        if (component.BedSpritePrefix is { } prefix)
        {
            foreach (var (layer, state, _) in BedLayers)
            {
                SpriteSystem.LayerMapReserve(ent, layer);
                SpriteSystem.LayerSetRsi(ent, layer, BedRsi);
                SpriteSystem.LayerSetRsiState(ent, layer, $"{prefix}-{state}");
                SpriteSystem.LayerSetVisible(ent, layer, layer == PlantHolderLayers.MoistSoil);
            }
        }

        SpriteSystem.LayerMapReserve(ent, PlantHolderLayers.Plant);
        SpriteSystem.LayerSetVisible(ent, PlantHolderLayers.Plant, false);
    }

    protected override void OnAppearanceChange(EntityUid uid, PlantHolderVisualsComponent component, ref AppearanceChangeEvent args)
    {
        if (args.Sprite == null)
            return;

        if (component.BedSpritePrefix != null)
        {
            foreach (var (layer, _, key) in BedLayers)
            {
                AppearanceSystem.TryGetData<bool>(uid, key, out var enabled, args.Component);
                SpriteSystem.LayerSetVisible((uid, args.Sprite), layer,
                    layer == PlantHolderLayers.MoistSoil ? !enabled : enabled);
            }
        }

        if (AppearanceSystem.TryGetData<string>(uid, PlantHolderVisuals.PlantRsi, out var rsi, args.Component)
            && AppearanceSystem.TryGetData<string>(uid, PlantHolderVisuals.PlantState, out var state, args.Component))
        {
            var valid = !string.IsNullOrWhiteSpace(state);

            SpriteSystem.LayerSetVisible((uid, args.Sprite), PlantHolderLayers.Plant, valid);

            if (valid)
            {
                SpriteSystem.LayerSetRsi((uid, args.Sprite), PlantHolderLayers.Plant, new ResPath(rsi));
                SpriteSystem.LayerSetRsiState((uid, args.Sprite), PlantHolderLayers.Plant, state);
            }
        }
    }
}

public enum PlantHolderLayers : byte
{
    Plant,
    HealthLight,
    WaterLight,
    NutritionLight,
    AlertLight,
    HarvestLight,
    MoistSoil,
    DrySoil,
    Weeds,
    LowNutrition,
}
