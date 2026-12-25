#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace ZhiweiSpire;

internal static partial class Snapshot
{
    // Scene-thread only. Retain numbers, not history text, other hands,
    // account IDs or a copy of the run. Only attach on a local player read.
    private sealed class Totals {
        public int Damage,Absorbed,HpUp,Buffs,Debuffs,Knockdowns,BlockGiven;
        public object Export(int index)=>new {seat=index+1,damage=Damage,absorbed=Absorbed,
            hpUp=HpUp,buffs=Buffs,debuffs=Debuffs,knockdowns=Knockdowns,blockGiven=BlockGiven};
    }
    private sealed record LastBattle(string Run,int Seat,string Party,object Recap);
    private static LastBattle? previousBattle;
    private static BattleFacts? observing;
    private sealed class BattleFacts
    {
        internal readonly CombatState Battle;
        internal readonly Player Me;
        internal readonly RunState Run;
        private readonly CombatManager manager;
        private readonly CombatHistory history;
        private readonly CombatRoom room;
        private readonly string id;
        private readonly Creature[] party;
        private readonly Totals[] totals;
        private readonly int[] hp;
        private readonly Dictionary<Creature,Foe> foes=new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<(int From,int To,int Factor),(int Hits,int Hp)> assists=new();
        private int processed;
        private bool partial,closed;
        private Choice? pending;
        private int number,serial,finished;
        private long sentAt;
        internal BattleFacts(CombatManager cm,RunState run,CombatRoom encounter,Player me,Roster roster){
            Run=run;Me=me;room=encounter;Battle=room.CombatState;manager=cm;history=cm.History;id=roster.Id;
            party=Run.Players.Select(p=>p.Creature).ToArray();
            totals=party.Select(_=>new Totals()).ToArray();
            hp=party.Select(c=>c.CurrentHp).ToArray();
            processed=history.Entries.Count();
            partial=processed>0 || Battle.RoundNumber>1;
        }
        internal void Start(){
            history.Changed+=Update;
            manager.CombatEnded+=End;
            foreach(var c in party)c.CurrentHpChanged+=Health;
        }
        internal void Stop(){
            if(closed)return;
            closed=true;
            history.Changed-=Update;
            manager.CombatEnded-=End;
            foreach(var c in party)c.CurrentHpChanged-=Health;
            if(ReferenceEquals(observing,this))observing=null;
        }
        private bool SameParty()=>SameActors(party,Run.Players.Select(p=>p.Creature).ToArray());
        private void Health(int _,int __){
            if(closed)return;
            try{
                for(int i=0;i<hp.Length;i++){
                    int now=party[i].CurrentHp;
                    // HP increases are not necessarily heals or attributable to a healer.
                    if(hp[i]>0 && now>hp[i])totals[i].HpUp+=now-hp[i];
                    hp[i]=now;
                }
            }catch{partial=true;}
        }
        private Totals? Seat(Creature? c){
            if(c==null)return null;
            int i=Array.FindIndex(party,p=>ReferenceEquals(c,p));
            return i<0?null:totals[i];
        }
        private static bool NumbersVisible(Foe foe)=>foe.Entity.HpDisplay!=HpDisplay.InfiniteWithoutNumbers &&
            Shown(foe.Node) && ReferenceEquals(foe.Node.Entity,foe.Entity) && EnemyHpShown(foe.Node);
        private bool VisibleEnemy(Creature? target)=>target!=null && foes.TryGetValue(target,out var foe) && NumbersVisible(foe);
        // Evidence of a powered hit under a visible modifier, NOT a
        // counterfactual. Never divide capped damage by the multiplier.
        private void KnockdownHits(DamageReceivedEntry hit){
            if(hit.Dealer==null || !hit.Result.Props.IsPoweredAttack() || hit.Result.UnblockedDamage<=0)return;
            int to=Array.FindIndex(party,c=>ReferenceEquals(c,hit.Dealer));
            if(to<0)return;
            foreach(var mark in hit.Receiver.Powers.OfType<KnockdownPower>()){
                if(!mark.IsVisible || mark.Amount<=1 || !ReferenceEquals(mark.Owner,hit.Receiver))continue;
                int from=Array.FindIndex(party,c=>ReferenceEquals(c,mark.Applier));
                if(from<0||from==to)continue;
                var key=(from+1,to+1,mark.Amount);
                var old=assists.GetValueOrDefault(key);
                assists[key]=(old.Hits+1,old.Hp+hit.Result.UnblockedDamage);
            }
        }
        private void Count(CombatHistoryEntry e){
            switch(e){
                case CardPlayFinishedEntry end when pending is {} request:
                    var play=end.CardPlay;
                    if(!play.IsAutoPlay && play.IsLastInSeries && ReferenceEquals(play.Player,Me) &&
                       ReferenceEquals(play.Card,request.Card) && ReferenceEquals(play.Target,request.Target)){
                        pending=null;finished=number;++serial;
                    }
                    break;
                case DamageReceivedEntry hit:
                    if(Seat(hit.Receiver) is {} defender)defender.Absorbed+=hit.Result.BlockedDamage;
                    else if(VisibleEnemy(hit.Receiver)){
                        var source=Seat(hit.Dealer)??Seat(hit.Dealer?.PetOwner?.Creature);
                        if(source!=null)source.Damage+=hit.Result.UnblockedDamage;
                        KnockdownHits(hit);
                    }
                    else if(Seat(hit.Dealer)!=null)partial=true;
                    break;
                case BlockGainedEntry block when block.Amount>0 && Seat(block.Receiver)!=null:
                    if(Seat(block.CardPlay?.Player.Creature) is {} giver)giver.BlockGiven+=block.Amount;
                    break;
                case PowerReceivedEntry applied when applied.Amount>0 && applied.Power.IsVisible:
                    if(Seat(applied.Applier) is not {} owner)break;
                    var power=applied.Power;
                    if(power.Type==PowerType.Buff && Seat(power.Owner)!=null)owner.Buffs++;
                    if(power.Type==PowerType.Debuff && VisibleEnemy(power.Owner)){
                        owner.Debuffs++;
                        if(power is KnockdownPower)owner.Knockdowns++;
                    }
                    break;
            }
        }
        private void Update(){
            if(closed)return;
            try{
                var entries=history.Entries;
                if(entries is IReadOnlyList<CombatHistoryEntry> rows){
                    while(processed<rows.Count)Count(rows[processed++]);
                }else foreach(var e in entries.Skip(processed)){++processed;Count(e);}
            }catch{partial=true;}
        }
        private void End(CombatRoom ended){
            try{
                if(!ReferenceEquals(ended,room)||closed||!SameParty())return;
                Update();
                // Keep the summary only on this run; no game objects in output.
                var rows=totals.Select((s,i)=>s.Export(i)).ToArray();
                var links=assists.Select(pair=>new {from=pair.Key.From,to=pair.Key.To,factor=pair.Key.Factor,
                    hits=pair.Value.Hits,hp=pair.Value.Hp}).ToArray();
                previousBattle=new(Tag(Run),Array.FindIndex(party,c=>ReferenceEquals(c,Me.Creature))+1,
                    PartyKey(Run),new {battle=id,partial,rows,links});
            }catch{previousBattle=null;}
            finally{Stop();}
        }
        internal void Begin(Choice choice,Roster roster){
            Update();number=roster.CardNumber(choice.Card);pending=choice;sentAt=Environment.TickCount64;
        }
        internal void Cancel()=>pending=null;
        internal bool BrieflyWait=>pending!=null && Environment.TickCount64-sentAt<165;
        internal object Observe(Foe[] visible){
            if(pending!=null && Environment.TickCount64-sentAt>12000)pending=null;
            foes.Clear();
            foreach(var foe in visible)
                if(NumbersVisible(foe))foes.Add(foe.Entity,foe);
                else partial=true;
            Update();
            return new {serial,finished};
        }
    }
    private static string PartyKey(RunState run)=>string.Join("/",run.Players.Select(p=>TagForSeat(p)));
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player,RunTag> seats=new();
    private static string TagForSeat(Player p)=>seats.GetValue(p,_=>new RunTag()).Token;
    private static object? Follow(CombatManager cm,RunState run,CombatRoom room,Player me,Roster roster,Foe[] visible){
        try{
            if(observing is not {} live || !ReferenceEquals(live.Battle,room.CombatState) ||
               !ReferenceEquals(live.Run,run) || !ReferenceEquals(live.Me,me)){
                observing?.Stop();previousBattle=null;
                observing=new BattleFacts(cm,run,room,me,roster);
                observing.Start();
            }
            return observing.Observe(visible);
        }catch{observing?.Stop();return null;}
    }
    private static object? Recap(RunState run,int seat){
        if(previousBattle is not {} last || last.Seat!=seat || last.Run!=Tag(run) ||
           last.Party!=PartyKey(run))return null;
        return last.Recap;
    }
    internal static bool WaitingForProof=>observing?.BrieflyWait==true;
    private static void DropFacts(){
        observing?.Stop();previousBattle=null;
    }
}
