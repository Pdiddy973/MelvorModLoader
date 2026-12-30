using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Trackers;
using Godot;

namespace ActionQueue;

/// <summary>
/// Keeps the game's bottom bar still while the queue runs. The game counts its rates from the start of the current
/// action, closes the bar whenever no action runs, and makes each part as wide as its text: with short steps or a loop
/// it empties, closes and jumps at every step. While the queue runs, the rates are taken over the bar's whole tracking
/// period (the game's own "current only" button, switched off), the last skill stays shown until the next step starts,
/// and each part keeps the most room it needed lately. When the queue stops, the bar is the game's again.
/// </summary>
sealed class SteadyBar
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const string SwitchedMeta = "action_queue_switched_off";
    /// <summary>Room that was not needed for this many seconds is given back.</summary>
    const double KeepRoom = 600;
    /// <summary>Room is given in steps, so one more digit does not move anything.</summary>
    const float RoomStep = 12;

    /// <summary>The parts whose width changes, by the footer's own part they are in ("" for the footer itself).
    /// (The time to the next level is not one: the game gives it a fixed width, and the XP Left mod its own.)</summary>
    static readonly (string Owner, string Name)[] s_parts =
    {
        ("", "EntityName"), ("", "CurrentActionContainer"),
        ("ExperienceView", "ExperienceRateContainer"),
        ("BankView", "BankGainLoss"), ("BankView", "GainsContainer"), ("BankView", "LossesContainer"), ("BankView", "TimeUntilDepletionLabel"),
        ("EquipableView", "LossesContainer"),
    };

    sealed class Room
    {
        public required Vector2 Before;
        public float Width;
        public double Needed;
    }

    readonly Dictionary<Control, Room> _rooms = new();
    readonly List<TrackerComponentFooterView> _footers = new();
    readonly SceneTree _tree;
    readonly Action<string> _log;
    TrackerComponent? _last;
    Game? _game;
    bool _on, _broken;
    ulong _lookedFor;

    public SteadyBar(SceneTree tree, Action<string> log)
    {
        (_tree, _log) = (tree, log);
        // Runs last in each frame, so what the game changed in the bar is put right before it is drawn. (The loader's
        // Frame comes before the game's own updates.) It stands still while the game computes offline progress.
        var last = new Timer { Name = "ActionQueueSteadyBar", WaitTime = 0.001, Autostart = true, ProcessPriority = int.MaxValue };
        last.Timeout += Tick;
        tree.Root.CallDeferred(Node.MethodName.AddChild, last);
    }

    void Tick()
    {
        if (_broken) return;
        try { Look(); }
        catch (Exception e)
        {
            _broken = true;
            _log("The bottom bar could not be kept still: " + e.Message);
        }
    }

    void Look()
    {
        Game? game = MelvorModLoader.GameAccess.CurrentGame;
        // (another character's skill must not be shown, nor kept alive)
        if (!ReferenceEquals(game, _game)) { _game = game; _last = null; }
        if (game == null || !Queue.SteadyBar || !Queue.Running)
        {
            if (_on) Undo();
            _on = false;
            return;
        }
        ulong now = Time.GetTicksMsec();
        if (!_on || now - _lookedFor >= 1000)
        {
            _lookedFor = now;
            _footers.Clear();
            Collect(_tree.Root);
        }
        _on = true;
        foreach (TrackerComponentFooterView footer in _footers)
        {
            if (!GodotObject.IsInstanceValid(footer)) continue;
            CountWholePeriod(footer);
            StayOpen(footer);
            KeepLine(footer);
            KeepWidths(footer, now / 1000.0);
        }
    }

    void Collect(Node node)
    {
        if (node is TrackerComponentFooterView footer) { _footers.Add(footer); return; }
        foreach (Node child in node.GetChildren()) Collect(child);
    }

    Label? TimeLine(TrackerComponentFooterView footer) =>
        Part(footer, "BankView") is { } bank ? Part(bank, "TimeUntilDepletionLabel") as Label : null;

    /// <summary>The line with the time left keeps its height while it is empty, so the rates above it stay where they are.</summary>
    void KeepLine(TrackerComponentFooterView footer)
    {
        if (TimeLine(footer) is not { Visible: false } line) return;
        line.Text = " ";
        line.Visible = true;
    }

    void KeepWidths(TrackerComponentFooterView footer, double now)
    {
        if (!footer.IsVisibleInTree()) return;
        foreach (var (owner, name) in s_parts)
            if ((owner == "" ? footer : Part(footer, owner)) is { } from && Part(from, name) is Control part && part.IsVisibleInTree()) Keep(part, now);
    }

    void Keep(Control part, double now)
    {
        if (!_rooms.TryGetValue(part, out Room? room)) _rooms[part] = room = new Room { Before = part.CustomMinimumSize, Needed = now };
        // (what the content needs, without the room given here)
        float needs = MathF.Ceiling(part.GetMinimumSize().X / RoomStep) * RoomStep;
        if (needs >= room.Width || now - room.Needed > KeepRoom) { room.Width = needs; room.Needed = now; }
        float width = Math.Max(room.Before.X, room.Width);
        if (Math.Abs(part.CustomMinimumSize.X - width) >= 1) part.CustomMinimumSize = new Vector2(width, part.CustomMinimumSize.Y);
    }

    /// <summary>Switches the game's "current only" off, once per footer: the player can still switch it on again.</summary>
    void CountWholePeriod(TrackerComponentFooterView footer)
    {
        if (Part(footer, "CurrentOnlyButton") is not BaseButton button || button.HasMeta(SwitchedMeta)) return;
        button.SetMeta(SwitchedMeta, button.ButtonPressed);
        button.ButtonPressed = false;
    }

    /// <summary>Shows the last skill again when the game closed the footer because its action stopped.</summary>
    void StayOpen(TrackerComponentFooterView footer)
    {
        if (Part(footer, "Tracker") is TrackerComponent tracker)
        {
            if (!tracker.IsPassive) _last = tracker;
        }
        else if (_last != null) footer.Bind(_last);
    }

    void Undo()
    {
        foreach (var (part, room) in _rooms)
            if (GodotObject.IsInstanceValid(part)) part.CustomMinimumSize = new Vector2(room.Before.X, part.CustomMinimumSize.Y);
        _rooms.Clear();
        foreach (TrackerComponentFooterView footer in _footers)
        {
            if (!GodotObject.IsInstanceValid(footer)) continue;
            if (Part(footer, "CurrentOnlyButton") is BaseButton button && button.HasMeta(SwitchedMeta))
            {
                if (button.GetMeta(SwitchedMeta).AsBool()) button.ButtonPressed = true;
                button.RemoveMeta(SwitchedMeta);
            }
            if (TimeLine(footer) is { Text: " " } line) line.Visible = false;
            // (its action no longer runs, so only this mod kept it open)
            if (Part(footer, "Tracker") is TrackerComponent { IsPassive: false, IsPaused: true }) footer.Unbind();
        }
        _last = null;
    }

    readonly Dictionary<(Type, string), PropertyInfo?> _properties = new();

    /// <summary>One of the game's private parts; one that a game update took away is told once and left out.</summary>
    object? Part(object from, string name)
    {
        var key = (from.GetType(), name);
        if (!_properties.TryGetValue(key, out PropertyInfo? property))
        {
            _properties[key] = property = from.GetType().GetProperty(name, All);
            if (property == null) _log($"This game version's skill footer has no {name}: the steady bar works without it.");
        }
        return property?.GetValue(from);
    }
}
