using System.Numerics;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Input;
using Robust.Shared.Timing;
using SixLabors.ImageSharp.PixelFormats;
using static Content.Client._Eclipse.AdvancedHealth.TreatmentMinigameControl;

namespace Content.Client._Eclipse.AdvancedHealth;

internal sealed class CprMinigameControl : Control
{
    private static readonly Vector2 Canvas = TreatmentMinigameState.Canvas;
    private static readonly Vector2 Sternum = new(320, 203);
    private const float HandScale = 2.23f;

    private readonly TreatmentHandRenderer _hands = new();
    private readonly Vector2[] _lineVertices = new Vector2[6];
    private Vector2 _contact = Sternum;
    private float _pressure;
    private bool _held;
    private ICursor? _handsCursor;

    public bool Running { get; set; } = true;
    public bool GoodRhythm { get; set; }
    public float? Phase { get; set; }
    public bool Aligned => Vector2.DistanceSquared(_contact, Sternum) <= 45 * 45;
    public event Action<bool>? CompressionChanged;

    public CprMinigameControl()
    {
        RectClipContent = true;
        MouseFilter = MouseFilterMode.Stop;
    }

    private float Scale => Math.Min(Size.X / Canvas.X, Size.Y / Canvas.Y);
    private Vector2 Origin => (Size - Canvas * Scale) / 2;
    private Vector2 ToStage(Vector2 point) => (point - Origin) / Math.Max(0.001f, Scale);

    protected override void EnteredTree()
    {
        base.EnteredTree();
        using var blank = new SixLabors.ImageSharp.Image<Rgba32>(8, 8);
        _handsCursor = IoCManager.Resolve<IClyde>().CreateCursor(blank, Vector2i.Zero);
        CustomCursorShape = _handsCursor;
    }

    protected override void ExitedTree()
    {
        CustomCursorShape = null;
        _handsCursor?.Dispose();
        _handsCursor = null;
        base.ExitedTree();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        PointAt(ToStage(args.RelativePosition));
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick)
            return;

        UserInterfaceManager.ControlFocused = this;
        Press(ToStage(args.RelativePosition));
        args.Handle();
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function != EngineKeyFunctions.UIClick)
            return;

        Release();
        args.Handle();
    }

    protected override void ControlFocusExited()
    {
        base.ControlFocusExited();
        Release();
    }

    private void PointAt(Vector2 point)
    {
        if (!_held && Running)
            _contact = Vector2.Clamp(point, new Vector2(43), Canvas - new Vector2(43));
    }

    private void Press(Vector2 point)
    {
        PointAt(point);
        if (!Running || _held || !Aligned)
            return;

        _held = true;
        CompressionChanged?.Invoke(true);
    }

    private void Release()
    {
        if (!_held)
            return;

        _held = false;
        if (Running)
            CompressionChanged?.Invoke(false);
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        var step = args.DeltaSeconds * (_held && Running ? 17f : -8f);
        _pressure = Math.Clamp(_pressure + step, 0f, 1f);
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        handle.DrawRect(PixelSizeBox, Background);
        var previous = handle.GetTransform();
        handle.SetTransform(Matrix3x2.CreateScale(Scale * UIScale) * Matrix3x2.CreateTranslation(Origin * UIScale) * previous);
        try
        {
            var displacement = new Vector2(0, 13 * _pressure);
            var contact = _contact + displacement;
            _hands.Draw(handle, contact + new Vector2(7, 12), TreatmentHandPose.Press,
                scale: HandScale, rotation: -0.48f, modulate: Color.FromHex("#abaaa6"));
            _hands.Draw(handle, contact + new Vector2(-6, -6), TreatmentHandPose.Press,
                scale: HandScale, rotation: 0.47f, mirror: true);

            if (Running)
            {
                var color = Aligned ? Accent : Muted;
                var target = Sternum + displacement;
                var vertices = _lineVertices.AsSpan();
                DrawRing(handle, vertices, target, 34, color.WithAlpha(GoodRhythm ? 0.90f : 0.59f));
                if (Phase is { } phase)
                    DrawRing(handle, vertices, target, 34f + (1f - phase) * 29f, Accent.WithAlpha(0.31f), 1f);
            }
        }
        finally
        {
            handle.SetTransform(previous);
        }
    }
}
