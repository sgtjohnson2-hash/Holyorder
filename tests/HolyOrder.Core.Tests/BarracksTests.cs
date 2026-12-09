using System.Linq;
using HolyOrder.Core;
using HolyOrder.Core.Building;
using Xunit;

namespace HolyOrder.Core.Tests;

public class BarracksTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(0, -1)]
    [InlineData(-1, 0)]
    public void FoundingBandOf20GetsABarracksWithABedEach(int gx, int gz)
    {
        var stages = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(gx, 0, gz), 20);
        var beds = stages[0].Placements.Where(p => p.Material == Material.Bed).ToList();
        Assert.Equal(20, beds.Count);
        var used = stages.Take(4).SelectMany(s => s.Placements).Where(p => p.Material != Material.Ditch).GroupBy(p => p.Pos).ToList();
        Assert.All(used, g => Assert.Single(g)); // the barracks, motte, hall and palisade don't overlap
        var cells = used.Select(g => g.Key).ToHashSet();
        foreach (var b in beds)
        {
            var head = new BlockPos3(b.Pos.X + b.Facing!.Value.X, b.Pos.Y, b.Pos.Z + b.Facing.Value.Z);
            Assert.DoesNotContain(head, cells); // the head cell is free floor
            Assert.True(System.Math.Abs(b.Pos.X) < 14 && System.Math.Abs(b.Pos.Z) < 14); // inside the palisade
        }
        // The gate lane to the camp chest stays clear.
        for (int i = 2; i < 14; i++) Assert.DoesNotContain(new BlockPos3(gx * i, 100, gz * i), cells);
    }
}
