using System.Text.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Content.Client.PDA;
using Content.Shared.PDA;
using NUnit.Framework;
using Robust.Shared.ContentPack;
using Robust.Shared.Utility;

namespace Content.Tests.Client;

[TestFixture]
public sealed class PdaDesktopTest
{
    [TestCase("https://www.youtube.com/watch?v=M7lc1UVf-VE&list=PLdemo", "M7lc1UVf-VE")]
    [TestCase("https://music.youtube.com/watch?v=M7lc1UVf-VE", "M7lc1UVf-VE")]
    [TestCase("https://youtu.be/M7lc1UVf-VE?si=demo", "M7lc1UVf-VE")]
    [TestCase("https://youtube.com/shorts/M7lc1UVf-VE", "M7lc1UVf-VE")]
    [TestCase("https://www.youtube.com/playlist?list=M7lc1UVf-VE", null)]
    [TestCase("https://youtube.com.example.org/watch?v=M7lc1UVf-VE", null)]
    [TestCase("https://user@youtube.com/watch?v=M7lc1UVf-VE", null)]
    [TestCase("https://youtube.com/watch?v=--baz=test", null)]
    public void YouTubeImportAcceptsOnlySingleVideoLinks(string link, string id)
    {
        Assert.That(PdaYoutubeImport.VideoId(link), Is.EqualTo(id));
    }

    [Test]
    public async Task YouTubeImportReadsTheHelperResponseAndRemovesTheJob()
    {
        var files = new VirtualWritableDirProvider();
        var queue = new ResPath("/PdaYouTube");
        files.CreateDir(queue);
        using (var ready = files.OpenWriteText(queue / "ready"))
            ready.Write(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var imported = PdaYoutubeImport.Fetch(files, "M7lc1UVf-VE", (audio, title) =>
        {
            Assert.That(audio.ReadByte(), Is.EqualTo((int) 'O'));
            Assert.That(title, Is.EqualTo("Track from YouTube"));
        }, cancel.Token);

        var request = queue / files.DirectoryEntries(queue).Single(name => name.EndsWith(".request", StringComparison.Ordinal));
        using (var reader = files.OpenText(request))
            Assert.That(reader.ReadLine(), Is.EqualTo("M7lc1UVf-VE"));
        var job = request.FilenameWithoutExtension;
        using (var stream = files.OpenWrite(queue / (job + ".ogg")))
            stream.WriteByte((byte) 'O');
        using (var result = files.OpenWriteText(queue / (job + ".result")))
            result.WriteLine("ok\nTrack from YouTube");

        Assert.That(await imported, Is.EqualTo(PdaYoutubeImport.Result.Imported));
        Assert.That(files.DirectoryEntries(queue), Is.EqualTo(new[] { "ready" }));
    }

    [Test]
    public void MediaLibraryKeepsTrackFilesAndPlaylistOrderAcrossReloads()
    {
        var files = new VirtualWritableDirProvider();
        var account = Guid.NewGuid();
        var library = new PdaMediaLibrary(files, account);
        var list = library.AddPlaylist("Flight");
        using var source = new MemoryStream([1, 2, 3]);
        library.AddTrack(source, "First", 12, list.Id);
        library.AddTrack(source, "Second", 34, list.Id);
        var first = library.Tracks[0].Id;
        var second = library.Tracks[1].Id;
        library.SetMembership(list.Id, second, true);
        library.MoveTrack(list.Id, second, -1);
        library.RenameTrack(second, "Afterburner");

        var reopened = new PdaMediaLibrary(files, account);
        Assert.That(reopened.Playlists[0].Tracks, Is.EqualTo(new[] { second, first }));
        Assert.That(reopened.Tracks[1].Title, Is.EqualTo("Afterburner"));
        using (var saved = reopened.OpenTrack(second))
            Assert.That(saved.ReadByte(), Is.EqualTo(1));
        Assert.That(new PdaMediaLibrary(files, Guid.NewGuid()).Tracks, Is.Empty);

        reopened.DeleteTrack(first);
        reopened = new PdaMediaLibrary(files, account);
        Assert.That(reopened.Playlists[0].Tracks, Is.EqualTo(new[] { second }));
        Assert.That(reopened.Tracks.Count, Is.EqualTo(1));
    }

    [TestCase("xaoser", true)]
    [TestCase("crew-17.omega", true)]
    [TestCase("ab", false)]
    [TestCase("Капитан", false)]
    [TestCase("with spaces", false)]
    [TestCase("Alice", false)]
    public void PublicIdsHaveAConsistentWireFormat(string id, bool valid) => Assert.That(PdaPublicId.Valid(id), Is.EqualTo(valid));

    [Test]
    public void FlightCanRestoreItsBestAndRestartWithoutDiscardingIt()
    {
        var game = new PocketFlappyModel();
        game.LoadBest(23);
        game.LoadBest(-10);
        game.Flap(); game.Tick(.02f);
        Assert.That(game.Distance, Is.GreaterThan(0));
        game.Restart();
        Assert.That(game.Best, Is.EqualTo(23));
        Assert.That(game.Distance, Is.Zero);
        game.Tick(10);
        Assert.That(game.Y, Is.EqualTo(140));
    }

    [Test]
    public void DesktopMoveSwapsOccupiedCellsAndSurvivesReloadAndResize()
    {
        var saved = new Dictionary<string, int> { ["bank"] = 0, ["calculator"] = 1, ["mail"] = 19, ["hidden"] = -1 };
        string[] apps = ["new-app", "bank", "calculator", "mail", "hidden"];
        var visible = PdaDesktopLayout.Arrange(apps, saved, 5, 4);
        Assert.That(visible["new-app"], Is.EqualTo(2));
        Assert.That(visible.ContainsKey("hidden"), Is.False);
        PdaDesktopLayout.Move(saved, visible, "bank", 1);
        Assert.That(saved["calculator"], Is.Zero);
        Assert.That(saved["bank"], Is.EqualTo(1));
        var restored = JsonSerializer.Deserialize<Dictionary<string, int>>(JsonSerializer.Serialize(saved))!;
        var narrow = PdaDesktopLayout.Arrange(apps, restored, 2, 4);
        Assert.That(narrow["mail"], Is.Not.EqualTo(19));
        Assert.That(restored["mail"], Is.EqualTo(19));
        var reopened = PdaDesktopLayout.Arrange(apps, restored, 5, 4);
        Assert.That(reopened["bank"], Is.EqualTo(1));
        Assert.That(reopened["calculator"], Is.Zero);
        Assert.That(reopened["mail"], Is.EqualTo(19));
    }

    [Test]
    public void FlightWaitsForInputScoresOnceAndKeepsBestAfterRestart()
    {
        var game = new PocketFlappyModel();
        game.Tick(1);
        Assert.That(game.Y, Is.EqualTo(140));
        game.Pipes.Add(new PocketFlappyModel.Pipe(0, 140));
        game.Flap();
        game.Tick(.01f);
        game.Tick(.01f);
        Assert.That(game.Score, Is.EqualTo(1));
        for (var i = 0; i < 300; i++) game.Tick(.02f);
        Assert.That(game.GameOver, Is.True);
        var y = game.Y;
        game.Tick(.1f);
        Assert.That(game.Y, Is.EqualTo(y));
        game.Restart();
        Assert.That(game.Best, Is.EqualTo(1));
        Assert.That(game.Score, Is.Zero);
        Assert.That(game.Pipes, Is.Empty);
        Assert.That(game.Started, Is.False);
    }

    [Test]
    public void DesktopProfileRoundTripsAccountEntitlementsAndHiddenShortcuts()
    {
        var profile = new PdaDesktopProfile
        {
            Wallpaper = "aurora", Owned = ["orbit", "aurora", "studio"],
            Card = true, Photo = true, CardText = "Personal note",
            Positions = new() { ["bank"] = 3, ["calculator"] = -1 },
        };
        var options = new JsonSerializerOptions { IncludeFields = true };
        var restored = JsonSerializer.Deserialize<PdaDesktopProfile>(JsonSerializer.Serialize(profile, options), options);
        Assert.That(restored.Wallpaper, Is.EqualTo("aurora"));
        Assert.That(restored.Owned, Is.EqualTo(profile.Owned));
        Assert.That(restored.Positions["calculator"], Is.EqualTo(-1));
        Assert.That(restored.CardText, Is.EqualTo(profile.CardText));
        Assert.That(restored.Photo, Is.True);
    }
}
