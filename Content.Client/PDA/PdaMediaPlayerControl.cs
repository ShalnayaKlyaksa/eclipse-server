using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using Content.Shared.PDA;
using Robust.Client.Audio;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Audio.Sources;
using Robust.Shared.ContentPack;
using Robust.Shared.Timing;

namespace Content.Client.PDA;

internal sealed class PdaMediaPlayerControl : BoxContainer
{
    private readonly PdaSystem _pda = IoCManager.Resolve<IEntityManager>().System<PdaSystem>();
    private readonly PdaSpeakerSystem _speaker = IoCManager.Resolve<IEntityManager>().System<PdaSpeakerSystem>();
    private readonly EntityUid? _device;
    private readonly IAudioManager _audio = IoCManager.Resolve<IAudioManager>();
    private readonly IFileDialogManager _files = IoCManager.Resolve<IFileDialogManager>();
    private readonly PdaMediaLibrary _library;
    private readonly OptionButton _lists = new() { HorizontalExpand = true };
    private readonly BoxContainer _tracks = Column();
    private readonly LineEdit _listName = new() { HorizontalExpand = true, PlaceHolder = Loc.GetString("pda-media-playlist-name") };
    private readonly Label _feedback = new() { ClipText = true, Visible = false, StyleClasses = { "terminal-muted" } };
    private readonly Label _speakerMode = new() { StyleClasses = { "terminal-muted" } };
    private readonly Label _speakerStatus = new() { ClipText = true, Visible = false, StyleClasses = { "terminal-muted" } };
    private readonly Label _nowPlaying = new() { ClipText = true, StyleClasses = { "pda-caption" } };
    private readonly Label _elapsed = new() { MinWidth = 34, StyleClasses = { "terminal-muted" } };
    private readonly Label _duration = new() { MinWidth = 34, Align = Label.AlignMode.Right, StyleClasses = { "terminal-muted" } };
    private readonly Slider _seek = new() { HorizontalExpand = true, MinHeight = 18 };
    private readonly Slider _volume = new() { MaxValue = 100, Value = 40, SetWidth = 100, MinHeight = 18 };
    private readonly Button _import = ButtonFor("pda-media-import", primary: true);
    private readonly LineEdit _youtubeLink = new() { HorizontalExpand = true, PlaceHolder = Loc.GetString("pda-media-youtube-link") };
    private readonly Button _youtube = ButtonFor("pda-media-youtube-import");
    private readonly Button _playList = ButtonFor("pda-media-play-list");
    private readonly Button _renameList = ButtonFor("pda-media-rename");
    private readonly Button _deleteList = ButtonFor("pda-media-delete-list");
    private readonly Button _play = ButtonFor("pda-media-play", primary: true);
    private readonly Button _stop = ButtonFor("pda-media-stop");
    private readonly Button _previous = ButtonFor("pda-media-previous");
    private readonly Button _next = ButtonFor("pda-media-next");

    private AudioStream? _buffer;
    private IAudioSource? _source;
    private Guid? _playlist;
    private Guid[] _queue = [];
    private int _index;
    private bool _playing;
    private bool? _headphones;
    private float _poll;
    private Popup? _trackMenu;
    private CancellationTokenSource? _youtubeJob;

    public PdaMediaPlayerControl(EntityUid? device = null)
    {
        _device = device;
        _library = _pda.GetMediaLibrary();
        _library.Changed += RefreshLibrary;
        Orientation = LayoutOrientation.Vertical;
        VerticalExpand = true;
        Margin = new Thickness(8, 6);
        SeparationOverride = 8;

        var header = PdaAppUi.Header(PdaCosmetics.MediaPlayerId, Loc.GetString("pda-media-library"), Loc.GetString("pda-media-formats"));
        header.Children[1].HorizontalExpand = true;
        header.AddChild(_import);
        AddChild(header);
        AddChild(Row(_youtubeLink, _youtube));
        AddChild(_feedback);

        var createList = ButtonFor("pda-media-create-list");
        createList.OnPressed += _ => Edit(() =>
        {
            _playlist = _library.AddPlaylist(_listName.Text).Id;
            _listName.Text = "";
            RefreshLibrary();
        });
        _renameList.OnPressed += _ => Edit(() =>
        {
            if (_playlist is { } id)
            {
                _library.RenamePlaylist(id, _listName.Text);
                _listName.Text = "";
            }
        });
        _deleteList.OnPressed += _ => Edit(() =>
        {
            if (_playlist is { } id)
                _library.DeletePlaylist(id);
        });
        _lists.OnItemSelected += args =>
        {
            _playlist = args.Id == 0 ? null : _library.Playlists[args.Id - 1].Id;
            _listName.Text = "";
            RefreshLibrary();
        };
        _playList.OnPressed += _ =>
        {
            if (VisibleTracks().FirstOrDefault() is { } first)
                StartQueue(first.Id);
        };
        var libraryControls = Column();
        libraryControls.AddChild(Row(_lists, _playList));
        libraryControls.AddChild(Row(_listName, createList, _renameList, _deleteList));
        AddChild(PdaAppUi.Card(libraryControls, "#21201D", "#4A4236", 8));

        var scroll = new ScrollContainer { HScrollEnabled = false, VerticalExpand = true, Children = { _tracks } };
        AddChild(scroll);

        var transport = Column();
        _speakerMode.Visible = device != null;
        transport.AddChild(_speakerMode);
        transport.AddChild(_speakerStatus);
        transport.AddChild(_nowPlaying);
        transport.AddChild(Row(_elapsed, _seek, _duration));
        transport.AddChild(Row(_previous, _play, _stop, _next, new Control { HorizontalExpand = true },
            new Label { Text = Loc.GetString("pda-media-volume"), StyleClasses = { "terminal-muted" } }, _volume));
        AddChild(PdaAppUi.Card(transport, "#26211C", "#67503A", 10));

        _import.OnPressed += _ => Import();
        _youtube.OnPressed += _ => ImportYoutube();
        _youtubeLink.OnTextEntered += _ => ImportYoutube();
        _previous.OnPressed += _ => PlayAt(_index - 1);
        _next.OnPressed += _ => PlayAt(_index + 1);
        _play.OnPressed += _ => TogglePlayback();
        _stop.OnPressed += _ => StopPlayback();
        _seek.OnValueChanged += _ =>
        {
            if (_source != null)
            {
                _source.PlaybackPosition = MathF.Min(_seek.Value, MathF.Max(0, _seek.MaxValue - .01f));
                if (!_seek.Grabbed)
                    SyncSpeaker();
            }
        };
        _seek.OnReleased += _ => SyncSpeaker();
        _volume.OnValueChanged += _ =>
        {
            if (_source != null)
                _source.Gain = _volume.Value / 100;
        };
        RefreshLibrary();
        RefreshTransport();
        UpdateSpeakerMode();
    }

    private async void Import()
    {
        _import.Disabled = true;
        try
        {
            await using var file = await _files.OpenFile(new FileDialogFilters(new FileDialogFilters.Group("ogg", "wav")), FileAccess.Read);
            if (file == null || Disposed || !VisibleInTree)
                return;

            SaveTrack(file, null, _playlist);
            Status("pda-media-imported");
        }
        catch (Exception)
        {
            if (!Disposed)
                Status("pda-media-import-error");
        }
        finally
        {
            if (!Disposed)
                _import.Disabled = false;
        }
    }

    private async void ImportYoutube()
    {
        if (_youtubeJob != null)
            return;

        if (PdaYoutubeImport.VideoId(_youtubeLink.Text) is not { } video)
        {
            Status("pda-media-youtube-invalid");
            return;
        }

        using var cancel = new CancellationTokenSource();
        _youtubeJob = cancel;
        _youtube.Disabled = true;
        var playlist = _playlist;
        Status("pda-media-youtube-loading");
        try
        {
            var data = IoCManager.Resolve<IResourceManager>().UserData;
            var result = await PdaYoutubeImport.Fetch(data, video, (file, title) => SaveTrack(file, title, playlist), cancel.Token);
            if (Disposed)
                return;
            if (result == PdaYoutubeImport.Result.Imported)
                _youtubeLink.Text = "";
            Status(result switch
            {
                PdaYoutubeImport.Result.Imported => "pda-media-imported",
                PdaYoutubeImport.Result.Offline => "pda-media-youtube-offline",
                PdaYoutubeImport.Result.TimedOut => "pda-media-youtube-timeout",
                _ => "pda-media-youtube-failed",
            });
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // The player was closed while the helper was working.
        }
        catch (Exception)
        {
            if (!Disposed)
                Status("pda-media-youtube-failed");
        }
        finally
        {
            _youtubeJob = null;
            if (!Disposed)
                _youtube.Disabled = false;
        }
    }

    private void SaveTrack(Stream file, string? suppliedTitle, Guid? playlist)
    {
        using var audio = PdaLocalAudio.Load(_audio, file);
        var title = string.IsNullOrWhiteSpace(suppliedTitle) ? audio.Title : suppliedTitle;
        if (string.IsNullOrWhiteSpace(title))
            title = Loc.GetString("pda-media-untitled", ("number", _library.Tracks.Count + 1));
        _library.AddTrack(file, title, (int) audio.Length.TotalSeconds, playlist);
    }

    private IEnumerable<PdaMediaLibrary.Track> VisibleTracks()
    {
        var list = _library.Playlists.FirstOrDefault(list => list.Id == _playlist);
        if (list == null)
            return _library.Tracks;

        var tracks = _library.Tracks.ToDictionary(track => track.Id);
        return list.Tracks.Where(tracks.ContainsKey).Select(id => tracks[id]);
    }

    private void RefreshLibrary()
    {
        _lists.Clear();
        _lists.AddItem(Loc.GetString("pda-media-all-tracks"), 0);
        var selected = 0;
        for (var i = 0; i < _library.Playlists.Count; i++)
        {
            var list = _library.Playlists[i];
            _lists.AddItem(list.Title, i + 1);
            if (list.Id == _playlist)
                selected = i + 1;
        }
        if (selected == 0)
            _playlist = null;
        _lists.SelectId(selected);
        _renameList.Visible = _deleteList.Visible = selected != 0;

        _tracks.RemoveAllChildren();
        var tracks = VisibleTracks().ToArray();
        _playList.Disabled = tracks.Length == 0;
        if (tracks.Length == 0)
            _tracks.AddChild(new Label { Text = Loc.GetString("pda-media-empty"), StyleClasses = { "terminal-muted" }, Margin = new Thickness(8) });

        foreach (var track in tracks)
        {
            var play = new ContainerButton
            {
                StyleClasses = { "button" },
                ToolTip = track.Title,
                HorizontalExpand = true,
                MinHeight = 30,
                Children = { new Label { Text = track.Title, ClipText = true, Margin = new Thickness(8, 0) } },
            };
            play.OnPressed += _ => StartQueue(track.Id);
            var actions = new Button { Text = "...", MinWidth = 38, ToolTip = Loc.GetString("pda-media-track-actions") };
            actions.OnPressed += _ => OpenTrackMenu(track, actions);
            _tracks.AddChild(Row(play, new Label { Text = Clock(track.Seconds), MinWidth = 42, Align = Label.AlignMode.Center }, actions));
        }

        if (_buffer != null)
        {
            var activeId = _queue[_index];
            var active = _library.Tracks.FirstOrDefault(track => track.Id == activeId);
            if (active == null)
                UnloadTrack();
            else
            {
                var existing = _library.Tracks.Select(track => track.Id).ToHashSet();
                _queue = _queue.Where(existing.Contains).ToArray();
                _index = Array.IndexOf(_queue, activeId);
                _nowPlaying.Text = active.Title;
                RefreshTransport();
            }
        }
    }

    private void OpenTrackMenu(PdaMediaLibrary.Track track, Control anchor)
    {
        _trackMenu?.Close();
        var popup = new Popup { Stylesheet = Stylesheet };
        var content = Column();
        var name = new LineEdit { Text = track.Title, HorizontalExpand = true };
        var rename = ButtonFor("pda-media-rename");
        rename.OnPressed += _ => { popup.Close(); Edit(() => _library.RenameTrack(track.Id, name.Text)); };
        content.AddChild(Row(name, rename));

        var destinations = _library.Playlists.Where(list => !list.Tracks.Contains(track.Id)).ToArray();
        if (destinations.Length > 0)
        {
            var addTo = new OptionButton { HorizontalExpand = true };
            addTo.AddItem(Loc.GetString("pda-media-add-to-list"), 0);
            for (var i = 0; i < destinations.Length; i++)
                addTo.AddItem(destinations[i].Title, i + 1);
            addTo.SelectId(0);
            addTo.OnItemSelected += args =>
            {
                if (args.Id == 0)
                    return;
                popup.Close();
                Edit(() => _library.SetMembership(destinations[args.Id - 1].Id, track.Id, true));
            };
            content.AddChild(addTo);
        }

        if (_playlist is { } list)
        {
            var up = ButtonFor("pda-media-move-up");
            var down = ButtonFor("pda-media-move-down");
            var members = _library.Playlists.First(item => item.Id == list).Tracks;
            var index = Array.IndexOf(members, track.Id);
            up.Disabled = index <= 0;
            down.Disabled = index < 0 || index == members.Length - 1;
            up.OnPressed += _ => { popup.Close(); Edit(() => _library.MoveTrack(list, track.Id, -1)); };
            down.OnPressed += _ => { popup.Close(); Edit(() => _library.MoveTrack(list, track.Id, 1)); };
            var remove = ButtonFor("pda-media-remove-from-list");
            remove.OnPressed += _ => { popup.Close(); Edit(() => _library.SetMembership(list, track.Id, false)); };
            content.AddChild(Row(up, down, remove));
        }
        var delete = ButtonFor("pda-media-delete-track");
        delete.OnPressed += _ => { popup.Close(); Edit(() => _library.DeleteTrack(track.Id)); };
        content.AddChild(delete);
        popup.AddChild(PdaAppUi.Card(content, "#26211C", "#67503A", 8));
        _trackMenu = popup;
        popup.OnPopupHide += () => { _trackMenu = null; popup.Orphan(); };
        UserInterfaceManager.ModalRoot.AddChild(popup);
        popup.Open(UIBox2.FromDimensions(anchor.GlobalPosition + new Vector2(0, anchor.Height), new Vector2(285, 0)),
            anchor.GlobalPosition, anchor.GlobalPosition);
    }

    private void Edit(Action action)
    {
        try
        {
            action();
            Status(null);
        }
        catch (Exception)
        {
            Status("pda-media-edit-error");
        }
    }

    private void StartQueue(Guid first)
    {
        var queue = VisibleTracks().Select(track => track.Id).ToArray();
        PlayAt(Array.IndexOf(queue, first), queue);
    }

    private bool PlayAt(int index, Guid[]? newQueue = null)
    {
        var queue = newQueue ?? _queue;
        if (index < 0 || index >= queue.Length ||
            _library.Tracks.FirstOrDefault(track => track.Id == queue[index]) is not { } track)
            return false;

        AudioStream? buffer = null;
        IAudioSource? source = null;
        long bytes;
        try
        {
            using var file = _library.OpenTrack(track.Id);
            bytes = file.Length;
            buffer = PdaLocalAudio.Load(_audio, file);
            source = _audio.CreateAudioSource(buffer) ?? throw new InvalidOperationException();
            source.Global = true;
            source.Gain = _volume.Value / 100;
            UnloadTrack();
            _pda.UseMediaPlayer(this);
            source.StartPlaying();
        }
        catch (Exception)
        {
            source?.Dispose();
            buffer?.Dispose();
            if (_source == null)
                _pda.ReleaseMediaPlayer(this);
            Status("pda-media-play-error");
            return false;
        }

        _source = source;
        _buffer = buffer;
        _queue = queue;
        _index = index;
        _playing = true;
        if (_device is { } device)
            _speaker.SelectTrack(this, device, track.Id, bytes, () => _library.OpenTrack(track.Id));
        _nowPlaying.Text = track.Title;
        _seek.MaxValue = (float) buffer.Length.TotalSeconds;
        RefreshTransport();
        Status(null);
        return true;
    }

    private void TogglePlayback()
    {
        if (_source == null)
        {
            if (VisibleTracks().FirstOrDefault() is { } first)
                StartQueue(first.Id);
            return;
        }

        if (_playing)
            _source.Pause();
        else
            _source.StartPlaying();
        _playing = !_playing;
        SyncSpeaker();
        RefreshTransport();
    }

    private void StopPlayback()
    {
        if (_source == null)
            return;

        _source.Playing = false;
        _source.PlaybackPosition = 0;
        _playing = false;
        SyncSpeaker(stop: true);
        RefreshTransport();
    }

    internal void UpdatePlayback(float elapsed)
    {
        _poll += elapsed;
        if (_source == null || _poll < 0.15f)
            return;
        _poll = 0;
        if (_playing && !_source.Playing)
        {
            _playing = false;
            if (PlayAt(_index + 1))
                return;
            SyncSpeaker(stop: true);
        }
        RefreshTransport();
    }

    internal void UnloadTrack()
    {
        _speaker.ClearTrack(this);
        SpeakerFeedback(null);
        _source?.Dispose();
        _source = null;
        _buffer?.Dispose();
        _buffer = null;
        _playing = false;
        _pda.ReleaseMediaPlayer(this);
        RefreshTransport();
    }

    private void RefreshTransport()
    {
        var position = _source?.PlaybackPosition ?? 0;
        var loaded = _buffer != null;
        if (!loaded)
            _nowPlaying.Text = Loc.GetString("pda-media-idle");
        _play.Text = Loc.GetString(_playing ? "pda-media-pause" : "pda-media-play");
        _previous.Disabled = !loaded || _index == 0;
        _next.Disabled = !loaded || _index + 1 >= _queue.Length;
        _stop.Disabled = _seek.Disabled = !loaded;
        if (!_seek.Grabbed)
            _seek.SetValueWithoutEvent(position);
        _elapsed.Text = Clock((int) position);
        _duration.Text = Clock((int) (_buffer?.Length.TotalSeconds ?? 0));
    }

    private void Status(string? key)
    {
        _feedback.Text = key == null ? "" : Loc.GetString(key);
        _feedback.Visible = key != null;
    }

    private void SyncSpeaker(bool stop = false) =>
        _speaker.SetPlayback(this, _source?.PlaybackPosition ?? 0, _playing, stop);

    internal void SpeakerFeedback(string? key)
    {
        _speakerStatus.Text = key == null ? "" : Loc.GetString(key);
        _speakerStatus.Visible = key != null;
    }

    private void UpdateSpeakerMode()
    {
        if (_device == null)
            return;

        var headphones = _speaker.HasHeadphones;
        if (_headphones == headphones)
            return;

        _headphones = headphones;
        _speakerMode.Text = Loc.GetString(headphones ? "pda-media-speaker-local" : "pda-media-speaker-mode");
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        UpdateSpeakerMode();
    }

    protected override void ExitedTree()
    {
        _trackMenu?.Close();
        base.ExitedTree();
    }

    protected override void VisibilityChanged(bool visible)
    {
        base.VisibilityChanged(visible);
        if (!visible)
            _trackMenu?.Close();
    }

    [Obsolete]
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _youtubeJob?.Cancel();
            _trackMenu?.Close();
            _library.Changed -= RefreshLibrary;
            UnloadTrack();
        }
        base.Dispose(disposing);
    }

    private static string Clock(int seconds) => $"{seconds / 60}:{seconds % 60:00}";
    private static Button ButtonFor(string key, bool primary = false) => PdaAppUi.Action(Loc.GetString(key), primary);
    private static BoxContainer Column() => new() { Orientation = LayoutOrientation.Vertical, SeparationOverride = 5 };
    private static BoxContainer Row(params Control[] children)
    {
        var row = new BoxContainer { SeparationOverride = 6 };
        foreach (var child in children)
            row.AddChild(child);
        return row;
    }
}
