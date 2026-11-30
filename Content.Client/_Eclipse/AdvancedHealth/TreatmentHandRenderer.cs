using System.Numerics;
using Content.Shared.Humanoid;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;

namespace Content.Client._Eclipse.AdvancedHealth;

internal enum TreatmentHandPose
{
    Open,
    Grip,
    Press,
}

internal sealed class TreatmentHandRenderer
{
    private readonly Texture _open;
    private readonly Texture _grip;
    private readonly Texture _press;

    public TreatmentHandRenderer()
    {
        const string directory = "/Textures/_Eclipse/Interface/AdvancedHealth/Treatment";
        var operatorEntity = IoCManager.Resolve<IPlayerManager>().LocalEntity;
        var entities = IoCManager.Resolve<IEntityManager>();
        var furred = entities.TryGetComponent<HumanoidProfileComponent>(operatorEntity, out var profile)
            && profile.Species.Id is "Therian" or "TherianCanine" or "TherianSmall" or "Molei" or "Avian" or "Harpy";
        var suffix = furred ? "-furred" : string.Empty;
        var cache = IoCManager.Resolve<IResourceCache>();
        _open = cache.GetResource<TextureResource>($"{directory}/hand-open{suffix}.png").Texture;
        _grip = cache.GetResource<TextureResource>($"{directory}/hand-grip{suffix}.png").Texture;
        _press = cache.GetResource<TextureResource>($"{directory}/hand-cpr{suffix}.png").Texture;
    }

    public void Draw(DrawingHandleScreen handle, Vector2 contact, TreatmentHandPose pose,
        float scale = 1.67f, float rotation = 0f, bool mirror = false, Color? modulate = null)
    {
        // Anchor each pose at its contact point so rotation and mirroring keep it on the target.
        var (texture, anchor) = pose switch
        {
            TreatmentHandPose.Grip => (_grip, new Vector2(32, 14)),
            TreatmentHandPose.Press => (_press, new Vector2(32, 45)),
            _ => (_open, new Vector2(31, 7)),
        };
        var previous = handle.GetTransform();
        handle.SetTransform(Matrix3x2.CreateScale(mirror ? -scale : scale, scale)
            * Matrix3x2.CreateRotation(rotation) * Matrix3x2.CreateTranslation(contact) * previous);
        try
        {
            handle.DrawTexture(texture, -anchor, modulate);
        }
        finally
        {
            handle.SetTransform(previous);
        }
    }
}
