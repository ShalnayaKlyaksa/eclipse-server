using System.Numerics;
using Content.Shared._Eclipse.AdvancedHealth;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Input;
using Robust.Shared.Timing;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Client._Eclipse.AdvancedHealth;

internal sealed class TreatmentMinigameControl : Control
{
    internal static readonly Color Background = Color.FromHex("#0e1012");
    private static readonly Color Steel = Color.FromHex("#d8d1c3");
    internal static readonly Color Muted = Color.FromHex("#747a77");
    internal static readonly Color Accent = Color.FromHex("#afc4ae");
    private static readonly Color TissueFill = Color.FromHex("#211d21");
    private static readonly Color TissueEdge = Color.FromHex("#a38880");
    private static readonly Color PainTint = Color.FromHex("#d8989a");
    private readonly ForeignBodyKind _foreignBody;
    private float _syringeCapacity;
    private readonly float _startingDose;
    private float _pain;
    private float _skin = 1;
    private readonly bool _hasTool;
    private readonly int _maxSegments;
    private readonly float _durability;
    private readonly DressingMaterial _dressing;
    private float _bleed;
    private readonly float _perSegment;
    private readonly Texture[] _blood;
    private readonly Font _font = HealthMenuStyle.Mono(12);
    private readonly Texture _forceps;
    private readonly Texture _shard;
    private readonly Texture _glass;
    private readonly Texture _bullet;
    private readonly Texture _syringe;
    private readonly Texture _syringePlunger;
    private readonly TreatmentHandRenderer _hands = new();
    private readonly Vector2[] _lineVertices = new Vector2[6];
    private readonly Vector2[] _irrigationBottleVertices = new Vector2[IrrigationBottle.Length + 2];
    private bool _pointerInside;
    private bool _reported;
    private ICursor? _toolCursor;
    public TreatmentMinigameState State { get; private set; }
    public event Action<MinigameResult>? OnFinished;
    public event Action? OnCancel;
    public event Action<float>? OnInjury;
    public event Action<float>? OnNeedleBroken;
    public bool IsRunning => State.Running;
    public int CompletedSegments => State.CompletedSegments;
    public int RemainingBandagePercent => Math.Max(0, (int) MathF.Round(_durability - CompletedSegments));
    public int IrrigationSpentPercent => Math.Min((int) _durability,
        (int) MathF.Floor(State.Progress * AdvancedWoundIrrigationComponent.PercentPerTreatment + 0.0001f));
    public int RemainingIrrigationPercent => Math.Max(0, (int) _durability - IrrigationSpentPercent);

    public TreatmentMinigameControl(AdvancedTreatmentType treatment, float pain, bool hasTool,
        int maxSegments, float durability, float bleed, float perSegment, ForeignBodyKind foreignBody = ForeignBodyKind.Unknown, float dose = 0,
        float syringeCapacity = 15, DressingMaterial dressing = DressingMaterial.Gauze)
    {
        _foreignBody = foreignBody;
        _syringeCapacity = Math.Max(0.001f, syringeCapacity);
        _startingDose = dose;
        _pain = pain;
        _hasTool = hasTool;
        _maxSegments = maxSegments;
        _durability = durability;
        _dressing = dressing;
        _bleed = bleed;
        _perSegment = perSegment;
        State = new TreatmentMinigameState(treatment, pain, hasTool, maxSegments);
        State.OnInjury += severity => OnInjury?.Invoke(severity);
        State.OnNeedleBroken += depth => OnNeedleBroken?.Invoke(depth);
        State.SetInjectionContents(0, _startingDose, _syringeCapacity);
        var cache = IoCManager.Resolve<IResourceCache>();
        const string directory = "/Textures/_Eclipse/Interface/AdvancedHealth/Treatment";
        _blood = new[] { HealthMenuStyle.Tex("blood_s"), HealthMenuStyle.Tex("blood"), HealthMenuStyle.Tex("blood_b") };
        _forceps = cache.GetResource<TextureResource>($"{directory}/forceps.png").Texture;
        _shard = cache.GetResource<TextureResource>($"{directory}/shard.png").Texture;
        _glass = cache.GetResource<TextureResource>($"{directory}/glass.png").Texture;
        _bullet = cache.GetResource<TextureResource>($"{directory}/bullet.png").Texture;
        _syringe = cache.GetResource<TextureResource>($"{directory}/syringe.png").Texture;
        _syringePlunger = cache.GetResource<TextureResource>($"{directory}/syringe-plunger.png").Texture;
        MouseFilter = MouseFilterMode.Stop;
        RectClipContent = true;
    }

    public void Restart()
    {
        State = new TreatmentMinigameState(State.Treatment, _pain, _hasTool, _maxSegments);
        State.OnInjury += severity => OnInjury?.Invoke(severity);
        State.OnNeedleBroken += depth => OnNeedleBroken?.Invoke(depth);
        State.SetInjectionContents(0, _startingDose, _syringeCapacity);
    }

    public void SetMedicalState(float operatorPain, float bleeding, float skin)
    {
        _pain = Math.Clamp(operatorPain, 0, 1);
        _bleed = Math.Max(0, bleeding);
        _skin = Math.Clamp(skin, 0, 1);
        State.SetPain(_pain);
    }

    public void SetInjectionAmount(float injected, float remaining, float? capacity = null)
    {
        if (capacity is > 0 && float.IsFinite(capacity.Value)) _syringeCapacity = capacity.Value;
        State.SetInjectionContents(injected, remaining, _syringeCapacity);
    }

    private float StageScale => Math.Min(Size.X / TreatmentMinigameState.Canvas.X, Size.Y / TreatmentMinigameState.Canvas.Y);
    private Vector2 StageOrigin => (Size - TreatmentMinigameState.Canvas * StageScale) / 2;
    private Vector2 ToStage(Vector2 point) => (point - StageOrigin) / Math.Max(0.001f, StageScale);

    protected override void EnteredTree()
    {
        base.EnteredTree();
        // The hand/tool is the pointer; keep the OS arrow out of the manipulation area.
        using var blank = new SixLabors.ImageSharp.Image<Rgba32>(8, 8);
        _toolCursor = IoCManager.Resolve<IClyde>().CreateCursor(blank, Vector2i.Zero);
        CustomCursorShape = _toolCursor;
    }

    protected override void ExitedTree()
    {
        CustomCursorShape = null;
        _toolCursor?.Dispose();
        _toolCursor = null;
        State.CancelGrip();
        base.ExitedTree();
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function == EngineKeyFunctions.UIRightClick)
        {
            State.CancelGrip();
            OnCancel?.Invoke();
            args.Handle();
            return;
        }
        if (args.Function != EngineKeyFunctions.UIClick) return;
        _pointerInside = true;
        State.Press(ToStage(args.RelativePosition));
        args.Handle();
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function != EngineKeyFunctions.UIClick) return;
        State.Move(ToStage(args.RelativePosition));
        State.Release();
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        _pointerInside = true;
        State.Move(ToStage(args.RelativePosition));
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        _pointerInside = false;
    }

    protected override void ControlFocusExited()
    {
        base.ControlFocusExited();
        State.CancelGrip();
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        if (State.Running)
        {
            _reported = false;
            State.Update(args.DeltaSeconds);
        }
        if (!State.Running && !_reported)
        {
            _reported = true;
            OnFinished?.Invoke(new MinigameResult(State.Success, State.Quality));
        }
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        handle.DrawRect(PixelSizeBox, Background);
        var previous = handle.GetTransform();
        var scale = StageScale * UIScale;
        handle.SetTransform(Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(StageOrigin * UIScale) * previous);
        try
        {
            switch (State.Mode)
            {
                case AdvancedTreatmentType.ForeignBodyRemoval: DrawExtraction(handle); break;
                case AdvancedTreatmentType.Injection: DrawSyringe(handle); break;
                case AdvancedTreatmentType.Suture: DrawSuture(handle); break;
                case AdvancedTreatmentType.SurgicalAccess: DrawIncision(handle); break;
                case AdvancedTreatmentType.SurgicalRetraction: DrawRetraction(handle); break;
                case AdvancedTreatmentType.InternalHemostasis: DrawVessels(handle); break;
                case AdvancedTreatmentType.Splint: DrawSplint(handle); break;
                case AdvancedTreatmentType.Bandage:
                case AdvancedTreatmentType.PressureBandage: DrawWrap(handle); break;
                case AdvancedTreatmentType.Tourniquet: DrawTourniquet(handle); break;
                case AdvancedTreatmentType.WoundCleaning: DrawIrrigation(handle); break;
                case AdvancedTreatmentType.LocalAnesthesia: DrawRegionalAnesthesia(handle); break;
                case AdvancedTreatmentType.MicrobiologyTest: DrawSwab(handle); break;
                default: DrawCompression(handle); break;
            }
        }
        finally { handle.SetTransform(previous); }
    }

    private void Line(DrawingHandleScreen h, Vector2 a, Vector2 b, Color color, float width = 1)
        => Stroke(h, _lineVertices, a, b, color, width);

    private void DrawRetraction(DrawingHandleScreen h)
    {
        DrawTissue(h);
        var center = TreatmentMinigameState.Center;
        var grip = State.RetractorGrip;
        var rest = TreatmentMinigameState.RetractorRest;
        var stop = TreatmentMinigameState.RetractorStop;
        var span = 6 + 33 * State.RetractionOpening;

        Line(h, rest, stop, Muted.WithAlpha(0.4f), 2);
        Ring(h, stop, 16, Accent.WithAlpha(0.75f));
        for (var side = -1; side <= 1; side += 2)
        {
            var jaw = center + new Vector2(side * span, 3);
            var shoulder = jaw + new Vector2(side * 13, 23);
            Line(h, center + new Vector2(0, -40), jaw, PainTint.WithAlpha(0.68f), 2);
            Line(h, jaw, center + new Vector2(0, 32), PainTint.WithAlpha(0.68f), 2);
            Line(h, jaw - new Vector2(0, 13), jaw, Steel, 4);
            Line(h, jaw, shoulder, Steel, 4);
            Line(h, shoulder, grip, Steel, 3);
        }

        h.DrawCircle(grip, 11, Background);
        Ring(h, grip, 11, State.Progress >= 1 ? Accent : Steel, 2);
        if (State.Progress > 0)
            DrawArc(h, stop, 16, -MathF.PI / 2, MathF.Tau * State.Progress, 3, Accent);
        DrawHand(h, State.Engaged || !_pointerInside ? grip : State.Cursor, State.Engaged);
    }

    internal static void Stroke(DrawingHandleScreen h, Span<Vector2> vertices, Vector2 a, Vector2 b, Color color, float width)
    {
        var delta = b - a;
        if (delta.LengthSquared() < 0.001f) return;
        var normal = Vector2.Normalize(new Vector2(-delta.Y, delta.X)) * width / 2;
        vertices[0] = a + normal;
        vertices[1] = a - normal;
        vertices[2] = vertices[3] = b + normal;
        vertices[4] = a - normal;
        vertices[5] = b - normal;
        h.DrawPrimitives(DrawPrimitiveTopology.TriangleList, vertices, color);
    }

    private static readonly Vector2[] BoneOutline =
    {
        new(11, -20), new(30, -12), new(118, -12), new(129, -25), new(143, -27),
        new(156, -18), new(160, -5), new(155, 3), new(160, 15), new(150, 26),
        new(136, 27), new(122, 14), new(31, 12), new(13, 20), new(21, 7),
        new(7, -2), new(20, -8),
    };
    private void Path(DrawingHandleScreen h, Vector2 origin, Vector2[] points, Color color, float width = 2, bool mirror = false)
        => Outline(h, _lineVertices, origin, points, color, width, mirror);

    private static void Outline(DrawingHandleScreen h, Span<Vector2> vertices, Vector2 origin, Vector2[] points,
        Color color, float width, bool mirror)
    {
        Vector2 Point(Vector2 p) => origin + new Vector2(mirror ? -p.X : p.X, p.Y);
        for (var i = 0; i < points.Length; i++)
            Stroke(h, vertices, Point(points[i]), Point(points[(i + 1) % points.Length]), color, width);
    }

    private void Ring(DrawingHandleScreen h, Vector2 center, float radius, Color color, float width = 2)
        => DrawRing(h, _lineVertices, center, radius, color, width);

    internal static void DrawRing(DrawingHandleScreen h, Span<Vector2> vertices, Vector2 center, float radius, Color color, float width = 2)
    {
        var previous = center + new Vector2(radius, 0);
        for (var i = 1; i <= 80; i++)
        {
            var angle = i * MathF.Tau / 80;
            var next = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
            Stroke(h, vertices, previous, next, color, width);
            previous = next;
        }
    }

    private Color HandTint => Color.InterpolateBetween(Color.White, PainTint, _pain);

    private void DrawHand(DrawingHandleScreen h, Vector2 tip, bool gripping, float rotation = 0f)
        => _hands.Draw(h, tip, gripping ? TreatmentHandPose.Grip : TreatmentHandPose.Open,
            rotation: rotation, modulate: HandTint);

    private void TissueLine(DrawingHandleScreen h, Vector2 start, Vector2 end, Color color, float width = 1)
    {
        const int segments = 96;
        for (var i = 0; i < segments; i++)
        {
            var t = (i + 0.5f) / segments;
            var fade = Math.Clamp(Math.Min(t, 1 - t) / 0.2f, 0, 1);
            fade *= fade * (3 - 2 * fade);
            Line(h, Vector2.Lerp(start, end, (float) i / segments),
                Vector2.Lerp(start, end, (float) (i + 1) / segments), color.WithAlpha(color.A * fade), width);
        }
    }

    private void DrawTissue(DrawingHandleScreen h, float left = 90, float right = 550, float top = 180, float bottom = 260)
    {
        const int fadeSteps = 10;
        const int fadeWidth = 65;
        var step = (float) fadeWidth / fadeSteps;
        var height = bottom - top;
        for (var i = 0; i < fadeSteps; i++)
        {
            var tint = Color.InterpolateBetween(Background, TissueFill, (i + 0.5f) / fadeSteps);
            h.DrawRect(UIBox2.FromDimensions(new Vector2(left + i * step, top), new Vector2(step, height)), tint);
            h.DrawRect(UIBox2.FromDimensions(new Vector2(right - (i + 1) * step, top), new Vector2(step, height)), tint);
        }
        h.DrawRect(new UIBox2(left + fadeWidth, top, right - fadeWidth, bottom), TissueFill);
        TissueLine(h, new Vector2(left, top), new Vector2(right, top), TissueEdge, 2);
        TissueLine(h, new Vector2(left, bottom), new Vector2(right, bottom), TissueEdge.WithAlpha(0.45f));
    }

    private void DrawIncision(DrawingHandleScreen h)
    {
        DrawTissue(h);
        for (var i = 0; i < 56; i++)
        {
            var t = i / 56f;
            Line(h, State.IncisionPoint(t), State.IncisionPoint((i + 1) / 56f),
                t < State.Progress ? Color.FromHex("#a96b61") : Accent.WithAlpha(0.3f), t < State.Progress ? 5 : 1);
            if (t < State.Progress)
                Line(h, State.IncisionPoint(t), State.IncisionPoint((i + 1) / 56f), Background, 1.5f);
        }
        var next = State.IncisionPoint(State.Progress);
        Ring(h, next, 14, Accent.WithAlpha(0.6f));
        DrawBleeding(h, next + new Vector2(-18, 24));
        var tip = State.Engaged ? State.Cursor : _pointerInside ? State.Cursor : next + new Vector2(72, -35);
        var previous = h.GetTransform();
        h.SetTransform(Matrix3x2.CreateTranslation(-tip) * Matrix3x2.CreateRotation(-0.45f)
            * Matrix3x2.CreateTranslation(tip) * previous);
        Path(h, tip, ScalpelBlade, Steel, 2);
        Line(h, tip + new Vector2(8, 24), tip + new Vector2(8, 56), Muted, 2);
        Line(h, tip + new Vector2(8, 55), tip + new Vector2(15, 147), Muted, 14);
        Line(h, tip + new Vector2(4, 56), tip + new Vector2(11, 145), Steel, 2);
        Line(h, tip + new Vector2(12, 56), tip + new Vector2(19, 145), Steel, 2);
        for (var y = 65; y <= 112; y += 6)
            Line(h, tip + new Vector2(5 + (y - 55) * 0.07f, y), tip + new Vector2(12 + (y - 55) * 0.07f, y - 2), Steel.WithAlpha(0.6f));
        DrawHand(h, tip + new Vector2(18, 91), true);
        h.SetTransform(previous);
    }

    private static readonly Vector2[] ScalpelBlade =
    {
        new(0, 0), new(1, 23), new(4, 44), new(9, 55), new(14, 50), new(13, 31), new(8, 10),
    };

    private void DrawVessels(DrawingHandleScreen h)
    {
        DrawTissue(h);
        // A retracted wound uses the same restrained tissue contours as extraction and suturing.
        for (var i = 0; i < 40; i++)
        {
            var a = i * MathF.Tau / 40;
            var b = (i + 1) * MathF.Tau / 40;
            Line(h, new Vector2(320 + MathF.Cos(a) * 166, 200 + MathF.Sin(a) * 68),
                new Vector2(320 + MathF.Cos(b) * 166, 200 + MathF.Sin(b) * 68), Color.FromHex("#99675d"), 2);
        }
        for (var i = 0; i < 3; i++)
        {
            var point = State.VesselPoint(i);
            var color = i < State.ClampedVessels ? Accent.WithAlpha(0.7f) : Color.FromHex("#b4776e");
            Line(h, point - new Vector2(25, 30), point - new Vector2(3, 5), color, 5);
            Line(h, point + new Vector2(3, 5), point + new Vector2(24, 43), color, 5);
            Line(h, point - new Vector2(25, 30), point - new Vector2(3, 5), Background, 1.5f);
            Line(h, point + new Vector2(3, 5), point + new Vector2(24, 43), Background, 1.5f);
            Line(h, point + new Vector2(14, 22), point + new Vector2(38, 14), color.WithAlpha(0.6f), 2);
            if (i == State.ClampedVessels)
            {
                Ring(h, point, 14, Accent.WithAlpha(0.55f));
                var pulse = 12 + MathF.Sin(State.Time * 6) * 2;
                h.DrawTextureRect(_blood[0], UIBox2.FromDimensions(point + new Vector2(-pulse, 8), new Vector2(pulse * 2)));
            }
            if (i < State.ClampedVessels)
                Line(h, point - new Vector2(10, 5), point + new Vector2(10, 5), Steel, 3);
        }
        var tip = State.Engaged ? State.CurrentVessel : _pointerInside ? State.Cursor : State.CurrentVessel + new Vector2(76, -40);
        DrawForceps(h, tip, State.Engaged);
    }

    private void DrawPuncture(DrawingHandleScreen h, Vector2 point)
    {
        var damage = Math.Clamp((1 - _skin) * 2 + State.InjuryFlash * 0.4f, 0, 1);
        h.DrawCircle(point, 7 + damage * 10, Color.FromHex("#653c37").WithAlpha(0.4f + damage * 0.3f));
        Line(h, point - new Vector2(8 + damage * 15, damage * 3), point + new Vector2(8 + damage * 15, damage * 3), Color.FromHex("#ad4b45"), 2 + damage * 2);
        Line(h, point - new Vector2(8, 0), point + new Vector2(8, 0), Color.FromHex("#bd8073"), 2);
    }

    private void DrawBleeding(DrawingHandleScreen h, Vector2 center, float size = 96)
    {
        var remaining = Math.Max(0, _bleed - CompletedSegments * _perSegment);
        var level = BodyPartState.GetBleedingLevel(remaining / 0.06f);
        if (level == BleedingLevel.None) return;
        h.DrawTextureRect(_blood[(int) level - 1],
            UIBox2.FromDimensions(center - new Vector2(size / 2), new Vector2(size)));
    }

    private void DrawExtraction(DrawingHandleScreen h)
    {
        DrawTissue(h);
        DrawPuncture(h, new Vector2(320, 196));
        DrawBleeding(h, new Vector2(276, 230));
        var shard = State.ShardPosition;
        if (!State.Success)
        {
            if (_foreignBody == ForeignBodyKind.Organ)
            {
                h.DrawCircle(shard, 15f, Color.FromHex("#984751"));
                h.DrawCircle(shard + new Vector2(-6f, -4f), 10f, Color.FromHex("#b35961"));
            }
            else if (_foreignBody == ForeignBodyKind.Needle)
            {
                Line(h, shard - new Vector2(0, 22), shard + new Vector2(0, 20), Steel, 2);
                Line(h, shard - new Vector2(0, 22), shard - new Vector2(4, 18), Muted, 2);
            }
            else
            {
                var texture = _foreignBody switch { ForeignBodyKind.Glass => _glass, ForeignBodyKind.Bullet => _bullet, _ => _shard };
                h.DrawTextureRect(texture, UIBox2.FromDimensions(shard - new Vector2(17, 22), new Vector2(34, 44)));
            }
            if (!State.Engaged)
            {
                Line(h, shard - new Vector2(25, 8), shard - new Vector2(25, 20), Accent, 2);
                Line(h, shard - new Vector2(25, 20), shard - new Vector2(13, 20), Accent, 2);
                Line(h, shard + new Vector2(25, 8), shard + new Vector2(25, 20), Accent, 2);
                Line(h, shard + new Vector2(25, 20), shard + new Vector2(13, 20), Accent, 2);
            }
        }
        var tip = State.Engaged ? shard : _pointerInside ? State.Cursor : shard + new Vector2(76, -40);
        if (State.UsesForceps)
            DrawForceps(h, tip, State.Engaged);
        else
            DrawHand(h, tip, State.Engaged);
    }

    private void DrawForceps(DrawingHandleScreen h, Vector2 tip, bool closed)
    {
        var old = h.GetTransform();
        h.SetTransform(Matrix3x2.CreateTranslation(-tip) * Matrix3x2.CreateRotation(-0.28f) * Matrix3x2.CreateTranslation(tip) * old);
        var frame = closed ? 48 : 0;
        h.DrawTextureRectRegion(_forceps, new UIBox2(tip.X - 36, tip.Y - 6, tip.X + 36, tip.Y + 162),
            new UIBox2(frame, 0, frame + 48, 112));
        DrawHand(h, tip + new Vector2(12, 91), true);
        h.SetTransform(old);
    }

    private void DrawSyringe(DrawingHandleScreen h)
    {
        DrawTissue(h, left: 45, right: 595, top: TreatmentMinigameState.TissueSurface,
            bottom: TreatmentMinigameState.TissueSurface + 44);
        if (State.NeedleInserted || State.NeedleBroken)
            DrawPuncture(h, new Vector2(State.NeedleBroken ? State.BrokenNeedlePosition.X : State.SyringeTip.X, TreatmentMinigameState.TissueSurface));
        if (State.NeedleBroken)
        {
            var embedded = State.BrokenNeedlePosition;
            Line(h, new Vector2(embedded.X, TreatmentMinigameState.TissueSurface - 3), embedded, Steel, 2);
            Line(h, new Vector2(embedded.X - 3, TreatmentMinigameState.TissueSurface - 5), new Vector2(embedded.X + 2, TreatmentMinigameState.TissueSurface - 2), Steel, 2);
        }
        var tip = State.SyringeTip + new Vector2(0, -State.NeedleKick * 2);
        var pivot = State.SyringePivot;
        var before = h.GetTransform();
        h.SetTransform(Matrix3x2.CreateTranslation(-pivot) * Matrix3x2.CreateRotation(State.SyringeAngle) * Matrix3x2.CreateTranslation(pivot) * before);
        var origin = tip - new Vector2(32, TreatmentMinigameState.SyringeTipY);
        var size = new Vector2(64, TreatmentMinigameState.SyringeHeight);
        h.DrawTextureRect(_syringePlunger, UIBox2.FromDimensions(origin + new Vector2(0, State.PistonTravel), size));
        var liquidTop = TreatmentMinigameState.ChamberTop + State.PistonTravel;
        if (liquidTop < TreatmentMinigameState.ChamberBottom)
        {
            var left = origin + new Vector2(22, liquidTop);
            var right = origin + new Vector2(42, TreatmentMinigameState.ChamberBottom);
            h.DrawRect(new UIBox2(left.X, left.Y, right.X, right.Y), Color.FromHex("#528e96").WithAlpha(0.65f));
            Line(h, left, new Vector2(right.X, left.Y), Color.FromHex("#9ac2be").WithAlpha(0.7f));
        }
        if (State.NeedleBroken)
            h.DrawTextureRectRegion(_syringe, UIBox2.FromDimensions(origin, new Vector2(64, 180)), new UIBox2(0, 0, 64, 180));
        else h.DrawTextureRect(_syringe, UIBox2.FromDimensions(origin, size));
        var hand = State.PlungerHeld ? State.PlungerGrip + new Vector2(12, 8)
            : State.Engaged ? State.SyringeGrip + new Vector2(12, 0)
            : _pointerInside ? State.Cursor : State.SyringeGrip + new Vector2(12, 0);
        h.SetTransform(before);
        var gripping = State.Engaged || !_pointerInside;
        DrawHand(h, hand, gripping, gripping ? State.SyringeAngle - 0.95f : 0f);
    }

    private void DrawSuture(DrawingHandleScreen h)
    {
        DrawTissue(h);
        DrawBleeding(h, new Vector2(155, 240));
        var torn = Math.Clamp(1 - _skin + State.InjuryFlash * 0.2f, 0, 1);
        var thread = Color.FromHex("#c5b8a8");
        // Each tightened stitch brings only its own wound edges together.
        for (var i = 0; i < State.StitchCount; i++)
        {
            var closure = i < State.Stitch ? 1 : i == State.Stitch ? State.WoundClosure : 0;
            var x = 198 + i * 64;
            var gap = (6 + torn * 8) * (1 - closure);
            Line(h, new Vector2(x, 222 - gap), new Vector2(x + 64, 222 - gap), Color.FromHex("#a7665b"), 2);
            Line(h, new Vector2(x, 222 + gap), new Vector2(x + 64, 222 + gap), Color.FromHex("#83473f"), 2);
            var a = State.StitchPoint(i, false);
            var b = State.StitchPoint(i, true);
            if (i < State.Stitch)
            {
                Line(h, a, b, thread, 2);
                Ring(h, (a + b) / 2, 3, thread, 2);
            }
            else
            {
                h.DrawCircle(a, 2.5f, Color.FromHex("#80443e"));
                h.DrawCircle(b, 2.5f, Color.FromHex("#80443e"));
            }
        }
        var index = Math.Min(State.Stitch, State.StitchCount - 1);
        var entry = State.StitchPoint(index, false);
        var exit = State.StitchPoint(index, true);
        var tip = State.NeedlePosition;
        if (State.SuturePhase is StitchPhase.Position or StitchPhase.Pass)
        {
            Ring(h, entry, 10, Accent, 1.5f);
            for (var i = 0; i < 12; i++)
                Line(h, State.NeedlePath(index, i / 12f), State.NeedlePath(index, (i + 1) / 12f),
                    Accent.WithAlpha(0.45f), 2);
            Ring(h, exit, 7, Accent, 1.5f);
        }
        if (State.SuturePhase != StitchPhase.Position)
        {
            var start = State.SuturePhase == StitchPhase.Pass ? State.StitchPoint(index, false) : exit;
            var slack = State.SuturePhase == StitchPhase.Pass ? 22 : Math.Max(0, 25 * (1 - State.ThreadTension));
            var color = State.ThreadTension > 1.25f ? Color.FromHex("#e85b50") : thread;
            var last = start;
            for (var i = 1; i <= 24; i++)
            {
                var t = i / 24f;
                var point = Vector2.Lerp(start, tip, t) + new Vector2(0, MathF.Sin(t * MathF.PI) * slack);
                Line(h, last, point, color, 1.5f);
                last = point;
            }
        }
        if (State.SuturePhase == StitchPhase.Tension)
        {
            var color = State.ThreadTension is >= 0.88f and <= 1.12f ? Accent : Muted;
            Ring(h, exit, 88, color.WithAlpha(0.55f), 1.5f);
        }
        if (State.SuturePhase == StitchPhase.Knot)
        {
            var centre = State.KnotCenter;
            var radius = State.KnotTied ? 3 : 18;
            for (var i = 0; i < 36; i++)
            {
                var a = i * MathF.Tau / 36;
                var b = (i + 1) * MathF.Tau / 36;
                Line(h, centre + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius,
                    centre + new Vector2(MathF.Cos(b), MathF.Sin(b)) * radius,
                    i / 36f <= State.KnotProgress ? thread : thread.WithAlpha(0.2f), 1.5f);
            }
        }
        var angle = State.NeedleAngle;
        var rotation = Matrix3x2.CreateRotation(angle);
        var centreNeedle = tip + Vector2.Transform(new Vector2(-17, 0), rotation);
        for (var i = 0; i < 16; i++)
        {
            var a = angle + i * 0.15f;
            var b = a + 0.15f;
            Line(h, centreNeedle + new Vector2(MathF.Cos(a), MathF.Sin(a)) * 17,
                centreNeedle + new Vector2(MathF.Cos(b), MathF.Sin(b)) * 17, Steel, 2);
        }
        if (_pointerInside || State.Engaged)
            DrawHand(h, State.Cursor, State.Engaged);
    }

    private void DrawSplint(DrawingHandleScreen h)
    {
        var c = TreatmentMinigameState.Center;
        DrawTissue(h, top: c.Y - 66, bottom: c.Y + 54);
        Path(h, c, BoneOutline, Steel, 3, mirror: true);
        Path(h, c, BoneOutline, Muted.WithAlpha(0.5f), 2);
        Path(h, c + State.BoneOffset, BoneOutline, State.Progress >= 1 ? Accent : Steel, 3);
        Line(h, c + new Vector2(-140, 0), c - new Vector2(28, 0), Muted, 2);
        Line(h, c + State.BoneOffset + new Vector2(30, 0), c + State.BoneOffset + new Vector2(139, 0), Muted, 2);
        if (!State.Engaged)
            Ring(h, c + State.BoneOffset, 22, Muted);
        var cursor = _pointerInside ? State.Cursor : c + State.BoneOffset + new Vector2(32, 32);
        DrawHand(h, cursor, State.Engaged);
    }

    private const int ArcSteps = 96;
    private readonly Vector2[] _arcVertices = new Vector2[2 * (ArcSteps + 1)];
    private const float BandageCoreRadius = 10f;

    internal static float BandageRollRadius(float remainingPercent)
    {
        var remaining = Math.Clamp(remainingPercent / 100f, 0f, 1f);
        // Exaggerate the outer wraps so that spending a few percent is visible at UI scale.
        return BandageCoreRadius + 42f * (0.65f * remaining + 0.35f * MathF.Pow(remaining, 8f));
    }

    private void DrawWrap(DrawingHandleScreen h)
    {
        const float limbRadius = 103;
        const float handScale = 2.8f;
        var center = TreatmentMinigameState.Center;
        var material = _dressing switch
        {
            DressingMaterial.Pressure => Color.FromHex("#829cac"),
            DressingMaterial.Cloth => Color.FromHex("#ac9475"),
            DressingMaterial.Silk => Color.FromHex("#a29aaf"),
            _ => Color.FromHex("#a7b5a3"),
        };
        var unwound = State.UnwoundBandagePercent;
        var radius = BandageRollRadius(_durability - unwound);
        var spool = State.WrapSpoolPosition;
        var covered = unwound * TreatmentMinigameState.SegmentAngle;
        var feedAngle = MathF.Atan2(spool.Y - center.Y, spool.X - center.X);
        var feedDirection = new Vector2(MathF.Cos(feedAngle), MathF.Sin(feedAngle));

        h.DrawCircle(center, limbRadius, Color.FromHex("#322b31"));
        DrawArc(h, center, limbRadius, 0, MathF.Tau, 3, TissueEdge);
        DrawArc(h, center, limbRadius + 2, MathF.PI, Math.Min(MathF.Tau, covered), 7, material);
        if (covered > MathF.Tau)
            DrawArc(h, center, limbRadius + 4, MathF.PI, covered % MathF.Tau, 2, Steel.WithAlpha(0.9f));

        DrawPuncture(h, center);
        DrawBleeding(h, center + new Vector2(0, 41), size: 55);
        if (unwound <= 0.001f)
            DrawWrapDirection(h, center);

        if (radius > BandageCoreRadius)
        {
            var attached = center + feedDirection * (limbRadius + 2);
            var loose = spool - feedDirection * radius;
            if (Vector2.Dot(loose - attached, feedDirection) > 0)
                Line(h, attached, loose, material, 6);
            h.DrawCircle(spool, radius, material);
            DrawArc(h, spool, radius - 0.75f, 0, MathF.Tau, 1.5f, Steel);

            var revolutions = (radius - BandageCoreRadius) / 7f;
            var samples = (int) MathF.Ceiling(revolutions * 20);
            var previous = loose;
            for (var i = 1; i <= samples; i++)
            {
                var t = (float) i / samples;
                var angle = feedAngle + MathF.PI - MathF.Tau * revolutions * t;
                var next = spool + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) *
                    (radius + (BandageCoreRadius - radius) * t);
                Line(h, previous, next, Background.WithAlpha(0.4f), 2);
                previous = next;
            }
        }

        h.DrawCircle(spool, BandageCoreRadius, Background);
        Ring(h, spool, BandageCoreRadius, material, 1.5f);
        if (State.Engaged || !_pointerInside)
        {
            _hands.Draw(h, spool - new Vector2(0, radius * 0.79f), TreatmentHandPose.Grip,
                scale: handScale, modulate: HandTint);
        }
        else
        {
            _hands.Draw(h, State.Cursor, TreatmentHandPose.Open, scale: handScale, modulate: HandTint);
        }
    }

    private void DrawWrapDirection(DrawingHandleScreen h, Vector2 center)
    {
        const float start = 3.35f;
        const float end = 4.12f;
        const float radius = 74;
        var color = Accent.WithAlpha(0.6f);
        DrawArc(h, center, radius, start, end - start, 2, color);
        var tip = center + new Vector2(MathF.Cos(end), MathF.Sin(end)) * radius;
        var direction = new Vector2(-MathF.Sin(end), MathF.Cos(end));
        var normal = new Vector2(-direction.Y, direction.X) * 5;
        Line(h, tip - direction * 9 + normal, tip, color, 2);
        Line(h, tip - direction * 9 - normal, tip, color, 2);
    }

    private void DrawArc(DrawingHandleScreen h, Vector2 center, float radius, float start, float sweep,
        float width, Color color)
    {
        if (sweep <= 0)
            return;

        var count = (int) MathF.Ceiling(sweep / MathF.Tau * ArcSteps);
        for (var i = 0; i <= count; i++)
        {
            var angle = start + sweep * i / count;
            var normal = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            _arcVertices[i * 2] = center + normal * (radius - width / 2);
            _arcVertices[i * 2 + 1] = center + normal * (radius + width / 2);
        }
        h.DrawPrimitives(DrawPrimitiveTopology.TriangleStrip, _arcVertices.AsSpan(0, (count + 1) * 2), color);
    }

    private void DrawTourniquet(DrawingHandleScreen h)
    {
        var c = TreatmentMinigameState.Center;
        h.DrawCircle(c, 116, TissueFill);
        Ring(h, c, 116, TissueEdge, 2);
        Line(h, c - new Vector2(111, 20), c + new Vector2(111, 20), Color.FromHex("#52635e"), 30);
        Line(h, c + new Vector2(-111, 6), c + new Vector2(111, 6), Steel, 2);
        Line(h, c + new Vector2(-111, 34), c + new Vector2(111, 34), Steel, 2);
        var target = State.TensionTarget * MathF.Tau * 0.65f;
        var targetDirection = new Vector2(MathF.Cos(target), MathF.Sin(target));
        Line(h, c - targetDirection * 74, c + targetDirection * 74, Accent.WithAlpha(0.25f), 7);
        var direction = new Vector2(MathF.Cos(State.WindlassAngle), MathF.Sin(State.WindlassAngle));
        Line(h, c - direction * 74, c + direction * 74, Steel, 9);
        Ring(h, c, 15, Steel, 2);
        h.DrawCircle(c, 11, Background);
        h.DrawCircle(State.WindlassTip, 9, Accent);
        DrawHand(h, State.Engaged ? State.WindlassTip : _pointerInside ? State.Cursor : State.WindlassTip + new Vector2(10, -14), State.Engaged);
    }

    private static readonly Vector2[] IrrigationBottle =
    {
        new(-5, 3), new(-5, -10), new(3, -18), new(3, -33),
        new(15, -44), new(62, -44), new(73, -33), new(73, -12),
        new(62, -5), new(16, -5), new(9, 3),
    };

    private void DrawIrrigation(DrawingHandleScreen h)
    {
        DrawTissue(h);
        for (var i = 0; i < TreatmentMinigameState.IrrigationSpots; i++)
        {
            var spot = State.IrrigationPoint(i);
            var clean = i < State.CleanedSpots;
            var tint = clean ? Accent.WithAlpha(0.38f) : Color.FromHex("#aa7366");
            Line(h, spot + new Vector2(-23, 5), spot + new Vector2(-9, -4), tint, 2);
            Line(h, spot + new Vector2(-9, -4), spot + new Vector2(16, 5), tint, 2);
            if (!clean)
            {
                h.DrawCircle(spot + new Vector2(-9, 9), 3.5f, tint);
                h.DrawCircle(spot + new Vector2(8, -8), 3f, tint);
                h.DrawCircle(spot + new Vector2(17, 12), 2.5f, tint);
            }
            if (i == State.CleanedSpots)
                Ring(h, spot, 18 - State.Wetting * 7, Accent.WithAlpha(0.7f));
        }

        var aim = _pointerInside || State.Held ? State.Cursor : State.IrrigationPoint(0) + new Vector2(80, -14);
        var nozzle = aim - new Vector2(0, 53);
        if (State.Held)
        {
            var water = Color.FromHex("#89c2c3");
            var outlet = nozzle + new Vector2(0, 4);
            for (var i = 0; i < 7; i++)
            {
                var phase = (State.Time * 3 + i / 7f) % 1;
                var spread = MathF.Sin(i * 2f) * phase * 11f;
                var drop = Vector2.Lerp(outlet, aim, phase) + new Vector2(spread, 0);
                Line(h, drop - new Vector2(spread * 0.14f, 5), drop + new Vector2(0, 1), water.WithAlpha(0.82f), 2);
            }
            Ring(h, aim + new Vector2(0, 2), 5 + (State.Time * 3 % 1) * 8, water.WithAlpha(0.38f), 1.25f);
        }
        var bottle = _irrigationBottleVertices.AsSpan();
        bottle[0] = nozzle + new Vector2(18, -8);
        for (var i = 0; i < IrrigationBottle.Length; i++)
            bottle[i + 1] = nozzle + IrrigationBottle[i];
        bottle[^1] = bottle[1];
        h.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, bottle, Color.FromHex("#344443"));
        Path(h, nozzle, IrrigationBottle, Steel);
        var fill = RemainingIrrigationPercent / (float) AdvancedWoundIrrigationComponent.FullReserve;
        Line(h, nozzle + new Vector2(16, -15), nozzle + new Vector2(58, -15), Muted.WithAlpha(0.32f), 2);
        if (fill > 0)
            Line(h, nozzle + new Vector2(16, -15), nozzle + new Vector2(16 + 42 * fill, -15), Accent.WithAlpha(0.8f), 2);
        Line(h, nozzle + new Vector2(20, -22), nozzle + new Vector2(20, -33), Muted);
        Line(h, nozzle + new Vector2(28, -22), nozzle + new Vector2(28, -29), Muted);
        DrawHand(h, nozzle + new Vector2(60, -25), true, -1.15f);
    }

    private void DrawRegionalAnesthesia(DrawingHandleScreen h)
    {
        DrawTissue(h);
        var target = State.HoldTarget;
        var tip = _pointerInside || State.Held ? State.Cursor : target + new Vector2(76, -12);
        const float scale = 0.48f;
        var origin = tip - new Vector2(32, TreatmentMinigameState.SyringeTipY) * scale;
        var size = new Vector2(64, TreatmentMinigameState.SyringeHeight) * scale;
        h.DrawTextureRect(_syringePlunger, UIBox2.FromDimensions(origin + new Vector2(0, State.Progress * 10), size));
        h.DrawTextureRect(_syringe, UIBox2.FromDimensions(origin, size));
        DrawHand(h, tip + new Vector2(14, -48), true, -0.75f);
        DrawHoldTarget(h);
    }

    private void DrawSwab(DrawingHandleScreen h)
    {
        DrawTissue(h);
        var tip = _pointerInside || State.Held ? State.Cursor : State.HoldTarget + new Vector2(88, -22);
        var grip = tip + new Vector2(62, 42);
        DrawHand(h, grip + new Vector2(9, 8), true, -0.35f);
        Line(h, tip, grip, Steel, 3);
        Line(h, tip, tip + new Vector2(10, 7), Color.FromHex("#d6d3bc"), 8);
        DrawHoldTarget(h);
    }

    private void DrawHoldTarget(DrawingHandleScreen h)
    {
        var target = State.HoldTarget;
        var targetColor = State.IsOverHoldTarget ? Accent : Steel;
        Ring(h, target, TreatmentMinigameState.HoldTargetRadius, targetColor, 2);
        h.DrawCircle(target, 2, targetColor);

        var start = target + new Vector2(-42, 44);
        Line(h, start, start + new Vector2(84, 0), Muted.WithAlpha(0.65f), 3);
        if (State.Progress > 0)
            Line(h, start, start + new Vector2(84 * State.Progress, 0), Accent, 3);
    }

    private void DrawCompression(DrawingHandleScreen h)
    {
        DrawTissue(h);
        DrawPuncture(h, State.HoldTarget);
        var pad = State.Mode == AdvancedTreatmentType.Hemostatic ? State.CompressionPadPosition
            : _pointerInside ? State.Cursor : new Vector2(470, 182);
        h.DrawRect(UIBox2.FromDimensions(pad - new Vector2(34, 27), new Vector2(68, 54)), Color.FromHex("#b8bbae"));
        h.DrawRect(UIBox2.FromDimensions(pad - new Vector2(34, 27), new Vector2(68, 54)), Steel, false);
        for (var x = -26; x <= 26; x += 6)
            Line(h, pad + new Vector2(x, -23), pad + new Vector2(x, 23), Background.WithAlpha(0.25f));
        for (var y = -21; y <= 21; y += 6)
            Line(h, pad + new Vector2(-30, y), pad + new Vector2(30, y), Background.WithAlpha(0.25f));
        if (State.Progress > 0)
            h.DrawCircle(pad, 4 + State.Progress * 12, Color.FromHex("#93675e").WithAlpha(0.6f));
        if (State.Engaged)
        {
            _hands.Draw(h, pad, TreatmentHandPose.Press, scale: 1.45f, modulate: HandTint);
            var start = pad + new Vector2(-34, -32);
            Line(h, start, start + new Vector2(68, 0), Muted.WithAlpha(0.55f), 2);
            Line(h, start, start + new Vector2(68 * State.Progress, 0), Accent, 2);
        }
        else
            DrawHand(h, _pointerInside ? State.Cursor : pad - new Vector2(0, 12), false);
    }
}

internal readonly record struct MinigameResult(bool Success, float Quality);
