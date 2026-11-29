using System.Numerics;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Client.Weapons.Melee;

public sealed class MeleeAttackSectorOverlay(
    IEntityManager entities,
    SharedTransformSystem transform,
    IGameTiming timing) : Overlay
{
    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(0.26);
    private static readonly Color AttackColor = Color.FromHex("#e7ac9e");
    private const int ArcSegments = 24;

    private readonly List<Sector> _sectors = [];
    private readonly Vector2[] _points = new Vector2[ArcSegments + 2];

    private readonly record struct Sector(EntityCoordinates Origin, Vector2 Reach, Angle Width, TimeSpan Start);

    public void Add(EntityCoordinates origin, Vector2 reach, Angle width)
        => _sectors.Add(new Sector(origin, reach, width, timing.RealTime));

    public void RemoveExpired()
    {
        if (_sectors.Count == 0)
            return;

        var now = timing.RealTime;
        _sectors.RemoveAll(sector => now >= sector.Start + Duration);
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args) => _sectors.Count > 0;

    protected override void Draw(in OverlayDrawArgs args)
    {
        var now = timing.RealTime;
        Span<Vector2> points = _points;
        foreach (var sector in _sectors)
        {
            if (!sector.Origin.IsValid(entities))
                continue;

            var center = transform.ToMapCoordinates(sector.Origin);
            if (center.MapId != args.MapId)
                continue;

            var opacity = (float) Math.Clamp(1d - (now - sector.Start) / Duration, 0d, 1d);
            var reach = transform.GetWorldRotation(sector.Origin.EntityId).RotateVec(sector.Reach);
            points[0] = center.Position;
            for (var i = 0; i <= ArcSegments; i++)
            {
                var angle = new Angle(sector.Width.Theta * (i / (double) ArcSegments - 0.5));
                points[i + 1] = center.Position + angle.RotateVec(reach);
            }

            args.WorldHandle.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, points, AttackColor.WithAlpha(0.14f * opacity));
            args.WorldHandle.DrawPrimitives(DrawPrimitiveTopology.LineStrip, points[1..], AttackColor.WithAlpha(0.85f * opacity));
            var edge = AttackColor.WithAlpha(0.35f * opacity);
            args.WorldHandle.DrawLine(points[0], points[1], edge);
            args.WorldHandle.DrawLine(points[0], points[^1], edge);
        }
    }
}
