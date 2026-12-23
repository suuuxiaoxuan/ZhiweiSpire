#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;

namespace ZhiweiSpire;

internal static partial class Snapshot
{
    // A number belongs to the actor object in this combat, never to its name,
    // array slot, model type or screen location. Don't recycle a dead one's slot.
    private sealed class Roster
    {
        internal readonly string Id = Guid.NewGuid().ToString("N");
        private readonly Dictionary<Creature, int> numbers = new(ReferenceEqualityComparer.Instance);
        // Assign only after a card is visible. Weak keys avoid keeping cards
        // alive. Never derive identity from title, cost, draw order or slot.
        private sealed record Tag(int Value);
        private readonly ConditionalWeakTable<CardModel, Tag> cards = new();
        private int last;
        internal int CardNumber(CardModel card) => cards.GetValue(card, _ => new Tag(++last)).Value;
        internal int Number(Creature who)
        {
            if (!numbers.TryGetValue(who, out int n)) numbers.Add(who, n = numbers.Count + 1);
            return n;
        }
    }
    private static readonly ConditionalWeakTable<CombatState, Roster> Rosters = new();
    private sealed record Foe(int Id, string Name, string Position, bool Targetable, Creature Entity, NCreature Node);

    // Use the hitbox, not the animated sprite. No pixels leave the game.
    private static float? Center(NCreature node)
    {
        try
        {
            var box = node.Hitbox;
            if (!GodotObject.IsInstanceValid(box)) return null;
            var rect = box.GetGlobalRect();
            var x = rect.GetCenter().X;
            return rect.Size.X > 0 && float.IsFinite(x) ? x : null;
        }
        catch (Exception) { return null; }
    }

    private static Foe[] VisibleEnemies(CombatState battle, NCombatRoom board, Roster roster)
    {
        var seen = new List<(Creature Entity, NCreature Node, float? X)>();
        foreach (var enemy in battle.Enemies)
        {
            if (!enemy.IsAlive) continue;
            var node = board.GetCreatureNode(enemy);
            if (node != null && Shown(node) && ReferenceEquals(node.Entity, enemy))
                seen.Add((enemy, node, Center(node)));
        }
        bool placed = seen.All(s => s.X.HasValue);
        if (placed) seen = seen.OrderBy(s => s.X).ToList();
        int count = seen.Count;
        string Position(int index)
        {
            if (count == 1) return "唯一可见";
            if (!placed) return "方位未确认";
            if ((index > 0 && seen[index].X - seen[index-1].X < 1f) ||
                (index+1 < count && seen[index+1].X - seen[index].X < 1f)) return "横向重叠";
            if (count <= 3) return index == 0 ? "左" : index == count-1 ? "右" : "中";
            return $"从左第{index+1}";
        }
        return seen.Select((s, i) => new Foe(roster.Number(s.Entity),
            Format(() => s.Entity.Monster?.Title.GetFormattedText() ?? ""), Position(i),
            s.Entity.IsHittable && battle.HittableEnemies.Any(x => ReferenceEquals(x, s.Entity)), s.Entity, s.Node)).ToArray();
    }
}
