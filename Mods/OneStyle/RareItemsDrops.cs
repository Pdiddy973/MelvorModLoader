using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using GamesByMalcs.Melvor2.Components.CombatLoot;
using GamesByMalcs.Melvor2.Components.ItemOpening;
using GamesByMalcs.Melvor2.Data.DropTables;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Random;
using Godot;

namespace OneStyle;

/// <summary>
/// The game's own drop list of a monster (the chest button in its row) gets One Style's part at the bottom: the rare
/// item chances of the normal monster, its Champion and its Unique, and the Unique's own item as a real row of the
/// game's drop table (icon, tooltip with its stats and power, the chance per Unique kill).
/// </summary>
public static partial class RareItems
{
    const string DropsName = "OneStyleDrops";

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_EnemyName")]
    static extern Label EnemyNameOf(ViewEnemyDropsModal modal);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_EnemyIcon")]
    static extern TextureRect EnemyIconOf(ViewEnemyDropsModal modal);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Drops")]
    static extern CombatDropsContainer DropsOf(ViewEnemyDropsModal modal);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_DropTablesContainer")]
    static extern VBoxContainer TablesOf(CombatDropsContainer drops);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_DropTableChanceContainerScene")]
    static extern PackedScene TableSceneOf(CombatDropsContainer drops);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Title")]
    static extern Label TitleOf(ItemDropTableChanceContainer container);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_ItemName")]
    static extern Label DropNameOf(ItemDropView view);

    /// <summary>For tests: the text of One Style's part of the drop list last built.</summary>
    public static string DropListText { get; private set; } = "";

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Enemy")]
    static extern Enemy? EnemyOfStats(GamesByMalcs.Melvor2.Entities.Combat.ViewEnemyStatsPanel panel);

    static Enemy? EnemyOfModal(ViewEnemyDropsModal modal)
    {
        if (s_game == null) return null;
        Texture2D? icon = EnemyIconOf(modal).Texture;
        string name = EnemyNameOf(modal).Text;
        IEnumerable<Enemy> all = s_game.Data.GetDataRegistryOutput<Enemy>().GetAllObjects();
        return all.FirstOrDefault(e => icon != null && ReferenceEquals(e.Sprite, icon)) ?? all.FirstOrDefault(e => e.DisplayName.Message == name);
    }

    /// <summary>
    /// Called by the frame walk for every drop list on screen: the drops window of a monster's row, and the drops tab
    /// (chest) of the fight screen, which shows the monster being fought. Adds One Style's part once per monster shown.
    /// </summary>
    static void DropList(CombatDropsContainer drops)
    {
        if (s_game is not { } game) return;
        Enemy? enemy = null;
        bool fighting = false;   // the fight screen's own tab, not a window opened over it for another monster
        for (Node? n = drops.GetParent(); n != null && enemy == null; n = n.GetParent())
        {
            if (n is ViewEnemyDropsModal modal) { enemy = EnemyOfModal(modal); break; }
            if (n is GamesByMalcs.Melvor2.Entities.Combat.ViewEnemyStatsPanel stats) { enemy = EnemyOfStats(stats); break; }
            // a dungeon's rewards: what its chest's gear can come as, in two short lines (that window cannot scroll)
            if (n is ViewDungeonRewardsModal rewards) { DungeonNote(drops, rewards); break; }
            // any other window is not a monster's drop list: a dungeon's "View Rewards" sits inside the fight screen too,
            // and a monster's rare drops there filled a window that cannot scroll past the screen (2026-11-25)
            if (n is GamesByMalcs.Melvor2.CustomControls.PanelContainerPopup) break;
            if (n is GamesByMalcs.Melvor2.Entities.Combat.CombatActiveView) { enemy = Combat(game)?.Enemy.Enemy; fighting = true; break; }
        }
        VBoxContainer tables = TablesOf(drops);
        Node? have = tables.GetNodeOrNull(DropsName);
        if (enemy == null)
        {
            if (have != null) { tables.RemoveChild(have); have.QueueFree(); }
            return;
        }
        // in a dungeon a monster drops nothing: only the fight screen can show one that is being fought there
        bool inDungeon = Tuning.OwnDropsOnly && fighting && Combat(game)?.Areas.CurrentArea?.Area is GamesByMalcs.Melvor2.Components.CombatAreas.Dungeon;
        string key = enemy.Id + "|" + inDungeon + "|" + DropStyle() + "|" + PreviewItemLevel(enemy) + "|" + KeepDrops + "|" + Tuning.Version + "|" + UniquePowers.RareLootMultiplier;
        if (Tuning.OwnDropsOnly) key += $"|{Elites.Enabled}|{Elites.DungeonRewardTimes}|{Elites.MissingGearEmber(PreviewItemLevel(enemy))}";
        if (have != null && !have.IsQueuedForDeletion() && have.GetMeta("enemy", "").AsString() == key) return;
        if (have != null) { tables.RemoveChild(have); have.QueueFree(); }

        var box = new VBoxContainer { Name = DropsName };
        box.SetMeta("enemy", key);
        box.AddThemeConstantOverride("separation", 3);
        var text = new List<string>();
        // short, as the game's own lists: what can drop and how often; the long explanation is in the One Style window
        // ("?" on the title, the Elites page's "How rare drops work"), in the README and on the mod page (user, 2026-11-24)
        var title = new HBoxContainer();
        title.AddThemeConstantOverride("separation", 6);
        var head0 = new Label { Text = "Possible rare drops  ·  per kill", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 30),
            VerticalAlignment = VerticalAlignment.Bottom };
        head0.AddThemeFontSizeOverride("font_size", 15);
        title.AddChild(head0);
        var help = new Button { Text = "?", TooltipText = "How rare drops work (One Style window)", FocusMode = Control.FocusModeEnum.None,
            CustomMinimumSize = new Vector2(30, 0), SizeFlagsVertical = Control.SizeFlags.ShrinkEnd };
        help.Pressed += () => OneStyleMod.Instance?.OpenElitesPage();
        title.AddChild(help);
        box.AddChild(title);
        text.Add(head0.Text);
        void Row(string left, string right, Color c)
        {
            var row = new PanelContainer();
            var bg = new StyleBoxFlat { BgColor = new Color(1, 1, 1, 0.045f) };
            bg.SetCornerRadiusAll(4);
            bg.SetContentMarginAll(5);
            bg.ContentMarginLeft = bg.ContentMarginRight = 10;
            row.AddThemeStyleboxOverride("panel", bg);
            var h = new HBoxContainer();
            var l = new Label { Text = left, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            l.AddThemeFontSizeOverride("font_size", 14);
            l.AddThemeColorOverride("font_color", c);
            var r = new Label { Text = right, HorizontalAlignment = HorizontalAlignment.Right };
            r.AddThemeFontSizeOverride("font_size", 14);
            h.AddChild(l);
            h.AddChild(r);
            row.AddChild(h);
            box.AddChild(row);
            text.Add($"{left}  {right}");
        }
        void Note(string s)
        {
            var l = new Label { Text = s, AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(300, 0) };
            l.AddThemeFontSizeOverride("font_size", 12);
            l.AddThemeColorOverride("font_color", new Color(0.62f, 0.64f, 0.68f));
            box.AddChild(l);
            text.Add(s);
        }
        bool elite = Elites.InfoOf(enemy.Id) != null && Elites.Enabled;
        int iLvl = PreviewItemLevel(enemy);
        var (pm, pr) = NormalChances();
        string Pct(double p) => FormattableString.Invariant($"{Math.Min(1, p) * 100:0.##}%");
        DungeonGear? asBoss = DungeonOfBoss(game, enemy);
        bool ownOnly = Tuning.OwnDropsOnly;
        List<(Item Item, double Chance)> ownGear = ownOnly && !inDungeon ? OwnGear(enemy) : new();
        if (ownOnly && ownGear.Count > 0)
        {
            double gear = OwnGearChance(enemy);
            var (om, or, or4) = OwnChances();
            Row("Magic item", Pct(gear * om), Colors[Rarity.Magic]);
            Row("Rare item", Pct(gear * (or + or4)), Colors[Rarity.Rare]);
            if (elite)
            {
                var (champion, unique) = Elites.SpawnChances(enemy, inArea: true);
                Row($"Champion ({Pct(champion)} of kills)", $"{(OwedPieces(false, Elites.OnSlayerTask(enemy)) is var c1 and > 1 ? $"up to {c1}" : "1 item")}, {Pct(OwnGearChance(enemy, EliteRolls(false)))} of the time", new Color(0.55f, 0.75f, 1f));
                Row($"Unique ({Pct(unique)} of kills)", $"up to {OwedPieces(true, Elites.OnSlayerTask(enemy))}, {Pct(OwnGearChance(enemy, EliteRolls(true)))} of the time", new Color(1f, 0.6f, 0.3f));
            }
            Note($"Your setting: only this monster's own gear comes rare, in place of the normal piece.{(elite ? $" A Champion or Unique with no gear to give pays {Elites.MissingGearEmber(iLvl)} Ember a piece." : "")}");
        }
        else if (ownOnly)
        {
            string who = inDungeon ? "In a dungeon monsters drop no gear" : "This monster drops no gear of its own";
            if (asBoss != null)
                Note($"Your setting: the last boss of {asBoss.Name} drops only that dungeon's chest gear as rare items (item level {asBoss.ILvl}). A normal one {Pct((pm + pr) * asBoss.GearChance)} a kill."
                     + (elite ? $" A Champion or Unique {Pct(asBoss.GearChance)} for each piece it owes, else {Elites.MissingGearEmber(asBoss.ILvl)} Ember for it." : ""));
            else Note($"{who}, so no rare items (your setting).{(elite ? $" Its Champion and Unique pay {Elites.MissingGearEmber(iLvl)} Ember a piece instead." : "")}");
        }
        else
        {
            Row("Magic item", Pct(pm), Colors[Rarity.Magic]);
            Row("Rare item", Pct(pr), Colors[Rarity.Rare]);
        }
        if (elite && !ownOnly)
        {
            var (champion, unique) = Elites.SpawnChances(enemy, inArea: true);
            Row($"Champion ({Pct(champion)} of kills)", "1 item", new Color(0.55f, 0.75f, 1f));
            Row($"Unique ({Pct(unique)} of kills)", "2 items", new Color(1f, 0.6f, 0.3f));
        }
        if (!ownOnly || ownGear.Count > 0) Note($"Item level {iLvl}{(iLvl > enemy.CombatLevel ? " (Slayer task +5)" : "")}  ·  level {Math.Clamp((int)Math.Round(iLvl * 0.8), 1, 99)}+ to wear");
        if (KeepDrops > 0 && (!ownOnly || ownGear.Count > 0 || asBoss != null)) Note($"Your drop filter: {KeepDropsNames[KeepDrops]}. {(ownOnly && ownGear.Count > 0 ? "A drop of another colour stays the normal item" : "The other drops are sold at once")} (One Style window).");
        if (asBoss != null && (!ownOnly || ownGear.Count > 0))
        {
            string line = $"As the final boss of {asBoss.Name}: {Pct(asBoss.GearChance)} of its rare drops are that dungeon's gear (item level {asBoss.ILvl}){(ownOnly ? ", and nothing else (your setting)" : "")}";
            Note(line);
        }
        // the game items a rare drop can be made from, as the game's own rows (icon, tooltip, chance of each)
        var shares = ownOnly ? new() : BaseShares(game, iLvl, DropStyle());
        if (shares.Count > 0 || ownGear.Count > 0 || (ownOnly && asBoss != null))
        {
            var slots = shares.GroupBy(x => SlotOf(x.Item)).ToList();
            // the list is long: closed until asked for, one part per slot. Open, it scrolls inside a box of its own, so it
            // can never make a window taller than the screen (a window that cannot scroll would lose its close button)
            var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            list.AddThemeConstantOverride("separation", 2);
            var scroll = new ScrollContainer { Visible = false, CustomMinimumSize = new Vector2(0, ownOnly ? Math.Min(340, 38 + 30 * (ownGear.Count + (asBoss?.Gear.Count ?? 0))) : 340),
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            scroll.AddChild(list);
            string rest = $"possible items ({(ownOnly ? ownGear.Count + (asBoss?.Gear.Count ?? 0) : shares.Count)})";
            var toggle = new Button { Text = "▸  Show " + rest, Alignment = HorizontalAlignment.Left };
            toggle.AddThemeColorOverride("font_color", new Color(1f, 0.9f, 0.55f));
            toggle.AddThemeColorOverride("font_hover_color", new Color(1f, 1f, 0.8f));
            toggle.AddThemeFontSizeOverride("font_size", 14);
            toggle.Pressed += () =>
            {
                scroll.Visible = !scroll.Visible;
                toggle.Text = (scroll.Visible ? "▾  Hide " : "▸  Show ") + rest;
            };
            box.AddChild(toggle);
            box.AddChild(scroll);
            if (asBoss != null)
            {
                // first: the dungeon's own gear, as its chest weighs it (only as the dungeon's final boss)
                var dh = new Label { Text = $"{asBoss.Name}'s gear  ·  {Pct(asBoss.GearChance)} {(ownOnly ? "for each rare drop" : "of rare drops")} as its final boss" };
                dh.AddThemeFontSizeOverride("font_size", 13);
                dh.CustomMinimumSize = new Vector2(0, 24);
                dh.VerticalAlignment = VerticalAlignment.Bottom;
                dh.AddThemeColorOverride("font_color", Colors[Rarity.Unique]);
                list.AddChild(dh);
                var dtable = new WeightedTable<WeightedItemDrop>();
                foreach (var (gearItem, chance) in asBoss.Gear) dtable.AddItem(new WeightedItemDrop(Math.Max(1, (int)Math.Round(chance * 10000)), gearItem, 1, 1));
                var dpart = TableSceneOf(drops).Instantiate<ItemDropTableChanceContainer>();
                list.AddChild(dpart);
                dpart.SetTable(new ItemDropTableChance(asBoss.GearChance, dtable), null);
                TitleOf(dpart).Visible = false;
                text.Add(dh.Text);
            }
            if (ownGear.Count > 0)
            {
                // its own gear, each with the chance the game drops it (the same number as in the game's lists above)
                var oh = new Label { Text = "Its own gear that can come rare  ·  how often it drops" };
                oh.AddThemeFontSizeOverride("font_size", 13);
                oh.CustomMinimumSize = new Vector2(0, 24);
                oh.VerticalAlignment = VerticalAlignment.Bottom;
                oh.AddThemeColorOverride("font_color", new Color(1f, 0.85f, 0.45f));
                list.AddChild(oh);
                text.Add(oh.Text);
                foreach (var (gearItem, chance) in ownGear)
                {
                    var one = new WeightedTable<WeightedItemDrop>();
                    one.AddItem(new WeightedItemDrop(1, gearItem, 1, 1));
                    var part = TableSceneOf(drops).Instantiate<ItemDropTableChanceContainer>();
                    list.AddChild(part);
                    part.SetTable(new ItemDropTableChance(chance, one), null);
                    TitleOf(part).Visible = false;
                    text.Add($"  {gearItem.DisplayName.Singular} {Pct(chance)}");
                }
            }
            foreach (var group in slots)
            {
                int n = group.Count();
                var head = new Label { Text = FormattableString.Invariant($"{group.Key}  ·  {100.0 / slots.Count:0.#}% of rare drops") };
                head.AddThemeFontSizeOverride("font_size", 13);
                head.CustomMinimumSize = new Vector2(0, 24);   // a little room above each slot
                head.VerticalAlignment = VerticalAlignment.Bottom;
                head.AddThemeColorOverride("font_color", new Color(1f, 0.85f, 0.45f));
                list.AddChild(head);
                var table = new WeightedTable<WeightedItemDrop>();
                foreach (var (baseItem, _) in group) table.AddItem(new WeightedItemDrop(1, baseItem, 1, 1));
                var part = TableSceneOf(drops).Instantiate<ItemDropTableChanceContainer>();
                list.AddChild(part);
                // per rare item dropped: per normal kill the numbers would be too small to read (0.00%)
                part.SetTable(new ItemDropTableChance(1.0 / slots.Count, table), null);
                TitleOf(part).Visible = false;
            }
            text.Add(toggle.Text);
        }
        if (elite && Uniques.ForMonster(enemy.Id) is { } u && Make(game, Uniques.RecordOf(u)) is { } item)
        {
            string who = Elites.InfoOf(enemy.Id)?.UniqueName is { Length: > 0 } n ? n : "its Unique";
            double chance = Uniques.ChanceNow(u);
            var uh = new Label { Text = $"{who}'s own item (per Unique kill)", CustomMinimumSize = new Vector2(0, 26), VerticalAlignment = VerticalAlignment.Bottom };
            uh.AddThemeFontSizeOverride("font_size", 13);
            uh.AddThemeColorOverride("font_color", Colors[Rarity.Unique]);
            box.AddChild(uh);
            text.Add($"{uh.Text}: {u.Name} {chance * 100:0}%");
            var table = new WeightedTable<WeightedItemDrop>();
            table.AddItem(new WeightedItemDrop(1, item, 1, 1));
            var row = TableSceneOf(drops).Instantiate<ItemDropTableChanceContainer>();
            box.AddChild(row);
            row.SetTable(new ItemDropTableChance(Math.Min(1, chance), table), null);
            TitleOf(row).Visible = false;   // our own line above says what it is
        }
        tables.AddChild(box);
        DropListText = string.Join("\n", text);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Enemy")]
    static extern Enemy? EnemyOfCard(GamesByMalcs.Melvor2.Components.CombatAreas.EnemyOptionsPanel card);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_LootTablesList")]
    static extern HBoxContainer LootIconsOf(GamesByMalcs.Melvor2.Components.CombatAreas.EnemyOptionsPanel card);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_LootTablesScene")]
    static extern PackedScene LootIconSceneOf(GamesByMalcs.Melvor2.Components.CombatAreas.EnemyOptionsPanel card);

    /// <summary>
    /// A monster's card in the combat area list shows its drops as icons: the Unique's own item joins them, with its
    /// real chance per kill there (the Unique's chance in a combat area times the item's chance per Unique kill).
    /// </summary>
    static void DropIcons(GamesByMalcs.Melvor2.Components.CombatAreas.EnemyOptionsPanel card)
    {
        if (s_game is not { } game || EnemyOfCard(card) is not { } enemy) return;
        HBoxContainer icons = LootIconsOf(card);
        const string name = "OneStyleUniqueIcon";
        Node? have = icons.GetNodeOrNull(name);
        string key = enemy.Id + "|" + Tuning.Version;
        if (have != null && !have.IsQueuedForDeletion() && have.GetMeta("enemy", "").AsString() == key) return;
        if (have != null) { icons.RemoveChild(have); have.QueueFree(); }
        if (!Elites.Enabled || Elites.InfoOf(enemy.Id) == null || Uniques.ForMonster(enemy.Id) is not { } u || Make(game, Uniques.RecordOf(u)) is not { } item
            || Combat(game) is not { } combat) return;
        double perKill = Elites.Chances(enemy, inArea: true).Unique * Math.Min(1, Uniques.ChanceNow(u));
        var table = new WeightedTable<WeightedItemDrop>();
        table.AddItem(new WeightedItemDrop(1, item, 1, 1));
        var view = LootIconSceneOf(card).Instantiate<GamesByMalcs.Melvor2.Components.DropTables.EnemyLootTableIconView>();
        view.Name = name;
        view.SetMeta("enemy", key);
        icons.AddChild(view);
        view.SetDrops(perKill, table, combat.Areas.Inventory);
        // its own header, so it is not a second "Chance for one of these"
        foreach (Node n in view.FindChildren("*", "Label", true, false))
            if (n is Label l && l.Text.StartsWith("Chance")) l.Text = "Its Unique's item";
        icons.Visible = true;
    }

    /// <summary>A unique item's name in the game's drop rows: in the Unique orange.</summary>
    static void DropRow(ItemDropView view)
    {
        Label name = DropNameOf(view);
        if (s_uniqueNames.Contains(name.Text)) name.Modulate = Colors[Rarity.Unique];
    }

    static HashSet<string> s_uniqueNames => _uniqueNames ??= Uniques.Defs.Values.Select(d => d.Name).ToHashSet();
    static HashSet<string>? _uniqueNames;
}
