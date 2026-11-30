using Content.Server.Administration.Managers;
using Content.Server.Chat.Systems;
using Content.Server.Communications;
using Content.Server.Ghost.Roles.Components;
using Content.Server.Humanoid.Systems;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.Station.Systems;
using Content.Shared._Eclipse.ImperialResponse;
using Content.Shared.Administration;
using Content.Shared.Database;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Server.GameObjects;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Eclipse.ImperialResponse;

public sealed partial class ImperialDispatchSystem : EntitySystem
{
    [Dependency] private readonly IAdminManager _admins = default!;
    [Dependency] private ChatSystem _chat = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private MetaDataSystem _metadata = default!;
    [Dependency] private RandomHumanoidSystem _humanoids = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly IPrototypeManager _prototypes = default!;
    [Dependency] private ShuttleSystem _shuttles = default!;
    [Dependency] private StationSystem _station = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<CommunicationsConsoleComponent, GetVerbsEvent<Verb>>(AddDeploymentVerbs);
    }

    private void AddDeploymentVerbs(Entity<CommunicationsConsoleComponent> console, ref GetVerbsEvent<Verb> ev)
    {
        var user = ev.User;
        if (!TryComp<ActorComponent>(user, out var actor) ||
            !_admins.HasAdminFlag(actor.PlayerSession, AdminFlags.Fun) ||
            _station.GetOwningStation(console.Owner) is not { } station)
            return;

        foreach (var detachment in _prototypes.EnumeratePrototypes<ImperialDetachmentPrototype>())
        {
            ev.Verbs.Add(new Verb
            {
                Text = Loc.GetString("imperial-response-deploy-verb", ("unit", Loc.GetString(detachment.Name))),
                Category = VerbCategory.Admin,
                Icon = detachment.Icon,
                Impact = LogImpact.High,
                Act = () =>
                {
                    if (_admins.HasAdminFlag(actor.PlayerSession, AdminFlags.Fun) && !TryDeploy(detachment, station, out _))
                        _popup.PopupEntity(Loc.GetString("cmd-imperialdispatch-failed"), user, user);
                },
            });
        }
    }

    public bool TryDeploy(ImperialDetachmentPrototype detachment, EntityUid station, out EntityUid shuttle)
    {
        shuttle = EntityUid.Invalid;
        if (_station.GetLargestGrid(station) is not { } target)
            return false;

        EntityUid? loadedShuttle = null;
        _maps.CreateMap(out var staging);
        try
        {
            if (!_loader.TryLoadGrid(staging, detachment.Shuttle, out var grid) ||
                !TryComp<ShuttleComponent>(grid.Value.Owner, out var shuttleComp))
                return false;

            var uid = grid.Value.Owner;
            loadedShuttle = uid;
            _shuttles.TryFTLDock(uid, shuttleComp, target);
            if (Transform(uid).MapID == staging)
                return false;

            var consoles = EntityQueryEnumerator<ZeroShiftConsoleComponent, TransformComponent>();
            while (consoles.MoveNext(out _, out var console, out var xform))
            {
                if (xform.GridUid == uid)
                    console.StationGrid = target;
            }

            foreach (var member in detachment.Members)
            {
                var coords = new EntityCoordinates(uid, member.Position);
                var name = Loc.GetString(member.Name);
                var operative = _humanoids.SpawnRandomHumanoid(member.Settings.Id, coords, name);
                _metadata.SetEntityName(operative, name);
                if (TryComp<GhostRoleComponent>(operative, out var role))
                    role.RoleName = member.Name;
            }

            shuttle = uid;
            if (detachment.Announcement is { } announcement)
                _chat.DispatchStationAnnouncement(station, Loc.GetString(announcement));

            return true;
        }
        finally
        {
            if (shuttle == EntityUid.Invalid)
                QueueDel(loadedShuttle);

            _maps.DeleteMap(staging);
        }
    }
}
