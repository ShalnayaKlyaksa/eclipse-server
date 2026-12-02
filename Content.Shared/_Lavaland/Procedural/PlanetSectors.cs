using System.Numerics;
using Robust.Shared.Maths;

namespace Content.Shared._Lavaland.Procedural;

public static class PlanetSectors
{
    public const int ChunkSize = 16;
    public const int SectorSize = 9 * ChunkSize;
    public const int Radius = PlanetGlobeMesh.SectorRadius;
    public const string LavaPlanetId = "Lavaland";

    // Shift each row by four chunks. Each square shares borders with six neighbors,
    // and each border stays aligned with the surface chunks.
    private const int RowOffset = 4 * ChunkSize;
    private const int Origin = -4 * ChunkSize;
    private static readonly HashSet<Vector2i> LavaLakeSectors = BuildLavaLakes();

    public static Vector2i GetSector(Vector2 position)
    {
        var row = (int) MathF.Floor((position.Y - Origin) / SectorSize);
        var column = (int) MathF.Floor((position.X - Origin - row * RowOffset) / SectorSize);
        return new Vector2i(column, row);
    }

    public static Vector2 GetCenter(Vector2i sector)
    {
        var center = Origin + SectorSize / 2;
        return new Vector2(center + sector.X * SectorSize + sector.Y * RowOffset, center + sector.Y * SectorSize);
    }

    public static int Distance(Vector2i a, Vector2i b)
    {
        var delta = a - b;
        return Math.Max(Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y)), Math.Abs(delta.X + delta.Y));
    }

    public static bool IsSelectable(Vector2i sector, int radius = Radius)
    {
        return sector.X >= -radius && sector.X <= radius && sector.Y >= -radius && sector.Y <= radius &&
            Distance(sector, Vector2i.Zero) <= radius && PlanetGlobeMesh.TryGetCell(sector, out _);
    }

    public static bool IsLavaLake(string planetId, int radius, Vector2i sector)
    {
        return planetId == LavaPlanetId && LavaLakeSectors.Contains(sector) && Distance(sector, Vector2i.Zero) <= radius;
    }

    public static bool IntersectsLavaLake(string planetId, Box2 area)
    {
        if (planetId != LavaPlanetId)
            return false;

        var half = new Vector2(SectorSize / 2f);
        foreach (var sector in LavaLakeSectors)
        {
            var center = GetCenter(sector);
            if (area.Intersects(new Box2(center - half, center + half)))
                return true;
        }

        return false;
    }

    private static HashSet<Vector2i> BuildLavaLakes()
    {
        // Each group has land between it and the others on the globe and on the surface.
        return
        [
            // Near side.
            new(1, 0), new(2, -1),
            new(0, -3), new(1, -3),
            new(-2, 1),
            new(0, 2), new(0, 3), new(-1, 3),
            // Far side.
            new(7, -3), new(7, -4),
            new(-7, 4), new(-7, 5),
            new(0, 6), new(-1, 6),
        ];
    }
}
