#nullable disable
using System;
using System.Linq;
using System.Text.Json;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using Request = ZhiweiSpire.ProposalPipe.Request;

namespace ZhiweiSpire;

public static class PlayDouble
{
    private static readonly JsonSerializerOptions Json = new() {PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    private static void Must(bool condition, string why) { if (!condition) throw new Exception("Fixture: "+why); }
    private static JsonElement Read() => JsonSerializer.SerializeToElement(Snapshot.Read(),Json);
    private static string Ticket() => Read().GetProperty("fight").GetProperty("ticket").GetString();

    public static string Mode(string exe,string[] args) => Snapshot.InstalledMode(args, exe).ToString();

    public static string Check()
    {
        NOverlayStack.Instance.overlay=null;
        var manager=RunManager.Instance;
        var run=manager.run=new RunState();
        var cm=CombatManager.Instance;
        var board=NCombatRoom.Instance=new NCombatRoom();
        var me=new Player {NetId=2}; me.local=me;
        var other=new Player {NetId=1};
        run.Players.AddRange(new[]{other,me});
        CombatState NewFight(){
            var b=cm.battle=new CombatState{RunState=run,PlayerCreatures={other.Creature,me.Creature}};
            run.CurrentRoom=new CombatRoom{CombatState=b};
            return b;
        }
        var battle=NewFight();
        NCreature Foe(int x){
            var n=new NCreature();
            n.Hitbox.X=x;
            board.extra.Add(n.Entity,n);
            battle.Enemies.Add(n.Entity);
            return n;
        }
        var right=Foe(600); var left=Foe(200); // scene list not ordered by screen position
        var h=new NCardHolder(); var twin=new NCardHolder();
        var card=h.Model;
        board.Ui.ActiveHolders.AddRange(new[]{h,twin}); me.Cards.AddRange(new[]{card,twin.Model});
        Must(Ticket()==null,"read-only mode issued a ticket");
        string directFlag="--zhiwei-spire-direct", confirmFlag="--zhiwei-spire-confirm", readFlag="--zhiwei-spire-readonly";
        Must(Snapshot.ModeFrom(new[]{directFlag})==Snapshot.PlayMode.Direct,"direct flag");
        Must(Snapshot.ModeFrom(new[]{confirmFlag})==Snapshot.PlayMode.Confirm,"confirm flag");
        foreach(var flags in new[]{Array.Empty<string>(),new[]{directFlag,confirmFlag},new[]{readFlag,directFlag},new[]{readFlag,confirmFlag}})
            Must(Snapshot.ModeFrom(flags)==Snapshot.PlayMode.ReadOnly,"ambiguous/default");
        Snapshot.Mode=Snapshot.PlayMode.Confirm;
        var mismatch=new Request(Ticket(),1,2,0,true);
        Snapshot.Offer(mismatch);
        Must(mismatch.Reply.Task.Result=="stale" && ConfirmUi.respond==null && card.plays==0,"direct cannot override confirm");
        var first=Read();
        board.Ui.ActiveHolders.Reverse();
        var movedHand=Read();
        board.Ui.ActiveHolders.Reverse();
        left.Hitbox.X=700; var shifted=Read();
        left.Entity.IsAlive=false; var last=Read();
        var summoned=Foe(100); var joined=Read();
        right.visible=false; var hidden=Read(); right.visible=true; var returned=Read();
        right.Hitbox.width=0; var unplaced=Read();right.Hitbox.width=35;
        var r=new Request(Ticket(),1,2,0);
        Snapshot.Offer(r);
        Must(card.plays==0 && ConfirmUi.respond!=null,"must await a human");
        string prompt=ConfirmUi.shown;
        var click=ConfirmUi.respond;
        click(true);click(true);
        Must(r.Reply.Task.Result=="submitted" && card.plays==1 && card.playedOn==right.Entity,"fixed target + one click");
        var replay=new Request(r.Token,1,2,0);
        Snapshot.Offer(replay);Must(replay.Reply.Task.Result=="stale" && card.plays==1,"ticket reused");

        string Try(int enemy=2,int player=0,Action before=null,Action after=null,bool accept=true,int slot=1){
            var req=new Request(Ticket(),slot,enemy,player);
            before?.Invoke(); Snapshot.Offer(req);
            if(after!=null) {Must(ConfirmUi.respond!=null,"expected a prompt");after();}
            ConfirmUi.respond?.Invoke(accept);
            Must(req.Reply.Task.IsCompleted,"proposal did not finish");
            return req.Reply.Task.Result;
        }
        Must(Try(accept:false)=="declined","cancel");
        Must(Try(0)=="invalid" && Try(1)=="blocked" && Try(2,1)=="invalid" && Try(slot:3)=="invalid","bad target");
        Must(Try(before:()=>battle.RoundNumber++)=="stale","round");
        Must(Try(after:()=>card.Cost++)=="stale","cost");
        Must(Try(after:()=>me.Energy--)=="stale","energy");
        Must(Try(after:()=>other.Creature.Block++)=="stale","teammate");
        Must(Try(after:()=>me.NetId=3)=="stale","seat");me.NetId=2;
        Must(Try(after:()=>manager.NetService.IsConnected=false)=="stale","disconnect");manager.NetService.IsConnected=true;
        Must(Try(after:()=>cm.IsPaused=true)=="stale","paused");cm.IsPaused=false;
        Must(Try(after:()=>NOverlayStack.Instance.overlay=new object())=="stale","overlay");NOverlayStack.Instance.overlay=null;
        Must(Try(after:()=>board.Ui.InCardPlay=true)=="stale","drag");board.Ui.InCardPlay=false;
        Must(Try(after:()=>board.Ui.IsInCardSelection=true)=="stale","selection");board.Ui.IsInCardSelection=false;
        Must(Try(after:()=>manager.IsRunning=true)=="stale","busy");manager.IsRunning=false;
        Must(Try(after:()=>NTargetManager.Instance.IsInSelection=true)=="stale","target selection");NTargetManager.Instance.IsInSelection=false;
        Must(Try(after:()=>right.Entity.IsHittable=false)=="stale","untargetable");right.Entity.IsHittable=true;
        Must(Try(after:()=>right.visible=false)=="stale","hidden");right.visible=true;
        Must(Try(after:()=>card.targetValid=false)=="blocked","game target rule");card.targetValid=true;
        Must(Try(after:()=>card.aiming=false)=="blocked","target guard");card.aiming=true;
        Must(Try(after:()=>card.play=false)=="stale","playability");card.play=true;
        Must(Try(after:()=>Read())=="stale","new read");
        twin.Model.Cost=card.Cost;
        Must(Try(after:()=>board.Ui.ActiveHolders.Reverse())=="stale","identical-looking hand reorder");board.Ui.ActiveHolders.Reverse();
        Must(Try(after:()=>{right.Entity.IsAlive=false;Foe(600);})=="stale","same-name replacement");
        Must(card.plays==1 && twin.Model.plays==0,"stale action reached engine");
        board.Ui.ActiveHolders.Remove(twin);Must(Ticket()==null,"partial hand");me.Cards.Remove(twin.Model);
        card.TargetType="Osty";Must(Try(0)=="unsupported","special");
        card.TargetType="AnyPlayer";
        Must(Try(0,1)=="submitted" && card.playedOn==other.Creature,"friendly");
        card.TargetType="AllEnemies";
        Must(Try(3)=="invalid" && Try(0)=="submitted" && card.playedOn==null,"all");
        card.TargetType="Self";Must(Try(0)=="submitted" && card.playedOn==null,"self");
        card.accepted=false;Must(Try(0)=="rejected","engine rejected");
        card.fault=true;Must(Try(0)=="unknown" && card.plays==6,"unknown: no retry");card.fault=false;card.accepted=true;
        var cancelled=new Request(Ticket(),1,0,0);
        Snapshot.Offer(cancelled);
        var late=ConfirmUi.respond;
        cancelled.Reply.TrySetResult("cancelled");Snapshot.Tick(new ProposalPipe());late(true);
        Must(card.plays==6 && ConfirmUi.respond==null,"cancelled/withdrawn");
        var aged=new Request(Ticket(),1,0,0);
        Snapshot.Offer(aged);
        battle=NewFight();Foe(500);
        ConfirmUi.respond(true);
        Must(aged.Reply.Task.Result=="stale" && card.plays==6,"new combat");
        var reset=Read();
        int plays=card.plays;
        Snapshot.Mode=Snapshot.PlayMode.Direct;
        var directView=Read().GetProperty("fight");
        Must(directView.GetProperty("direct").GetBoolean() && !directView.GetProperty("proposals").GetBoolean(),"mode advertised");
        string Do(Request req) {
            Snapshot.Offer(req);
            Must(ConfirmUi.respond==null && req.Reply.Task.IsCompleted,"direct path opened a popup");
            return req.Reply.Task.Result;
        }
        string Direct(Action before=null,int enemy=1,int player=0) {
            var req=new Request(Ticket(),1,enemy,player,true);
            before?.Invoke();
            return Do(req);
        }
        card.TargetType="AnyEnemy";
        Must(Do(new Request(Ticket(),1,1,0))=="stale","old wire cannot play");
        Must(Do(new Request(Ticket(),1,1,0,true){Deadline=0})=="expired","delayed packet");
        var withdrawn=new Request(Ticket(),1,1,0,true);withdrawn.Withdraw("cancelled");
        Must(Do(withdrawn)=="cancelled","withdraw before submit");
        var claimed=new Request(Ticket(),1,1,0,true);Must(claimed.TryCommit()&&!claimed.TryCommit(),"single commit");
        claimed.Withdraw("cancelled");Must(claimed.Reply.Task.Result=="unknown","disconnect during submit");
        Must(Direct(()=>battle.RoundNumber++)=="stale","round drift");
        Must(Direct(()=>me.Energy++)=="stale","energy drift");
        Must(Direct(()=>card.Cost++)=="stale","cost drift");
        Must(Direct(()=>other.Creature.CurrentHp--)=="stale","other player drift");
        var liveBar=board.GetCreatureNode(battle.Enemies[0]).bar;
        Must(Direct(()=>liveBar.label.visible=false)=="stale" && card.plays==plays,"hidden hp must invalidate ticket");
        liveBar.label.visible=true;
        Must(Direct(()=>me.Character.Title.value="Claude大小姐")=="stale" && card.plays==plays,"skin title drift");
        other.Character.Title.value=me.Character.Title.value;
        Must(Direct(()=>manager.NetService.IsConnected=false)=="stale","network");manager.NetService.IsConnected=true;
        Must(Direct(()=>board.Ui.IsInCardSelection=true)=="stale","selection");board.Ui.IsInCardSelection=false;
        Must(Direct(()=>manager.IsRunning=true)=="stale","other action");manager.IsRunning=false;
        Must(Direct(()=>cm.IsPaused=true)=="stale","pause");cm.IsPaused=false;
        Must(Direct(()=>me.NetId=5)=="stale","wrong seat");me.NetId=2;
        var clone=new CardModel{Cost=card.Cost};
        Must(Direct(()=>{h.Model=clone;me.Cards[0]=clone;})=="stale" && clone.plays==0,"identical card replacement");
        h.Model=card;me.Cards[0]=card;
        var oldEnemy=battle.Enemies[0];var newEnemy=new NCreature();
        Must(Direct(()=>{oldEnemy.IsAlive=false;newEnemy=Foe(500);})=="stale","same-name replacement");
        Must(Direct()=="blocked" && card.plays==plays,"old enemy never retargeted");
        var order=new Request(Ticket(),1,2,0,true);
        Must(Do(order)=="submitted" && ReferenceEquals(card.playedOn,newEnemy.Entity),"fresh choice");
        Must(Do(new Request(order.Token,1,2,0,true))=="stale" && card.plays==plays+1,"duplicate");
        card.TargetType="AllEnemies";Must(Direct(null,0)=="submitted" && card.playedOn==null,"all");
        card.TargetType="AnyAlly";Must(Direct(null,0,1)=="submitted" && card.playedOn==other.Creature,"ally");
        card.TargetType="Self";card.fault=true;Must(Direct(null,0)=="unknown","uncertain submit");
        Must(card.plays==plays+4,"no automatic retries");
        return JsonSerializer.Serialize(new { first,movedHand,shifted,last,joined,hidden,returned,unplaced,reset,prompt,plays,
            directPlays=card.plays-plays },Json);
    }
}
