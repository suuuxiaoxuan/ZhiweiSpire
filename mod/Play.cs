#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Runs;
using Request = ZhiweiSpire.ProposalPipe.Request;

namespace ZhiweiSpire;

internal static partial class Snapshot
{
    private sealed record View(string Token, CombatState Battle, Player Me, Creature[] Party,
                               CardModel[] Hand, Card[] Cards, Foe[] Enemies);
    private sealed record Permit(View View, byte[] Board, long Deadline, object[]? Keys, PlayScope? Scope);
    private sealed record PlayScope(object Run,object Room,object Battle,object Me,int Seat,int Round,int Energy,int Stars,
        string Locale, Creature[] Party, CardModel[] Hand, Card[] Cards,
        string[] Allies, Dictionary<int,string> Opponents, string Counters,
        string Vitals,int? Block,OrbLock Orbs,int Receipt);
    private static string? SelfDrift(PlayScope a,PlayScope b,bool card){
        if(a.Vitals!=b.Vitals||a.Counters!=b.Counters)return "self";
        var log=observing;
        bool credited=card && log!=null && ReferenceEquals(a.Battle,log.Battle) && a.Receipt>0 &&
            a.Receipt==b.Receipt && b.Receipt==log.LateReceipt;
        if(a.Block!=b.Block && !(credited && a.Block is int from && b.Block is int to && log!.BlockMatches(from,to)))
            return "block";
        var x=a.Orbs;var y=b.Orbs;
        if(x.Capacity!=y.Capacity || x.Capacity<0 || x.Slots.Length>y.Slots.Length)return "orbs";
        for(int i=0;i<x.Slots.Length;i++)
            if(!ReferenceEquals(x.Slots[i].Model,y.Slots[i].Model)||x.Slots[i]!=y.Slots[i])return "orbs";
        // Only a proven append can arrive late. Replacement, evocation,
        // changed values and uncredited additions require a new decision.
        for(int i=x.Slots.Length;i<y.Slots.Length;i++)
            if(!credited||!log!.Added(y.Slots[i].Model))return "orbs";
        return null;
    }
    // Freeze values as well as object identities: stats on a live actor mutate in place.
    private static string? Drift(PlayScope a, PlayScope? b,Request r,int selected=-1)
    {
        if(b==null)return "phase";
        if(!ReferenceEquals(a.Run,b.Run)||!ReferenceEquals(a.Room,b.Room)||!ReferenceEquals(a.Battle,b.Battle))return "battle";
        if(!ReferenceEquals(a.Me,b.Me)||a.Seat!=b.Seat||!SameActors(a.Party,b.Party))return "seat";
        if(a.Round!=b.Round||a.Locale!=b.Locale)return "round";
        if(a.Energy!=b.Energy||a.Stars!=b.Stars)return "resource";
        if(a.Hand.Length!=b.Hand.Length)return "hand";
        for(int i=0;i<a.Hand.Length;i++){
            int j=Array.FindIndex(b.Hand,x=>ReferenceEquals(x,a.Hand[i]));
            if(j<0)return "hand";
            var x=a.Cards[i];var y=b.Cards[j];
            if(x.Instance!=y.Instance||x.Name!=y.Name||x.Type!=y.Type||x.Target!=y.Target)return "hand";
            if(x.Cost!=y.Cost||x.Star!=y.Star)return "cost";
            if((selected<0||selected==i)&&(x.ShotArrows!=y.ShotArrows||x.Body!=y.Body||x.Playable!=y.Playable))return "effect";
        }
        if(SelfDrift(a,b,selected>=0) is {} drift)return drift;
        var aim=selected<0?"end":a.Cards[selected].Target;
        if(aim=="AllAllies"&&!a.Allies.SequenceEqual(b.Allies))return "recipient";
        if(r.Player>0&&r.Player<=a.Allies.Length&&a.Allies[r.Player-1]!=b.Allies[r.Player-1])return "recipient";
        if(r.Enemy>0){
            if(!b.Opponents.ContainsKey(r.Enemy))return "target";
            if(a.Opponents.GetValueOrDefault(r.Enemy)!=b.Opponents[r.Enemy])return "recipient";
        }
        // A self card still belongs to the decision window it came from.
        if((a.Opponents.Count==0)!=(b.Opponents.Count==0))return "enemies";
        if((aim is "end" or "AllEnemies" or "RandomEnemy") &&
           (a.Opponents.Count!=b.Opponents.Count||a.Opponents.Any(k=>b.Opponents.GetValueOrDefault(k.Key)!=k.Value)))return "enemies";
        return null;
    }
    private sealed record Choice(CardModel Card, Creature? Target, string Text);
    private sealed record Pending(Request Request, Permit Permit, ConfirmUi Ui);
    private static Permit? latest;
    private static Pending? prompt;
    internal enum PlayMode { ReadOnly, Confirm, Direct }
    internal static PlayMode Mode { get; set; }

    internal static PlayMode ModeFrom(IEnumerable<string> args)
    {
        var flags = args.ToHashSet(StringComparer.Ordinal);
        bool direct = flags.Contains("--zhiwei-spire-direct");
        bool confirm = flags.Contains("--zhiwei-spire-confirm");
        if (flags.Contains("--zhiwei-spire-readonly") || direct == confirm) return PlayMode.ReadOnly;
        return direct ? PlayMode.Direct : PlayMode.Confirm;
    }

    // Local opt-in belongs to this Mod, never to Steam account settings.
    // Explicit launch flags override the file; conflicts are read-only.
    internal static PlayMode InstalledMode(IEnumerable<string> args, string executable)
    {
        var flags = args.ToArray();
        if (flags.Any(x => x.StartsWith("--zhiwei-spire-", StringComparison.Ordinal))) return ModeFrom(flags);
        try
        {
            if (!Path.IsPathFullyQualified(executable)) return PlayMode.ReadOnly;
            var path = Path.Combine(Path.GetDirectoryName(executable)!, "mods", "ZhiweiSpire", "ZhiweiSpire.mode");
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 16 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                return PlayMode.ReadOnly;
            return File.ReadAllText(path).Trim() switch {
                "direct" => PlayMode.Direct, "confirm" => PlayMode.Confirm, _ => PlayMode.ReadOnly
            };
        }
        catch (Exception) { return PlayMode.ReadOnly; }
    }

    private static bool Ready(RunManager manager, CombatManager cm, Player me, bool inCardPlay)
    {
        try
        {
            return !inCardPlay && cm.IsPartOfPlayerTurn(me) && !cm.IsExecutingCardOrPotionEffect(me)
                && manager.ActionExecutor is { IsRunning: false, IsPaused: false, CurrentlyRunningAction: null }
                && NTargetManager.Instance?.IsInSelection != true && NModalContainer.Instance?.OpenModal == null;
        }
        catch (Exception) { return false; }
    }

    internal static object Read()
    {
        latest = null;
        options = null;
        if (prompt != null) Finish(prompt, "stale");
        var token = Mode != PlayMode.ReadOnly ? Guid.NewGuid().ToString("N") : null;
        var board = Capture(token, out var view, out var menu);
        if (view != null || menu?.HasActions == true)
        {
            // A scoped play and scoped end-turn never compare board bytes.
            // Serialize here only for legacy validation or other menu controls.
            var scoped=menu?.Scope!=null;
            var bytes=scoped && menu!.Rows.All(row=>row.Kind=="end")
                ? Array.Empty<byte>() : JsonSerializer.SerializeToUtf8Bytes(board);
            var until = Environment.TickCount64 + 90000;
            if (view != null) latest = new Permit(view, bytes, until, menu?.Keys.ToArray(),menu?.Scope);
            if (menu?.HasActions == true) options = new MenuPermit(token!, menu.Keys.ToArray(), bytes, until,menu.Scope,menu.Rows.FindIndex(r=>r.Kind=="end")+1,menu.EndButton);
        }
        return board;
    }

    private static bool SameActors<T>(T[] x, T[] y) where T : class =>
        x.Length == y.Length && x.Zip(y).All(p => ReferenceEquals(p.First, p.Second));

    // Resolve again, including duplicate-looking cards and same-name replacements.
    // The screen label is never used to locate an actor or infer a missing target.
    private static string? Resolve(Permit permit, Request req, out Choice? chosen)
    {
        chosen = null;
        if (!req.Active || Environment.TickCount64 >= permit.Deadline) return "expired";
        if (Mode != (req.Direct ? PlayMode.Direct : PlayMode.Confirm)) return "stale";
        var old = permit.View;
        var board = Capture(req.Token, out var now, out var menu);
        if(now==null)return req.Mismatch("phase");
        if(old.Token!=req.Token)return req.Mismatch("token");
        if(!ReferenceEquals(old.Battle,now.Battle))return req.Mismatch("battle");
        if(req.Card<1 || req.Card>old.Hand.Length)return "invalid";
        if(req.Direct && permit.Scope!=null){
            if(Drift(permit.Scope,menu?.Scope,req,req.Card-1) is {} why)return req.Mismatch(why);
        }else if(!SameActors(old.Enemies.Select(e=>e.Entity).ToArray(),now.Enemies.Select(e=>e.Entity).ToArray()) ||
            (permit.Keys!=null && (menu==null || !SameActors(permit.Keys,menu.Keys.ToArray()))) ||
            !ReferenceEquals(old.Me,now.Me) || !SameActors(old.Hand,now.Hand) || !SameActors(old.Party,now.Party) ||
            !permit.Board.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(board)))return "stale";
        var card=old.Hand[req.Card-1];
        var index=Array.FindIndex(now.Hand,c=>ReferenceEquals(c,card));
        if(index<0 || old.Cards[req.Card-1].Playable!=true)return "blocked";
        var desc=now.Cards[index];
        if (desc.Playable != true || desc.Name.Length == 0 || desc.Cost.Length == 0 || desc.Star == "") return "blocked";
        Creature? target = null;
        string label;
        switch (desc.Target)
        {
            case "AnyEnemy":
                if (req.Enemy <= 0 || req.Player != 0) return "invalid";
                var foe = now.Enemies.SingleOrDefault(e => e.Id == req.Enemy);
                if (foe==null && old.Enemies.Any(e=>e.Id==req.Enemy))return req.Mismatch("target");
                if (foe == null || !foe.Targetable || foe.Name.Length == 0 ||
                    !old.Enemies.Any(e => e.Id == req.Enemy && e.Targetable && ReferenceEquals(e.Entity, foe.Entity))) return "blocked";
                target = foe.Entity;
                label = $"敌{foe.Id} {foe.Name}（{foe.Position}）";
                break;
            case "AnyAlly":
            case "AnyPlayer":
                if (req.Enemy != 0 || req.Player < 1 || req.Player > now.Party.Length) return "invalid";
                target = now.Party[req.Player-1];
                if (!target.IsAlive || !now.Battle.PlayerCreatures.Any(p => ReferenceEquals(p, target))) return "blocked";
                label = (ReferenceEquals(target, now.Me.Creature) ? "自己" : "队友") + req.Player + "号位";
                break;
            case "Self": case "None": case "AllEnemies": case "RandomEnemy": case "AllAllies":
                if (req.Enemy != 0 || req.Player != 0) return "invalid";
                label = desc.Target switch { "Self" => "自己", "AllEnemies" => "所有敌人",
                    "RandomEnemy" => "随机敌人", "AllAllies" => "全体友方", _ => "无指定目标" };
                break;
            default: return "unsupported";
        }
        if (!card.CanPlay() || (target != null && !card.IsValidTarget(target)) || !card.CanPlayTargeting(target)) return "blocked";
        string star = desc.Star == null ? "" : $"，{desc.Star} 星";
        chosen = new Choice(card, target, $"手牌 {req.Card} · {desc.Name}（{desc.Cost} 费{star}） → {label}");
        return null;
    }

    private static void Finish(Pending pending, string result)
    {
        if (!ReferenceEquals(prompt, pending)) return;
        prompt = null;
        pending.Request.Reply.TrySetResult(result);
        pending.Ui.Close();
    }

    // Entry points share the same last-moment checks. Capture, resolve and
    // submit still happen on one scene tick, after any peer-only busy period.
    private static string Submit(Permit permit, Request request)
    {
        var issue = Resolve(permit, request, out var choice);
        if (issue != null || choice == null) return issue ?? "blocked";
        if (Environment.TickCount64 >= permit.Deadline || !request.TryCommit()) return "expired";
        var facts=request.Direct && permit.Scope!=null && ReferenceEquals(observing?.Battle,permit.View.Battle)
            ?observing:null;
        try{
            if(facts!=null && Rosters.TryGetValue(permit.View.Battle,out var roster))facts.Begin(choice,roster);
        }catch{facts?.Cancel();}
        try{
            if(choice.Card.TryManualPlay(choice.Target))return "submitted";
            facts?.Cancel();return "rejected";
        }
        catch (Exception) { facts?.Cancel();return "unknown"; }
    }

    private static void Decide(Request request, bool accept)
    {
        var active = prompt;
        if (active == null || !ReferenceEquals(request, active.Request)) return;
        if (!accept) { Finish(active, "declined"); return; }
        string result;
        try { result = Submit(active.Permit, request); }
        catch (Exception) { result = "blocked"; }
        Finish(active, result);
    }

    // One original, uncommitted request may wait out a peer's active card.
    // Never buffer an accepted command, an arbitrary busy state or a second
    // request. A new read invalidates the permit. No fallback to a new ticket.
    private static Request? peerWait;
    private static bool PeerPlaying(Request r)
    {
        if(!PlayerOn || Mode!=PlayMode.Direct || !r.Direct || r.Say!=null || !r.Active)return false;
        var scope=r.Option==0 && latest is {Scope:{} cardScope} permit && r.Token==permit.View.Token &&
            r.Card>=1 && r.Card<=cardScope.Hand.Length ? cardScope :
            r.Card==0 && r.Option>0 && options is {Scope:{} endScope} op && op.Token==r.Token && op.End==r.Option ? endScope : null;
        if(scope?.Me is not Player me || scope.Battle is not CombatState battle)return false;
        try{
            var manager=RunManager.Instance;
            var cm=CombatManager.Instance;
            if(manager.ActionExecutor is not {IsPaused:false,IsRunning:true} executor)return false;
            // A queue may be between two peer cards for one frame. Only an
            // already-held request can cross this empty tick, never a fresh one.
            if(executor.CurrentlyRunningAction is MegaCrit.Sts2.Core.GameActions.PlayCardAction action){
                if(ReferenceEquals(action.Player,me) ||
                   !scope.Party.Any(c=>ReferenceEquals(c,action.Player.Creature)))return false;
            }else if(executor.CurrentlyRunningAction!=null||!ReferenceEquals(peerWait,r))return false;
            var run=manager.DebugOnlyGetState();
            return manager.NetService is {IsConnected:true,IsGameLoading:false} &&
                run!=null && !run.IsGameOver && ReferenceEquals(run,scope.Run) && ReferenceEquals(run.CurrentRoom,scope.Room) &&
                ReferenceEquals(cm.DebugOnlyGetState(),scope.Battle) && battle.RoundNumber==scope.Round &&
                cm.IsInProgress && !cm.IsPaused && !cm.IsOverOrEnding && !cm.PlayerActionsDisabled &&
                cm.IsPartOfPlayerTurn(me) && !cm.IsPlayerReadyToEndTurn(me) &&
                !cm.IsExecutingCardOrPotionEffect(me) &&
                NTargetManager.Instance?.IsInSelection!=true && NModalContainer.Instance?.OpenModal==null;
        }catch{return false;}
    }
    internal static void Dispatch(Request? incoming)
    {
        if(peerWait!=null && incoming!=null){
            incoming.Reply.TrySetResult("blocked");incoming=null;
        }
        var req=peerWait??incoming;
        if(req==null)return;
        if(PeerPlaying(req)){peerWait=req;return;}
        if(peerWait!=null && !req.Active && (latest?.View.Token==req.Token||options?.Token==req.Token)){latest=null;options=null;}
        peerWait=null;
        Offer(req);
    }
    internal static void Tick(ProposalPipe proposals)
    {
        long t = Environment.TickCount64;
        if (latest != null && t >= latest.Deadline) latest = null;
        if (options != null && t >= options.Deadline) options = null;
        if (prompt != null && (!prompt.Request.Active || t >= prompt.Permit.Deadline))
            Finish(prompt, "expired");
        Dispatch(proposals.Take());
    }

    internal static void Offer(Request req)
    {
        if (!req.Active) { req.Reply.TrySetResult("expired"); return; }
        if(req.Say!=null){
            try{req.Reply.TrySetResult(Team.Speak(req));}catch{req.Reply.TrySetResult("unknown");}
            return;
        }
        if (req.Option != 0) { OfferOption(req); return; }
        if (Mode != (req.Direct ? PlayMode.Direct : PlayMode.Confirm) ||
            prompt != null || latest is not { } permit || permit.View.Token != req.Token)
        {
            req.Reply.TrySetResult("stale");
            return;
        }
        latest = null; // once, including declined or invalid proposals
        options = null;
        try
        {
            if (req.Direct)
            {
                req.Reply.TrySetResult(Submit(permit, req));
                return;
            }
            var issue = Resolve(permit, req, out var choice);
            if (issue != null || choice == null) { req.Reply.TrySetResult(issue ?? "blocked"); return; }
            if (!req.Active) { req.Reply.TrySetResult("expired"); return; }
            var ui = new ConfirmUi();
            prompt = new Pending(req, permit, ui);
            ui.Show(choice.Text, yes => Decide(req, yes));
        }
        catch (Exception)
        {
            if (prompt != null) Finish(prompt, "blocked");
            else req.Reply.TrySetResult("blocked");
        }
    }
}
