using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading.Tasks;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Utility;

namespace Content.Server.GameTicking;

public sealed partial class GameTicker
{
    private ResPath? _stationMapPreloadPath;
    private Task<MappingDataNode?>? _stationMapPreload;

    private void PreloadSelectedStationMap()
    {
        if (_gameMapManager.GetSelectedMap() is not { IsGrid: false } selected)
        {
            ResetStationMapPreload();
            return;
        }

        var path = selected.MapPath.ToRootedPath();
        if (_stationMapPreloadPath == path || _stationMapPreload is { IsCompleted: false })
            return;

        ResetStationMapPreload();
        _stationMapPreloadPath = path;

        // UserData can be edited before the round starts. Let the usual loader open these files at use time.
        if (_resourceManager.UserData.Exists(path) || !_resourceManager.TryContentFileRead(path, out var stream))
            return;

        _stationMapPreload = Task.Run(() =>
        {
            using var reader = new StreamReader(stream);
            using var documents = DataNodeParser.ParseYamlStream(reader).GetEnumerator();
            return documents.MoveNext() && documents.Current.Root is MappingDataNode map && !documents.MoveNext()
                ? map
                : null;
        });
    }

    private bool TryTakePreparsedStationMap(ResPath mapPath, [NotNullWhen(true)] out MappingDataNode? data)
    {
        data = null;
        var path = mapPath.ToRootedPath();
        if (_stationMapPreloadPath != path || _stationMapPreload is not { IsCompleted: true } preload)
            return false;

        _stationMapPreload = null;
        if (!preload.IsCompletedSuccessfully)
        {
            _ = preload.Exception;
            return false;
        }

        if (_resourceManager.UserData.Exists(path))
            return false;

        // The task has completed successfully, so this only retrieves its value.
        data = preload.GetAwaiter().GetResult();
        return data != null;
    }

    private void ResetStationMapPreload()
    {
        _stationMapPreloadPath = null;

        // Let an in-flight parser own and close its reader. A new task can start once it finishes.
        if (_stationMapPreload is not { IsCompleted: true } preload)
            return;

        _ = preload.Exception;
        _stationMapPreload = null;
    }
}
