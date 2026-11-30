using System.Numerics;
using System.Linq;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared.Chemistry.Reagent;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Utility;
using Robust.Shared.Prototypes;

namespace Content.Client._Eclipse.AdvancedHealth;

/// <summary>A completed examination is a snapshot; the schematic never polls the patient's live health.</summary>
public sealed class MedicalDiagnosticReportWindow : DefaultWindow
{
    private const float ReferenceWidth = 110f;
    private const float ReferenceGap = 16f;

    public MedicalDiagnosticReportWindow(MedicalDiagnosticReport report)
    {
        Title = Loc.GetString("diagnostic-report-title-" + report.Kind.ToString().ToLowerInvariant());
        var available = Vector2.Max(Vector2.One, UserInterfaceManager.WindowRoot.Size - new Vector2(24));
        MinSize = Vector2.Min(new Vector2(380, 360), available);
        SetSize = Vector2.Min(new Vector2(640, 650), available);
        var root = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 8,
            Margin = new Thickness(12),
        };
        Contents.AddChild(root);
        root.AddChild(new Label { Text = Loc.GetString("diagnostic-report-patient", ("patient", report.PatientName)), ClipText = true });
        root.AddChild(new Label { Text = Loc.GetString("diagnostic-report-time", ("time", report.CollectedAt.ToString(@"hh\:mm\:ss"))), ClipText = true });
        if (report.Kind is MedicalDiagnosticKind.XRay or MedicalDiagnosticKind.Ecg)
        {
            root.AddChild(new Label { Text = Loc.GetString("advanced-health-part-" + report.Slot.ToString().ToLowerInvariant()) });
            root.AddChild(report.Kind == MedicalDiagnosticKind.XRay
                ? new MedicalRadiographControl(report) { MinHeight = 250, HorizontalExpand = true }
                : new DiagnosticSchematic(report) { MinHeight = 160, HorizontalExpand = true });
            root.AddChild(new Label { Text = Loc.GetString("diagnostic-schematic"), ClipText = true });
        }
        var scroll = new ScrollContainer { VerticalExpand = true, HorizontalExpand = true, HScrollEnabled = false };
        root.AddChild(scroll);
        var content = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 5, HorizontalExpand = true };
        scroll.AddChild(content);
        if (report.Kind == MedicalDiagnosticKind.Blood)
            AppendLaboratory(content, report);
        else
            foreach (var (key, value) in report.Readings)
                AddText(content, Loc.GetString("diagnostic-reading-" + key, ("value", ClinicalLaboratoryModel.FormatValue(value))));
        foreach (var finding in report.Findings) AddText(content, Loc.GetString(finding));
        var prototypes = IoCManager.Resolve<IPrototypeManager>();
        foreach (var id in report.DetectedConditions)
            if (prototypes.TryIndex<AdvancedDiseasePrototype>(id, out var condition))
                AddText(content, Loc.GetString("diagnostic-condition-detected", ("condition", Loc.GetString(condition.Name))));
        var close = new Button { Text = Loc.GetString("diagnostic-close") };
        close.OnPressed += _ => Close();
        root.AddChild(close);
    }

    private static RichTextLabel AddText(Control parent, string value, Color? color = null)
    {
        var text = new RichTextLabel { HorizontalExpand = true };
        var message = new FormattedMessage();
        message.AddText(value);
        text.SetMessage(message, color ?? Color.FromHex("#cccfc5"));
        parent.AddChild(text);
        return text;
    }

    private static void AppendLaboratory(BoxContainer parent, MedicalDiagnosticReport report)
    {
        var prototypes = IoCManager.Resolve<IPrototypeManager>();
        var fluid = prototypes.TryIndex<ReagentPrototype>(report.BodyFluid, out var reagent)
            ? reagent.LocalizedName
            : report.BodyFluid;
        AddText(parent, Loc.GetString("diagnostic-blood-group", ("group", report.BloodGroup), ("fluid", fluid)));
        foreach (var (name, markers) in ClinicalLaboratoryModel.Sections)
        {
            if (!markers.Any(report.Readings.ContainsKey)) continue;
            parent.AddChild(new Label
            {
                Text = Loc.GetString("diagnostic-section-" + name),
                FontColorOverride = Color.FromHex("#b4c4b1"), Margin = new Thickness(0,12,0,3),
            });
            foreach (var marker in markers)
            {
                if (!report.Readings.TryGetValue(marker, out var value)) continue;
                var phrase = Loc.GetString("diagnostic-reading-" + marker, ("value", ClinicalLaboratoryModel.FormatValue(value)));
                var reference = report.Readings.ContainsKey("hemoglobin")
                    ? ClinicalLaboratoryModel.FormatReference(marker, value) : null;
                var abnormal = reference is not null && (reference.StartsWith('↓') || reference.StartsWith('↑'));
                var color = abnormal ? Color.FromHex("#e4ae77") : Color.FromHex("#dddcd3");
                var row = new Control { HorizontalExpand = true };
                var reading = AddText(row, phrase, color);
                if (reference != null)
                {
                    reading.Margin = new Thickness(0, 0, ReferenceWidth + ReferenceGap, 0);
                    row.AddChild(new Label
                    {
                        Text = reference, SetWidth = ReferenceWidth,
                        HorizontalAlignment = HAlignment.Right, VerticalAlignment = VAlignment.Top,
                        FontColorOverride = abnormal ? color : Color.FromHex("#7e8980"),
                        ToolTip = Loc.GetString("diagnostic-reference"),
                    });
                }
                parent.AddChild(row);
            }
        }
        if (report.Medications.Count == 0)
            return;

        parent.AddChild(new Label { Text = Loc.GetString("diagnostic-section-medications"), Margin = new Thickness(0,12,0,3), FontColorOverride = Color.FromHex("#b4c4b1") });
        foreach (var (drug, quantity) in report.Medications)
            AddText(parent, Loc.GetString("diagnostic-medication", ("drug", prototypes.Index<ReagentPrototype>(drug).LocalizedName), ("value", ClinicalLaboratoryModel.FormatValue(quantity))));
    }

    private sealed class DiagnosticSchematic(MedicalDiagnosticReport report) : Control
    {
        protected override void Draw(DrawingHandleScreen handle)
        {
            base.Draw(handle);
            handle.DrawRect(new UIBox2(Vector2.Zero, Size), Color.FromHex("#080f17"));
            if (report.Kind == MedicalDiagnosticKind.Ecg)
            {
                for (var x = 0; x < Size.X; x += 20)
                    handle.DrawLine(new Vector2(x, 0), new Vector2(x, Size.Y), Color.FromHex("#19322b"));
                for (var y = 0; y < Size.Y; y += 20)
                    handle.DrawLine(new Vector2(0, y), new Vector2(Size.X, y), Color.FromHex("#19322b"));
                var rate = report.Readings.GetValueOrDefault("heart-rate");
                var previous = new Vector2(0, Size.Y / 2);
                // A six-second schematic of the recorded rate, without inventing an arrhythmia model.
                for (var x = 1; x <= (int) Size.X; x++)
                {
                    var phase = rate <= 0 ? 0.6f : x / Math.Max(1f, Size.X) * 6 * rate / 60 % 1;
                    var wave = rate <= 0 ? 0 : MathF.Exp(-MathF.Pow((phase - 0.3f) / 0.025f, 2)) * 48
                        - MathF.Exp(-MathF.Pow((phase - 0.34f) / 0.025f, 2)) * 20;
                    var next = new Vector2(x, Size.Y / 2 - wave);
                    handle.DrawLine(previous, next, Color.FromHex("#91e1b0"));
                    previous = next;
                }
                return;
            }
        }
    }
}
