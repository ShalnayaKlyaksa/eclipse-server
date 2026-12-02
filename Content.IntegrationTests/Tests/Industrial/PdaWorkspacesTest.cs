#nullable enable annotations

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Content.Client.CartridgeLoader.Cartridges;
using Content.Client.PDA;
using Content.IntegrationTests.Fixtures;
using Content.Server.Eclipse.Economy;
using Content.Shared.CartridgeLoader.Cartridges;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.PDA;
using Content.Shared.Radio.Components;
using Content.Shared.CriminalRecords.Systems;
using Content.Shared.Security;
using Content.Shared.StationRecords;
using Robust.Client.Audio;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface;
using Robust.Shared.ContentPack;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests.Industrial;

public sealed class PdaWorkspacesTest : GameTest
{
    private static T Field<T>(object target, string name) => (T) target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    [Test]
    public async Task MusicKeyEnablesPrivatePlaybackUnderHelmetAndKeepsRadioChannels()
    {
        var map = await Pair.CreateTestMap();
        await Server.WaitAssertion(() =>
        {
            var location = new MapCoordinates(5, 5, map.MapId);
            var engineer = SEntMan.SpawnEntity("MobHuman", location);
            var helmet = SEntMan.SpawnEntity("ClothingHeadHelmetHardsuitEngineering", location);
            var headset = SEntMan.SpawnEntity("ClothingHeadsetEngineering", location);
            var key = SEntMan.SpawnEntity("EncryptionKeyPdaMusic", location);
            var inventory = SEntMan.System<InventorySystem>();
            var pda = SEntMan.System<Content.Server.PDA.PdaSystem>();

            Assert.That(inventory.TryEquip(engineer, helmet, "head"), Is.True);
            Assert.That(pda.HasMediaHeadphones(engineer), Is.False);
            Assert.That(inventory.TryEquip(engineer, headset, "ears"), Is.True);
            Assert.That(pda.HasMediaHeadphones(engineer), Is.False);

            var interaction = new InteractUsingEvent(engineer, key, headset, SEntMan.GetComponent<TransformComponent>(headset).Coordinates);
            SEntMan.EventBus.RaiseLocalEvent(headset, interaction);
            var keys = SComp<EncryptionKeyHolderComponent>(headset);
            Assert.That(keys.KeyContainer.ContainedEntities, Does.Contain(key));
            Assert.That(pda.HasMediaHeadphones(engineer), Is.True);
            Assert.That(inventory.TryGetSlotEntity(engineer, "head", out var equippedHelmet), Is.True);
            Assert.That(equippedHelmet, Is.EqualTo(helmet));
            Assert.That(SComp<HeadsetComponent>(headset).IsEquipped, Is.True);
            Assert.That(keys.Channels.Select(channel => channel.Id), Is.EquivalentTo(new[] { "Engineering", "Common" }));
            Assert.That(keys.DefaultChannel, Is.EqualTo("Engineering"));

            Assert.That(inventory.TryUnequip(engineer, "ears"), Is.True);
            Assert.That(pda.HasMediaHeadphones(engineer), Is.False);
            Assert.That(inventory.TryEquip(engineer, headset, "ears"), Is.True);
            Assert.That(pda.HasMediaHeadphones(engineer), Is.True);
            Assert.That(SEntMan.System<SharedContainerSystem>().Remove(key, keys.KeyContainer), Is.True);
            Assert.That(pda.HasMediaHeadphones(engineer), Is.False);
        });
    }

    [Test]
    public async Task PdaSpeakerAcceptsGrantedAudioAndStopsWhenMusicKeyIsInserted()
    {
        var map = await Pair.CreateTestMap();
        await using var listenerPair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var listener = listenerPair.Client;
        var listenerNet = listener.ResolveDependency<IClientNetManager>();
        const string listenerName = "PdaSpeakerListener";
        EntityUid actor = default;
        EntityUid headset = default;
        NetEntity device = default;
        PdaMediaPlayerControl? player = null;
        var bytes = new byte[16044];
        using (var wav = new MemoryStream(bytes, writable: true))
        using (var writer = new BinaryWriter(wav))
        {
            writer.Write("RIFF"u8);
            writer.Write(16036);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short) 1);
            writer.Write((short) 1);
            writer.Write(8000);
            writer.Write(8000);
            writer.Write((short) 1);
            writer.Write((short) 8);
            writer.Write("data"u8);
            writer.Write(16000);
        }

        async Task RunBothClients(int ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                await Server.WaitRunTicks(1);
                await Client.WaitRunTicks(1);
                await listener.WaitRunTicks(1);
            }
        }

        try
        {
            listener.SetConnectTarget(Server);
            await listener.WaitPost(() => listenerNet.ClientConnect(null!, 0, listenerName));
            await RunBothClients(16);
            await Server.WaitAssertion(() =>
            {
                actor = SSpawnAtPosition("MobHuman", map.GridCoords);
                headset = SSpawnAtPosition("ClothingHeadsetEngineering", map.GridCoords);
                Assert.That(SEntMan.System<InventorySystem>().TryEquip(actor, headset, "ears"), Is.True);
                var viewer = SSpawnAtPosition("MobHuman", map.GridCoords);
                var pda = SSpawnAtPosition("PassengerPDA", map.GridCoords);
                device = SEntMan.GetNetEntity(pda);
                Server.PlayerMan.SetAttachedEntity(ServerSession!, actor);
                Server.PlayerMan.SetAttachedEntity(Server.PlayerMan.Sessions.Single(session => session.Name == listenerName), viewer);
                var wallet = SEntMan.System<EclipseCurrencyManager>();
                wallet.AddCurrency(ServerSession!.UserId, 500, 0);
                Assert.That(wallet.TryBuyDesktopCosmetic(ServerSession.UserId, PdaCosmetics.MediaPlayerId, false), Is.True);
            });
            await RunBothClients(16);
            await Client.WaitAssertion(() =>
            {
                var pda = CEntMan.GetEntity(device);
                player = new PdaMediaPlayerControl(pda);
                var speaker = CEntMan.System<PdaSpeakerSystem>();
                speaker.SelectTrack(player, pda, Guid.NewGuid(), bytes.Length, () => new MemoryStream(bytes));
                speaker.FrameUpdate(0);
                speaker.SetPlayback(player, 0, playing: false, stop: false);
            });
            await RunBothClients(16);
            await Client.WaitAssertion(() => CEntMan.System<PdaSpeakerSystem>().FrameUpdate(0));
            await RunBothClients(16);
            await Server.WaitAssertion(() =>
            {
                var speaker = SEntMan.System<Content.Server.PDA.PdaSpeakerSystem>();
                var track = Field<IDictionary>(speaker, "_tracks").Values.Cast<object>().Single();
                Assert.That(track.GetType().GetField("Received")!.GetValue(track), Is.EqualTo(bytes.Length));
                Assert.That(track.GetType().GetField("Duration")!.GetValue(track), Is.EqualTo(2f));
                Assert.That(track.GetType().GetField("Mode")!.GetValue(track), Is.EqualTo(PdaSpeakerMode.Paused));
            });
            await Task.Delay(250);
            await Client.WaitAssertion(() =>
            {
                var speaker = CEntMan.System<PdaSpeakerSystem>();
                speaker.SetPlayback(player!, 0, playing: true, stop: false);
                speaker.FrameUpdate(0);
            });
            await RunBothClients(16);
            await Task.Delay(275);
            await RunBothClients(16);
            await listener.WaitAssertion(() =>
            {
                var speaker = listener.EntMan.System<PdaSpeakerSystem>();
                var track = Field<IDictionary>(speaker, "_incoming").Values.Cast<object>().Single();
                Assert.That(track.GetType().GetField("Received")!.GetValue(track), Is.EqualTo(bytes.Length));
                Assert.That(track.GetType().GetField("Mode")!.GetValue(track), Is.EqualTo(PdaSpeakerMode.Playing));
                speaker.FrameUpdate(0);
                Assert.That(track.GetType().GetField("Buffer")!.GetValue(track), Is.Not.Null);
            });
            await Server.WaitAssertion(() =>
            {
                var key = SSpawnAtPosition("EncryptionKeyPdaMusic", map.GridCoords);
                SEntMan.EventBus.RaiseLocalEvent(headset, new InteractUsingEvent(actor, key, headset, map.GridCoords));
                var speaker = SEntMan.System<Content.Server.PDA.PdaSpeakerSystem>();
                var track = Field<IDictionary>(speaker, "_tracks").Values.Cast<object>().Single();
                Assert.That(track.GetType().GetField("Mode")!.GetValue(track), Is.EqualTo(PdaSpeakerMode.Off));
            });
            await RunBothClients(12);
            await Client.WaitAssertion(() => Assert.That(CEntMan.System<PdaSpeakerSystem>().HasHeadphones, Is.True));
            await listener.WaitAssertion(() =>
            {
                var speaker = listener.EntMan.System<PdaSpeakerSystem>();
                var track = Field<IDictionary>(speaker, "_incoming").Values.Cast<object>().Single();
                Assert.That(track.GetType().GetField("Mode")!.GetValue(track), Is.EqualTo(PdaSpeakerMode.Off));
                Assert.That(track.GetType().GetField("Buffer")!.GetValue(track), Is.Null);
            });
        }
        finally
        {
            await Client.WaitPost(() => player?.Dispose());
            await Server.WaitPost(() => Server.PlayerMan.SetAttachedEntity(ServerSession!, null));
            await listener.WaitPost(() => listenerNet.ClientDisconnect("PDA speaker test complete"));
            await RunBothClients(5);
        }
        await listenerPair.CleanReturnAsync();
    }

    [Test]
    public async Task MediaPlayerRequiresOwnershipAndLoadsLocalWavAndVorbis()
    {
        await Client.WaitAssertion(() =>
        {
            using var menu = new PdaMenu();
            var desktop = menu.FindControl<PdaDesktopCanvas>("Desktop");
            var open = typeof(PdaMenu).GetMethod("OpenMediaPlayer", BindingFlags.Instance | BindingFlags.NonPublic)!;
            open.Invoke(menu, []);
            Assert.That(menu.RunningAppCount, Is.Zero);
            Assert.That(desktop.Children.OfType<PdaDesktopIcon>().Select(icon => icon.AppId), Does.Not.Contain(PdaCosmetics.MediaPlayerId));

            menu.ApplyDesktopProfile(new PdaDesktopProfileMessage(new PdaDesktopProfile { Owned = ["orbit", PdaCosmetics.MediaPlayerId] }, 0, 0));
            Assert.That(desktop.Children.OfType<PdaDesktopIcon>().Select(icon => icon.AppId), Does.Contain(PdaCosmetics.MediaPlayerId));
            open.Invoke(menu, []);
            Assert.That(menu.RunningAppCount, Is.EqualTo(1));

            var audio = Client.ResolveDependency<IAudioManager>();
            using var wav = new MemoryStream();
            using (var writer = new BinaryWriter(wav, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                writer.Write("RIFF"u8); writer.Write(16036); writer.Write("WAVEfmt "u8); writer.Write(16);
                writer.Write((short) 1); writer.Write((short) 1); writer.Write(8000); writer.Write(16000);
                writer.Write((short) 2); writer.Write((short) 16); writer.Write("data"u8); writer.Write(16000);
                writer.Write(new byte[16000]);
            }
            wav.Position = 0;
            using var pcm = PdaLocalAudio.Load(audio, wav);
            Assert.That(pcm.Length, Is.EqualTo(TimeSpan.FromSeconds(1)));
            using var ogg = Client.ResolveDependency<IResourceManager>().ContentFileRead(new ResPath("/Audio/UserInterface/click.ogg"));
            using var vorbis = PdaLocalAudio.Load(audio, ogg);
            Assert.That(vorbis.Length, Is.GreaterThan(TimeSpan.Zero));
            ogg.Position = 0;
            Assert.That(ogg.ReadByte(), Is.EqualTo((int) 'O'));
            using var malformed = new MemoryStream(wav.ToArray()[..50]);
            Assert.That(() => PdaLocalAudio.Load(audio, malformed), Throws.TypeOf<InvalidDataException>());
        });
    }

    [Test]
    public async Task TaskEditorPreservesCompletionAndSeparateDrafts()
    {
        await Client.WaitAssertion(() =>
        {
            using var fragment = new NanoTaskUiFragment();
            var completed = new NanoTaskItem("Completed task", "Cargo", true, NanoTaskPriority.High);
            var other = new NanoTaskItem("Other task", "Science", false, NanoTaskPriority.Low);
            fragment.UpdateState([new(1, completed), new(2, other)]);
            fragment.Editor.Select(1, completed);
            var description = Field<TextEdit>(fragment.Editor, "_description"); description.InsertAtCursor(" draft");
            var draft = fragment.Editor.MakeItem();
            Assert.That(draft.IsTaskDone, Is.True, "Editing a completed task must not silently reopen it.");
            fragment.Editor.Select(2, other); fragment.Editor.Select(1, completed);
            Assert.That(fragment.Editor.MakeItem().Description, Is.EqualTo(draft.Description));
            fragment.UpdateState([new(1, completed), new(2, other)]);
            Assert.That(fragment.Editor.MakeItem().Description, Is.EqualTo(draft.Description), "Server refreshes must not overwrite an unsaved edit.");
            Assert.That(new NanoTaskItem(new string('x', 256), "", false, NanoTaskPriority.Medium).Validate(), Is.True);
            Assert.That(new NanoTaskItem(new string('x', 257), "", false, NanoTaskPriority.Medium).Validate(), Is.False);
            Assert.That(new NanoTaskItem(" ", "", false, NanoTaskPriority.Medium).Validate(), Is.False);
            Assert.That(new NanoTaskItem("task", "", false, (NanoTaskPriority) 255).Validate(), Is.False);
            fragment.Editor.Select(null, null);
            description.InsertAtCursor("A new task that must survive until acknowledgment");
            var created = fragment.Editor.MakeItem();
            fragment.Editor.GetType().GetMethod("Save", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(fragment.Editor, []);
            Assert.That(fragment.Editor.MakeItem().Description, Is.EqualTo(created.Description), "Sending must not erase the draft before acknowledgment.");
            fragment.UpdateState([new(1, completed), new(2, other), new(3, created)]);
            Assert.That(fragment.Editor.EditingId, Is.EqualTo(3), "The new task becomes an edit after its server ID arrives.");
        });
    }

    [Test]
    public async Task AppearanceDraftSurvivesNavigationAndProfileRefresh()
    {
        await Client.WaitAssertion(() =>
        {
            using var menu = new PdaMenu();
            menu.ApplyDesktopProfile(new PdaDesktopProfileMessage(new PdaDesktopProfile { Owned = ["orbit", "studio"] }, 0, 0));
            var open = menu.GetType().GetMethod("OpenAppearance", BindingFlags.Instance | BindingFlags.NonPublic)!;
            open.Invoke(menu, []);
            var page = menu.FindControl<BoxContainer>("AppearancePage");
            static IEnumerable<Control> Descendants(Control root) => root.Children.SelectMany(child => Descendants(child).Prepend(child));
            var text = Descendants(page).OfType<LineEdit>().Single();
            text.SetText("Unsaved desktop card", invokeEvent: true);
            menu.ToHomeScreen(); open.Invoke(menu, []);
            Assert.That(Descendants(page).OfType<LineEdit>().Single(), Is.SameAs(text));
            menu.ApplyDesktopProfile(new PdaDesktopProfileMessage(new PdaDesktopProfile { Owned = ["orbit", "studio"], CardText = "Server text" }, 0, 0));
            Assert.That(text.Text, Is.EqualTo("Unsaved desktop card"));
        });
    }

    [Test]
    public async Task ProbeRefreshDoesNotMutateServerOrderAndSearchRemainsApplied()
    {
        await Client.WaitAssertion(() =>
        {
            using var network = new NetProbeUiFragment();
            var devices = new List<ProbedNetworkDevice> { new("First", "ABC", "100", "Science"), new("Last", "DEF", "200", "Cargo") };
            network.UpdateState(devices); network.UpdateState(devices);
            Assert.That(devices.Select(device => device.Name), Is.EqualTo(new[] { "First", "Last" }));
            network.FindControl<LineEdit>("Search").SetText("cargo", invokeEvent: true);
            Assert.That(network.FindControl<Label>("Count").Text, Is.EqualTo("1/2"));
            network.UpdateState([..devices, new("Third", "GHI", "200", "Cargo")]);
            Assert.That(network.FindControl<Label>("Count").Text, Is.EqualTo("2/3"));
            using var logs = new LogProbeUiFragment();
            logs.UpdateState("Door", [new(System.TimeSpan.FromSeconds(30), "Anna"), new(System.TimeSpan.FromSeconds(45), "Boris")]);
            logs.FindControl<LineEdit>("Search").SetText("anna", invokeEvent: true);
            Assert.That(logs.FindControl<Label>("Count").Text, Is.EqualTo("1/2"));
        });
    }

    [Test]
    public async Task WantedRefreshKeepsSelectionAndCaseInsensitiveSearch()
    {
        await Client.WaitAssertion(() =>
        {
            using var wanted = new WantedListUiFragment();
            var anna = new WantedRecord(new GeneralStationRecord { Name = "Anna", JobTitle = "Scientist", Species = "Human" }, SecurityStatus.Wanted, "Questioning", "Security", []);
            var boris = new WantedRecord(new GeneralStationRecord { Name = "Boris", JobTitle = "Engineer", Species = "Human" }, SecurityStatus.Detained, "Fine", "Security", []);
            wanted.UpdateState([anna, boris]);
            wanted.GetType().GetMethod("ShowRecord", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(wanted, [anna]);
            wanted.FindControl<LineEdit>("SearchBar").SetText("ANNA", invokeEvent: true);
            wanted.UpdateState([anna, boris]);
            Assert.That(wanted.FindControl<Label>("PersonName").Text, Is.EqualTo("Anna"));
            Assert.That(wanted.FindControl<BoxContainer>("PersonContainer").Visible, Is.True);
            wanted.FindControl<LineEdit>("SearchBar").SetText("nobody", invokeEvent: true);
            Assert.That(wanted.FindControl<BoxContainer>("PersonContainer").Visible, Is.False);
            wanted.FindControl<LineEdit>("SearchBar").SetText("", invokeEvent: true);
            Assert.That(wanted.FindControl<Label>("PersonName").Text, Is.EqualTo("Anna"));
        });
    }
}
