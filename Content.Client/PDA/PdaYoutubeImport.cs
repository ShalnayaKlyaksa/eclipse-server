using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Robust.Shared.ContentPack;
using Robust.Shared.Utility;

namespace Content.Client.PDA;

internal static class PdaYoutubeImport
{
    private static readonly ResPath Queue = new("/PdaYouTube");
    private static readonly TimeSpan ImportTimeout = TimeSpan.FromMinutes(4);

    public static string? VideoId(string link)
    {
        if (!Uri.TryCreate(null, link.Trim(), out var url) ||
            url.Scheme is not ("http" or "https") || !url.IsDefaultPort || url.UserInfo.Length != 0)
            return null;

        var path = url.AbsolutePath.TrimEnd('/').Split('/');
        string? id = url.Host switch
        {
            "youtu.be" when path.Length == 2 => path[1],
            "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com" => path switch
            {
                ["", "watch"] => url.Query.TrimStart('?').Split('&')
                    .FirstOrDefault(part => part.StartsWith("v=", StringComparison.Ordinal))?[2..],
                ["", "shorts" or "live" or "embed", var video] => video,
                _ => null,
            },
            _ => null,
        };
        return id is { Length: 11 } && id.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_')
            ? id
            : null;
    }

    public static async Task<Result> Fetch(
        IWritableDirProvider storage,
        string video,
        Action<Stream, string?> save,
        CancellationToken cancel)
    {
        if (!HelperIsRunning(storage))
            return Result.Offline;

        var job = Guid.NewGuid().ToString("N");
        var request = Queue / (job + ".request");
        var staging = Queue / (job + ".new");
        var working = Queue / (job + ".working");
        var audio = Queue / (job + ".ogg");
        var result = Queue / (job + ".result");
        var deadline = DateTime.UtcNow + ImportTimeout;
        try
        {
            using (TextWriter writer = storage.OpenWriteText(staging))
                writer.WriteLine(video);
            storage.Rename(staging, request);
            while (DateTime.UtcNow < deadline)
            {
                cancel.ThrowIfCancellationRequested();
                if (storage.Exists(result))
                {
                    using TextReader reader = storage.OpenText(result);
                    if (reader.ReadLine() != "ok")
                        return Result.Failed;

                    using var file = storage.OpenRead(audio);
                    save(file, reader.ReadLine());
                    return Result.Imported;
                }
                await Task.Delay(250, cancel);
            }
            return Result.TimedOut;
        }
        finally
        {
            // Removing the request or in-progress marker also cancels it in the local helper.
            foreach (var path in new[] { request, working, staging, audio, result })
            {
                try { storage.Delete(path); }
                catch (IOException) { /* Stale job files are cleared by the helper. */ }
            }
        }
    }

    private static bool HelperIsRunning(IWritableDirProvider storage)
    {
        var ready = Queue / "ready";
        try
        {
            if (!storage.Exists(ready))
                return false;
            using TextReader reader = storage.OpenText(ready);
            return long.TryParse(reader.ReadLine(), out var pulse) &&
                DateTimeOffset.UtcNow.ToUnixTimeSeconds() - pulse is >= -5 and <= 10;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public enum Result
    {
        Imported,
        Offline,
        Failed,
        TimedOut,
    }
}
