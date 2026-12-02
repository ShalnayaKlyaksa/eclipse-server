using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Client._Lavaland.Shuttles.UI;
using Content.Client.Shuttles.UI;
using Content.IntegrationTests.Fixtures;
using Content.Shared._Lavaland.Procedural;
using Content.Shared._Lavaland.Shuttles;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Shuttles.Systems;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Eclipse;

public sealed class PlanetaryLandingConsoleTest : GameTest
{
    [Test]
    public async Task OrbitalChartKeepsTheSelectedSectorWhenTheFlightStateChanges()
    {
        await Client.WaitAssertion(() =>
        {
            var ui = Client.ResolveDependency<IUserInterfaceManager>();
            using var window = new DockingConsoleWindow(EntityUid.Invalid);
            ui.RootControl.AddChild(window);
            Assert.That(window.FindControl<Button>("ShuttleCallButton").Visible, Is.True);

            var lava = new PlanetDestination("Lavaland", "Lavaland", Color.Orange, PlanetSectors.Radius);
            var ice = new PlanetDestination("IceMoon", "Ice Moon", Color.LightBlue, PlanetSectors.Radius);
            window.UpdateState(new DockingConsoleState(FTLState.Available, default, [], [], [lava, ice]));
            window.ForceRunStyleUpdate();
            var size = new Vector2(720, 550);
            window.Measure(size);
            window.Arrange(UIBox2.FromDimensions(Vector2.Zero, size));

            var panel = window.PlanetNavigation;
            var globe = panel.FindControl<PlanetGlobeControl>("Globe");
            Assert.That(globe.Width, Is.GreaterThanOrEqualTo(300));
            Assert.That(globe.Height, Is.GreaterThanOrEqualTo(260));
            Assert.That(globe.Sectors, Has.Count.EqualTo(162));
            Assert.That(globe.Sectors.All(sector => PlanetSectors.IsSelectable(sector)), Is.True);
            Assert.That(panel.FindControl<OptionButton>("SectorSelector").ItemCount, Is.EqualTo(163));
            Assert.That(window.FindControl<Button>("ShuttleCallButton").Visible, Is.False);

            var selected = Vector2i.Zero;
            panel.SelectSector(selected);
            window.UpdateState(new DockingConsoleState(FTLState.Travelling, default, [], [], [ice, lava]));
            Assert.That(globe.SelectedSector, Is.EqualTo(selected));
            Assert.That(panel.FindControl<Button>("JumpButton").Disabled, Is.True);
        });
    }

    [Test]
    public async Task StandardConsoleShowsThePlanetChartAndKeepsLocalNavigation()
    {
        await Client.WaitAssertion(() =>
        {
            var ui = Client.ResolveDependency<IUserInterfaceManager>();
            using var window = new ShuttleConsoleWindow();
            ui.RootControl.AddChild(window);

            var roster = new List<PlanetDestination>
            {
                new("Lavaland", "Лаваленд", Color.Orange, PlanetSectors.Radius),
                new("EclipseIceMoon", "Ледяная луна Eclipse", Color.LightBlue, PlanetSectors.Radius),
                new("EclipseAshDunes", "Пепельные дюны Eclipse", Color.Brown, PlanetSectors.Radius),
            };
            var state = new ShuttleBoundUserInterfaceState(new NavInterfaceState(0f, null, null, new()),
                new ShuttleMapInterfaceState(FTLState.Available, default, [], []), new DockingInterfaceState(new()),
                roster, canLandOnPlanets: true);
            window.UpdateState(EntityUid.Invalid, state);
            Assert.That(window.Mode, Is.EqualTo(ShuttleConsoleWindow.ShuttleConsoleMode.Planet));
            var panel = window.PlanetNavigation;
            var globe = panel.FindControl<PlanetGlobeControl>("Globe");
            Assert.That(globe.Sectors, Has.Count.EqualTo(162));

            var jump = panel.FindControl<Button>("JumpButton");
            var lake = globe.Sectors.First(globe.IsLavaLake);
            panel.SelectSector(lake);
            Assert.That(jump.Disabled, Is.True);
            Assert.That(panel.FindControl<RichTextLabel>("SectorStatus").Visible, Is.True);

            var land = Vector2i.Zero;
            panel.SelectSector(land);
            Assert.That(jump.Disabled, Is.False);
            Assert.That(globe.IsVisited(land), Is.False);
            state.Planets = [roster[0] with { VisitedSectors = [land] }, roster[1], roster[2]];
            window.UpdateState(EntityUid.Invalid, state);
            Assert.That(panel.SelectedSector, Is.EqualTo(land));
            Assert.That(globe.IsVisited(land), Is.True);
            Assert.That(panel.FindControl<RichTextLabel>("SectorStatus").Visible, Is.True);

            window.SwitchMode(ShuttleConsoleWindow.ShuttleConsoleMode.Map);
            state.CanLandOnPlanets = false;
            window.UpdateState(EntityUid.Invalid, state);
            Assert.That(window.Mode, Is.EqualTo(ShuttleConsoleWindow.ShuttleConsoleMode.Map));
            Assert.That(jump.Disabled, Is.True);
        });
    }
}
