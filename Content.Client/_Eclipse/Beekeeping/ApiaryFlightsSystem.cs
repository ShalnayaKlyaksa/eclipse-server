using System.Numerics;
using Content.Shared._Eclipse.Beekeeping;
using Content.Shared.CCVar;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Client._Eclipse.Beekeeping;

public sealed class ApiaryFlightsSystem : EntitySystem
{
    [Dependency] private readonly IConfigurationManager _config = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IOverlayManager _overlays = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SpriteSystem _sprites = default!;

    private static readonly SpriteSpecifier Bee = new SpriteSpecifier.Rsi(new ResPath("Mobs/Animals/bee.rsi"), "0");
    private readonly Dictionary<string, Color> _colors = new();
    private FlightOverlay _overlay = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlay = new FlightOverlay(this);
        _overlays.AddOverlay(_overlay);
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay(_overlay);
        base.Shutdown();
    }

    private Color GetColor(string species)
    {
        if (_colors.TryGetValue(species, out var color))
            return color;

        color = _prototypes.TryIndex<EntityPrototype>($"EclipseBee{species}Princess", out var specimen)
            && specimen.TryGetComponent<SpriteComponent>(out var sprite, EntityManager.ComponentFactory)
            ? sprite.Color
            : Color.White;
        _colors.Add(species, color);
        return color;
    }

    private void Draw(in OverlayDrawArgs args)
    {
        var now = _timing.CurTime;
        var reduced = _config.GetCVar(CCVars.ReducedMotion);
        var query = EntityQueryEnumerator<ApiaryFlightsComponent, TransformComponent>();
        var handle = args.WorldHandle;
        var bounds = args.WorldAABB;
        Texture? texture = null;
        var remaining = 120;
        while (query.MoveNext(out _, out var flights, out var hive))
        {
            if ((flights.Routes.Length == 0 && !flights.Defense.HasValue) || hive.MapID != args.MapId)
                continue;

            var origin = _transform.GetWorldPosition(hive);
            if ((origin - bounds.ClosestPoint(origin)).LengthSquared() > 36)
                continue;

            var color = GetColor(flights.Species);
            if (flights.Defense is { } defense && TryGetEntity(defense.Target, out var offender)
                && TryComp<TransformComponent>(offender, out var offenderXform) && offenderXform.MapID == hive.MapID)
            {
                const int workers = 8;
                var age = (float) (now - defense.Departure).TotalSeconds;
                var target = _transform.GetWorldPosition(offenderXform) + new Vector2(0, 0.2f);
                for (var worker = 0; worker < workers; worker++)
                {
                    var elapsed = age - worker * 0.025f;
                    if (elapsed < 0)
                        continue;

                    var approach = Math.Clamp(elapsed / 0.45f, 0, 1);
                    var angle = MathF.Tau * worker / workers + (reduced ? 0 : elapsed * 10);
                    var radius = 0.24f + worker % 3 * 0.09f;
                    if (!reduced)
                        radius *= 0.8f + MathF.Sin(elapsed * 16 + worker) * 0.2f;
                    var offset = new Vector2(MathF.Cos(angle), MathF.Sin(angle) * 0.75f) * radius;
                    if (!DrawBee(Vector2.Lerp(origin, target + offset, approach), color))
                        return;
                }
                continue;
            }

            if (!hive.Anchored)
                continue;

            foreach (var flight in flights.Routes)
            {
                var age = (float) (now - flight.Departure).TotalSeconds;
                var returnStart = flight.TravelSeconds + ApiaryFlightsComponent.FlowerSeconds;
                if (age < 0 || age >= returnStart + flight.TravelSeconds
                    || !TryGetEntity(flight.Bed, out var bed) || !TryComp<TransformComponent>(bed, out var bedXform)
                    || !bedXform.Anchored || bedXform.GridUid != hive.GridUid)
                    continue;

                var target = _transform.GetWorldPosition(bedXform);
                var path = target - origin;
                if (path.LengthSquared() < 0.01f)
                    continue;

                var along = age < flight.TravelSeconds
                    ? age / flight.TravelSeconds
                    : 1 - MathF.Max(0, age - returnStart) / flight.TravelSeconds;
                var side = Vector2.Normalize(new Vector2(-path.Y, path.X));
                var spread = MathF.Min(1, along * 5);
                var center = Vector2.Lerp(origin, target, along);
                for (var worker = -1; worker <= 1; worker++)
                {
                    var sway = reduced ? 0 : MathF.Sin(age * 13 + worker * 2.1f) * 0.06f;
                    var offset = side * ((worker * 0.14f + sway) * spread)
                        + new Vector2(0, (0.12f + worker * 0.04f) * spread);
                    if (!DrawBee(center + offset, color))
                        return;
                }
            }
        }

        bool DrawBee(Vector2 position, Color color)
        {
            if (!bounds.Contains(position))
                return true;

            texture ??= _sprites.GetFrame(Bee, reduced ? TimeSpan.Zero : now);
            handle.DrawTextureRect(texture, Box2.CenteredAround(position, new Vector2(1.65f)), color);
            return --remaining > 0;
        }
    }

    private sealed class FlightOverlay(ApiaryFlightsSystem system) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

        protected override void Draw(in OverlayDrawArgs args) => system.Draw(args);
    }
}
