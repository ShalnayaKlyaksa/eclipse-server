using System.Numerics;
using Content.Shared._Eclipse.AdvancedHealth;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Timing;
using Localization = Robust.Shared.Localization.Loc;

namespace Content.Client._Eclipse.AdvancedHealth;

public sealed class AdvancedCprClientSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    private CprWindow? _window;

    public override void Initialize()
    {
        SubscribeNetworkEvent<AdvancedCprOpenEvent>(ev =>
        {
            _window?.Close();
            _window = new CprWindow(ev, _timing, input => RaiseNetworkEvent(new AdvancedCprInputEvent(ev.Id, input)));
            _window.OnClose += () => RaiseNetworkEvent(new AdvancedCprInputEvent(ev.Id, AdvancedCprInput.Cancel));
            _window.OpenCentered();
        });
        SubscribeNetworkEvent<AdvancedCprStatusEvent>(ev =>
        {
            if (_window?.Id == ev.Id)
                _window.SetStatus(ev.Hits, ev.Feedback, ev.CompressionsPerMinute, ev.Stopped);
        });
    }

    private sealed class CprWindow : BaseWindow
    {
        private readonly IGameTiming _timing;
        private readonly CprMinigameControl _scene = new() { VerticalExpand = true, HorizontalExpand = true };
        private readonly Label _hits = AdvancedHealthTreatmentMinigameWindow.Text("", 13, Color.FromHex("#dadbd3"));
        private readonly Label _prompt = AdvancedHealthTreatmentMinigameWindow.Text("", 13, Color.FromHex("#a8c5b2"));
        private readonly Label _tempo = AdvancedHealthTreatmentMinigameWindow.Text("", 13, Color.FromHex("#a8c5b2"));
        private double? _lastPress;
        private double _period = AdvancedCprRhythm.InitialPeriod;
        private string _feedback = string.Empty;
        private bool _stopped;
        public readonly int Id;

        public CprWindow(AdvancedCprOpenEvent ev, IGameTiming timing, Action<AdvancedCprInput> sendInput)
        {
            Id = ev.Id;
            _timing = timing;
            MouseFilter = MouseFilterMode.Stop;
            Resizable = false;
            var available = Vector2.Max(Vector2.One, UserInterfaceManager.WindowRoot.Size - new Vector2(24));
            MinSize = Vector2.Min(new Vector2(540, 390), available);
            SetSize = Vector2.Min(new Vector2(720, 520), available);
            var shell = new PanelContainer
            {
                PanelOverride = new StyleBoxFlat
                {
                    BackgroundColor = Color.FromHex("#080909"), BorderColor = Color.FromHex("#555a54"),
                    BorderThickness = new Thickness(1),
                },
            };
            AddChild(shell);
            var root = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical };
            shell.AddChild(root);
            var header = new PanelContainer { PanelOverride = new StyleBoxFlat(Color.FromHex("#101210")) };
            root.AddChild(header);
            var heading = new BoxContainer { SeparationOverride = 12, Margin = new Thickness(14, 8) };
            header.AddChild(heading);
            var title = AdvancedHealthTreatmentMinigameWindow.Text(Localization.GetString("advanced-cpr-title"), 16, Color.FromHex("#dddcd3"), true);
            title.HorizontalExpand = true;
            heading.AddChild(title);
            var close = AdvancedHealthTreatmentMinigameWindow.MakeButton("×", Close);
            close.MinSize = new Vector2(30);
            heading.AddChild(close);
            var hint = AdvancedHealthTreatmentMinigameWindow.Text(Localization.GetString("advanced-cpr-hint"), 13, Color.FromHex("#92978f"));
            hint.Margin = new Thickness(14, 7, 14, 0);
            root.AddChild(hint);
            root.AddChild(_scene);
            var footer = new BoxContainer { Margin = new Thickness(14, 6, 14, 12), SeparationOverride = 12 };
            _prompt.HorizontalExpand = true;
            footer.AddChild(_prompt);
            footer.AddChild(_tempo);
            footer.AddChild(_hits);
            root.AddChild(footer);
            _scene.CompressionChanged += pressed =>
            {
                if (pressed)
                    _lastPress = _timing.RealTime.TotalSeconds;
                sendInput(pressed ? AdvancedCprInput.Press : AdvancedCprInput.Release);
            };
            SetStatus(0, AdvancedCprFeedback.FindTempo, 0, false);
        }

        protected override DragMode GetDragModeFor(Vector2 position) => position.Y < 48 ? DragMode.Move : DragMode.None;

        public void SetStatus(int hits, AdvancedCprFeedback feedback, int compressionsPerMinute, bool stopped)
        {
            _stopped = stopped;
            _hits.Text = Localization.GetString("advanced-cpr-hits", ("hits", hits), ("total", AdvancedCprRhythm.TargetCompressions));
            _tempo.Text = compressionsPerMinute > 0
                ? Localization.GetString("advanced-cpr-tempo", ("rate", compressionsPerMinute))
                : string.Empty;
            _scene.Running = !stopped;
            _scene.GoodRhythm = feedback == AdvancedCprFeedback.Good;
            if (_scene.GoodRhythm && compressionsPerMinute > 0)
                _period = 60d / compressionsPerMinute;
            _feedback = Localization.GetString(feedback switch
            {
                AdvancedCprFeedback.Good => "advanced-cpr-good-rhythm",
                AdvancedCprFeedback.TooFast => "advanced-cpr-too-fast",
                AdvancedCprFeedback.TooSlow => "advanced-cpr-too-slow",
                AdvancedCprFeedback.HoldLonger => "advanced-cpr-hold-longer",
                AdvancedCprFeedback.ReleaseSooner => "advanced-cpr-release-sooner",
                AdvancedCprFeedback.ReleaseBetween => "advanced-cpr-release-between",
                _ => "advanced-cpr-find-tempo",
            });
            if (stopped)
                _prompt.Text = Localization.GetString(feedback switch
                {
                    AdvancedCprFeedback.Restarted => "advanced-cpr-restarted",
                    AdvancedCprFeedback.NoPulse => "advanced-cpr-no-pulse",
                    AdvancedCprFeedback.PulsePresent => "advanced-cpr-pulse-present",
                    _ => "advanced-cpr-stopped",
                });
        }

        protected override void FrameUpdate(FrameEventArgs args)
        {
            base.FrameUpdate(args);
            if (_stopped)
                return;

            var elapsed = _timing.RealTime.TotalSeconds - _lastPress;
            _scene.Phase = elapsed is { } seconds && seconds <= _period ? (float) (seconds / _period) : null;
            _prompt.Text = _scene.Aligned ? _feedback : Localization.GetString("advanced-cpr-align");
        }
    }
}
