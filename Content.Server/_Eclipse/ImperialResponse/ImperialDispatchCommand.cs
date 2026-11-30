using System.Linq;
using Content.Server.Administration;
using Content.Server.Station.Systems;
using Content.Shared._Eclipse.ImperialResponse;
using Content.Shared.Administration;
using JetBrains.Annotations;
using Robust.Shared.Console;
using Robust.Shared.Prototypes;

namespace Content.Server._Eclipse.ImperialResponse;

[UsedImplicitly]
[AdminCommand(AdminFlags.Fun)]
public sealed partial class ImperialDispatchCommand : LocalizedCommands
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public override string Command => "imperialdispatch";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length is < 1 or > 2 ||
            !_prototypes.TryIndex<ImperialDetachmentPrototype>(args[0], out var detachment))
        {
            shell.WriteError(Help);
            return;
        }

        var stations = _entities.System<StationSystem>();
        EntityUid? station;
        if (args.Length == 2)
        {
            station = _entities.TryParseNetEntity(args[1], out var target) ? stations.GetOwningStation(target) : null;
        }
        else
        {
            station = stations.GetOwningStation(shell.Player?.AttachedEntity);
            if (station == null && stations.GetStations() is [var onlyStation])
                station = onlyStation;
        }

        if (station == null)
        {
            shell.WriteError(Loc.GetString("cmd-imperialdispatch-no-station"));
            return;
        }

        if (!_entities.System<ImperialDispatchSystem>().TryDeploy(detachment, station.Value, out var shuttle))
        {
            shell.WriteError(Loc.GetString("cmd-imperialdispatch-failed"));
            return;
        }

        shell.WriteLine(Loc.GetString("cmd-imperialdispatch-done", ("unit", detachment.ID),
            ("shuttle", _entities.GetNetEntity(shuttle).ToString())));
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        if (args.Length == 1)
            return CompletionResult.FromOptions(_prototypes.EnumeratePrototypes<ImperialDetachmentPrototype>().Select(p => p.ID));

        return CompletionResult.Empty;
    }
}
