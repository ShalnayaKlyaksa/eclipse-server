using Content.Server._Lavaland.Procedural.Components;
using Content.Server.GameTicking;
using Content.Server.Popups;
using Content.Server.Radio.EntitySystems;
using Content.Shared._Lavaland.Procedural;
using Content.Shared.Mind;
using Content.Shared.Radio;
using Content.Shared.Roles.Jobs;
using Content.Shared.Verbs;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Eclipse.PlanetaryMining;

public sealed class PlanetaryPickupSystem : EntitySystem
{
    private static readonly ProtoId<RadioChannelPrototype> Supply = "Supply";

    [Dependency] private readonly GameTicker _ticker = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedMapSystem _map = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedMindSystem _minds = default!;
    [Dependency] private readonly SharedJobSystem _jobs = default!;
    [Dependency] private readonly RadioSystem _radio = default!;
    [Dependency] private readonly PopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<PlanetaryMiningClaimComponent, GetVerbsEvent<AlternativeVerb>>(OnPickupVerb);
    }

    private void OnPickupVerb(Entity<PlanetaryMiningClaimComponent> claim, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !_minds.TryGetMind(args.User, out var mindId, out var mind) ||
            mind.OwnedEntity != args.User || !_jobs.MindHasJobWithId(mindId, "SalvageSpecialist") ||
            !Transform(claim).Anchored || !HasComp<LavalandMapComponent>(Transform(claim).MapUid))
        {
            return;
        }

        var user = args.User;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("planetary-pickup-request"),
            Disabled = _timing.CurTime < claim.Comp.NextPickupRequest,
            Act = () => RequestPickup(claim, user),
        });
    }

    private void RequestPickup(Entity<PlanetaryMiningClaimComponent> claim, EntityUid user)
    {
        if (_timing.CurTime < claim.Comp.NextPickupRequest || Transform(claim).MapUid is not { } planet ||
            !_map.TryGetMap(_ticker.DefaultMap, out var station))
        {
            return;
        }

        var position = _transform.GetWorldPosition(claim);
        var sector = PlanetSectors.GetSector(position);
        if (!PlanetSectors.IsSelectable(sector))
            return;

        claim.Comp.NextPickupRequest = _timing.CurTime + TimeSpan.FromMinutes(1);
        _radio.SendRadioMessage(claim, Loc.GetString("planetary-pickup-dispatch",
            ("planet", Name(planet)), ("q", sector.X), ("r", sector.Y),
            ("x", (int) MathF.Floor(position.X)), ("y", (int) MathF.Floor(position.Y))), Supply, station.Value);
        _popup.PopupEntity(Loc.GetString("planetary-pickup-sent"), claim, user);
    }
}
