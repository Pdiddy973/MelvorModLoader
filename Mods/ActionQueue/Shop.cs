using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Shop;
using GamesByMalcs.Melvor2.Core.InventoryWalletTransactions;
using GamesByMalcs.Melvor2.Data.Currencies;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Data.Recipes;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Components.Toolbelt;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Components.Loadouts;
using GamesByMalcs.Melvor2.Entities.Shop;

namespace ActionQueue;

/// <summary>
/// The "buy" step (0.27.0): buys from the game's shop, through the shop's own purchase code (as its Buy button does),
/// at the shop's price, within its buy limits and requirements. It mirrors the sell step: it waits for the steps before
/// it, is over at once, and buys what it can pay for.
/// </summary>
public static partial class Queue
{
    /// <summary>The game's shop (null: this game has none, or no character is open).</summary>
    internal static ShopComponent? ShopOf(Game game)
    {
        try { return game.Entities.GetAllObjects().OfType<ShopEntity>().FirstOrDefault()?.Shop; }
        catch (Exception) { return null; }
    }

    /// <summary>The shop purchase with this id (null: not in this game's shop).</summary>
    internal static ShopPurchase? PurchaseOf(Game game, string id)
    {
        if (id == "" || ShopOf(game) is not { } shop) return null;
        try { return shop.Purchases.FirstOrDefault(p => p.Id == id); }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Bank slots (the shop's "Bank Capacity" group) are left out: the queue never buys them, they are bought by hand.
    /// </summary>
    internal static bool IsBankSlots(ShopPurchase purchase)
    {
        try { string id = purchase.Subcategory.Id; return id == "MelvorBase:BankCapacity" || id == "BankCapacity" || id.EndsWith(":BankCapacity", StringComparison.Ordinal); }
        catch (Exception) { return false; }
    }

    /// <summary>The item a purchase puts in the bank and how many of it each purchase gives (null: an upgrade, no item).</summary>
    internal static (Item Item, long Each)? ProvidedItem(ShopPurchase purchase)
    {
        try { return purchase.Provides.Items.FirstOrDefault() is { } q ? (q.Item, Math.Max(1, (long)q.Quantity)) : null; }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// How many of an item are worn or in a toolbelt: a buy step counts them with the bank (an Equip step after it
    /// empties the bank into the slot, and a queue that starts over would otherwise buy again each time round).
    /// </summary>
    internal static long InUse(Game game, Item item)
    {
        long n = 0;
        CombatEntity? combat = game.Entities.TryGetObjectById(CombatId, out GameEntity? e) ? e as CombatEntity : null;
        LoadoutSlot? current = null;
        try { current = combat?.Loadouts.CurrentLoadout?.Data; } catch (Exception) { }
        try
        {
            if (combat != null && item.Capabilities.TryGet<GamesByMalcs.Melvor2.Components.Equipment.EquipmentCapability>(out var equip))
            {
                if (combat.Equipment.IsItemEquipped(item)) n += Math.Max(1, combat.Equipment.GetEquippedQuantity(item));
                // (the loadouts not in use keep their own gear, out of the bank: a fight that switched loadout left it there)
                if (StoredLoadouts<EquipmentLoadout>(combat.Equipment) is { } sets)
                    foreach (var (slot, set) in sets)
                    {
                        if (slot == current) continue;   // (its stored copy is what is worn now: counted above)
                        long held = set.Slots.Values.Where(s => s.Equipped?.Item == item).Sum(s => (long)Math.Max(1, s.Quantity));
                        n += equip.CanEquipQuantity ? held : Math.Min(1, held);   // (a two-handed weapon fills two slots)
                    }
            }
        }
        catch (Exception) { }
        try
        {
            if (item.Capabilities.TryGet<ToolbeltCapability>(out _))
                foreach (var belt in Toolbelts(game))
                {
                    if (belt.Toolbelt.IsItemEquipped(item)) n += Math.Max(0, belt.Toolbelt.GetEquippedQuantity(item));
                    if (StoredLoadouts<ToolbeltLoadout>(belt.Toolbelt) is { } sets)
                        foreach (var (slot, set) in sets)
                            if (slot != current) n += set.Slots.Values.Where(s => s.Equipped?.Item == item).Sum(s => (long)Math.Max(0, s.Quantity));
                }
        }
        catch (Exception) { }
        return n;
    }

    /// <summary>
    /// The loadouts a component keeps (equipment, a toolbelt), by loadout slot: the game keeps them to itself (null: a
    /// game build without them). Each holds what was on when another loadout was put on, out of the bank.
    /// </summary>
    static IReadOnlyDictionary<LoadoutSlot, T>? StoredLoadouts<T>(object component)
    {
        try
        {
            return component.GetType().GetProperty("Loadouts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                ?.GetValue(component) as IReadOnlyDictionary<LoadoutSlot, T>;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Whether an item can be worn or go in a toolbelt: then a buy step's number counts those too (its <see cref="Step.Extra"/>).</summary>
    internal static string InUseKind(Item item)
    {
        try
        {
            if (item.Capabilities.TryGet<GamesByMalcs.Melvor2.Components.Equipment.EquipmentCapability>(out _)) return Step.BuyCountsWorn;
            if (item.Capabilities.TryGet<ToolbeltCapability>(out _)) return Step.BuyCountsToolbelt;
        }
        catch (Exception) { }
        return "";
    }

    /// <summary>How many of a purchase the bank and the wallet can pay for now (long.MaxValue: it costs nothing).</summary>
    internal static long Affordable(ShopComponent shop, ShopPurchase purchase)
    {
        long most = long.MaxValue;
        foreach (ItemQuantity q in purchase.Costs.Items)
            if (q.Quantity > 0) most = Math.Min(most, (long)shop.Inventory.GetQuantity(q.Item) / q.Quantity);
        foreach (CurrencyQuantity q in purchase.Costs.Currencies)
            if (q.Quantity > 0) most = Math.Min(most, (long)shop.Wallet.GetQuantity(q.Currency) / q.Quantity);
        return most;
    }

    /// <summary>
    /// The most of a purchase the shop can count in one go: the largest of its prices and of what it gives, times this,
    /// still fits an int, with room to spare for a price the shop raises (a lower one only makes it smaller).
    /// </summary>
    internal static int MostCountable(ShopPurchase purchase)
    {
        long largest = 1;
        try
        {
            foreach (ItemQuantity q in purchase.Costs.Items) largest = Math.Max(largest, q.Quantity);
            foreach (CurrencyQuantity q in purchase.Costs.Currencies) largest = Math.Max(largest, (long)q.Quantity);
            foreach (ItemQuantity q in purchase.Provides.Items) largest = Math.Max(largest, q.Quantity);
        }
        catch (Exception) { }
        return (int)Math.Max(1, int.MaxValue / 4 / largest);
    }

    /// <summary>
    /// How many of <paramref name="most"/> the shop would sell now at its own price (bonuses that lower it included): the
    /// shop's check of a purchase, without making it, by halving. The shop keeps that check to itself (GetPurchaseCosts
    /// is private); on a game build without it, what the listed price allows.
    /// </summary>
    internal static int AffordableAtShopPrice(ShopComponent shop, ShopPurchase purchase, int most)
    {
        try
        {
            if (s_purchaseCosts is not { } costs) throw new MissingMethodException();
            // (only "cannot pay" counts against it: any other answer is left to the purchase itself to report)
            bool Can(int n) => ((InventoryWalletTransaction)costs.Invoke(shop, new object[] { purchase, n })!).Validate() is not (InventoryWalletTransactionResult.CantAffordItems or InventoryWalletTransactionResult.CantAffordCurrencies);
            if (most <= 0) return 0;
            if (Can(most)) return most;
            int low = 0, high = most;   // low can be paid for, high cannot
            while (high - low > 1)
            {
                int mid = low + (high - low) / 2;
                if (Can(mid)) low = mid; else high = mid;
            }
            return low;
        }
        catch (Exception) { return (int)Math.Min(most, Affordable(shop, purchase)); }
    }

    static readonly System.Reflection.MethodInfo? s_purchaseCosts = typeof(ShopComponent).GetMethod("GetPurchaseCosts",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
        null, new[] { typeof(ShopPurchase), typeof(int) }, null) is { } m && m.ReturnType == typeof(InventoryWalletTransaction) ? m : null;

    /// <summary>What <paramref name="times"/> of a purchase cost, in words ("4,500 Gold Pieces + 10 Feathers"; "nothing").</summary>
    internal static string CostText(RecipeIngredients costs, long times)
    {
        var parts = new List<string>();
        foreach (CurrencyQuantity q in costs.Currencies) parts.Add($"{q.Quantity * times:N0} {q.Currency.DisplayName.Text}");
        foreach (ItemQuantity q in costs.Items) parts.Add($"{q.Quantity * times:N0} {q.Item.DisplayName.GetPluralText((int)Math.Min(int.MaxValue, q.Quantity * times))}");
        return parts.Count == 0 ? Lang.T("buy.costs_nothing", "nothing") : string.Join(" + ", parts);
    }

    /// <summary>
    /// A buy step: once what comes before it is over, buys the purchase. One that gives an item buys until the bank holds
    /// the step's number of it; an upgrade (no item) is bought once. Short of money, it buys as many as it can pay for. Only
    /// while the game is open: the shop's purchase code was never tried on the game's offline thread.
    /// </summary>
    static void Buy(Game game, Step step)
    {
        if (EarlierAtWork(step)) { Wait(step, Lang.T("queue.waiting_steps_before_finish", "waiting: for the steps before it to finish")); return; }
        if (!TakeIf(game, step)) return;
        if (!Targets.OnMainThread)
        {
            string later = Lang.T("queue.waits_game_open_shop", "waits for the game to be open (shop)");
            if (step.State != later) { step.Run = RunState.Waiting; Say(step, StepStatus.Waiting, later); Trace($"{Number(step)}: {later}"); }
            return;
        }
        if (ShopOf(game) is not { } shop) { End(step, StepStatus.Skipped, Lang.T("queue.skipped_game_has_no_shop", "skipped: this game has no shop")); return; }
        if (PurchaseOf(game, step.TargetId) is not { } purchase) { End(step, StepStatus.Skipped, Lang.T("queue.skipped_not_in_shop", "skipped: this is not in the shop of this game")); return; }
        string name = purchase.DisplayName.Text;
        if (IsBankSlots(purchase)) { End(step, StepStatus.Skipped, Lang.T("queue.skipped_buy_bank_slots", "skipped: the queue does not buy bank slots")); return; }
        if (purchase.DisplayRequirements != null && !purchase.DisplayRequirements.AreMet) { End(step, StepStatus.Skipped, Lang.T("queue.skipped_not_in_shop_yet", "skipped: the shop does not offer it yet")); return; }
        if (shop.IsPurchased(purchase)) { End(step, StepStatus.Done, Lang.T("queue.done_bought_all_already", "done: nothing to buy (bought all of it already)")); return; }
        if (!purchase.Requirements.AreMet) { End(step, StepStatus.Skipped, Lang.F("queue.skipped_shop_needs", "skipped: {needs}", ("needs", Needs(purchase.Requirements)))); return; }

        long want;
        var provided = ProvidedItem(purchase);
        if (step.IsBuyItem)
        {
            // (saved for a purchase that gave this item: one that no longer does is not bought by the bank's number)
            if (provided is not { } give || give.Item.Id != step.Subject) { End(step, StepStatus.Skipped, Lang.F("queue.skipped_buy_no_longer_gives", "skipped: it no longer gives {item}", ("item", step.SubjectName != "" ? step.SubjectName : step.Subject))); return; }
            // (what is worn or in a toolbelt counts: an Equip step after this one empties the bank into it)
            long inBank = (long)shop.Inventory.GetQuantity(give.Item), inUse = InUse(game, give.Item), owned = inBank + inUse, goal = (long)Math.Max(1, Math.Floor(step.Amount));
            if (owned >= goal)
            {
                End(step, StepStatus.Done, inUse > 0
                    ? Lang.F("queue.done_nothing_buy_have", "done: nothing to buy (you have {owned:N0}: {bank:N0} in the bank, {used:N0} in use)", ("owned", owned), ("bank", inBank), ("used", inUse))
                    : Lang.F("queue.done_nothing_buy_bank_holds", "done: nothing to buy (the bank holds {owned:N0})", ("owned", owned)));
                return;
            }
            want = (goal - owned + give.Each - 1) / give.Each;
        }
        else want = 1;   // an upgrade: the shop sells each one once
        int capped = shop.CapPurchaseQuantity(purchase, (int)Math.Min(int.MaxValue, want));
        if (capped <= 0) { End(step, StepStatus.Done, Lang.T("queue.done_bought_all_already", "done: nothing to buy (bought all of it already)")); return; }
        // (no more than can be counted: the shop multiplies price and what it gives by the quantity as an int, so a very
        // large number would wrap round to almost nothing in its own check and its purchase)
        long can = AffordableAtShopPrice(shop, purchase, Math.Min(capped, MostCountable(purchase)));
        if (can <= 0)
        {
            string price = CostText(purchase.Costs, 1);
            End(step, StepStatus.Skipped, provided is { } one
                ? Lang.F("queue.skipped_cannot_pay_for", "skipped: cannot pay for it ({cost} for {count:N0} {item})", ("cost", price), ("count", one.Each), ("item", one.Item.DisplayName.GetPluralText((int)Math.Min(int.MaxValue, one.Each))))
                : Lang.F("queue.skipped_cannot_pay_upgrade", "skipped: cannot pay for it ({cost})", ("cost", price)));
            return;
        }

        // What it pays is read from the bank and the wallet before and after: the shop's price may differ from the
        // listed one (bonuses), and one sold one at a time is bought once for each.
        var before = Holdings(shop, purchase);
        long bought = 0;
        InventoryWalletTransactionResult last = InventoryWalletTransactionResult.Success;
        if (purchase.AllowBulkPurchase)
        {
            // short of money by the shop's own price: half as many, and after each purchase the rest again
            int left = (int)Math.Min(capped, can), n = left;
            while (n > 0 && left > 0)
            {
                last = Purchase(shop, purchase, n, step);
                if (last == InventoryWalletTransactionResult.Success) { bought += n; left -= n; n = left; continue; }
                if (last is not (InventoryWalletTransactionResult.CantAffordItems or InventoryWalletTransactionResult.CantAffordCurrencies)) break;
                n /= 2;
            }
        }
        else
            for (long i = 0; i < Math.Min(capped, can); i++)
            {
                if (shop.CapPurchaseQuantity(purchase, 1) <= 0) break;
                last = Purchase(shop, purchase, 1, step);
                if (last != InventoryWalletTransactionResult.Success) break;
                bought++;
            }
        if (bought == 0)
        {
            string why = last switch
            {
                InventoryWalletTransactionResult.CantAffordItems or InventoryWalletTransactionResult.CantAffordCurrencies => Lang.T("queue.skipped_buy_cannot_pay", "skipped: the shop says you cannot pay for it"),
                InventoryWalletTransactionResult.NotEnoughInventorySpace => Lang.T("queue.skipped_buy_bank_full", "skipped: the bank is full"),
                InventoryWalletTransactionResult.RequirementsNotMet => Lang.F("queue.skipped_shop_needs", "skipped: {needs}", ("needs", Needs(purchase.Requirements))),
                _ => Lang.T("queue.skipped_buy_failed", "skipped: the purchase did not go through"),
            };
            End(step, StepStatus.Skipped, why);
            return;
        }
        string cost = PaidText(before, Holdings(shop, purchase));
        step.Ran = true; s_ranThisRound = true; s_workedThisRound = true; s_laneRan.Add(LaneOf(step));
        Trace($"{Number(step)}: bought {bought:N0} x {name} for {cost}");
        if (provided is not { } got) { End(step, StepStatus.Done, Lang.F("queue.done_bought_upgrade", "done: bought {upgrade} for {cost}", ("upgrade", name), ("cost", cost))); return; }
        // (in items, as the goal counts them: 2 packs of 500 arrows are 1,000 arrows)
        long items = bought * got.Each, wanted = capped * got.Each;
        string itemName = got.Item.DisplayName.GetPluralText((int)Math.Min(int.MaxValue, items));
        End(step, StepStatus.Done, bought < capped
            ? Lang.F("queue.done_bought_items_short", "done: bought {count:N0} {item} for {cost} (all it could, of {wanted:N0})", ("count", items), ("item", itemName), ("cost", cost), ("wanted", wanted))
            : Lang.F("queue.done_bought_items", "done: bought {count:N0} {item} for {cost}", ("count", items), ("item", itemName), ("cost", cost)));
    }

    static InventoryWalletTransactionResult Purchase(ShopComponent shop, ShopPurchase purchase, int quantity, Step step)
    {
        // (bought, not made: a "make N more" step in another lane does not count it, as with what Unequip puts back)
        s_takingBack = true;
        try { return shop.ProcessPurchase(purchase, quantity); }
        catch (Exception e) { Trace($"{Number(step)}: the purchase failed: {e.Message}"); return InventoryWalletTransactionResult.FailedUnknown; }
        finally { s_takingBack = false; }
    }

    /// <summary>What the bank and the wallet hold of each thing a purchase costs: (its name, how many).</summary>
    static List<(string Name, Func<long, string> Text, long Have)> Holdings(ShopComponent shop, ShopPurchase purchase)
    {
        var list = new List<(string, Func<long, string>, long)>();
        foreach (CurrencyQuantity q in purchase.Costs.Currencies)
            list.Add((q.Currency.Id, n => $"{n:N0} {q.Currency.DisplayName.Text}", (long)shop.Wallet.GetQuantity(q.Currency)));
        foreach (ItemQuantity q in purchase.Costs.Items)
            list.Add((q.Item.Id, n => $"{n:N0} {q.Item.DisplayName.GetPluralText((int)Math.Min(int.MaxValue, n))}", (long)shop.Inventory.GetQuantity(q.Item)));
        return list;
    }

    /// <summary>What went out between two <see cref="Holdings"/>, in words ("nothing" when it was free).</summary>
    static string PaidText(List<(string Name, Func<long, string> Text, long Have)> before, List<(string Name, Func<long, string> Text, long Have)> after)
    {
        var parts = before.Zip(after, (b, a) => (b.Text, Spent: b.Have - a.Have)).Where(x => x.Spent > 0).Select(x => x.Text(x.Spent)).ToList();
        return parts.Count == 0 ? Lang.T("buy.costs_nothing", "nothing") : string.Join(" + ", parts);
    }

    /// <summary>
    /// What a purchase still needs, in words ("needs the Skilled Chef rank of the Cooking Mastery Guild"). A Mastery
    /// Guild rank is named with its skill; other requirements in the game's own words.
    /// </summary>
    internal static string Needs(GamesByMalcs.Melvor2.Conditions.ConditionGroup needs)
    {
        var ranks = new List<string>();
        bool others = false;
        try
        {
            foreach (var c in needs.Conditions)
            {
                if (c.IsMet) continue;
                if (c is GamesByMalcs.Melvor2.Components.MasteryGuild.MasteryGuildRankCondition rank)
                {
                    string skill = "";
                    try { skill = (rank.Component as GamesByMalcs.Melvor2.Components.GameComponent)?.Entity?.DisplayName.Text ?? ""; } catch (Exception) { }
                    ranks.Add(skill == "" ? Lang.F("buy.needs_rank", "the {rank} Mastery Guild rank", ("rank", rank.Rank.DisplayName.Text))
                        : Lang.F("buy.needs_rank_of", "the {rank} rank of the {skill} Mastery Guild", ("rank", rank.Rank.DisplayName.Text), ("skill", skill)));
                }
                else others = true;
            }
        }
        catch (Exception) { return Targets.Missing(needs); }
        // (an "or" group, or ranks together with other needs: the game's words for all of it, then the ranks named)
        if (ranks.Count == 0) return Targets.Missing(needs);
        string named = Lang.F("buy.needs", "needs {what}", ("what", string.Join(", ", ranks)));
        return others ? Targets.Missing(needs) + " (" + named + ")" : named;
    }

    /// <summary>The first Mastery Guild rank a purchase still needs, by name ("Skilled Chef"; "" when none).</summary>
    internal static string RankNeeded(GamesByMalcs.Melvor2.Conditions.ConditionGroup needs)
    {
        try
        {
            return needs.Conditions.OfType<GamesByMalcs.Melvor2.Components.MasteryGuild.MasteryGuildRankCondition>().FirstOrDefault(c => !c.IsMet)?.Rank.DisplayName.Text ?? "";
        }
        catch (Exception) { return ""; }
    }
}
