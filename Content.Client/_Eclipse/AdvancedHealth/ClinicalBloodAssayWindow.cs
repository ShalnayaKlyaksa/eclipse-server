using System.Numerics;
using Content.Shared._Eclipse.AdvancedHealth;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client._Eclipse.AdvancedHealth;

public sealed class ClinicalBloodAssayWindow : DefaultWindow
{
    public ClinicalBloodAssayWindow(IReadOnlyList<ClinicalAssayChannel> channels, ClinicalTest method, Action<int, int> submit)
    {
        var microscopy = method == ClinicalTest.Microbiology;
        Title = Loc.GetString(microscopy ? "diagnostic-microscopy-title" : "diagnostic-calibration-title");
        var root = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 10,
            Margin = new Thickness(14),
        };
        Contents.AddChild(root);
        var submitted = false;
        OnClose += () =>
        {
            if (!submitted)
                submit(-1, -1);
        };
        void Submit(int index, int background)
        {
            submitted = true;
            submit(index, background);
            Close();
        }

        if (microscopy)
        {
            AddMicroscopy(root, channels, Submit);
            return;
        }

        root.AddChild(new Label
        {
            Text = Loc.GetString("diagnostic-calibration-instructions", ("positive", ClinicalAssayChannel.MinimumPositive),
                ("blank", ClinicalAssayChannel.MaximumBlank)),
        });

        for (var i = 0; i < channels.Count; i++)
        {
            var index = i;
            var channel = channels[i];
            var row = new BoxContainer { SeparationOverride = 12 };
            row.AddChild(new Label { Text = Loc.GetString("diagnostic-calibration-channel", ("channel", i + 1)) });
            row.AddChild(Reading("diagnostic-calibration-positive", channel.Positive));
            row.AddChild(Reading("diagnostic-calibration-blank", channel.Blank));
            var use = new Button { Text = Loc.GetString("diagnostic-calibration-use") };
            use.OnPressed += _ => Submit(index, -1);
            row.AddChild(use);
            root.AddChild(row);
        }
    }

    private static void AddMicroscopy(BoxContainer root, IReadOnlyList<ClinicalAssayChannel> channels, Action<int, int> submit)
    {
        var signal = -1;
        var background = -1;
        var confirm = new Button { Text = Loc.GetString("diagnostic-microscopy-confirm"), Disabled = true };
        confirm.OnPressed += _ => submit(signal, background);

        AddMicroscopyRow(root, Loc.GetString("diagnostic-microscopy-signal"), channels, false, index =>
        {
            signal = index;
            confirm.Disabled = background < 0;
        });
        AddMicroscopyRow(root, Loc.GetString("diagnostic-microscopy-background"), channels, true, index =>
        {
            background = index;
            confirm.Disabled = signal < 0;
        });
        root.AddChild(confirm);
    }

    private static void AddMicroscopyRow(BoxContainer root, string prompt, IReadOnlyList<ClinicalAssayChannel> channels,
        bool background, Action<int> select)
    {
        root.AddChild(new Label { Text = prompt });
        var row = new BoxContainer { SeparationOverride = 8 };
        root.AddChild(row);
        var group = new ButtonGroup();
        for (var i = 0; i < channels.Count; i++)
        {
            var index = i;
            var channel = channels[i];
            var marks = background ? (channel.Blank + 19) / 20 : channel.Positive / 20;
            var field = new ContainerButton
            {
                Group = group,
                HorizontalExpand = true,
                ToolTip = Loc.GetString("diagnostic-microscopy-field", ("field", i + 1), ("marks", marks)),
            };
            field.AddChild(new MicroscopyField(marks, i, background)
            {
                MinSize = new Vector2(72, 60),
                MouseFilter = MouseFilterMode.Ignore,
            });
            field.OnPressed += _ => select(index);
            row.AddChild(field);
        }
    }

    private sealed class MicroscopyField(int marks, int index, bool background) : Control
    {
        private static readonly Color Glass = Color.FromHex("#192329");
        private static readonly Color Rim = Color.FromHex("#799192");
        private static readonly Color SelectedRim = Color.FromHex("#efd29a");
        private static readonly Color Signal = Color.FromHex("#a7d6ba");
        private static readonly Color Noise = Color.FromHex("#d5a178");

        protected override void Draw(DrawingHandleScreen handle)
        {
            base.Draw(handle);
            var center = PixelSize / 2f;
            var radius = MathF.Min(center.X, center.Y) - 4 * UIScale;
            if (radius <= 0)
                return;

            var selected = Parent is BaseButton { Pressed: true };
            var rimWidth = (selected ? 3.5f : 1f) * UIScale;
            handle.DrawCircle(center, radius, selected ? SelectedRim : Rim);
            handle.DrawCircle(center, MathF.Max(0, radius - rimWidth), Glass);
            for (var i = 0; i < marks; i++)
            {
                var angle = i * MathF.Tau / 5 + index * 0.8f;
                var position = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius * 0.57f;
                handle.DrawCircle(position, 3 * UIScale, background ? Noise : Signal);
            }
        }
    }

    private static Control Reading(string label, int value)
    {
        var cell = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 3, HorizontalExpand = true };
        cell.AddChild(new Label { Text = Loc.GetString(label, ("value", value)) });
        cell.AddChild(new ProgressBar { MaxValue = 100, Value = value, MinWidth = 130 });
        return cell;
    }
}
