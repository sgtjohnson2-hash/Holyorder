using HolyOrder.Core;
using HolyOrder.Core.Building;

namespace HolyOrder.Core.Tests;

/// <summary>The emergent building core (0.9): programs, forms and plot fitting.</summary>
public class ArchitectTests
{
    private static int Flat(int x, int z) => 100;
    private static int Slope(int x, int z) => 100 + x / 2;

    [Fact]
    public void ABarracksHasABedForEveryMan()
    {
        var b = Architect.Design(new ArchRequest { Purpose = "barracks", At = new BlockPos3(0, 0, 0), Occupants = 20, Seed = 1 }, Flat);
        Assert.Equal(20, b.Placements.Count(p => p.Material == Material.Bed));
        Assert.Contains(b.Placements, p => p.Material == Material.Door);
        Assert.Contains(b.Placements, p => p.Material == Material.Roof && p.Pos.Y > 103); // a pitched roof rises above the eaves
    }

    [Fact]
    public void OnASlopeTheHighSideIsCutAndTheLowSideBuiltUp()
    {
        var h = Architect.Design(new ArchRequest { Purpose = "house", At = new BlockPos3(0, 0, 0), Occupants = 4, Seed = 3 }, Slope);
        Assert.Contains(h.Placements, p => p.Material == Material.Ditch);
        Assert.Contains(h.Placements, p => p.Material == Material.Earth);
        // Every wall course of the first room starts on one floor level.
        int floor = h.Placements.Where(p => p.Material == Material.Door).Min(p => p.Pos.Y);
        Assert.All(h.Placements.Where(p => p.Material == Material.Bed), p => Assert.Equal(floor, p.Pos.Y));
    }

    [Fact]
    public void HousesDifferByWealthAndSeed()
    {
        var poor = Architect.Design(new ArchRequest { Purpose = "house", At = new BlockPos3(0, 0, 0), Occupants = 3, Wealth = 0.1, Culture = "folk", Seed = 1 }, Flat);
        var rich = Architect.Design(new ArchRequest { Purpose = "house", At = new BlockPos3(0, 0, 0), Occupants = 6, Wealth = 0.9, Stone = true, Seed = 1 }, Flat);
        Assert.True(rich.Placements.Count > poor.Placements.Count * 1.5, $"rich {rich.Placements.Count} vs poor {poor.Placements.Count}");
        Assert.Contains(rich.Placements, p => p.Material == Material.StoneWall);
        Assert.DoesNotContain(poor.Placements, p => p.Material == Material.StoneWall);
        var forms = Enumerable.Range(0, 20).Select(s => Architect.Design(new ArchRequest { Purpose = "house", At = new BlockPos3(0, 0, 0), Occupants = 6, Wealth = 0.6, Seed = s }, Flat).Name).Distinct().Count();
        Assert.True(forms >= 2, "every house came out the same form");
    }
}
