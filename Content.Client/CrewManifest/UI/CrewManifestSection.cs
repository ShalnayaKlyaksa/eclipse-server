using System.Numerics;
using Content.Client.MainMenu.UI;
using Content.Shared.CrewManifest;
using Content.Shared.Roles;
using Content.Shared.StatusIcon;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.Client.CrewManifest.UI;

public sealed class CrewManifestSection : BoxContainer
{
    public CrewManifestSection(
        IPrototypeManager prototypeManager,
        SpriteSystem spriteSystem,
        DepartmentPrototype section,
        List<CrewManifestEntry> entries)
    {
        Orientation = LayoutOrientation.Vertical;
        HorizontalExpand = true;
        Margin = new Thickness(0, 0, 0, 12);

        AddChild(new PanelContainer
        {
            Margin = new Thickness(0, 0, 0, 6),
            PanelOverride = EclipsePanel("#251600D8", "#50505070", 5f, 8f, 4f),
            Children =
            {
                new Label
                {
                    StyleIdentifier = MainMenuControl.StyleIdentifierHeaderGold,
                    Text = Loc.GetString(section.Name),
                }
            }
        });

        foreach (var entry in entries)
        {
            var row = new BoxContainer
            {
                Margin = new Thickness(8, 2),
                SeparationOverride = 5,
            };
            var text = new BoxContainer { Orientation = LayoutOrientation.Vertical, HorizontalExpand = true };
            var name = new RichTextLabel();
            name.SetMessage(entry.Name);
            var title = new RichTextLabel();
            title.SetMessage(entry.JobTitle, Color.FromHex("#B0B0B0"));
            text.AddChild(name);
            text.AddChild(title);

            if (prototypeManager.TryIndex<JobIconPrototype>(entry.JobIcon, out var jobIcon))
            {
                row.AddChild(new TextureRect
                {
                    TextureScale = new Vector2(2, 2),
                    VerticalAlignment = VAlignment.Center,
                    Texture = spriteSystem.Frame0(jobIcon.Icon),
                });
            }

            row.AddChild(text);
            AddChild(row);
        }
    }

    private static EclipseStyleBoxRounded EclipsePanel(
        string background,
        string border,
        float radius,
        float horizontalPadding,
        float verticalPadding)
    {
        var style = new EclipseStyleBoxRounded
        {
            BackgroundColor = Color.FromHex(background),
            BorderColor = Color.FromHex(border),
            BorderThickness = new Thickness(1),
            Radius = radius,
        };

        style.SetContentMarginOverride(StyleBox.Margin.Horizontal, horizontalPadding);
        style.SetContentMarginOverride(StyleBox.Margin.Vertical, verticalPadding);
        return style;
    }
}
