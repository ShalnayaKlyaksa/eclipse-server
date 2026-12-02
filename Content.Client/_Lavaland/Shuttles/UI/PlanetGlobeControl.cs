// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Shared._Lavaland.Procedural;
using Content.Shared.Shuttles.Systems;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Input;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Lavaland.Shuttles.UI;

public sealed class PlanetGlobeControl : Control
{
    // Interpolate the spherical edges so the silhouettes stay round at the limb.
    private const int EdgeSteps = 3;
    private const int MaxPolygonSize = 6 * EdgeSteps + 2;
    private const float HaloExtent = 1.12f;
    private const float SectorMode = 4f;
    private const float LakeMode = 8f;
    private const int StarCount = 176;
    private static readonly ProtoId<ShaderPrototype> GlobeSurface = "PlanetGlobeSurface";
    private static readonly Color Sky = Color.FromHex("#0c1120");
    private static readonly Color Stars = Color.FromHex("#a8c0df59");
    private static readonly Color Atmosphere = Color.FromHex("#465770");
    private static readonly Color Border = Color.FromHex("#14203918");
    private static readonly Color HoverOutline = Color.FromHex("#dcecffb0");
    private static readonly Color SelectionOutline = Color.FromHex("#f0f7ff");
    private static readonly Color Solumbrite = Color.FromHex("#97bbff");
    private static readonly Color SectorLight = Color.FromHex("#d0d1bc");
    private static readonly Color SectorShade = Color.FromHex("#222934");

    public static readonly Color VisitedColor = Color.FromHex("#88cbea");
    public static readonly Color LavaColor = Color.FromHex("#ef9e64");

    private readonly Vector2[] _starPositions = new Vector2[StarCount];
    private readonly Vector2[] _starLines = new Vector2[StarCount * 2];
    private readonly DrawVertexUV2DColor[] _globeDisk = new DrawVertexUV2DColor[4];
    private readonly HashSet<Vector2i> _visited = [];
    private readonly HashSet<Vector3> _landCorners = [];
    private readonly float[] _coastDistances = new float[MaxPolygonSize];
    private readonly Vector2[] _polygons = new Vector2[PlanetGlobeMesh.Cells.Count * MaxPolygonSize];
    private readonly int[] _polygonCounts = new int[PlanetGlobeMesh.Cells.Count];
    private readonly Vector2[] _borders = new Vector2[PlanetGlobeMesh.Cells.Count * MaxPolygonSize * 2];
    private readonly Vector2[] _visitedLakeBorders = new Vector2[PlanetGlobeMesh.Cells.Count * MaxPolygonSize * 2];
    private readonly DrawVertexUV2DColor[] _vertices = new DrawVertexUV2DColor[PlanetGlobeMesh.Cells.Count * (MaxPolygonSize + 1)];
    private readonly ushort[] _indices = new ushort[PlanetGlobeMesh.Cells.Count * MaxPolygonSize * 3];
    private int _vertexCount;
    private int _indexCount;
    private int _borderCount;
    private int _visitedLakeBorderCount;
    private Vector2 _meshCenter;
    private float _meshRadius;
    private bool _meshDirty = true;
    private ShaderInstance? _surfaceShader;
    private Color _planetTint;
    private string? _planetId;
    private int _sectorRadius;
    private int _planetType;
    private float _yaw;
    private float _pitch;
    private float _zoom = 1f;
    private bool _pressed;
    private bool _dragged;
    private Vector2 _pressPosition;
    private Vector2i? _hovered;
    private FTLState _jumpState;
    private float _jumpProgress;
    private float _jumpClock;

    public event Action<Vector2i>? SectorPressed;

    public IReadOnlyList<Vector2i> Sectors { get; private set; } = [];
    public Vector2i? SelectedSector { get; set; }
    public bool IsVisited(Vector2i sector) => _visited.Contains(sector);
    public bool IsLavaLake(Vector2i sector) =>
        _planetId is { } id && PlanetSectors.IsLavaLake(id, _sectorRadius, sector);

    private Matrix4x4 Rotation => Matrix4x4.CreateRotationY(_yaw) * Matrix4x4.CreateRotationX(_pitch);
    private Vector2 Center => PixelSize * 0.5f;
    private float Radius => MathF.Min(PixelWidth, PixelHeight) * 0.43f * _zoom;

    public PlanetGlobeControl()
    {
        MouseFilter = MouseFilterMode.Stop;
        RectClipContent = true;
        var stars = new Random(421);
        for (var i = 0; i < _starPositions.Length; i++)
            _starPositions[i] = new Vector2(stars.NextSingle(), stars.NextSingle());
    }

    public void SetPlanet(string? id, Color tint, int sectorRadius, Vector2i[]? visited)
    {
        _planetId = id;
        _planetTint = Color.InterpolateBetween(Atmosphere, tint, 0.10f);
        _sectorRadius = sectorRadius;
        _planetType = id switch
        {
            "Lavaland" => 0,
            "EclipseAshDunes" => 2,
            _ => 1,
        };
        var sectors = new List<Vector2i>();
        _landCorners.Clear();
        if (id != null)
        {
            foreach (var cell in PlanetGlobeMesh.Cells)
            {
                if (PlanetSectors.IsSelectable(cell.Sector, sectorRadius))
                    sectors.Add(cell.Sector);
                if (_planetType == 0 && !IsLavaLake(cell.Sector))
                    _landCorners.UnionWith(cell.Corners);
            }
        }

        Sectors = sectors;
        SetVisitedSectors(visited);
        SelectedSector = null;
        ResetView();
    }

    public bool SetVisitedSectors(Vector2i[]? visited)
    {
        visited ??= [];
        if (_visited.SetEquals(visited))
            return false;

        _visited.Clear();
        _visited.UnionWith(visited);
        _meshDirty = true;
        return true;
    }

    public void ResetView()
    {
        _yaw = -0.07f;
        _pitch = 0.10f;
        _zoom = 1f;
        _hovered = null;
        _meshDirty = true;
    }

    public void CenterOnSector(Vector2i sector)
    {
        if (!PlanetGlobeMesh.TryGetCell(sector, out var cell))
            return;

        var direction = cell.Direction;
        _yaw = MathF.Atan2(-direction.X, direction.Z);
        _pitch = MathF.Atan2(direction.Y, new Vector2(direction.X, direction.Z).Length());
        _hovered = null;
        _meshDirty = true;
    }

    public void UpdateJump(FTLState state, float progress)
    {
        if (_jumpState != state)
            _jumpClock = 0f;

        _jumpState = state;
        _jumpProgress = progress;
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        if (InJump())
            _jumpClock += args.DeltaSeconds;
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.Use || _planetId == null)
            return;

        _pressPosition = args.RelativePosition;
        _pressed = true;
        _dragged = false;
        args.Handle();
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function != EngineKeyFunctions.Use || !_pressed)
            return;

        _pressed = false;
        if (!_dragged && HitTest(args.RelativePixelPosition) is { } sector)
            SectorPressed?.Invoke(sector);

        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (_pressed && (_dragged || Vector2.DistanceSquared(_pressPosition, args.RelativePosition) >= 16f))
        {
            _dragged = true;
            _yaw = MathF.IEEERemainder(_yaw + args.Relative.X * 0.012f, MathF.Tau);
            _pitch = Math.Clamp(_pitch + args.Relative.Y * 0.012f, -MathF.PI / 2f, MathF.PI / 2f);
            _meshDirty = true;
            _hovered = null;
            return;
        }

        _hovered = HitTest(args.RelativePixelPosition);
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        _hovered = null;
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);
        if (_planetId == null)
            return;

        _zoom = Math.Clamp(_zoom + args.Delta.Y * 0.085f, 0.74f, 1.65f);
        _hovered = HitTest(args.RelativePixelPosition);
        args.Handle();
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        handle.DrawRect(PixelSizeBox, Sky);
        for (var i = 0; i < _starPositions.Length; i++)
        {
            var point = _starPositions[i] * PixelSize;
            _starLines[i * 2] = point;
            _starLines[i * 2 + 1] = point + new Vector2(i % 11 == 0 ? 2f : 1f, 0f) * UIScale;
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.LineList, _starLines, Stars);
        var center = Center;
        var radius = Radius;
        if (_planetId == null || radius < 1f)
            return;

        if (_surfaceShader == null)
        {
            _surfaceShader = IoCManager.Resolve<IPrototypeManager>().Index(GlobeSurface).InstanceUnique();
            _meshDirty = true;
        }

        EnsureProjection();
        var previousShader = handle.GetShader();
        handle.UseShader(_surfaceShader);
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, Texture.White, _globeDisk);
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White,
            _indices.AsSpan(0, _indexCount), _vertices.AsSpan(0, _vertexCount));
        handle.UseShader(previousShader);
        if (_zoom >= 1.23f)
            handle.DrawPrimitives(DrawPrimitiveTopology.LineList, _borders.AsSpan(0, _borderCount), Border);
        if (_visitedLakeBorderCount > 0)
            handle.DrawPrimitives(DrawPrimitiveTopology.LineList, _visitedLakeBorders.AsSpan(0, _visitedLakeBorderCount), VisitedColor);
        if (_hovered != SelectedSector)
            DrawOutline(handle, _hovered, HoverOutline);
        DrawOutline(handle, SelectedSector, SelectionOutline);

        if (InJump())
            DrawJump(handle, center, radius);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _surfaceShader?.Dispose();

        base.Dispose(disposing);
    }

    private void DrawOutline(DrawingHandleScreen handle, Vector2i? sector, Color color)
    {
        if (sector == null)
            return;

        for (var i = 0; i < PlanetGlobeMesh.Cells.Count; i++)
        {
            if (PlanetGlobeMesh.Cells[i].Sector != sector)
                continue;

            if (_polygonCounts[i] >= 3)
                handle.DrawPrimitives(DrawPrimitiveTopology.LineLoop, _polygons.AsSpan(i * MaxPolygonSize, _polygonCounts[i]), color);
            return;
        }
    }

    private bool InJump() => _jumpState is FTLState.Starting or FTLState.Travelling or FTLState.Arriving;

    private void DrawJump(DrawingHandleScreen handle, Vector2 center, float radius)
    {
        var pulse = _jumpClock * 0.6f % 1f;
        var strength = _jumpState switch
        {
            FTLState.Starting => 0.25f + _jumpProgress * 0.75f,
            FTLState.Arriving => 1f - _jumpProgress * 0.75f,
            _ => 1f,
        };

        handle.DrawCircle(center, radius * (1.01f + pulse * 0.14f),
            Solumbrite.WithAlpha((1f - pulse) * strength * 0.8f), filled: false);
    }

    private void EnsureProjection()
    {
        var center = Center;
        var radius = Radius;
        if (!_meshDirty && _meshCenter == center && _meshRadius == radius)
            return;

        var rotation = Rotation;
        if (_surfaceShader is { } shader)
        {
            var inverse = Matrix4x4.Transpose(rotation);
            shader.SetParameter("globeRight", Vector3.Transform(Vector3.UnitX, inverse));
            shader.SetParameter("globeUp", Vector3.Transform(Vector3.UnitY, inverse));
            shader.SetParameter("globeForward", Vector3.Transform(Vector3.UnitZ, inverse));
            shader.SetParameter("planetType", _planetType);
            shader.SetParameter("atmosphereColor", Color.FromSrgb(_planetTint).RGBA);
            shader.SetParameter("feather", 1f / radius);

            var extent = radius * HaloExtent;
            _globeDisk[0] = new DrawVertexUV2DColor(center + new Vector2(-extent, -extent), new Vector2(-HaloExtent, HaloExtent), Color.White);
            _globeDisk[1] = new DrawVertexUV2DColor(center + new Vector2(extent, -extent), new Vector2(HaloExtent, HaloExtent), Color.White);
            _globeDisk[2] = new DrawVertexUV2DColor(center + new Vector2(extent, extent), new Vector2(HaloExtent, -HaloExtent), Color.White);
            _globeDisk[3] = new DrawVertexUV2DColor(center + new Vector2(-extent, extent), new Vector2(-HaloExtent, -HaloExtent), Color.White);
        }

        _vertexCount = 0;
        _indexCount = 0;
        _borderCount = 0;
        _visitedLakeBorderCount = 0;
        for (var i = 0; i < PlanetGlobeMesh.Cells.Count; i++)
        {
            var cell = PlanetGlobeMesh.Cells[i];
            var lake = IsLavaLake(cell.Sector);
            var polygon = _polygons.AsSpan(i * MaxPolygonSize, MaxPolygonSize);
            var count = ProjectCell(cell.Corners, rotation, center, radius, lake, polygon, out var interior);
            _polygonCounts[i] = count;
            if (count < 3)
                continue;

            var visited = IsVisited(cell.Sector);
            var color = lake ? Color.White : visited
                ? VisitedColor.WithAlpha(0.30f)
                : GetSectorTint(cell.Sector);
            var mode = lake ? LakeMode : SectorMode;

            var start = _vertexCount;
            _vertices[_vertexCount++] = SurfaceVertex(interior, center, radius, mode, color);
            for (var point = 0; point < count; point++)
            {
                var next = (point + 1) % count;
                _vertices[_vertexCount++] = SurfaceVertex(polygon[point], center, radius, mode, color, _coastDistances[point]);
                _borders[_borderCount++] = polygon[point];
                _borders[_borderCount++] = polygon[next];
                if (lake && visited)
                {
                    _visitedLakeBorders[_visitedLakeBorderCount++] = polygon[point];
                    _visitedLakeBorders[_visitedLakeBorderCount++] = polygon[next];
                }

                _indices[_indexCount++] = (ushort) start;
                _indices[_indexCount++] = (ushort) (start + point + 1);
                _indices[_indexCount++] = (ushort) (start + next + 1);
            }
        }

        _meshCenter = center;
        _meshRadius = radius;
        _meshDirty = false;
    }

    private static Color GetSectorTint(Vector2i sector)
    {
        var index = unchecked((uint) (sector.X * 73856093 ^ sector.Y * 19349663));
        var strength = (index % 17) / 16f;
        return (index & 16) == 0
            ? SectorLight.WithAlpha(0.014f + strength * 0.028f)
            : SectorShade.WithAlpha(0.020f + strength * 0.066f);
    }

    private static DrawVertexUV2DColor SurfaceVertex(Vector2 position, Vector2 center, float radius, float mode,
        Color color, float coastDistance = 1f)
    {
        var normal = (position - center) / radius;
        return new DrawVertexUV2DColor(position, new Vector2(normal.X + mode, -normal.Y), color)
        {
            UV2 = new Vector2(coastDistance, 0f),
        };
    }

    private int ProjectCell(Vector3[] corners, Matrix4x4 rotation, Vector2 center, float radius, bool lake,
        Span<Vector2> polygon, out Vector2 interior)
    {
        var count = 0;
        var sum = Vector3.Zero;
        var a = Vector3.Transform(corners[^1], rotation);
        // All lake cells share coastline values where they meet land.
        var coastA = lake && _landCorners.Contains(corners[^1]) ? 0f : 1f;
        var previous = a;
        var previousCoast = coastA;
        foreach (var corner in corners)
        {
            var b = Vector3.Transform(corner, rotation);
            var coastB = lake && _landCorners.Contains(corner) ? 0f : 1f;
            for (var step = 1; step <= EdgeSteps; step++)
            {
                var weight = step / (float) EdgeSteps;
                var coast = coastA + (coastB - coastA) * weight;
                var point = step == EdgeSteps ? b : Vector3.Normalize(Vector3.Lerp(a, b, weight));
                if ((previous.Z < 0f) != (point.Z < 0f))
                {
                    var crossing = previous.Z / (previous.Z - point.Z);
                    var cut = Vector3.Normalize(Vector3.Lerp(previous, point, crossing));
                    _coastDistances[count] = previousCoast + (coast - previousCoast) * crossing;
                    polygon[count++] = center + new Vector2(cut.X, -cut.Y) * radius;
                    sum += cut;
                }

                if (point.Z >= 0f)
                {
                    _coastDistances[count] = coast;
                    polygon[count++] = center + new Vector2(point.X, -point.Y) * radius;
                    sum += point;
                }
                previous = point;
                previousCoast = coast;
            }
            a = b;
            coastA = coastB;
        }

        var direction = count >= 3 ? Vector3.Normalize(sum) : Vector3.Zero;
        interior = center + new Vector2(direction.X, -direction.Y) * radius;
        return count;
    }

    private Vector2i? HitTest(Vector2 pixel)
    {
        var radius = Radius;
        var center = Center;
        if (_planetId == null || radius < 1f || Vector2.DistanceSquared(center, pixel) > radius * radius)
            return null;

        EnsureProjection();
        for (var cell = 0; cell < PlanetGlobeMesh.Cells.Count; cell++)
        {
            var count = _polygonCounts[cell];
            if (count < 3)
                continue;

            var polygon = _polygons.AsSpan(cell * MaxPolygonSize, count);
            var inside = false;
            for (int i = 0, j = count - 1; i < count; j = i++)
            {
                var a = polygon[i];
                var b = polygon[j];
                if ((a.Y > pixel.Y) != (b.Y > pixel.Y) && pixel.X < (b.X - a.X) * (pixel.Y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }

            var sector = PlanetGlobeMesh.Cells[cell].Sector;
            if (inside && PlanetSectors.IsSelectable(sector, _sectorRadius))
                return sector;
        }

        return null;
    }
}
