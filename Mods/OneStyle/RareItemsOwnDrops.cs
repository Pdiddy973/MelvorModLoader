using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.CombatLoot;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities.Combat;

namespace OneStyle;

/// <summary>
/// "Rare gear only from the monster's own drops" (Tuning.OwnDropsOnly, off as the mod comes; a Nexus request of 26 Dec
/// 2026). No gear is added any more: a piece the monster drops anyway comes Magic or Rare IN PLACE of the normal copy, as
/// gear from a dungeon's chest does. Design with Codex and Gemini: Ortak-Calisma\onestyle-kendi-esyalari\karar.md.
///   A normal kill: 25% of the time one piece it dropped (Magic 15, Rare 8, Rare with 4 affixes 2), times the settings.
///   A Champion always makes 1 piece of its gear rare, a Unique 2 (+1 on your Slayer task and from the same powers as
///   before), out of the kill's own drops and the elite's extra loot rolls together, the rarest piece first.
///   A piece an elite owes and has no gear for is paid in Ember: 2 to 10, the price of one reroll at that item level.
///   A dungeon's last boss: only its chest's gear, as often as the chest gives gear. Other dungeon monsters drop nothing.
/// Only one piece of a stack changes (a monster can drop 25 javelins), and only what went into the bank.
/// </summary>
public static partial class RareItems
{
    public const double OwnMagic = 0.15, OwnRare = 0.08, OwnRare4 = 0.02;

    /// <summary>What a normal monster's own gear comes as when it drops: with the settings and the powers, together never above 100%.</summary>
    public static (double Magic, double Rare, double Rare4) OwnChances()
    {
        double k = Tuning.RareDrops * UniquePowers.RareLootMultiplier;
        double m = OwnMagic * k, r = OwnRare * k, r4 = OwnRare4 * k;
        if (m + r + r4 > 1) { double f = 1 / (m + r + r4); m *= f; r *= f; r4 *= f; }
        return (m, r, r4);
    }

    /// <summary>The gear that this kill put into the bank, one entry for each time the loot was rolled (not for each piece of a stack).</summary>
    static readonly List<Item> s_ownLoot = new();

    /// <summary>How many of each dropped piece the bank had before this kill. No more than that now means something took the
    /// drop (Cheat Menu's loot filter sells it at once): the copies the player had are never used in its place.</summary>
    static readonly Dictionary<Item, int> s_ownBefore = new();

    /// <summary>Gear this kill brought into the bank that had no place there before, not even an empty one. With the game's
    /// "automatic placeholders" on, taking the normal copy out again would leave an empty slot the player never made.</summary>
    static readonly HashSet<Item> s_ownNewStack = new();
    static Item? s_lastNewStack;
    static ulong s_lastNewStackFrame;

    /// <summary>A new kill, or the last one is dealt with.</summary>
    internal static void ClearOwnLoot() { s_ownLoot.Clear(); s_ownBefore.Clear(); s_ownNewStack.Clear(); s_lastNewStack = null; }

    /// <summary>The bank made a new place for an item (this comes just before the loot's inventory tells of the item).</summary>
    internal static void BankStackMade(Item item) { s_lastNewStack = item; s_lastNewStackFrame = Godot.Engine.GetProcessFrames(); }

    /// <summary>Loot of a fight just went into the bank (told by the loot's own inventory, before anyone hears of the kill).</summary>
    internal static void OwnLootAdded(Item item, int added)
    {
        if (s_game is not { } game || Bank(game) is not { } bank || !CanBeRare(item, needArt: false)) return;
        s_ownBefore.TryAdd(item, Math.Max(0, bank.Inventory.GetQuantity(item) - added));   // the elite's extra loot comes later: the first one counts
        if (ReferenceEquals(s_lastNewStack, item) && s_lastNewStackFrame == Godot.Engine.GetProcessFrames()) s_ownNewStack.Add(item);
        s_lastNewStack = null;
    }

    /// <summary>A roll of the loot gave this item and it went into the bank.</summary>
    internal static void NoteOwnLoot(Item item)
    {
        if (Tuning.OwnDropsOnly && CanBeRare(item, needArt: false)) s_ownLoot.Add(item);
    }

    /// <summary>The monster's own gear that can come rare, with the chance of each per kill, the most common first.</summary>
    public static List<(Item Item, double Chance)> OwnGear(Enemy enemy)
    {
        var found = new Dictionary<Item, double>();
        foreach (var f in enemy.Drops.FixedItems)
            if (CanBeRare(f.Item, needArt: false)) found[f.Item] = 1;
        foreach (var table in GearOfTables(enemy.Drops))
            foreach (var (item, chance) in table)
                found[item] = 1 - (1 - found.GetValueOrDefault(item)) * (1 - chance);
        return found.Select(x => (x.Key, x.Value)).OrderByDescending(x => x.Value).ThenBy(x => x.Key.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>The gear of each loot table (a table gives one item when it is rolled), with its chance per kill.</summary>
    static IEnumerable<List<(Item Item, double Chance)>> GearOfTables(CombatDrops drops) =>
        drops.ItemTables.Select(table => table.Table.Items.Where(w => CanBeRare(w.Item, needArt: false))
            .GroupBy(w => w.Item).Select(g => (g.Key, Math.Min(1, table.Chance) * g.Sum(w => table.Table.GetItemChance(w)))).ToList());

    /// <summary>The chance that <paramref name="rolls"/> rolls of the monster's loot give at least one piece of gear.</summary>
    public static double OwnGearChance(Enemy enemy, int rolls = 1)
    {
        double none = enemy.Drops.FixedItems.Any(f => CanBeRare(f.Item, needArt: false)) ? 0 : 1;
        foreach (var table in GearOfTables(enemy.Drops)) none *= 1 - Math.Min(1, table.Sum(g => g.Chance));
        return 1 - Math.Pow(none, rolls);
    }

    /// <summary>Loot rolls of a Champion's or a Unique's kill together (its own one and the extra ones, the first kill aside).</summary>
    public static int EliteRolls(bool unique) => unique ? Elites.DungeonRewardTimes.Unique : Elites.DungeonRewardTimes.Champion;

    /// <summary>Ember for one piece an elite has no gear for (before the Ember bonuses).</summary>
    public static int MissingEmber(int iLvl) => 2 * Math.Min(5, 1 + Math.Max(1, iLvl) / 20);

    /// <summary>Rare pieces a Champion or a Unique owes: 1 or 2, one more on your Slayer task or as a dungeon's last boss.</summary>
    static int OwedPieces(bool unique, bool special) => (unique ? 2 : 1) + (special ? 1 : 0);

    static Rarity? OwnRarity()
    {
        double r = s_rng.NextDouble();
        var (m, rare, r4) = OwnChances();
        return r < m ? Rarity.Magic : r < m + rare ? Rarity.Rare : r < m + rare + r4 ? Rarity.Rare4 : null;
    }

    /// <summary>The kill's gear, the rarest piece first (it is the one a player hopes for).</summary>
    static Queue<Item> TakeOwnLoot(Enemy enemy)
    {
        if (s_ownLoot.Count == 0) return new Queue<Item>();
        var chances = OwnGear(enemy).ToDictionary(x => x.Item, x => x.Chance);
        var q = new Queue<Item>(s_ownLoot.OrderBy(i => chances.GetValueOrDefault(i, 1)));
        s_ownLoot.Clear();
        return q;
    }

    /// <summary>
    /// One normal copy that just dropped leaves the bank and the rare one comes in its place. A colour the player's drop
    /// filter does not keep changes nothing: the normal copy is the game's own drop and is never sold for it.
    /// False when it could not be done (the copy is not there any more): the drop stays as it was.
    /// </summary>
    static bool MakeOwnRare(Game game, Item item, Rarity rarity, int iLvl, string style)
    {
        if (!Kept(rarity)) return true;
        if (Bank(game) is not { } bank || bank.Inventory.GetQuantity(item) <= s_ownBefore.GetValueOrDefault(item)) return false;
        if (bank.Inventory.RemoveQuantity(item, 1) <= 0) return false;
        // before the rare one goes in, so it fits when the dropped copy took the bank's last slot
        if (bank.Inventory.GetQuantity(item) == 0 && s_ownNewStack.Contains(item)) bank.Inventory.SetItemAsPlaceholder(item, false);
        if (Give(game, Roll(game, item, rarity, Math.Max(iLvl, PoolLevelOf(item)), style)) != null) return true;
        bank.Inventory.AddQuantity(item, 1, GamesByMalcs.Melvor2.Components.Inventories.AddItemFlags.None);
        return false;
    }
}
