using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Shared._Lavaland.Procedural;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Eclipse;

[TestFixture]
public sealed class PlanetGlobeMeshTest
{
    [Test]
    public void GlobeClosesAroundThePlanetAndPreservesLegacySectors()
    {
        var cells = PlanetGlobeMesh.Cells;
        Assert.That(cells, Has.Count.EqualTo(162));
        Assert.That(cells.Count(cell => cell.Corners.Length == 5), Is.EqualTo(12));
        Assert.That(cells.Count(cell => cell.Corners.Length == 6), Is.EqualTo(150));
        Assert.That(cells.Select(cell => cell.Sector).Distinct().Count(), Is.EqualTo(cells.Count));

        var edges = new HashSet<(Vector3 From, Vector3 To)>();
        foreach (var cell in cells)
        {
            for (var i = 0; i < cell.Corners.Length; i++)
            {
                var first = cell.Corners[i];
                var second = cell.Corners[(i + 1) % cell.Corners.Length];
                Assert.That(Vector3.Dot(Vector3.Cross(first, second), cell.Direction), Is.Positive);
                Assert.That(edges.Add((first, second)), Is.True);
            }
        }

        Assert.That(edges.All(edge => edges.Contains((edge.To, edge.From))), Is.True);
        Assert.That(PlanetGlobeMesh.TryGetCell(Vector2i.Zero, out var central), Is.True);
        Assert.That(Vector3.Dot(central.Direction, Vector3.UnitZ), Is.GreaterThan(0.999f));
        for (var y = -2; y <= 2; y++)
        {
            for (var x = -2; x <= 2; x++)
            {
                var sector = new Vector2i(x, y);
                if (PlanetSectors.Distance(sector, Vector2i.Zero) <= 2)
                    Assert.That(PlanetGlobeMesh.TryGetCell(sector, out _), Is.True, $"Missing sector {sector}");
            }
        }
    }
}
