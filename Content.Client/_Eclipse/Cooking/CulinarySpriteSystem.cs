using Content.Shared._Eclipse.Cooking;
using Robust.Client.GameObjects;

namespace Content.Client._Eclipse.Cooking;

public sealed class CulinarySpriteSystem : EntitySystem
{
    private const string CookwareLayer = "culinary-cookware";
    [Dependency] private readonly SpriteSystem _sprites = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<CulinarySpriteComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<CulinarySpriteComponent, AfterAutoHandleStateEvent>(OnState);
    }

    private void OnStartup(Entity<CulinarySpriteComponent> ent, ref ComponentStartup args) => UpdateSprite(ent);
    private void OnState(Entity<CulinarySpriteComponent> ent, ref AfterAutoHandleStateEvent args) => UpdateSprite(ent);

    private void UpdateSprite(Entity<CulinarySpriteComponent> ent)
    {
        if (!TryComp(ent, out SpriteComponent? sprite)) return;
        if (!ent.Comp.Overlay)
        {
            if (ent.Comp.State is {} prepared)
                _sprites.LayerSetSprite((ent, sprite), 0, CulinarySpriteComponent.Sprite(prepared));
            return;
        }

        if (ent.Comp.State is {} cookware)
        {
            var layer = _sprites.LayerMapReserve((ent, sprite), CookwareLayer);
            _sprites.LayerSetSprite((ent, sprite), layer, CulinarySpriteComponent.Sprite(cookware));
            _sprites.LayerSetVisible((ent, sprite), layer, true);
        }
        else if (_sprites.LayerMapTryGet((ent, sprite), CookwareLayer, out var layer, false))
            _sprites.LayerSetVisible((ent, sprite), layer, false);
    }
}
