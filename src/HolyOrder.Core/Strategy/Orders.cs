using System.Collections.Generic;
using HolyOrder.Core.Building;

namespace HolyOrder.Core.Strategy;

public enum OrderKind
{
    Idle,
    MoveTo,
    Gather,     // harvest blocks of a resource kind, carry to the home chest
    Hunt,       // kill a prey animal, collect drops
    Craft,      // execute a known recipe at home using items from the chest
    Build,      // place blueprint blocks, pulling materials from the chest
    Deposit,    // put everything carried into the home chest
    Equip,      // take gear from the chest (weapon, armor, shield, tools)
    Eat,
    Scout,
    Patrol,
    Rest,
    Warn,       // tell an outsider to leave
    Farm,       // till, sow and reap the listed field cells
    Fight,      // formation / combat order, see CombatOrder
    Collect,    // fetch the output of a finished unattended process (kiln, barrel, charcoal pit)
    Tend,       // animal work, see AnimalTask
    Fish,       // fish with rod and bait at the given water
    Sail,       // board a boat and sail it (or ride along) to Target
    Explore,    // ride/walk/sail a list of waypoints and report what is there
    Burn,       // set Murmur blight alight with a lit torch at Target (ResourceKind: heart, pod or rot)
    Haul,       // carry goods (ResourceKind pattern, Quantity) from the chest at Waypoints[0] to the chest at Target
    Trade,      // TargetEntityId = trader; RecipeId "sell" or "buy"; ResourceKind = item code; Quantity
    Mine,       // cut a stairway down from Target (one forward, one down a step), Quantity steps, taking ore in its walls
    Prospect    // three prospecting-pick samples around Target (4+ apart, as the game needs), read the ore, report the nodes
}

/// <summary>Skirmish (Rangers): shoot, give ground to a better spot (higher, sideways by SlotOffset.X), shoot again; blade only
/// when the foe is on him. With FallBackTo set: shoot while falling back toward it (from an overmatch, or drawing raiders onto the line).</summary>
public enum CombatStance { HoldSlot, Engage, Shoot, FallBack, Pursue, Charge, Rally, Reload, Skirmish }

public enum AnimalTask { Lead, Release, Feed, SaddleBreak, Saddle, Mount, Dismount, Milk, Slaughter,
    /// <summary>Take eggs from the hen boxes (Target = paddock).</summary>
    CollectEggs,
    /// <summary>Place a baited animal trap at Target (wild animals below generation 2 won't take a rope).</summary>
    SetTrap,
    /// <summary>Go to the trap at Target: a caught animal is carried to the paddock (Waypoints[0]) and let out.</summary>
    CheckTrap,
    /// <summary>Stand by the herd: bring strays back, keep watch.</summary>
    Watch }

public sealed class CombatOrder
{
    public string BattleId { get; init; } = "";
    public V3 Anchor { get; init; }
    public V3 Facing { get; init; }
    public V3 SlotOffset { get; init; }
    public CombatStance Stance { get; init; }
    public long? TargetId { get; init; }
    public V3? FallBackTo { get; init; }
    public V3 SlotWorld => Tactics.FormationGeometry.ToWorld(Anchor, Facing, SlotOffset);
}

/// <summary>One instruction for one knight. The mod's executors turn it into movement and real game actions.</summary>
public sealed class Order
{
    public string Id { get; init; } = System.Guid.NewGuid().ToString("N")[..8];
    public OrderKind Kind { get; init; }
    public V3? Target { get; init; }
    public long? TargetEntityId { get; init; }
    public string? ResourceKind { get; init; }
    public int Quantity { get; init; }
    public string? RecipeId { get; init; }
    public List<Placement>? Placements { get; init; }
    public List<V3>? Waypoints { get; init; }
    public CombatOrder? Combat { get; init; }
    public AnimalTask? Animal { get; init; }
    /// <summary>Ride the assigned mount for this order if he has one (patrols, crusades, exploring, cavalry).</summary>
    public bool Mounted { get; init; }
    /// <summary>Boat to use for Sail orders; the first knight aboard steers.</summary>
    public long? BoatId { get; init; }
    public string Reason { get; init; } = "";
    public int Priority { get; init; }

    public override string ToString() => $"{Kind}{(ResourceKind != null ? ":" + ResourceKind : "")}{(RecipeId != null ? ":" + RecipeId : "")} ({Reason})";
}
