using System.IO;
using System.Linq;
using Robust.Shared.ContentPack;
using Robust.Shared.Utility;

namespace Content.Client.PDA;

internal sealed class PdaMediaLibrary
{
    private const int Version = 1;
    private const int TrackLimit = 512;
    private const int PlaylistLimit = 64;
    public const int TitleLimit = 80;

    private readonly IWritableDirProvider _data;
    private readonly ResPath _directory;
    private readonly ResPath _index;
    private readonly ResPath _backup;
    private MediaIndex _contents;

    public Guid Account { get; }
    public IReadOnlyList<Track> Tracks => _contents.Tracks;
    public IReadOnlyList<Playlist> Playlists => _contents.Playlists;
    public event Action? Changed;

    public PdaMediaLibrary(IWritableDirProvider data, Guid account)
    {
        _data = data;
        Account = account;
        _directory = new ResPath("/PdaMedia") / account.ToString("N");
        _index = _directory / "library.dat";
        _backup = _directory / "library.backup";
        _contents = Read(_index) ?? Read(_backup) ?? new([], []);
    }

    public void AddTrack(Stream source, string title, int seconds, Guid? playlist = null)
    {
        if (Tracks.Count >= TrackLimit)
            throw new InvalidDataException();

        var track = new Track(Guid.NewGuid(), NormalizeTitle(title), seconds);
        var path = AudioPath(track.Id);
        _data.CreateDir(_directory);
        try
        {
            source.Position = 0;
            using (var output = _data.OpenWrite(path))
                source.CopyTo(output);
            Save(new([.. _contents.Tracks, track], Playlists
                .Select(list => list.Id == playlist ? list with { Tracks = [.. list.Tracks, track.Id] } : list)
                .ToArray()));
        }
        catch
        {
            TryDelete(path);
            throw;
        }

        Changed?.Invoke();
    }

    public Stream OpenTrack(Guid id) => _data.OpenRead(AudioPath(id));

    public void RenameTrack(Guid id, string title)
    {
        var name = NormalizeTitle(title);
        Update(_contents with { Tracks = Tracks.Select(track => track.Id == id ? track with { Title = name } : track).ToArray() });
    }

    public void DeleteTrack(Guid id)
    {
        Update(new(Tracks.Where(track => track.Id != id).ToArray(),
            Playlists.Select(list => list with { Tracks = list.Tracks.Where(track => track != id).ToArray() }).ToArray()));
        TryDelete(AudioPath(id));
    }

    public Playlist AddPlaylist(string title)
    {
        if (Playlists.Count >= PlaylistLimit)
            throw new InvalidDataException();

        var list = new Playlist(Guid.NewGuid(), NormalizeTitle(title), []);
        Update(_contents with { Playlists = [.. _contents.Playlists, list] });
        return list;
    }

    public void RenamePlaylist(Guid id, string title)
    {
        var name = NormalizeTitle(title);
        Update(_contents with { Playlists = Playlists.Select(list => list.Id == id ? list with { Title = name } : list).ToArray() });
    }

    public void DeletePlaylist(Guid id) =>
        Update(_contents with { Playlists = Playlists.Where(list => list.Id != id).ToArray() });

    public void SetMembership(Guid playlist, Guid track, bool add)
    {
        var target = Playlists.FirstOrDefault(list => list.Id == playlist);
        if (target == null || target.Tracks.Contains(track) == add || !Tracks.Any(item => item.Id == track))
            return;

        var tracks = add ? [.. target.Tracks, track] : target.Tracks.Where(id => id != track).ToArray();
        SavePlaylistTracks(playlist, tracks);
    }

    public void MoveTrack(Guid playlist, Guid track, int offset)
    {
        var target = Playlists.FirstOrDefault(list => list.Id == playlist);
        if (target == null)
            return;

        var position = Array.IndexOf(target.Tracks, track);
        var next = position + offset;
        if (position < 0 || next < 0 || next >= target.Tracks.Length)
            return;

        var tracks = target.Tracks.ToArray();
        (tracks[position], tracks[next]) = (tracks[next], tracks[position]);
        SavePlaylistTracks(playlist, tracks);
    }

    private void SavePlaylistTracks(Guid playlist, Guid[] tracks) => Update(_contents with
    {
        Playlists = Playlists.Select(list => list.Id == playlist ? list with { Tracks = tracks } : list).ToArray(),
    });

    private static string NormalizeTitle(string title)
    {
        title = title.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (title.Length == 0)
            throw new InvalidDataException();
        return title[..Math.Min(title.Length, TitleLimit)];
    }

    private ResPath AudioPath(Guid id) => _directory / (id.ToString("N") + ".audio");

    private void TryDelete(ResPath path)
    {
        try { _data.Delete(path); }
        catch (Exception) { /* The index is authoritative if removal of an unused file fails. */ }
    }

    private MediaIndex? Read(ResPath path)
    {
        try
        {
            if (!_data.Exists(path))
                return null;

            using var stream = _data.OpenRead(path);
            if (stream.Length > 2 * 1024 * 1024)
                return null;
            using TextReader reader = new StreamReader(stream);
            if (ReadCount(reader, Version) != Version)
                return null;

            var tracks = new Track[ReadCount(reader, TrackLimit)];
            for (var i = 0; i < tracks.Length; i++)
                tracks[i] = new(ReadId(reader), NormalizeTitle(ReadLine(reader)), ReadCount(reader, 600));
            if (tracks.Select(track => track.Id).Distinct().Count() != tracks.Length)
                return null;

            var playlists = new Playlist[ReadCount(reader, PlaylistLimit)];
            for (var i = 0; i < playlists.Length; i++)
            {
                var id = ReadId(reader);
                var name = NormalizeTitle(ReadLine(reader));
                var ids = new Guid[ReadCount(reader, TrackLimit)];
                for (var j = 0; j < ids.Length; j++)
                    ids[j] = ReadId(reader);
                playlists[i] = new(id, name, ids);
            }
            return new(tracks.Where(track => _data.Exists(AudioPath(track.Id))).ToArray(), playlists);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int ReadCount(TextReader reader, int max)
    {
        return int.TryParse(ReadLine(reader), out var count) && count >= 0 && count <= max
            ? count
            : throw new InvalidDataException();
    }

    private static string ReadLine(TextReader reader) => reader.ReadLine() ?? throw new InvalidDataException();

    private static Guid ReadId(TextReader reader) => Guid.ParseExact(ReadLine(reader), "N");

    private void Update(MediaIndex next)
    {
        Save(next);
        Changed?.Invoke();
    }

    private void Save(MediaIndex next)
    {
        _data.CreateDir(_directory);
        var temporary = _directory / "library.new";
        using (TextWriter writer = _data.OpenWriteText(temporary))
        {
            writer.WriteLine(Version);
            writer.WriteLine(next.Tracks.Length);
            foreach (var track in next.Tracks)
            {
                writer.WriteLine(track.Id.ToString("N"));
                writer.WriteLine(track.Title);
                writer.WriteLine(track.Seconds);
            }
            writer.WriteLine(next.Playlists.Length);
            foreach (var playlist in next.Playlists)
            {
                writer.WriteLine(playlist.Id.ToString("N"));
                writer.WriteLine(playlist.Title);
                writer.WriteLine(playlist.Tracks.Length);
                foreach (var id in playlist.Tracks)
                    writer.WriteLine(id.ToString("N"));
            }
        }

        if (_data.Exists(_index))
        {
            _data.Delete(_backup);
            _data.Rename(_index, _backup);
        }
        _data.Rename(temporary, _index);
        _contents = next;
    }

    internal sealed record Track(Guid Id, string Title, int Seconds);
    internal sealed record Playlist(Guid Id, string Title, Guid[] Tracks);
    private sealed record MediaIndex(Track[] Tracks, Playlist[] Playlists);
}
