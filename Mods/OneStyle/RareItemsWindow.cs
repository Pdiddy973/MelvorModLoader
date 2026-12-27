using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities.Combat;
using Godot;

namespace OneStyle;

/// <summary>What a monster's Normal, Champion and Unique versions drop of rare items, for the Elites window.</summary>
public static partial class RareItems
{
    public static void HookWindow() => Elites.DropLines = DropLines;

    /// <summary>The item level a drop of this monster gets now: +5 while it is your Slayer task, as the real drop.</summary>
    public static int PreviewItemLevel(Enemy enemy) => enemy.CombatLevel + (Elites.OnSlayerTask(enemy) ? 5 : 0);

    /// <summary>Which game items a rare drop is made from: not the monster's own drops, any gear of about its level.</summary>
    public static string PoolLine(int iLvl, bool inDrops = false)
    {
        if (s_game is not { } game) return "";
        List<Item> pool = Window(game, iLvl, DropStyle());
        if (pool.Count == 0) return "";
        int lo = pool.Min(PoolLevelOf), hi = pool.Max(PoolLevelOf);
        var slots = pool.Select(SlotOf).Distinct().OrderBy(x => x).ToList();
        string style = DropStyle() != "" ? $" Weapons only of your class's style ({Patches.Current})." : "";
        string level = lo == hi ? $"level {lo}" : $"level {lo}-{hi}";
        return $"Made from one of {pool.Count} game items of {level} ({string.Join(", ", slots)}), not from this monster's own drops: "
             + $"each of the {slots.Count} slots is equally likely, then each item in that slot.{style}"
             + (inDrops ? "" : " The list is in this monster's drops (the chest button).");
    }

    /// <summary>What a monster gives with "only from the monster's own drops".</summary>
    static (string Text, Color Color, Texture2D? Icon) OwnDropLine(Enemy enemy, EliteTier tier, string level)
    {
        double gear = OwnGearChance(enemy);
        DungeonGear? boss = gear <= 0 && s_game is { } game ? DungeonOfBoss(game, enemy) : null;
        string none = boss == null ? "none, it has no gear of its own" : $"only {boss.Name}'s chest gear, as its last boss";
        string ember = $"{Elites.MissingGearEmber(PreviewItemLevel(enemy))} Ember";
        Color color = Colors[tier == EliteTier.Champion ? Rarity.Magic : Rarity.Rare];
        if (tier == EliteTier.Normal)
        {
            var (m, r, r4) = OwnChances();
            return (gear > 0 ? $"Rare drops: its own gear ({Elites.Pct(gear)} of kills) comes Magic {Elites.Pct(m)}, Rare {Elites.Pct(r + r4)} of the time  ·  {level}"
                             : $"Rare drops: {none}", color, null);
        }
        bool unique = tier == EliteTier.Unique;
        int owed = OwedPieces(unique, boss != null || Elites.OnSlayerTask(enemy));
        string most = owed > 1 ? $"up to {owed} pieces" : "1 piece";
        if (boss != null)
            return ($"Rare drops: {none}. {most}, each {Elites.Pct(boss.GearChance)} of the time, else {Elites.MissingGearEmber(boss.ILvl)} Ember for it", color, null);
        return (gear > 0 ? $"Rare drops: {most} of its own gear, when it drops any ({Elites.Pct(OwnGearChance(enemy, EliteRolls(unique)))} of these kills). {ember} for {(owed > 1 ? "each piece" : "a piece")} it does not have"
                         : $"Rare drops: {none}. {(owed > 1 ? $"{owed} times " : "")}{ember} instead", color, null);
    }

    static IEnumerable<(string Text, Color Color, Texture2D? Icon)> DropLines(Enemy enemy, EliteTier tier)
    {
        int iLvl = PreviewItemLevel(enemy);
        int best = BestTier(iLvl);
        string task = iLvl > enemy.CombatLevel ? " (+5: your Slayer task)" : "";
        if (Tuning.OwnDropsOnly) yield return OwnDropLine(enemy, tier, $"item level {iLvl}{task}, tiers up to T{best}");
        switch (tier)
        {
            case EliteTier.Normal when !Tuning.OwnDropsOnly:
                var (pm, pr) = NormalChances();
                yield return (System.FormattableString.Invariant($"Rare drops: Magic {pm * 100:0.##}%, Rare {pr * 100:0.##}% a kill  ·  item level {iLvl}{task}, tiers up to T{best}"), Colors[Rarity.Rare], null);
                break;
            case EliteTier.Champion when !Tuning.OwnDropsOnly:
                yield return ("Rare drops: 1 item (Magic 60%, Rare 33%, Rare with 4 affixes 7%)", Colors[Rarity.Magic], null);
                break;
            case EliteTier.Unique:
                if (!Tuning.OwnDropsOnly) yield return ("Rare drops: 2 items (1 Rare, 1 as a Champion's)", Colors[Rarity.Rare], null);
                if (Uniques.ForMonster(enemy.Id) is { } u)
                {
                    double chance = Uniques.ChanceNow(u);
                    yield return (System.FormattableString.Invariant($"Unique item: {u.Name} ({u.Slot}). Chance: {chance * 100:0.#}% on every Unique kill."),
                        Colors[Rarity.Unique], Uniques.IconOf(u));
                    foreach (UniqueStat s in u.Stats) yield return ("   " + s.Text, new Color(1f, 0.78f, 0.55f), null);
                    if (u.MechanicName != "") yield return ($"   {u.MechanicName}: {u.Mechanic}", new Color(1f, 0.78f, 0.55f), null);
                }
                break;
        }
    }
}
