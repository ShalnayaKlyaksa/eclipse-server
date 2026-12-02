using System.Linq;
using Content.Client.Resources;
using Content.Client.Stylesheets;
using Content.Client.UserInterface.Controls;
using Content.Shared.Shuttles.Systems;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using static Content.Client.Stylesheets.StylesheetHelpers;

namespace Content.Client.Shuttles.UI;

internal static class ShuttleConsoleStyle
{
    public const string Tab = "ShuttleConsoleTab";
    public const string Selection = "ShuttleConsoleSelection";
    public const string Action = "ShuttleConsoleAction";
    public const string Items = "ShuttleConsoleItems";
    public const string Section = "ShuttleConsoleSection";
    public const string Heading = "ShuttleConsoleHeading";
    public const string Subheading = "ShuttleConsoleSubheading";
    public const string Quiet = "ShuttleConsoleQuiet";

    public static readonly Color Background = Color.FromHex("#101520");
    public static readonly Color Surface = Color.FromHex("#151e2f");
    public static readonly Color Border = Color.FromHex("#344464");
    public static readonly Color Accent = Color.FromHex("#a6bafe");
    public static readonly Color Text = Color.FromHex("#e8edff");
    public static readonly Color Muted = Color.FromHex("#acbad3");

    public static void ApplyChrome(FancyWindow window)
    {
        var root = (Control) window;
        root.Stylesheet = CreateStyles(root.Stylesheet ?? IoCManager.Resolve<IStylesheetManager>().SheetNanotrasen);
        window.FindControl<PanelContainer>("WindowHeader").PanelOverride = Panel(Surface, Border);
        window.FindControl<Label>("WindowTitle").FontColorOverride = Text;
    }

    public static StyleBoxFlat Panel(Color background, Color border) => new(background)
    {
        BorderColor = border,
        BorderThickness = new Thickness(1),
    };

    public static Color DriveColor(FTLState state) => state switch
    {
        FTLState.Starting or FTLState.Travelling => Color.FromHex("#c9a1ff"),
        FTLState.Arriving => Color.FromHex("#8fe0ff"),
        FTLState.Available => Accent,
        _ => Muted,
    };

    public static Stylesheet CreateStyles(Stylesheet stationStyle)
    {
        var fonts = IoCManager.Resolve<IResourceCache>();
        var body = fonts.GetFont("/Fonts/NotoSans/NotoSans-Regular.ttf", 12);
        var quiet = fonts.GetFont("/Fonts/NotoSans/NotoSans-Regular.ttf", 11);
        var bold = fonts.GetFont("/Fonts/NotoSans/NotoSans-Bold.ttf", 12);
        var heading = fonts.GetFont("/Fonts/NotoSans/NotoSans-Bold.ttf", 17);
        var normal = ButtonBox("#1c2940", Border);
        var hovered = ButtonBox("#283c59", Accent.WithAlpha(0.65f));
        var active = ButtonBox("#354b76", Accent);
        var disabled = ButtonBox("#121a29", Border.WithAlpha(0.5f));
        StyleRule[] rules =
        [
            E<PanelContainer>().Class("BackgroundPanel").Panel(new StyleBoxFlat(Background)),
            E<PanelContainer>().Class("LowDivider").Panel(Panel(Border, Border)),
            E<PanelContainer>().Class(Section).Panel(Panel(Surface, Border)),
            E<Label>().Class(Heading).Font(heading).FontColor(Text),
            E<Label>().Class(Subheading).Font(bold).FontColor(Text),
            E<Label>().Class(Quiet).Font(quiet).FontColor(Muted),
            E<Label>().Class(OptionButton.StyleClassOptionButton).Font(body).FontColor(Text),
            E<RichTextLabel>().Class(Quiet).Font(quiet).FontColor(Muted),
            E<ContainerButton>().Class(Tab).Box(normal),
            E<ContainerButton>().Class(Tab).PseudoHovered().Box(hovered),
            E<ContainerButton>().Class(Tab).PseudoPressed().Box(active),
            E<ContainerButton>().Class(Tab).PseudoDisabled().Box(disabled),
            E<ContainerButton>().Class(Selection).Box(normal),
            E<ContainerButton>().Class(Selection).PseudoHovered().Box(hovered),
            E<ContainerButton>().Class(Selection).PseudoPressed().Box(active),
            E<ContainerButton>().Class(Selection).PseudoDisabled().Box(disabled),
            E<ContainerButton>().Class(Action).Box(ButtonBox("#415b99", Accent)),
            E<ContainerButton>().Class(Action).PseudoHovered().Box(ButtonBox("#5068a7", Text)),
            E<ContainerButton>().Class(Action).PseudoPressed().Box(active),
            E<ContainerButton>().Class(Action).PseudoDisabled().Box(disabled),
            E<ContainerButton>().Class(Tab).ParentOf(E<Label>()).Font(bold).FontColor(Text),
            E<ContainerButton>().Class(Selection).ParentOf(E<Label>()).Font(body).FontColor(Text),
            E<ContainerButton>().Class(Action).ParentOf(E<Label>()).Font(bold).FontColor(Text),
            E<ContainerButton>().Class(Action).PseudoDisabled().ParentOf(E<Label>()).FontColor(Muted),
            E<ItemList>().Class(Items)
                .Prop(ItemList.StylePropertyBackground, new StyleBoxFlat(Background))
                .Prop(ItemList.StylePropertyItemBackground, normal)
                .Prop(ItemList.StylePropertySelectedItemBackground, active)
                .Prop(ItemList.StylePropertyDisabledItemBackground, disabled)
                .Font(body).FontColor(Text),
        ];
        return new Stylesheet(stationStyle.Rules.Concat(rules).ToArray());
    }

    private static StyleBoxFlat ButtonBox(string background, Color border) => new(Color.FromHex(background))
    {
        BorderColor = border,
        BorderThickness = new Thickness(1),
        ContentMarginLeftOverride = 10,
        ContentMarginRightOverride = 10,
        ContentMarginTopOverride = 4,
        ContentMarginBottomOverride = 4,
    };
}
