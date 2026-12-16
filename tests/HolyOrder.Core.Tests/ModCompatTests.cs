using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;
using Xunit;

namespace HolyOrder.Core.Tests;

/// <summary>Full server mod set: other mods' creatures and items as the Order sees them.</summary>
public class ModCompatTests
{
    [Theory]
    [InlineData("fantasycreatures:skeleton-normal", true)]
    [InlineData("fantasycreatures:skeletonblkgrd-normal", true)]
    [InlineData("fantasycreatures:surface_skeleton-normal", true)]
    [InlineData("primitivesurvival:livingdead-normal", true)]
    [InlineData("runelore:risen-normal", true)]
    [InlineData("fantasycreatures:cavegoblin-normal", true)]
    [InlineData("fantasycreatures:treant-normal", false)]
    [InlineData("game:wolf-eurasian-adult-male", false)]
    public void Undead_and_goblins_are_hated(string code, bool hated)
    {
        var d = new Doctrine();
        Assert.Equal(hated, d.IsHated(Relations.GroupKeyFor(code, null)));
    }

    [Fact]
    public void A_serf_rising_is_not_the_risen_dead()
    {
        Assert.False(Doctrine.IsAbomination("risen serfs"));
        Assert.True(Doctrine.IsAbomination("risen"));
    }

    [Fact]
    public void Smoke_and_powder_port_guns_are_preferred_ranged_weapons()
    {
        var eq = new EquipmentPolicy();
        Assert.Contains("riflemod122:musket-iron*", eq.Preferences[GearSlot.Bow]);
        Assert.Equal("riflemod122:cartridge-ball-*", eq.AmmoFor["riflemod122:*"]);
    }
}
