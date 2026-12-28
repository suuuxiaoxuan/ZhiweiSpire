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
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace ZhiweiSpire;

internal static partial class Snapshot
{
    // Scene-thread only. Retain numbers, not history text, other hands,
    // account IDs or a copy of the run. Only attach on a local player read.
    private sealed class Totals {
        public long Damage,Overflow,Peak,PeakHp,PeakExtra,Absorbed,HpUp,Buffs,Debuffs,Knockdowns,BlockGiven;
        public string PeakCard="";
        public object Export(int index)=>new {seat=index+1,damage=Damage,overflow=Overflow,peak=Peak,peakHp=PeakHp,peakExtra=PeakExtra,peakCard=PeakCard,absorbed=Absorbed,
            hpUp=HpUp,buffs=Buffs,debuffs=Debuffs,knockdowns=Knockdowns,blockGiven=BlockGiven};
    }
    private sealed record LastBattle(string Run,int Seat,string Party,object Recap,WeakReference<CombatRoom> Room);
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
        private readonly Dictionary<(int From,int To,int Factor),(int Hits,long Hp)> assists=new();
        private readonly Roster ids;
        private sealed record Played(int Seq,int Round,int Seat,string Name,bool Auto,int Instance,int? Pen=null);
        private int? priorPen;
        private readonly Queue<Played> recent=new();
        private readonly Queue<Played> automatic=new();
        private readonly Queue<object> kills=new();
        private int processed,playIndex,autoIndex,killCount;
        private static string Title(CardModel? card){
            if(card==null)return "";
            var t=Format(()=>card.Title);
            return t.Length is >0 and <=96 && !t.Any(char.IsControl)?t:"";
        }
        private static void Keep<T>(Queue<T> log,T item,int max){
            log.Enqueue(item);while(log.Count>max)log.Dequeue();
        }
        // Only observed public plays. A short same-round timeline is not
        // evidence that preceding cards caused the kill or boosted its value.
        private void Started(CardPlayStartedEntry entry){
            var p=entry.CardPlay;
            if(pending is {} local && !p.IsAutoPlay && ReferenceEquals(p.Player,Me) &&
               ReferenceEquals(p.Card,local.Card) && ReferenceEquals(p.Target,local.Target) &&
               requestRound==Battle.RoundNumber)started=true;
            else Disturb();
            int seat=Array.FindIndex(party,c=>ReferenceEquals(c,p.Player.Creature))+1;
            if(seat<=0)return;
            Keep(recent,new Played(++playIndex,Battle.RoundNumber,seat,Title(p.Card),p.IsAutoPlay,
                ReferenceEquals(p.Player,Me)?ids.CardNumber(p.Card):0,
                !p.IsAutoPlay&&ReferenceEquals(p.Player,Me)&&ReferenceEquals(pending?.Card,p.Card)?priorPen:null),8);
        }
        private void EnemyHit(DamageReceivedEntry hit,Totals s){
            int lost=hit.Result.UnblockedDamage,extra=hit.Result.OverkillDamage;
            if(lost<0||extra<0){partial=true;return;}
            s.Damage+=lost;s.Overflow+=extra;
            long total=(long)lost+extra;
            if(total>s.Peak){
                s.Peak=total;s.PeakHp=lost;s.PeakExtra=extra;s.PeakCard=Title(hit.CardSource);
            }
            if(!hit.Result.WasTargetKilled)return;
            var foe=foes[hit.Receiver];
            var trail=recent.Where(x=>x.Round==Battle.RoundNumber).TakeLast(5)
                .Select(x=>new {seat=x.Seat,name=x.Name,auto=x.Auto,pen=x.Pen}).ToArray();
            ++killCount;
            Keep(kills,(object)new {seat=Array.IndexOf(totals,s)+1,round=Battle.RoundNumber,
                enemy=foe.Id,name=foe.Name,card=Title(hit.CardSource),hp=lost,overflow=extra,trail,
                marks=Marks(hit).Select(m=>new {from=m.From,factor=m.Factor}).ToArray()},6);
        }
        private bool partial,closed;
        private Choice? pending;
        // Per-active-play evidence, not an inference from a changing screen.
        // A peer/autoplay touching the same window invalidates attribution,
        // not a plan whose remaining decisions are unaffected.
        private Choice? origin;
        private bool started,clean,choosing;
        private int attempt;
        private int requestRound,external,initialBlock,blockCredit,procBlock;
        private string? feral;
        private bool attack;
        private readonly HashSet<string> primed=new();
        private bool Triggered(string kind) => primed.Contains(kind) &&
            Me.Relics.Any(r=>r.ShowCounter&&CounterKind(r)==kind&&r.DisplayAmount==0);
        // A null applier is not a general self-buff permit. Only the matching
        // attack, effect, amount and actual displayed counter reset qualify.
        private bool CounterBuff(PowerReceivedEntry e)=>attack && e.Amount==1 &&
            (e.Applier==null || ReferenceEquals(e.Applier,Me.Creature)) &&
            (e.Power is DexterityPower && Triggered("Kunai") ||
             e.Power is StrengthPower && Triggered("Shuriken"));
        private long completedAt;
        private readonly HashSet<OrbModel> additions=new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string,int> buffs=new();
        private void Disturb(){++external;clean=false;}
        private bool Isolated => clean && started && requestRound==Battle.RoundNumber && SameParty();
        internal int LocalReceipt=>Isolated && pending==null && finished==number?serial:0;
        // Credit is only usable by the very next command, during the
        // current animation tail, not an unrelated action much later.
        internal int LateReceipt=>Environment.TickCount64-completedAt<=1500?LocalReceipt:0;
        internal bool BlockMatches(int before,int after) =>
            before>=initialBlock && after>before && after<=initialBlock+blockCredit;
        internal bool Added(OrbModel orb)=>additions.Contains(orb);
        internal object? SelectionProof(CombatRoom active){
            if(!ReferenceEquals(room,active) || closed || !SameParty())return null;
            Update();
            if(!started || pending==null || requestRound!=Battle.RoundNumber ||
               (!choosing && Environment.TickCount64-sentAt>12000))return null;
            // A player can spend much longer than the animation deadline
            // choosing. The same choice must not go stale for taking time.
            choosing=true;
            return new {battle=id,round=requestRound,instance=number,attempt,serial,autoIndex};
        }
        private int number,serial,finished;
        private long sentAt;
        internal BattleFacts(CombatManager cm,RunState run,CombatRoom encounter,Player me,Roster roster){
            ids=roster;Run=run;Me=me;room=encounter;Battle=room.CombatState;manager=cm;history=cm.History;id=roster.Id;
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
        private IEnumerable<(int From,int To,int Factor)> Marks(DamageReceivedEntry hit){
            if(hit.Dealer==null || !hit.Result.Props.IsPoweredAttack() || hit.Result.UnblockedDamage<=0)yield break;
            int to=Array.FindIndex(party,c=>ReferenceEquals(c,hit.Dealer));
            if(to<0)yield break;
            foreach(var mark in hit.Receiver.Powers.OfType<KnockdownPower>()){
                if(!mark.IsVisible || mark.Amount<=1 || !ReferenceEquals(mark.Owner,hit.Receiver))continue;
                int from=Array.FindIndex(party,c=>ReferenceEquals(c,mark.Applier));
                if(from>=0&&from!=to)yield return (from+1,to+1,mark.Amount);
            }
        }
        private void KnockdownHits(DamageReceivedEntry hit){
            foreach(var key in Marks(hit).Distinct()){
                var old=assists.GetValueOrDefault(key);
                assists[key]=(old.Hits+1,old.Hp+hit.Result.UnblockedDamage);
            }
        }
        private void Count(CombatHistoryEntry e){
            switch(e){
                case CardPlayStartedEntry start:Started(start);break;
                case CardPlayFinishedEntry end:
                    var play=end.CardPlay;
                    if(!ReferenceEquals(play.Player,Me)||play.IsAutoPlay)Disturb();
                    if(play.IsAutoPlay && ReferenceEquals(play.Player,Me))
                        Keep(automatic,new Played(++autoIndex,Battle.RoundNumber,Array.IndexOf(party,Me.Creature)+1,
                            Title(play.Card),true,ids.CardNumber(play.Card)),16);
                    if(started && requestRound==Battle.RoundNumber && pending is {} request &&
                       !play.IsAutoPlay && play.IsLastInSeries && ReferenceEquals(play.Player,Me) &&
                       ReferenceEquals(play.Card,request.Card) && ReferenceEquals(play.Target,request.Target)){
                        pending=null;finished=number;++serial;completedAt=Environment.TickCount64;
                    }
                    break;
                case DamageReceivedEntry hit:
                    if(Seat(hit.Receiver) is {} defender)defender.Absorbed+=hit.Result.BlockedDamage;
                    else if(VisibleEnemy(hit.Receiver)){
                        var source=Seat(hit.Dealer)??Seat(hit.Dealer?.PetOwner?.Creature);
                        if(source!=null)EnemyHit(hit,source);
                        else if(hit.Result.UnblockedDamage>0||hit.Result.OverkillDamage>0)partial=true;
                        KnockdownHits(hit);
                    }
                    else if(Seat(hit.Dealer)!=null)partial=true;
                    break;
                case OrbChanneledEntry channel when ReferenceEquals(channel.Orb.Owner,Me):
                    if(started && clean && pending!=null)additions.Add(channel.Orb);
                    else Disturb();
                    break;
                case BlockGainedEntry block when block.Amount>0 && Seat(block.Receiver)!=null:
                    if(ReferenceEquals(block.Receiver,Me.Creature)){
                        if(started && clean && origin!=null && block.CardPlay is {} source && !source.IsAutoPlay &&
                           ReferenceEquals(source.Player,Me) && ReferenceEquals(source.Card,origin.Card))
                            blockCredit=checked(blockCredit+block.Amount);
                        // Proc entries need not name a card. Count them only
                        // inside an uninterrupted local play, never as late
                        // credit for a future ticket or as a teammate assist.
                        else if(Isolated && block.CardPlay==null && attack &&
                           (pending!=null || LateReceipt>0 && Triggered("OrnamentalFan") && block.Amount==4))
                            procBlock=checked(procBlock+block.Amount);
                        else Disturb();
                    }
                    if(Seat(block.CardPlay?.Player.Creature) is {} giver)giver.BlockGiven+=block.Amount;
                    break;
                case PowerReceivedEntry applied when applied.Amount>0 && applied.Power.IsVisible:
                    if(ReferenceEquals(applied.Power.Owner,Me.Creature)){
                        if(Isolated && (pending!=null && ReferenceEquals(applied.Applier,Me.Creature) ||
                            (pending!=null || LateReceipt>0) && CounterBuff(applied)) &&
                            applied.Power.Type==PowerType.Buff && applied.Amount<=int.MaxValue &&
                            applied.Amount==decimal.Truncate(applied.Amount)){
                            var title=Format(()=>applied.Power.Title.GetFormattedText());
                            if(title.Length is >0 and <=96 && buffs.Count<32)
                                buffs[title]=checked(buffs.GetValueOrDefault(title)+(int)applied.Amount);
                        }else Disturb();
                    }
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
            }catch{partial=true;Disturb();}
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
                    PartyKey(Run),new {battle=id,partial,rows,links,killCount,kills=kills.ToArray(),settlement=Evidence()},new(room));
            }catch{previousBattle=null;}
            finally{Stop();}
        }
        internal void Begin(Choice choice,Roster roster){
            Update();number=roster.CardNumber(choice.Card);priorPen=null;
            procBlock=0;feral=null;primed.Clear();
            attack=choice.Card.Type.ToString()=="Attack";
            try{
                var pen=Me.Relics.SingleOrDefault(r=>r.ShowCounter&&CounterKind(r)=="PenNib");
                if(pen!=null)priorPen=pen.DisplayAmount;
                if(attack){
                    var power=Me.Creature.Powers.OfType<FeralPower>().SingleOrDefault(p=>p.IsVisible&&p.DisplayAmount==1);
                    if(power!=null)feral=Format(()=>power.Title.GetFormattedText());
                    foreach(var r in Me.Relics.Where(r=>r.ShowCounter && r.DisplayAmount==2))
                        if(CounterKind(r) is "Kunai" or "Shuriken" or "OrnamentalFan")primed.Add(CounterKind(r));
                }
            }catch{ /* Unknown is not a trigger. */ }
            ++attempt;choosing=false;requestRound=Battle.RoundNumber;initialBlock=Me.Creature.Block;
            blockCredit=0;additions.Clear();buffs.Clear();started=false;clean=true;
            origin=pending=choice;sentAt=Environment.TickCount64;
        }
        internal void Cancel(){pending=origin=null;clean=started=choosing=false;}
        internal bool BrieflyWait=>pending!=null && Environment.TickCount64-sentAt<165;
        private object Evidence()=>new {attempt,serial,finished,autoIndex,automatic=automatic.ToArray(),external,
            started,feral=LocalReceipt>0?feral:null,blockGain=LocalReceipt>0?(long)blockCredit+procBlock:0,
            isolated=LocalReceipt>0,buffs=LocalReceipt>0?buffs.Select(p=>new {name=p.Key,amount=p.Value}).ToArray():null};
        internal object Observe(Foe[] visible){
            if(pending!=null && (requestRound!=Battle.RoundNumber||!choosing&&Environment.TickCount64-sentAt>12000))Cancel();
            foes.Clear();
            foreach(var foe in visible)
                if(NumbersVisible(foe))foes.Add(foe.Entity,foe);
                else partial=true;
            Update();
            return Evidence();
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
