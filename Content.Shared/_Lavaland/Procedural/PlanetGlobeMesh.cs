using System.Linq;
using System.Numerics;

namespace Content.Shared._Lavaland.Procedural;

/// <summary>
/// Sector chart for the orbital console. The dual of a subdivided icosahedron has six-sided
/// cells everywhere except the twelve five-sided cells required to close the sphere.
/// </summary>
public static class PlanetGlobeMesh
{
    public const int SectorRadius = 7;
    private const int Subdivisions = 4;

    public readonly record struct Cell(Vector2i Sector, Vector3 Direction, Vector3[] Corners);

    public static IReadOnlyList<Cell> Cells { get; } = BuildCells();
    private static readonly Dictionary<Vector2i, Cell> CellsBySector = Cells.ToDictionary(cell => cell.Sector);

    public static bool TryGetCell(Vector2i sector, out Cell cell) => CellsBySector.TryGetValue(sector, out cell);

    private static Cell[] BuildCells()
    {
        var golden = (1f + MathF.Sqrt(5f)) / 2f;
        Vector3[] vertices =
        [
            new(-1f, golden, 0f), new(1f, golden, 0f), new(-1f, -golden, 0f), new(1f, -golden, 0f),
            new(0f, -1f, golden), new(0f, 1f, golden), new(0f, -1f, -golden), new(0f, 1f, -golden),
            new(golden, 0f, -1f), new(golden, 0f, 1f), new(-golden, 0f, -1f), new(-golden, 0f, 1f),
        ];
        (int A, int B, int C)[] faces =
        [
            (0, 11, 5), (0, 5, 1), (0, 1, 7), (0, 7, 10), (0, 10, 11),
            (1, 5, 9), (5, 11, 4), (11, 10, 2), (10, 7, 6), (7, 1, 8),
            (3, 9, 4), (3, 4, 2), (3, 2, 6), (3, 6, 8), (3, 8, 9),
            (4, 9, 5), (2, 4, 11), (6, 2, 10), (8, 6, 7), (9, 8, 1),
        ];

        // Put the middle of this edge at the chart center, with the adjoining cells horizontal.
        var front = Vector3.Normalize(vertices[0] + vertices[11]);
        var right = Vector3.Normalize(vertices[11] - vertices[0]);
        var up = Vector3.Cross(front, right);
        var indices = new Dictionary<Vector3, int>();
        var directions = new List<Vector3>();
        var corners = new List<List<Vector3>>();
        var faceIndices = new int[Subdivisions + 1, Subdivisions + 1];

        foreach (var face in faces)
        {
            for (var row = 0; row <= Subdivisions; row++)
            {
                for (var column = 0; column <= Subdivisions - row; column++)
                {
                    // Adjacent faces produce identical unnormalized positions along their shared edge.
                    var point = vertices[face.A] * (Subdivisions - row - column) +
                        vertices[face.B] * column + vertices[face.C] * row;
                    if (!indices.TryGetValue(point, out var index))
                    {
                        index = directions.Count;
                        indices.Add(point, index);
                        directions.Add(Vector3.Normalize(new Vector3(Vector3.Dot(point, right),
                            Vector3.Dot(point, up), Vector3.Dot(point, front))));
                        corners.Add(new List<Vector3>(6));
                    }

                    faceIndices[row, column] = index;
                }
            }

            for (var row = 0; row < Subdivisions; row++)
            {
                for (var column = 0; column < Subdivisions - row; column++)
                {
                    var rightIndex = faceIndices[row, column + 1];
                    var bottomIndex = faceIndices[row + 1, column];
                    AddCorner(faceIndices[row, column], rightIndex, bottomIndex);
                    if (column + row + 1 < Subdivisions)
                        AddCorner(rightIndex, faceIndices[row + 1, column + 1], bottomIndex);
                }
            }
        }

        var cells = new List<Cell>(directions.Count);
        var assigned = new bool[directions.Count];
        foreach (var sector in GetSectors().OrderBy(sector => sector.X * sector.X + sector.X * sector.Y + sector.Y * sector.Y))
        {
            var target = GetSectorDirection(sector);
            var index = -1;
            var best = int.MinValue;
            for (var i = 0; i < directions.Count; i++)
            {
                // Preserve the same tie order on clients with different hardware rounding.
                var match = (int) MathF.Round(Vector3.Dot(target, directions[i]) * 10_000f);
                if (assigned[i] || match <= best)
                    continue;

                best = match;
                index = i;
            }

            assigned[index] = true;
            var direction = directions[index];
            var tangent = Vector3.Normalize(corners[index][0] - Vector3.Dot(corners[index][0], direction) * direction);
            var bitangent = Vector3.Cross(direction, tangent);
            var boundary = corners[index].OrderBy(corner =>
                MathF.Atan2(Vector3.Dot(corner, bitangent), Vector3.Dot(corner, tangent)));
            cells.Add(new Cell(sector, direction, boundary.ToArray()));
        }

        return cells.OrderBy(cell => cell.Sector.Y).ThenBy(cell => cell.Sector.X).ToArray();

        void AddCorner(int first, int second, int third)
        {
            var point = Vector3.Normalize(directions[first] + directions[second] + directions[third]);
            corners[first].Add(point);
            corners[second].Add(point);
            corners[third].Add(point);
        }
    }

    private static IEnumerable<Vector2i> GetSectors()
    {
        // Keep the existing central sectors. Omit seven cells from the edge of the axial chart
        // so each sector has exactly one face on the sphere and keeps its square on the surface map.
        for (var y = -SectorRadius; y <= SectorRadius; y++)
        {
            var first = Math.Max(-SectorRadius, -SectorRadius - y);
            var last = Math.Min(SectorRadius, SectorRadius - y);
            for (var x = first; x <= last; x++)
            {
                var isCorner = (x == first || x == last) && (Math.Abs(y) == SectorRadius || y == 0);
                if (isCorner || (x, y) == (4, 3))
                    continue;

                yield return new Vector2i(x, y);
            }
        }
    }

    private static Vector3 GetSectorDirection(Vector2i sector)
    {
        // Approximate an equal-area projection when assigning the flat sector coordinates to cells.
        var flat = new Vector2(sector.X + sector.Y * 0.5f, -sector.Y * MathF.Sqrt(3f) * 0.5f) / (SectorRadius - 0.35f);
        var distanceSquared = flat.LengthSquared();
        var projected = flat * (2f * MathF.Sqrt(1f - distanceSquared));
        return new Vector3(projected, 1f - 2f * distanceSquared);
    }
}
