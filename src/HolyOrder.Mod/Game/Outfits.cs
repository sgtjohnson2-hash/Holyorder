using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Cosmetic clothing by estate and office, using the base game's villager clothing parts (game:villageraccessories).
/// Face, hair and skin stay as rolled at birth. Clothing gives no stats; real armour the knight crafted renders on top.
/// Every code here can be overridden in the config (OutfitsByRank) to use clothing from other mods.
/// </summary>
/// <summary>A crafted livery item and the NPC outfit code it shows as, in one clothing slot.</summary>
public sealed class LiveryPiece
{
    public string Item { get; set; } = "";
    public string Slot { get; set; } = "";
    public string Outfit { get; set; } = "";
    public LiveryPiece() { }
    public LiveryPiece(string item, string slot, string outfit) { Item = item; Slot = slot; Outfit = outfit; }
}

public static class Outfits
{
    public static readonly string[] ClothingSlots =
        { "head", "shoulder", "upperbody", "upperbodyover", "lowerbody", "waist", "foot", "hand", "arm", "neck" };

    private static readonly Dictionary<string, Dictionary<string, string[]>> BuiltIn = Defaults();

    public static Dictionary<string, Dictionary<string, string[]>> Defaults() => new()
    {
        ["Serf"] = new()
        {
            ["head"] = new[] { "head-straw", "head-peasant1", "head-peasant2", "" },
            ["shoulder"] = new[] { "shoulder-{sex}-shortsleeve-peasant1", "shoulder-{sex}-shortsleeve-peasant2", "shoulder-{sex}-shortsleeve-peasant3" },
            ["upperbody"] = new[] { "upperbody-{sex}-shortsleeve-peasant1", "upperbody-{sex}-shortsleeve-peasant2", "upperbody-{sex}-shortsleeve-peasant3", "upperbody-{sex}-shortsleeve-peasant4" },
            ["upperbodyover"] = new[] { "" },
            ["lowerbody"] = new[] { "lowerbody-pants-peasant1", "lowerbody-pants-peasant2", "lowerbody-pants-peasant3" },
            ["waist"] = new[] { "waist-peasant1", "waist-peasant2" },
            ["foot"] = new[] { "foot-peasant1", "foot-peasant2" },
            ["hand"] = new[] { "", "hand-peasant1" },
            ["arm"] = new[] { "", "arm-peasant-bracer" },
            ["neck"] = new[] { "" },
        },
        ["Squire"] = new()
        {
            ["head"] = new[] { "head-hunter", "" },
            ["shoulder"] = new[] { "shoulder-{sex}-longsleeve-hunter" },
            ["upperbody"] = new[] { "upperbody-{sex}-shortsleeve-hunter" },
            ["upperbodyover"] = new[] { "" },
            ["lowerbody"] = new[] { "lowerbody-pants-hunter" },
            ["waist"] = new[] { "waist-hunter" },
            ["foot"] = new[] { "foot-hunter" },
            ["hand"] = new[] { "hand-gloves" },
            ["arm"] = new[] { "" },
            ["neck"] = new[] { "" },
        },
        ["Knight"] = new()
        {
            ["head"] = new[] { "head-guard" },
            ["shoulder"] = new[] { "shoulder-{sex}-shortsleeve-guard" },
            ["upperbody"] = new[] { "upperbody-{sex}-shortsleeve-guard" },
            ["upperbodyover"] = new[] { "", "upperbodyover-{sex}-shortsleeve-coat-short" },
            ["lowerbody"] = new[] { "lowerbody-pants-guard" },
            ["waist"] = new[] { "waist-guard" },
            ["foot"] = new[] { "foot-guard" },
            ["hand"] = new[] { "hand-gloves" },
            ["arm"] = new[] { "arm-guard-bracers" },
            ["neck"] = new[] { "" },
        },
        // Men-at-arms wear the guard's kit without the knight's bracers; sergeants add the short coat.
        ["ManAtArms"] = new()
        {
            ["head"] = new[] { "head-guard", "head-hunter" },
            ["shoulder"] = new[] { "shoulder-{sex}-shortsleeve-guard" },
            ["upperbody"] = new[] { "upperbody-{sex}-shortsleeve-guard" },
            ["upperbodyover"] = new[] { "" },
            ["lowerbody"] = new[] { "lowerbody-pants-guard" },
            ["waist"] = new[] { "waist-guard" },
            ["foot"] = new[] { "foot-guard" },
            ["hand"] = new[] { "", "hand-gloves" },
            ["arm"] = new[] { "" },
            ["neck"] = new[] { "" },
        },
        ["Sergeant"] = new()
        {
            ["head"] = new[] { "head-guard" },
            ["shoulder"] = new[] { "shoulder-{sex}-shortsleeve-guard" },
            ["upperbody"] = new[] { "upperbody-{sex}-shortsleeve-guard" },
            ["upperbodyover"] = new[] { "upperbodyover-{sex}-shortsleeve-coat-short" },
            ["lowerbody"] = new[] { "lowerbody-pants-guard" },
            ["waist"] = new[] { "waist-guard" },
            ["foot"] = new[] { "foot-guard" },
            ["hand"] = new[] { "hand-gloves" },
            ["arm"] = new[] { "" },
            ["neck"] = new[] { "" },
        },
        ["Noble"] = new()
        {
            ["head"] = new[] { "head-guard" },
            ["shoulder"] = new[] { "shoulder-{sex}-shortsleeve-guard" },
            ["upperbody"] = new[] { "upperbody-{sex}-shortsleeve-guard" },
            ["upperbodyover"] = new[] { "upperbodyover-{sex}-longsleeve-coat-long" },
            ["lowerbody"] = new[] { "lowerbody-pants-guard" },
            ["waist"] = new[] { "waist-guard" },
            ["foot"] = new[] { "foot-guard" },
            ["hand"] = new[] { "hand-gloves" },
            ["arm"] = new[] { "arm-copper-armlet" },
            ["neck"] = new[] { "neck-ebony-amulet" },
        },
        // Clergy of the Ashen Sun: acolytes in plain robes, priests robed, the bishop in the long coat and amulet.
        ["Acolyte"] = new() { ["upperbody"] = new[] { "upperbody-{sex}-longsleeve-extended-alchemist" }, ["head"] = new[] { "" }, ["neck"] = new[] { "" } },
        ["Priest"] = new()
        {
            ["upperbody"] = new[] { "upperbody-{sex}-longsleeve-extended-alchemist" },
            ["upperbodyover"] = new[] { "upperbodyover-{sex}-capelet-alchemist" },
            ["lowerbody"] = new[] { "lowerbody-pants-alchemist" }, ["waist"] = new[] { "waist-alchemist" },
            ["head"] = new[] { "" }, ["neck"] = new[] { "neck-flint-amulet" }
        },
        ["Bishop"] = new()
        {
            ["upperbody"] = new[] { "upperbody-{sex}-longsleeve-extended-alchemist" },
            ["upperbodyover"] = new[] { "upperbodyover-{sex}-longsleeve-extended-coat-verylong" },
            ["lowerbody"] = new[] { "lowerbody-pants-alchemist" }, ["waist"] = new[] { "waist-alchemist" },
            ["head"] = new[] { "" }, ["neck"] = new[] { "neck-ebony-amulet" }
        },
        // Offices override some parts of the estate's clothing.
        // Rangers: the hunter's leathers and hood, no tabard. Light, for the woods.
        ["Ranger"] = new()
        {
            ["head"] = new[] { "head-hunter" }, ["shoulder"] = new[] { "shoulder-{sex}-longsleeve-hunter" },
            ["upperbody"] = new[] { "upperbody-{sex}-shortsleeve-hunter" }, ["lowerbody"] = new[] { "lowerbody-pants-hunter" },
            ["waist"] = new[] { "waist-hunter" }, ["foot"] = new[] { "foot-hunter" }, ["upperbodyover"] = new[] { "" }
        },
        // Outlaws: the Order's tabard torn off; whatever they had underneath.
        ["Outlaw"] = new() { ["upperbodyover"] = new[] { "" }, ["neck"] = new[] { "" }, ["head"] = new[] { "head-peasant2", "" } },
        ["GrandMaster"] = new() { ["upperbodyover"] = new[] { "upperbodyover-{sex}-longsleeve-extended-coat-verylong" } },
        ["Chaplain"] = new()
        {
            ["upperbody"] = new[] { "upperbody-{sex}-longsleeve-extended-alchemist" },
            ["upperbodyover"] = new[] { "upperbodyover-{sex}-capelet-alchemist" },
            ["lowerbody"] = new[] { "lowerbody-pants-alchemist" }, ["waist"] = new[] { "waist-alchemist" },
            ["head"] = new[] { "" }, ["neck"] = new[] { "neck-flint-amulet" }
        },
        ["Steward"] = new() { ["shoulder"] = new[] { "shoulder-{sex}-innkeeper-apron-innkeeper" }, ["waist"] = new[] { "waist-innkeeper-accessories" } },
        ["Reeve"] = new() { ["upperbody"] = new[] { "upperbody-{sex}-longsleeve-shepherd" }, ["head"] = new[] { "head-shepherd" } },
        ["Smith"] = new() { ["shoulder"] = new[] { "shoulder-{sex}-blacksmith-apron-blacksmith" }, ["hand"] = new[] { "hand-blacksmith" } },
    };

    /// <summary>Re-dresses the knight for his estate/office. Picks are stable per knight (seeded by entity id).</summary>
    public static void Apply(EntityDressedHumanoid e, KnightProfile p, bool isGrandMaster, bool isSmith,
        Dictionary<string, Dictionary<string, string[]>> table, List<LiveryPiece> livery = null)
    {
        var slots = e.OutfitSlots?.ToList() ?? new List<string>();
        var codes = e.OutfitCodes?.ToList() ?? new List<string>();
        string sex = e.Code.Path.EndsWith("female") ? "female" : "male";
        var rnd = new Random((int)(e.EntityId * 7919 % int.MaxValue));

        var chosen = new Dictionary<string, string>();
        void Layer(string key)
        {
            // A config written before a rank existed has no entry for it: use the built-in look.
            if (!table.TryGetValue(key, out var parts) && !BuiltIn.TryGetValue(key, out parts)) return;
            foreach (var kv in parts)
                if (kv.Value.Length > 0) chosen[kv.Key] = kv.Value[rnd.Next(kv.Value.Length)].Replace("{sex}", sex);
        }
        if (p.Estate == Estate.Burgher) Layer("Serf"); // a townsman dresses as the commons do, unless the config gives burghers their own look
        Layer(p.Estate.ToString());
        if (isSmith) Layer("Smith");
        if (p.Office != Office.None) Layer(p.Office.ToString());
        if (p.Clergy != ClergyRank.None) Layer(p.Clergy.ToString());
        if (isGrandMaster) Layer("GrandMaster");
        if (p.Ranger) Layer("Ranger");
        if (p.OutlawTitle != null) Layer("Outlaw");
        // Livery he actually carries (crafted from cloth): worn over the rest.
        if (livery != null) foreach (var pc in livery) chosen[pc.Slot] = pc.Outfit.Replace("{sex}", sex);

        foreach (var kv in chosen)
        {
            int i = slots.IndexOf(kv.Key);
            if (i >= 0) codes[i] = kv.Value;
            else { slots.Add(kv.Key); codes.Add(kv.Value); }
        }
        if (e.OutfitCodes != null && codes.SequenceEqual(e.OutfitCodes) && slots.SequenceEqual(e.OutfitSlots)) return;
        e.OutfitSlots = slots.ToArray();
        e.OutfitCodes = codes.ToArray();
    }
}
