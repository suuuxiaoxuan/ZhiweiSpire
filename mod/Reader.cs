#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace ZhiweiSpire;

[ModInitializer(nameof(Initialize))]
public static class Reader
{
    private static readonly FramePipe Inbox = new();
    private static readonly FramePipe Feed = new();
    private static readonly FramePipe Deck = new();
    private static readonly ProposalPipe Speech = new(){ChatOnly=true};
    private static readonly ProposalPipe Proposals = new();
    private static readonly CancellationTokenSource Stop = new();
    private static int started;

    public static void Initialize()
    {
        if (!OperatingSystem.IsWindows() || Interlocked.Exchange(ref started, 1) != 0) return;
        // A changed game build needs another API/visibility check, not guessed fields.
        if (typeof(LocalContext).Assembly.ManifestModule.ModuleVersionId !=
            new Guid("6672e056-6803-48b0-bd60-8036a84e7fbd"))
        {
            GD.PrintErr("[ZhiweiSpire] Unverified game version. Reader disabled.");
            return;
        }
        Callable.From(Connect).CallDeferred();
    }

    private static void Connect()
    {
        if (Engine.GetMainLoop() is not SceneTree tree ||
            tree.Connect(SceneTree.SignalName.ProcessFrame, Callable.From(Tick)) != Error.Ok)
        {
            GD.PrintErr("[ZhiweiSpire] Scene unavailable. Reader disabled.");
            return;
        }
        tree.Root.TreeExiting += Stop.Cancel;
        // The game and the desktop must each opt in separately.
        Snapshot.Mode = Snapshot.InstalledMode(OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs()), OS.GetExecutablePath());
        Snapshot.PlayerOn = Snapshot.Mode == Snapshot.PlayMode.Direct && Snapshot.PlayerOptIn(OS.GetExecutablePath());
        if (Snapshot.PlayerOn)
        {
            _ = Task.Run(() => Inbox.Serve("ZhiweiSpire.Team.v1", Stop.Token));
            _ = Task.Run(() => Speech.Serve("ZhiweiSpire.Speech.v2", Stop.Token, direct:true));
        }
        if (Snapshot.PlayerOn)
            _ = Task.Run(() => Deck.Serve("ZhiweiSpire.Deck.v1", Stop.Token));
        if (Snapshot.Mode == Snapshot.PlayMode.Direct)
            _ = Task.Run(() => Proposals.Serve(ProposalPipe.DirectName, Stop.Token, direct: true));
        else if (Snapshot.Mode == Snapshot.PlayMode.Confirm)
            _ = Task.Run(() => Proposals.Serve(ProposalPipe.Name, Stop.Token));
        _ = Task.Run(() => Feed.Serve(FramePipe.Name, Stop.Token));
    }

    private static void Tick()
    {
        Team.Tick();
        if(Speech.Take() is {} speech){
            try{speech.Reply.TrySetResult(Team.Speak(speech));}catch{speech.Reply.TrySetResult("unknown");}
        }
        if(Snapshot.PlayerOn)Inbox.Frame(Team.Read);
        // Coalesce only reads immediately after our own submission. The
        // native completion event releases the read; no sleep on the game thread.
        if(!Snapshot.WaitingForProof)Feed.Frame(Snapshot.Read);
        if (Snapshot.PlayerOn) Deck.Frame(Snapshot.ReadDeck);
        if (Snapshot.Mode != Snapshot.PlayMode.ReadOnly) Snapshot.Tick(Proposals);
    }
}

internal static partial class Snapshot
{
    // A run token is local and random; it contains no seed, account or lobby ID.
    private sealed class RunTag { public readonly string Token = Guid.NewGuid().ToString("N"); }
    private static readonly ConditionalWeakTable<RunState, RunTag> Tags = new();
    internal static string Tag(RunState run)=>Tags.GetValue(run, _ => new RunTag()).Token;
    // Queue is ordered by the game's EvokeNext (head), NOT by node enumeration.
    // Screen-right is only reported if the rendered local slots agree with the queue.
    private sealed record Sphere(OrbModel Model,string Name,decimal Passive,decimal Evoke);
    private sealed record OrbLock(int Capacity,Sphere[] Slots);
    private static object? Orbs(Player me,NCombatRoom room,out OrbLock guard){
        guard=new(-1,Array.Empty<Sphere>());
        try{
            var q=me.PlayerCombatState?.OrbQueue;
            if(q==null||q.Capacity==0){guard=new(0,Array.Empty<Sphere>());return null;}
            var slots=q.Orbs.ToArray();
            if(slots.Length>q.Capacity||slots.Any(o=>!ReferenceEquals(o.Owner,me)))return new{unknown=true};
            int? right=null;
            try{
                var ui=Visible<MegaCrit.Sts2.Core.Nodes.Orbs.NOrbManager>(room).SingleOrDefault(x=>x.IsLocal);
                if(ui!=null&&slots.Length>0){
                    var nodes=Visible<MegaCrit.Sts2.Core.Nodes.Orbs.NOrb>(ui).Where(n=>n.Model!=null).ToArray();
                    if(nodes.Length==slots.Length&&slots.All(o=>nodes.Count(n=>ReferenceEquals(n.Model,o))==1)
                       &&nodes.Select(n=>n.GlobalPosition.X).Distinct().Count()==nodes.Length){
                        var last=nodes.OrderByDescending(n=>n.GlobalPosition.X).First().Model;
                        right=Array.FindIndex(slots,o=>ReferenceEquals(o,last))+1;
                    }
                }
            }catch{ /* layout not stable */ }
            // 'right' is rendered geometry, not queue order. It may disappear
            // for a frame when two nodes cross. Never use it as a play lock.
            var stable=slots.Select(o=>new Sphere(o,Format(()=>o.Title.GetFormattedText()),o.PassiveVal,o.EvokeVal)).ToArray();
            guard=new(q.Capacity,stable);
            return new{capacity=q.Capacity,right,slots=stable.Select(o=>new{
                name=o.Name,passive=o.Passive,evoke=o.Evoke
            }).ToArray()};
        }catch{return new{unknown=true};}
    }
    private sealed record Tip(string Id, string Name, string Body);
    private sealed record Item(string Name, int? Amount, string Body, Tip[] Tips);
    // Only identify supported counters, never expose arbitrary mod type names.
    private static string CounterKind(object relic)
    {
        var type = relic.GetType();
        if(type.Assembly!=typeof(CardModel).Assembly || type.Namespace!="MegaCrit.Sts2.Core.Models.Relics")return "";
        return type.Name switch {
            "Pocketwatch" or "Nunchaku" or "LetterOpener" or "IronClub" or "OrnamentalFan" or
            "Kunai" or "Shuriken" or "PenNib" or "VelvetChoker" => type.Name,
            _ => ""
        };
    }
    private sealed record Card(string Name, string Cost, string? Star, string Type, string Target,
                               string Body, bool? Playable, Tip[] Tips, int? Instance = null,
                               int? ShotArrows = null);

    private static bool Shown(CanvasItem? node)
    {
        if (node == null || !GodotObject.IsInstanceValid(node) || !node.IsVisibleInTree()) return false;
        if (node.SelfModulate.A <= 0.01f) return false;
        for (CanvasItem? p = node; p != null; p = p.GetParent() as CanvasItem)
            if (p.Modulate.A <= 0.01f) return false;
        return true;
    }

    private static string Format(Func<string> read)
    {
        try { return read() ?? ""; } catch (Exception) { return ""; }
    }

    // Use the game's uninstanced power definition for rules, NOT an amount or
    // target-dependent description as the glossary identity. Inspect can still
    // ask the game for the tooltip with the displayed amount filled in.
    private static Tip? Definition(IHoverTip tip)
    {
        if (tip is not HoverTip text) return null;
        if (tip.CanonicalModel is PowerModel power)
        {
            var standard = power.GetDumbHoverTip(null);
            return new Tip(power.Id.ToString(), standard.Title ?? power.Title.GetFormattedText(), standard.Description);
        }
        return new Tip(tip.CanonicalModel?.Id.ToString() ?? tip.Id, text.Title ?? "", text.Description);
    }

    private static Tip[] Tips(Func<IEnumerable<IHoverTip>> get, Tip? main = null)
    {
        var tips = new Dictionary<string, Tip>(StringComparer.Ordinal);
        void Add(Tip? tip)
        {
            if (tip != null && !string.IsNullOrWhiteSpace(tip.Name) && !string.IsNullOrWhiteSpace(tip.Body))
                tips.TryAdd(string.IsNullOrWhiteSpace(tip.Id) ? tip.Name : tip.Id, tip);
        }
        Add(main);
        try
        {
            foreach (var tip in get())
            {
                try { Add(Definition(tip)); } catch (Exception) { /* No invented text. */ }
                if (tips.Count >= 24) break;
            }
        }
        catch (Exception) { /* The caller still gets the visible name/value. */ }
        return tips.Values.ToArray();
    }

    private static Item Status(PowerModel power)
    {
        var title = Format(() => power.Title.GetFormattedText());
        var basic = Format(() => power.GetDumbHoverTip(null).Description);
        return new Item(title, power.DisplayAmount, Format(() => power.GetDumbHoverTip(power.DisplayAmount).Description),
            Tips(() => power.HoverTips, new Tip(power.Id.ToString(), title, basic)));
    }

    private static Card Describe(CardModel card, bool inHand, bool canCheck)
    {
        var cost = Format(() => card.EnergyCost.CostsX ? "X" : card.EnergyCost.GetAmountToSpend().ToString());
        var star = card.HasStarCostX ? "X" : card.CurrentStarCost < 0 ? null
            : Format(() => card.GetStarCostWithModifiers().ToString());
        bool? playable = null;
        if (canCheck) { try { playable = card.CanPlay(); } catch (Exception) { } }
        return new Card(Format(() => card.Title), cost, star, card.Type.ToString(), card.TargetType.ToString(),
            Format(() => card.GetDescriptionForPile(inHand ? PileType.Hand : PileType.None)), playable,
            Tips(() => card.HoverTips.Concat(card.Keywords.Where(k => k != CardKeyword.None)
                .Select(HoverTipFactory.FromKeyword))));
    }

    // v0.115.0: only the live scene establishes whether an enemy's numbers
    // are visible. Scene-unique names alone don't prove which creature owns them.
    private static bool EnemyHpShown(NCreature node)
    {
        if (NCombatUi.IsDebugHidingHpBar) return false;
        // Creature and its state display both name a child %HealthBar.
        // The outer one is NOT the numbers widget (v0.115).
        var display = node.GetNodeOrNull<NCreatureStateDisplay>("%HealthBar");
        if (display == null || !Shown(display) || !node.IsAncestorOf(display)) return false;
        var bar = display.GetNodeOrNull<NHealthBar>("%HealthBar");
        if (bar == null || !Shown(bar) || !display.IsAncestorOf(bar) || !Shown(bar.HpBarContainer)) return false;
        var label = bar.GetNodeOrNull<CanvasItem>("%HpLabel");
        return label != null && Shown(label) && bar.IsAncestorOf(label);
    }

    private sealed record VisibleStats(int? hp,int? max,int? block,Item[] powers);
    private static VisibleStats Stats(Creature creature, bool combat, bool numbersVisible)
    {
        bool showHp = numbersVisible && creature.HpDisplay != HpDisplay.InfiniteWithoutNumbers;
        return new(showHp?creature.CurrentHp:null, showHp?creature.MaxHp:null,
            combat&&showHp?creature.Block:null,
            combat?creature.Powers.Where(p=>p.IsVisible).Select(Status).ToArray():Array.Empty<Item>());
    }

    private static object[] Intents(NCreature node, Creature enemy, CombatState battle, bool allowed)
    {
        if (!allowed || !Shown(node.IntentContainer) || enemy.Monster == null) return Array.Empty<object>();
        // Do not turn a hidden or animating intent into a prediction.
        int shown = node.IntentContainer.GetChildren().OfType<NIntent>().Count(x => Shown(x));
        if (shown == 0) return Array.Empty<object>();
        var intents = enemy.Monster.NextMove?.Intents.ToArray();
        if (intents == null || intents.Length != shown ||
            intents.Any(i => i.IntentType is IntentType.Hidden or IntentType.Unknown)) return Array.Empty<object>();
        var targets = battle.PlayerCreatures;
        return intents.Select(i => new {
            title = Format(() => i.GetHoverTip(targets, enemy).Title ?? ""),
            label = Format(() => i.GetIntentLabel(targets, enemy).GetFormattedText()),
            body = Format(() => i.GetHoverTip(targets, enemy).Description)
        }).ToArray();
    }

    private static readonly ConditionalWeakTable<NCardRewardSelectionScreen,Roster> RewardOrders = new();
    private static IEnumerable<NCardHolder> RewardHolders(NCardRewardSelectionScreen screen,Menu? menu)
    {
        // Keep a single first-seen order for presentation and actions. A
        // focus change can reorder the tree. Still invalidate an outstanding
        // decision on ANY raw order/identity change between read and submit.
        var order=RewardOrders.GetValue(screen,_=>new Roster());
        var rows=new List<(int Number,NCardHolder Holder)>();
        foreach(var h in Visible<NCardHolder>(screen))
        {
            if(h.CardNode is not { Visibility: ModelVisibility.Visible, Model: { } card } node || !Shown(node)
                || !ReferenceEquals(screen.GetCardHolder(card),h))continue;
            menu?.Keys.Add(h);
            rows.Add((order.CardNumber(card),h));
        }
        return rows.OrderBy(row=>row.Number).Select(row=>row.Holder);
    }

    private static object Capture(string? token, out View? view, out Menu? menu, bool deckOnly=false)
    {
        view = null;
        menu = null;
        var manager = RunManager.Instance;
        var run = manager.DebugOnlyGetState();
        if (run == null){DropFacts();return FramePipe.Stop("outside");}
        var net = manager.NetService;
        if (net == null || net.Type is not (NetGameType.Host or NetGameType.Client or NetGameType.Singleplayer)
            || (net.Type != NetGameType.Singleplayer && !net.IsConnected))
            {DropFacts();return FramePipe.Stop("disconnected");}
        // Loading can replace NRun. Lethal damage can also precede a revive
        // trigger. Neither interval is a playable frame, even for deck reads.
        if (net.IsGameLoading) return FramePipe.Stop("transition");
        if (run.IsGameOver && run.CurrentRoom is CombatRoom &&
            CombatManager.Instance is { IsInProgress:true, IsOverOrEnding:false })
            return FramePipe.Stop("transition");
        if (run.IsGameOver || NRun.Instance == null){
            // End-of-run is never a playable frame. Release a final report only
            // with an ended encounter, matching roster, local seat and session.
            if(run.IsGameOver && !deckOnly && PlayerOn && Mode==PlayMode.Direct &&
               previousBattle is {} last && last.Room.TryGetTarget(out var final) &&
               ReferenceEquals(run.CurrentRoom,final) && LocalContext.GetMe(run) is {} actor &&
               LocalContext.IsMe(actor) && run.Players.Count(p=>LocalContext.IsMe(p))==1 &&
               run.Players.ElementAtOrDefault(last.Seat-1)==actor &&
               (net.Type==NetGameType.Singleplayer || actor.NetId==net.NetId) && Recap(run,last.Seat) is {} report)
                return new {v=1,status="outside",run=last.Run,seat=last.Seat,locale=LocManager.Instance.Language,
                    party=run.Players.Select(p=>new {name=Format(()=>p.Character.Title.GetFormattedText())}).ToArray(),recap=report};
            if(!run.IsGameOver || observing==null)DropFacts();
            return FramePipe.Stop("outside");
        }
        // Rebind on every read, including a resumed run. Never default to seat 1.
        var me = LocalContext.GetMe(run);
        if (me == null || !LocalContext.IsMe(me) || run.Players.Count(p => LocalContext.IsMe(p)) != 1 ||
            !run.Players.Any(p => ReferenceEquals(p, me)) || (net.Type != NetGameType.Singleplayer && me.NetId != net.NetId))
            {DropFacts();return FramePipe.Stop("no_seat");}
        if(observing is {} old && (!ReferenceEquals(old.Run,run)||!ReferenceEquals(old.Me,me)))DropFacts();
        int seat = run.Players.ToList().FindIndex(p => ReferenceEquals(p, me)) + 1;
        if (deckOnly)
            return new { v=1, status="ok", seat, deck=me.Deck.Cards.Select(c=>Describe(c,false,false)).ToArray() };

        var room = run.CurrentRoom;
        if (room == null) return FramePipe.Stop("transition");
        var overlay = NOverlayStack.Instance?.Peek();
        bool map = NMapScreen.Instance?.IsOpen == true;
        string screen = map ? "Map" : overlay is NCardRewardSelectionScreen ? "Reward" :
            overlay != null ? "Overlay" : room.RoomType.ToString();
        Card[] offers = !map && overlay is NCardRewardSelectionScreen reward ?
            RewardHolders(reward,null).Select(h=>Describe(h.CardNode!.Model!,false,false)).ToArray() : Array.Empty<Card>();
        var cm = CombatManager.Instance;
        if (PlayerOn && Mode == PlayMode.Direct && token != null)
            menu = NewMenu(run, me, room, overlay, map);
        object? fight = null;
        VisibleStats[]? combatStats=null;
        if (!map && overlay == null && room is CombatRoom encounter && cm.IsInProgress)
        {
            var board = NCombatRoom.Instance;
            var battle = encounter.CombatState;
            var local = me.PlayerCombatState;
            if (!Shown(board) || board == null || local == null || cm.IsStarting || cm.IsOverOrEnding ||
                !ReferenceEquals(battle.RunState, run) || !ReferenceEquals(battle, cm.DebugOnlyGetState()) ||
                !ReferenceEquals(me, LocalContext.GetMe(battle))) return FramePipe.Stop("transition");
            var hand = board.Ui.Hand;
            bool playersAct = battle.CurrentSide == CombatSide.Player && !cm.EndingPlayerTurnPhaseOne &&
                !cm.EndingPlayerTurnPhaseTwo && !cm.IsEnemyTurnStarted;
            bool playing = playersAct && local.Phase == PlayerTurnPhase.Play && !cm.IsPaused &&
                !cm.PlayerActionsDisabled && !cm.IsPlayerReadyToEndTurn(me) && me.Creature.IsAlive;
            bool selecting = hand.IsInCardSelection;
            var roster = Rosters.GetValue(battle, _ => new Roster());
            var cards = new List<Card>();
            var refs = new List<CardModel>();
            if (Shown(hand))
            {
                foreach (var holder in hand.ActiveHolders)
                {
                    if (holder.CardNode is not { Visibility: ModelVisibility.Visible, Model: { } c } face ||
                        !Shown(face) || !LocalContext.IsMine(c) || !local.Hand.Cards.Any(owned => ReferenceEquals(owned, c))) continue;
                    cards.Add(Describe(c, true, playing && !selecting) with { Instance = roster.CardNumber(c) });
                    refs.Add(c);
                }
            }
            bool partial = cards.Count != local.Hand.Cards.Count || refs.Distinct(ReferenceEqualityComparer.Instance).Count() != refs.Count;
            var visible = VisibleEnemies(battle, board, roster);
            if (menu != null)
                CombatOptions(menu, me, board, battle, visible, playing, selecting, partial, refs.ToArray());
            // CanPlay is a legality check. Shoot can be playable with no
            // ammunition. Only bind the local count when its HUD is visible.
            if(menu?.Arrows is int arrows)
                for(int i=0;i<cards.Count;++i)
                    if(refs[i].Tags.Contains(CardTag.Shoot))cards[i]=cards[i] with {ShotArrows=arrows};
            var foes = visible.Select(e => new {
                id = e.Id, name = e.Name, position = e.Position, targetable = e.Targetable,
                stats = Stats(e.Entity, true, EnemyHpShown(e.Node)),
                intents = Intents(e.Node, e.Entity, battle, playersAct && !NCombatUi.IsDebugHidingIntent)
            }).ToArray();
            if (token != null && menu?.StopPlay != true && playing && !selecting && !partial && cards.Count > 0 &&
                Ready(manager, cm, me, hand.InCardPlay))
                view = new View(token, battle, me, run.Players.Select(p => p.Creature).ToArray(),
                    refs.ToArray(), cards.ToArray(), visible);
            object? osty=null;
            try{
                var pet=local.GetPet<MegaCrit.Sts2.Core.Models.Monsters.Osty>();
                if(pet!=null && ReferenceEquals(pet.PetOwner,me) && board.GetCreatureNode(pet) is {} node &&
                   Shown(node) && ReferenceEquals(node.Entity,pet))
                    osty=Stats(pet,true,EnemyHpShown(node));
            }catch{ /* Pet not rendered yet. */ }
            var orbs=Orbs(me,board,out var orbLock);
            combatStats=run.Players.Select(p=>Stats(p.Creature,true,true)).ToArray();
            var settlement=menu!=null?Follow(cm,run,encounter,me,roster,visible):null;
            if(menu!=null && playing && !selecting && !partial && !menu.StopPlay && Ready(manager,cm,me,hand.InCardPlay))
                menu.Scope = new PlayScope(run,room,battle,me,seat,battle.RoundNumber,local.Energy,local.Stars,
                    LocManager.Instance.Language,run.Players.Select(p=>p.Creature).ToArray(),refs.ToArray(),cards.ToArray(),
                    combatStats.Select(s=>JsonSerializer.Serialize(s)).ToArray(),
                    foes.ToDictionary(f=>f.id,f=>JsonSerializer.Serialize(new {f.stats,f.targetable,f.intents})),
                    JsonSerializer.Serialize(new {osty,local.MaxEnergy,menu.Arrows,
                        counters=me.Relics.Where(r=>r.ShowCounter).Select(r=>r.DisplayAmount).ToArray()}),
                    JsonSerializer.Serialize(combatStats[seat-1] with {block=null}),combatStats[seat-1].block,
                    orbLock,observing?.LateReceipt??0);
            bool ended=cm.IsPlayerReadyToEndTurn(me);
            var pendingSeats=playersAct && ended ? run.Players.Select((player,i)=>(player,seat:i+1))
                .Where(x=>!ReferenceEquals(x.player,me) && x.player.Creature.IsAlive &&
                          !cm.IsPlayerReadyToEndTurn(x.player)).Select(x=>x.seat).ToArray():null;
            fight = new { osty, orbs, settlement,
                actionScope = menu?.Scope != null, battle = roster.Id, ticket = view?.Token,
                proposals = Mode == PlayMode.Confirm, direct = Mode == PlayMode.Direct,
                round = battle.RoundNumber, side = battle.CurrentSide.ToString(),
                phase = selecting ? "Select" : playing ? "Play" : "Wait",
                ended, pendingSeats, waitingForTeam = pendingSeats is {Length:>0},
                ready = playing && !selecting && !partial && menu?.StopPlay!=true && Ready(manager,cm,me,hand.InCardPlay),
                energy = local.Energy, capacity = local.MaxEnergy,
                stars = me.Character.ShouldAlwaysShowStarCounter || local.Stars > 0 ? local.Stars : (int?)null,
                draw = local.DrawPile.Cards.Count, discard = local.DiscardPile.Cards.Count,
                exhaust = local.ExhaustPile.Cards.Count, hand = cards, partial,
                enemies = foes
            };
        }
        if(menu is {ChoicePage:true,HasActions:true,Blocked:false} && room is CombatRoom active &&
           cm.IsInProgress && !cm.IsOverOrEnding && observing is {} log &&
           ReferenceEquals(log.Run,run) && ReferenceEquals(log.Me,me) && ReferenceEquals(log.Battle,active.CombatState))
            menu.FollowUp=log.SelectionProof(active);
        // Keep only material the local player can read. No account IDs, piles,
        // other hands, queued actions, RNG, save data, future rooms or chat.
        return new {
            v = 1, status = "ok", run = Tags.GetValue(run, _ => new RunTag()).Token,
            locale = LocManager.Instance.Language, act = run.CurrentActIndex + 1, floor = run.TotalFloor,
            screen, seat, gold = me.Gold, fight, offers, together=PlayerOn && Mode==PlayMode.Direct ? 1 : 0,
            deckSize=PlayerOn && Mode==PlayMode.Direct ? me.Deck.Cards.Count : (int?)null,
            menu = menu?.Export(token), recap=menu!=null&&fight==null?Recap(run,seat):null,
            party = run.Players.Select((p, index) => new {
                seat = index + 1, name = Format(() => p.Character.Title.GetFormattedText()),
                stats = combatStats?[index]??Stats(p.Creature,false,true)
            }).ToArray(),
            relics = me.Relics.Select(r => new {
                Name=Format(() => r.Title.GetFormattedText()), Amount=r.ShowCounter ? r.DisplayAmount : (int?)null,
                Body=Format(() => r.DynamicDescription.GetFormattedText()), Tips=Tips(() => r.HoverTipsExcludingRelic),
                Counter=r.ShowCounter ? CounterKind(r) : ""
            }).ToArray(),
            potions = me.Potions.Select(p => new Item(Format(() => p.Title.GetFormattedText()), null,
                Format(() => p.DynamicDescription.GetFormattedText()), Tips(() => p.ExtraHoverTips))).ToArray()
        };
    }
}
