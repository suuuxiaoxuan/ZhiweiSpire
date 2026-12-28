// UI-only fixtures. All calls through the actual player reader, chooser and stale checks.
#nullable disable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Events.Custom.CrystalSphere;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Nodes.TreasureRooms;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using Request=ZhiweiSpire.ProposalPipe.Request;
using Button=MegaCrit.Sts2.Core.Nodes.GodotExtensions.NClickableControl;
using P=MegaCrit.Sts2.Core.Models.Potion;
namespace MegaCrit.Sts2.Core.ControllerInput {public static class MegaInput {public const string select="select";}}
namespace Godot {
    public class Variant(double value):IDisposable{
        public enum Type {Float}
        public Type VariantType=>Type.Float;
        public double AsDouble()=>value;
        public void Dispose(){}
    }
    public class ShaderMaterial {
        public double width;
        public Variant GetShaderParameter(string name)=>new(name=="width"?width:0);
    }
    public class Outline:CanvasItem {public ShaderMaterial Material=new();}
    public class InputEvent {public string Action;public bool Pressed;public float Strength;
        public bool IsActionPressed(string action)=>Pressed && action==Action && Strength>0;}
    public class InputEventAction:InputEvent, IDisposable {public void Dispose(){}}
    public class Label:Control {public string Text;}
    public class RichTextLabel:Control {public bool BbcodeEnabled,ScrollActive,ScrollFollowing;public string Text;public string GetParsedText()=>"说明";}
}
namespace MegaCrit.Sts2.Core.Nodes.GodotExtensions {
    public class NClickableControl:CanvasItem {
        public static class SignalName {public const string Released="Released";}
        public bool released=true;
        public bool HasConnections(string name)=>released&&name==SignalName.Released;
        public Control.MouseFilterEnum MouseFilter;
        public int clicks; public bool IsEnabled=true, fault;
        public Action afterClick;public void ForceClick(){clicks++;afterClick?.Invoke();if(fault)throw new Exception("unknown");}
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Events {
    public class NDivinationButton:Button {
        public Control outline;
        public override T GetNodeOrNull<T>(string path)=>path=="%Outline"?outline as T:null;
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Events.Custom.CrystalSphere {
    public class NCrystalSphereScreen:Control {
        public readonly Dictionary<string,Node> slots=new();
        public T Slot<T>(string name,T n) where T:Node {
            slots.Add("%"+name,n);n.parent=this;children.Add(n);return n;
        }
        public override T GetNodeOrNull<T>(string path)=>slots.GetValueOrDefault(path) as T;
    }
    public class NCrystalSphereCell:Button {
        public class Tile {
            public int X,Y;public bool IsHidden=true;
            public object Item=>throw new Exception("must not read behind fog");
        }
        public Tile Entity=new();
        public void Reveal(){Entity.IsHidden=false;MouseFilter=Control.MouseFilterEnum.Ignore;}
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext {
    public class ActiveScreenContext {
        public static ActiveScreenContext Instance=new();
        public CanvasItem top;
        public object GetCurrentScreen()=>top;
    }
}
namespace MegaCrit.Sts2.Core.Nodes {
    public partial class NRun {
        public NRun GlobalUi=>this; public NRun CapstoneContainer=>this;public object CurrentCapstoneScreen;
        public NRun TopBar=>this; public NRun PotionContainer=>this;public List<PotionHolder> Holders=new();
        public NMerchantRoom MerchantRoom;public NEventRoom EventRoom;public NRestSiteRoom RestSiteRoom;public NTreasureRoom TreasureRoom;
    }
    public class PotionHolder:Button {
        public int drops,locks;public PotionHolder Potion=>this;public P Model;
        public void DisableUntilPotionRemoved()=>locks++;
        public bool HasPotion=>Model!=null; public bool IsPotionUsable=>throw new Exception("popup not open");
        public void DiscardPotion()=>drops++;
    }
}
namespace MegaCrit.Sts2.Core.Nodes.CommonUi {
    public class NBackButton:Button{}
    public class NProceedButton:Button{public bool IsSkip;}
    public class NConfirmButton:Button{}
}
namespace MegaCrit.Sts2.Core.Entities.Players {
    public partial class Player {
        public bool CanUseOrRemovePotions=true,HasOpenPotionSlots=true;
        public List<P> slots=new(); public int GetPotionSlotIndex(P p)=>slots.IndexOf(p);
        public P GetPotionAtSlotIndex(int i)=>slots[i];
        public class Pile {public List<CardModel> Cards=new();}
        public Pile Deck=new();
    }
}
namespace MegaCrit.Sts2.Core.Entities.Potions {public enum PotionUsage {Automatic,AnyTime,CombatOnly}}
namespace MegaCrit.Sts2.Core.Nodes.Potions {
    public static class NPotionPopup {
        public static bool CanEnableUseButton(PotionUsage usage,bool combat,bool custom)=>custom&&
            (usage==PotionUsage.AnyTime||combat&&usage==PotionUsage.CombatOnly);
    }
}
namespace MegaCrit.Sts2.Core.Models {
    public class Potion:PowerModel {
        public new Player Owner;public bool IsQueued,HasBeenRemovedFromState,throwRule,custom=true;
        public bool PassesCustomUsabilityCheck=>throwRule?throw new Exception("rule unavailable"):custom;
        public string TargetType="AnyEnemy";public PotionUsage Usage=PotionUsage.CombatOnly;
        public int uses; public Creature selected;
        public bool IsValidTarget(Creature t)=>t==null || t.IsHittable;
        public void EnqueueManualUse(Creature t){selected=t;uses++;}
    }
}
namespace MegaCrit.Sts2.Core.Models.Characters {public class Fool:Creature{}}
namespace MegaCrit.Sts2.Core.Commands {public static class MelodyCmd {public static int MelodyCount(Player p)=>2;}}
namespace MegaCrit.Sts2.Core.Nodes.Combat {public class NFoolCombatUi:CanvasItem{}public class NFoolArrowUi:CanvasItem{}}
namespace MegaCrit.Sts2.Core.Map {
    public enum MapPointState {Travelable,Traveled,Untravelable}
    public class MapPoint {public (int row,int col) coord;public string PointType="Unknown";public HashSet<MapPoint> Children=new();}
    public struct Vote {public int mapGenerationCount;public (int row,int col) coord;}
}
namespace MegaCrit.Sts2.Core.GameActions {
    public record DiscardPotionGameAction(Player Owner,uint Slot,bool Combat);
}
namespace MegaCrit.Sts2.Core.Runs {
    public partial class RunManager {
        public RunManager TreasureRoomRelicSynchronizer=>this;
        public List<PowerModel> CurrentRelics=new(); public Dictionary<Player,int> picks=new();
        public (bool voteReceived,int? index) GetPlayerVote(Player p)=>picks.TryGetValue(p,out var i)?(true,i):(false,null);
        public RunManager ActionQueueSynchronizer=>this;
        public List<MegaCrit.Sts2.Core.GameActions.DiscardPotionGameAction> discards=new();
        public void RequestEnqueue(MegaCrit.Sts2.Core.GameActions.DiscardPotionGameAction action)=>discards.Add(action);
        public RunManager MapSelectionSynchronizer=>this;
        public int MapGenerationCount=2;
        public Vote? vote;
        public Vote? GetVote(Player p)=>p.NetId==1?vote:null;
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.Map {
    public partial class NMapScreen {public bool IsTravelEnabled=true,IsTraveling,IsDebugTravelEnabled;
        public bool onScreen=true;public bool IsNodeOnScreen(NMapPoint p)=>onScreen;}
    public class NMapPoint:Button {public MapPoint Point=new();public MapPointState State;}
    public class NNormalMapPoint:NMapPoint {
        private readonly TextureRect _questIcon=new();
        public TextureRect Mark=>_questIcon;
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Cards.Holders {
    public class NPreviewCardHolder:NCardHolder{}
    public partial class NCardHolder {
    public Outline CardHighlight=new();
    public CardModel Bound;
    public CardModel CardModel=>Bound??Model;
    public Button Hitbox=new();public bool IsShowingUpgradedCard;
    public static class SignalName {public const string Pressed="Pressed";}
    public int presses,selected;public bool wired=true;
    public Error EmitSignal(string name,NCardHolder subject){
        if(!HasConnections(name)||subject!=this)return Error.Failed;
        selected++;return Error.Ok;
    }
    public bool HasConnections(string name)=>wired && name==SignalName.Pressed;
    public void _GuiInput(InputEvent input){if(wired && input.IsActionPressed("select")) presses++;}
}}
namespace MegaCrit.Sts2.Core.CardSelection {
    public struct CardSelectorPrefs{ public int MaxSelect,MinSelect; }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.CardSelection {
    public partial class NCardRewardSelectionScreen {
        public NCardHolder GetCardHolder(CardModel c)=>children.OfType<NCardHolder>().FirstOrDefault(x=>x.Model==c);
    }
    public class NChooseACardSelectionScreen:CanvasItem{}
    public class NChooseABundleSelectionScreen:CanvasItem{}
    public class NCardGridSelectionScreen:CanvasItem{}
    public class NSimpleCardSelectScreen:NCardGridSelectionScreen{
        private MegaCrit.Sts2.Core.CardSelection.CardSelectorPrefs _prefs=new(){MinSelect=2,MaxSelect=2};
        private readonly HashSet<CardModel> _selectedCards=new();
        public void Pick(CardModel c){_selectedCards.Add(c);}
        public int Max=>_prefs.MaxSelect;
    }
    public class NCombatPileCardSelectScreen:NCardGridSelectionScreen{
        private MegaCrit.Sts2.Core.CardSelection.CardSelectorPrefs _prefs=new(){MinSelect=1,MaxSelect=1};
        private readonly HashSet<CardModel> _selectedCards=new();
        public void Multi(CardModel c){_prefs.MaxSelect=2;_selectedCards.Add(c);}
    }
    public class NDeckCardSelectScreen:NCardGridSelectionScreen{
        public CanvasItem preview;
        public override T GetNodeOrNull<T>(string path) => path=="%PreviewContainer"?preview as T:null;
    }
    public class NDeckUpgradeSelectScreen:NCardGridSelectionScreen{
        private readonly List<CardModel> _selectedCards=new();
        private MegaCrit.Sts2.Core.CardSelection.CardSelectorPrefs _prefs=new();
        public void Multi(int max){_prefs.MaxSelect=_prefs.MinSelect=max;}
        public void Pick(CardModel c){_selectedCards.Add(c);}
        public CanvasItem preview;
        public override T GetNodeOrNull<T>(string path) => path=="%UpgradeSinglePreviewContainer"?preview as T:null;
    }
    public class NDeckTransformSelectScreen:NCardGridSelectionScreen{
        public CanvasItem preview;
        public override T GetNodeOrNull<T>(string path) => path=="%PreviewContainer"?preview as T:null;
    }
    public class NDeckEnchantSelectScreen:NCardGridSelectionScreen{
        private MegaCrit.Sts2.Core.CardSelection.CardSelectorPrefs _prefs=new(){MinSelect=2,MaxSelect=2};
        private readonly HashSet<CardModel> _selectedCards=new();
        public void Pick(CardModel c){_selectedCards.Add(c);}
        public int Max=>_prefs.MaxSelect;
    }
    public class NCardRewardAlternativeButton:Button{}
    public class NChoiceSelectionSkipButton:Button{}
}
namespace MegaCrit.Sts2.Core.Nodes.Screens {public class NRewardsScreen:CanvasItem{public bool IsComplete;}}
namespace MegaCrit.Sts2.Core.Rewards {public class CardReward:MegaCrit.Sts2.Core.Nodes.Rewards.Reward{}}
namespace MegaCrit.Sts2.Core.Nodes.Cards {
    public class NTransformPreview:Control{
        public Control before,after;
        public override T GetNodeOrNull<T>(string path)=>(path switch{
            "%Before"=>before,"%After"=>after,_=>null
        }) as T;
    }
    public class NCardBundle:CanvasItem{
        public Vector2 GlobalPosition;
        public Button Hitbox=new();
        public List<CardModel> Bundle=new();
        public List<NCardHolder> CardNodes=new();
        public static class SignalName{ public const string Clicked="Clicked";}
        public int clicked;
        public bool HasConnections(string s)=>s==SignalName.Clicked;
        public Error EmitSignal(string name,NCardBundle bundle){if(bundle!=this||!HasConnections(name))return Error.Failed;clicked++;return Error.Ok;}
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Rewards {
    public class Reward {
        public bool SuccessfullySelected;public Player Player;public Text Description=new(){value="金币"};
        public List<IHoverTip> HoverTips=new();
    }
    public class NRewardButton:Button {public Reward Reward=new();}
}
namespace MegaCrit.Sts2.Core.Nodes.Rooms {
    public class NRestSiteRoom:CanvasItem{
        public class Visitor:CanvasItem{public Player Player;}
        public Visitor visitor;
        public Visitor GetCharacterForPlayer(Player ally)=>visitor;public NProceedButton ProceedButton;}
    public class NMerchantRoom:CanvasItem {
        public NMerchantRoom(){MerchantButton.parent=this;}
        public NMerchantInventory Inventory=new();public Merchant MerchantButton=new();public NProceedButton ProceedButton;
        public class Merchant:Button{public bool IsLocalPlayerDead;}
    }
    public class NTreasureRoom:CanvasItem {public NProceedButton ProceedButton;}
    public class NEventRoom:CanvasItem {public NEventRoom Layout=>this;public List<EventButton> OptionButtons=new();}
    public class EventButton:Button {public Option Event=new();public Option Option=new();}
    public class Option {
        public Text Title=new(){value="选择"}, Description=new(){value="内容"};
        public bool IsShared, IsLocked, IsProceed, WasChosen, IsEnabled=true;
        public List<IHoverTip> HoverTips=new();
    }
}
namespace MegaCrit.Sts2.Core.Entities.RestSite {public class MendRestSiteOption:Option{}}
namespace MegaCrit.Sts2.Core.Nodes.RestSite {public class NRestSiteButton:Button {public Option Option=new();}}
namespace MegaCrit.Sts2.Core.Nodes.TreasureRooms {public class NTreasureButton:Button{}}
namespace MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic {
    public class NTreasureRoomRelicHolder:Button {
        public int Index; public Strip VoteContainer=new();public class Strip:CanvasItem {public List<Player> Players=new();}
        public NTreasureRoomRelicHolder Relic=>this;public PowerModel Model=new();
    }
    public class NTreasureRoomRelicCollection:CanvasItem{}
}
namespace MegaCrit.Sts2.Core.Entities.Merchant {
    public class Entry {public int Cost=50; public Player Player;public bool IsStocked=true;public bool EnoughGold=>Player.Gold>=Cost;}
    public class MerchantCardEntry:Entry{public MerchantCardEntry CreationResult=>this; public CardModel Card=new();}
    public class MerchantCardRemovalEntry:Entry{}
    public class MerchantRelicEntry:Entry{public PowerModel Model=new();}
    public class MerchantPotionEntry:Entry{public P Model=new();}
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.Shops {
    public class NMerchantInventory:CanvasItem {
        public bool IsOpen;public List<Slot> slots=new();public List<Slot> GetAllSlots()=>slots;
    }
    public class Slot:CanvasItem {public Entry Entry;public Button Hitbox=new();public int purchases;
        public void _GuiInput(InputEvent input){if(input.IsActionPressed("select"))purchases++;}}
}

namespace ZhiweiSpire {
public static class PlayerCases {
    static readonly JsonSerializerOptions Json=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    static void Must(bool pass,string reason){if(!pass)throw new Exception(reason);}
    public static bool Enabled(string file)=>Snapshot.PlayerOptIn(file);
    public static string Check() {
        var manager=RunManager.Instance=new RunManager();
        var run=manager.run;
        var me=new Player{NetId=2,Gold=87};me.local=me;
        var other=new Player{NetId=1};run.Players.AddRange(new[]{other,me});
        me.Deck.Cards.Add(new CardModel{Title="常驻牌"});
        var cm=CombatManager.Instance=new CombatManager();
        var combat=cm.battle=new CombatState{RunState=run,PlayerCreatures={other.Creature,me.Creature}};
        run.CurrentRoom=new CombatRoom{CombatState=combat};
        var board=NCombatRoom.Instance=new NCombatRoom();
        var game=NRun.Instance=new NRun();
        var root=ActiveScreenContext.Instance;
        var overlays=NOverlayStack.Instance;overlays.overlay=null;
        root.top=board;
        NMapScreen.Instance=new NMapScreen();
        NTargetManager.Instance.IsInSelection=false;
        var hand=new NCardHolder();
        me.Cards.Add(hand.Model);board.Ui.ActiveHolders.Add(hand);
        combat.Enemies.Add(board.node.Entity);
        JsonElement Read()=>JsonSerializer.SerializeToElement(Snapshot.Read(),Json);
        JsonElement Menu()=>Read().GetProperty("menu");
        int Index(JsonElement menu,string kind,int num=1){
            int i=0;
            foreach(var row in menu.GetProperty("choices").EnumerateArray()){
                i++;if(row.GetProperty("kind").GetString()==kind && --num==0)return i;
            }return 0;
        }
        Request Get(string kind,int n=1){
            var v=Menu();int i=Index(v,kind,n);Must(i>0,"no "+kind+" "+v.GetRawText());
            return new Request(v.GetProperty("ticket").GetString(),0,0,0,true,i);
        }
        string Send(Request r){Snapshot.Offer(r);return r.Reply.Task.Result;}
        void Use(string kind,Button b,int n=1){
            int before=b.clicks;
            Must(Send(Get(kind,n))=="submitted" && b.clicks==before+1,"wrong control "+kind);
        }
        void Stale(string kind,Action change){var req=Get(kind);change();Must(Send(req)=="stale","not stale: "+kind);}
        void Top(CanvasItem top,bool overlay=false){overlays.overlay=overlay?top:null;root.top=top;}
        var packet="A1 "+new string('a',32)+" ";
        Must(ProposalPipe.Parse(packet+"1\n",true)?.Option==1 && ProposalPipe.Parse(packet+"1\n")==null,"action protocol");
        foreach(string suffix in new[]{"0\n","257\n","-2\n","1 0\n","1\n2\n","foo\n","1","01\n"})
            Must(ProposalPipe.Parse(packet+suffix,true)==null,"packet injection");
        Snapshot.Mode=Snapshot.PlayMode.Direct;Snapshot.PlayerOn=false;
        Must(Read().GetProperty("menu").ValueKind==JsonValueKind.Null,"old mode upgraded");
        Snapshot.PlayerOn=true; Snapshot.Mode=Snapshot.PlayMode.Confirm;
        Must(Read().GetProperty("menu").ValueKind==JsonValueKind.Null,"confirm mode upgraded");
        Snapshot.Mode=Snapshot.PlayMode.Direct;
        me.Character=new MegaCrit.Sts2.Core.Models.Characters.Fool();board.Ui.children.Add(new NFoolCombatUi());
        var arrows=new NFoolArrowUi();board.Ui.children.Add(arrows);me.AvailableArrowCount=6;
        var ready=Read();
        Must(Menu().GetProperty("info").EnumerateArray().Any(row=>row.GetString()=="可用箭矢：6"),"visible arrow counter");
        arrows.visible=false;
        Must(!Menu().GetProperty("info").EnumerateArray().Any(row=>row.GetString().Contains("可用箭矢")),"hidden arrow HUD");
        var spark=new OrbModel{Owner=me};
        var ice=new OrbModel{Owner=me,Title=new Text{value="冰"},PassiveVal=2,EvokeVal=5};
        me.OrbQueue.Capacity=3;me.OrbQueue.Orbs.AddRange(new[]{spark,ice});
        var localOrbs=new MegaCrit.Sts2.Core.Nodes.Orbs.NOrbManager();
        localOrbs.children.Add(new MegaCrit.Sts2.Core.Nodes.Orbs.NOrb{Model=ice,GlobalPosition=new(30,0)});
        localOrbs.children.Add(new MegaCrit.Sts2.Core.Nodes.Orbs.NOrb{Model=spark,GlobalPosition=new(10,0)});
        board.children.Add(localOrbs);
        var balls=Read().GetProperty("fight").GetProperty("orbs");
        Must(balls.GetProperty("right").GetInt32()==2&&balls.GetProperty("slots")[0].GetProperty("evoke").GetInt32()==8,"orb order and rightmost");
        localOrbs.visible=false;
        Must(Read().GetProperty("fight").GetProperty("orbs").GetProperty("right").ValueKind==JsonValueKind.Null,"no guessed layout");
        ice.Owner=other;
        Must(Read().GetProperty("fight").GetProperty("orbs").GetProperty("unknown").GetBoolean(),"never read foreign orbs");
        me.OrbQueue=new();board.children.Remove(localOrbs);
        string Status()=>Read().GetProperty("status").GetString();
        manager.NetService.IsGameLoading=true;
        Must(Status()=="transition","loading is not disconnect");
        manager.NetService.IsConnected=false;
        Must(Status()=="disconnected","lost connection even if loading");
        manager.NetService.IsConnected=true;manager.NetService.IsGameLoading=false;
        run.IsGameOver=true;
        Must(Status()=="transition","wait for lethal triggers");
        cm.IsOverOrEnding=true;Must(Status()=="outside","final game over");
        run.IsGameOver=false;cm.IsOverOrEnding=false;
        Must(ready.GetProperty("run").GetString()==Read().GetProperty("run").GetString(),"same run");
        me.pet=new Creature{PetOwner=me,CurrentHp=19};
        var sidekick=board.extra[me.pet]=new NCreature{Entity=me.pet};
        JsonElement Pet()=>Read().GetProperty("fight").GetProperty("osty");
        Must(Pet().GetProperty("hp").GetInt32()==19,"osty hp");
        sidekick.bar.label.visible=false;Must(Pet().GetProperty("hp").ValueKind==JsonValueKind.Null,"hidden pet");
        sidekick.visible=false;Must(Pet().ValueKind==JsonValueKind.Null,"pet visibility");
        board.extra.Clear();me.pet=null;
        var end=board.Ui.EndTurnButton;
        var drift=Get("end");other.Creature.Block++;
        Must(Send(drift)=="submitted" && end.clicks==1,"end rejected teammate block");end.clicks=0;
        var extra=new NCardHolder();
        board.Ui.ActiveHolders.Add(extra);me.Cards.Add(extra.Model);
        var picked=Get("end");
        board.Ui.ActiveHolders.Reverse();other.Creature.Block++;
        Must(Send(new Request(picked.Token,2,1,0,true))=="submitted" && extra.Model.plays==1 && hand.Model.plays==0,"same physical card after move");
        var prior=Get("end");
        extra.Model.Cost++;
        Must(Send(new Request(prior.Token,1,1,0,true))=="stale" && extra.Model.plays==1,"cost drift");
        var replaced=Get("end");
        board.Ui.ActiveHolders.Remove(extra);me.Cards.Remove(extra.Model);
        var clone=new NCardHolder();clone.Model.Cost=extra.Model.Cost;
        board.Ui.ActiveHolders.Insert(0,clone);me.Cards.Add(clone.Model);
        Must(Send(new Request(replaced.Token,1,1,0,true))=="stale" && clone.Model.plays==0,"same-name substitution");
        board.Ui.ActiveHolders.Remove(clone);me.Cards.Remove(clone.Model);
        hand.Model.TargetType="Self";
        var enterSetup=new Request(Get("end").Token,1,0,0,true);
        board.node.visible=false;
        Must(Send(enterSetup)=="stale" && enterSetup.Reason=="enemies","lost opponent before setup");
        var leaveSetup=new Request(Get("end").Token,1,0,0,true);
        board.node.visible=true;
        Must(Send(leaveSetup)=="stale" && leaveSetup.Reason=="enemies","opponent back before setup card");
        hand.Model.TargetType="AnyEnemy";
        Stale("end",()=>me.Energy--);
        Stale("end",()=>root.top=new CanvasItem());Top(board);
        Stale("end",()=>NModalContainer.Instance.OpenModal=new object());NModalContainer.Instance.OpenModal=null;
        Stale("end",()=>manager.NetService.IsConnected=false);manager.NetService.IsConnected=true;
        Stale("end",()=>board.Ui.InCardPlay=true);board.Ui.InCardPlay=false;
        Stale("end",()=>end.IsEnabled=false);end.IsEnabled=true;
        Stale("end",()=>board.Ui.ActiveHolders[0].visible=false);hand.visible=true;
        board.Ui.IsInCardSelection=true;Must(Index(Menu(),"end")==0,"end while choosing");
        Must(Send(Get("select"))=="submitted" && hand.presses==1 && hand.Hitbox.clicks==0,"hand native select");
        board.Ui.IsInCardSelection=false;
        Stale("end",()=>Snapshot.ReadDeck());
        var request=Get("end");Must(Send(request)=="submitted" && Send(new Request(request.Token,1,1,0,true))=="stale","action reuse");
        var reverse=Get("end");
        Must(Send(new Request(reverse.Token,1,1,0,true))=="submitted" && Send(reverse)=="stale","card reuse");
        Must(hand.Model.plays==1 && end.clicks==1,"duplicate or wrong action");
        JsonElement noArrow,proof,follow,pileOne,priorFollow;
        {
            var history=cm.History;var enemy=board.node.Entity;
            Request Play()=>new(Get("end").Token,1,1,0,true);
            void Peer(bool busy){
                manager.IsRunning=busy;
                manager.CurrentlyRunningAction=busy?new MegaCrit.Sts2.Core.GameActions.PlayCardAction{Player=other}:null;
            }
            Request Delay(){
                var r=Play();Peer(true);Snapshot.Dispatch(r);
                Must(!r.Reply.Task.IsCompleted,"should hold only the original peer-busy request");return r;
            }
            var withdrawn=Delay();withdrawn.Withdraw("cancelled");Snapshot.Dispatch(null);Peer(false);
            Must(withdrawn.Reply.Task.Result=="cancelled"&&hand.Model.plays==1,"played after cancellation");
            var stopped=Delay();me.Energy++;Peer(false);Snapshot.Dispatch(null);
            Must(stopped.Reply.Task.Result=="stale"&&hand.Model.plays==1,"played with changed energy");
            Must(stopped.Reason=="resource","missing resource rejection");
            var damaged=Delay();enemy.CurrentHp--;Peer(false);Snapshot.Dispatch(null);
            Must(damaged.Reply.Task.Result=="stale"&&damaged.Reason=="recipient"&&hand.Model.plays==1,"target HP drift");
            var peerEnd=Get("end");Peer(true);Snapshot.Dispatch(peerEnd);
            Must(!peerEnd.Reply.Task.IsCompleted,"premature peer end");
            other.Creature.Block++;Peer(false);Snapshot.Dispatch(null);
            Must(peerEnd.Reply.Task.Result=="submitted"&&end.clicks==2,"peer end not released");end.clicks=1;
            var dead=Delay();enemy.IsHittable=false;Peer(false);Snapshot.Dispatch(null);
            Must(dead.Reply.Task.Result!="submitted"&&hand.Model.plays==1,"target lost while waiting");enemy.IsHittable=true;
            var obsolete=Delay();Read();Peer(false);Snapshot.Dispatch(null);
            Must(obsolete.Reply.Task.Result=="stale"&&hand.Model.plays==1,"new read supersedes wait");
            var pen=new MegaCrit.Sts2.Core.Models.Relics.PenNib{ShowCounter=true,DisplayAmount=8};me.Relics.Add(pen);
            var waiting=Delay();other.Creature.Block++;Snapshot.Dispatch(null);
            Must(!waiting.Reply.Task.IsCompleted,"early submission during peer action");
            manager.CurrentlyRunningAction=null;Snapshot.Dispatch(null);
            Must(!waiting.Reply.Task.IsCompleted,"queue gap discarded original held request");
            Peer(false);Snapshot.Dispatch(null);Snapshot.Dispatch(null);
            Must(waiting.Reply.Task.Result=="submitted"&&hand.Model.plays==2,"peer animation must release once");
            CardPlay Finish(Player player,bool auto=false,bool last=true)=>new(){Player=player,Card=hand.Model,
                Target=enemy,IsAutoPlay=auto,IsLastInSeries=last};
            pen.DisplayAmount=9;
            history.Add(new CardPlayStartedEntry{CardPlay=Finish(me)});
            history.Add(new CardPlayFinishedEntry{CardPlay=Finish(other)});
            history.Add(new CardPlayFinishedEntry{CardPlay=Finish(me,true)});
            history.Add(new CardPlayFinishedEntry{CardPlay=Finish(me,false,false)});
            JsonElement Proof()=>Read().GetProperty("fight").GetProperty("settlement");
            Must(Proof().GetProperty("serial").GetInt32()==0,"false play receipt");
            history.Add(new CardPlayFinishedEntry{CardPlay=Finish(me)});
            history.Add(new CardPlayFinishedEntry{CardPlay=Finish(me)});
            proof=Proof();
            Must(proof.GetProperty("serial").GetInt32()==1&&!Snapshot.WaitingForProof,"finish exactly once");
            hand.Model.Tags.Add(CardTag.Shoot);arrows.visible=true;me.AvailableArrowCount=1;
            var arrowPlay=Play();me.AvailableArrowCount=0;
            Must(Send(arrowPlay)=="stale"&&hand.Model.plays==2,"arrows changed during shot");
            noArrow=Read();
            Must(noArrow.GetProperty("fight").GetProperty("hand")[0].GetProperty("playable").GetBoolean(),"legality is distinct from ammunition");
            arrows.visible=false;
            Must(Read().GetProperty("fight").GetProperty("hand")[0].GetProperty("shotArrows").ValueKind==JsonValueKind.Null,"hidden arrows");
            hand.Model.Tags.Clear();
            var knock=new MegaCrit.Sts2.Core.Models.Powers.KnockdownPower{Owner=enemy,Applier=other.Creature,Amount=3,Type=PowerType.Debuff};
            history.Add(new PowerReceivedEntry{Amount=3,Applier=other.Creature,Power=knock});
            enemy.Powers.Add(knock);
            history.Add(new CardPlayStartedEntry{CardPlay=Finish(other)});
            history.Add(new CardPlayStartedEntry{CardPlay=Finish(me)});
            history.Add(new DamageReceivedEntry{WasTargetKilled=true,CardSource=hand.Model,Dealer=me.Creature,Receiver=enemy,UnblockedDamage=15,OverkillDamage=10,Props={attack=true}});
            history.Add(new DamageReceivedEntry{Dealer=me.Creature,Receiver=enemy,UnblockedDamage=5});
            history.Add(new DamageReceivedEntry{Dealer=other.Creature,Receiver=enemy,UnblockedDamage=4,Props={attack=true}});
            enemy.Powers.Remove(knock);
            board.node.bar.label.visible=false;
            history.Add(new DamageReceivedEntry{Dealer=me.Creature,Receiver=enemy,UnblockedDamage=999});
            board.node.bar.label.visible=true;
            history.Add(new DamageReceivedEntry{Dealer=enemy,Receiver=me.Creature,BlockedDamage=8});
            history.Add(new BlockGainedEntry{CardPlay=Finish(other),Receiver=me.Creature,Amount=13});
            history.Add(new PowerReceivedEntry{Amount=2,Applier=other.Creature,Power=new PowerModel{Owner=me.Creature,Type=PowerType.Buff}});
            history.Add(new PowerReceivedEntry{Amount=1,Applier=other.Creature,Power=new PowerModel{IsVisible=false,Owner=me.Creature,Type=PowerType.Buff}});
            me.Creature.SetHp(10);me.Creature.SetHp(16);
            Must(Read().GetProperty("recap").ValueKind==JsonValueKind.Null,"midfight summary");
            // One original request; a real local start, not the sight of a
            // grid alone, identifies the intermediate selection.
            priorFollow=Read();
            Must(Send(new Request(priorFollow.GetProperty("fight").GetProperty("ticket").GetString(),1,1,0,true))=="submitted","follow request");
            var pilePage=new NCombatPileCardSelectScreen();
            var option1=new NCardHolder();var option2=new NCardHolder();
            pilePage.children.AddRange(new Node[]{option1,option2});
            Top(pilePage,true);
            Must(Menu().GetProperty("followUp").ValueKind==JsonValueKind.Null,"unrelated overlay");
            history.Add(new CardPlayStartedEntry{CardPlay=Finish(me)});
            follow=Read();
            Must(follow.GetProperty("menu").GetProperty("followUp").GetProperty("instance").GetInt32()>0,"no active origin");
            pilePage.Multi(option1.Model);pileOne=Read();
            Must(Index(Menu(),"select",2)==0&&Index(Menu(),"select")==1,"pile toggle");
            history.Add(new CardPlayFinishedEntry{CardPlay=Finish(me)});
            Must(Menu().GetProperty("followUp").ValueKind==JsonValueKind.Null,"finished play claimed new page");
            Top(board);
            // A rendered rightmost marker changing is not an orb moving
            // in the queue. Both block and new slots still need evidence.
            ice.Owner=me;me.OrbQueue.Capacity=3;me.OrbQueue.Orbs.AddRange(new[]{spark,ice});
            board.children.Add(localOrbs);localOrbs.visible=true;
            var layout=Play();localOrbs.visible=false;
            Must(Send(layout)=="submitted","orb layout is not an input");
            history.Add(new CardPlayStartedEntry{CardPlay=Finish(me)});
            var fresh=new OrbModel{Owner=me};
            history.Add(new OrbChanneledEntry{Orb=fresh});
            history.Add(new BlockGainedEntry{Receiver=me.Creature,CardPlay=Finish(me),Amount=5});
            history.Add(new CardPlayFinishedEntry{CardPlay=Finish(me)});
            var late=Play();me.Creature.Block+=5;me.OrbQueue.Orbs.Add(fresh);
            Must(Send(late)=="submitted","verified delayed own effects");
            var driftBlock=Play();me.Creature.Block++;
            Must(Send(driftBlock)=="stale" && driftBlock.Reason=="block","uncredited block ignored");
            var shift=Play();me.OrbQueue.Orbs.Reverse();
            Must(Send(shift)=="stale" && shift.Reason=="orbs","different orb order");
            var power=Play();ice.EvokeVal++;
            Must(Send(power)=="stale" && power.Reason=="orbs","orb value drift");
            me.OrbQueue.Orbs.RemoveAt(2);
            var peerOrb=Play();me.OrbQueue.Orbs.Add(new OrbModel{Owner=me});
            Must(Send(peerOrb)=="stale" && peerOrb.Reason=="orbs","uncredited orb ignored");
            board.children.Remove(localOrbs);me.OrbQueue=new();
            cm.Ended.Add(me);
            var idle=Read().GetProperty("fight");
            Must(idle.GetProperty("waitingForTeam").GetBoolean()&&
                idle.GetProperty("pendingSeats").GetArrayLength()==1&&
                idle.GetProperty("pendingSeats")[0].GetInt32()==1,"only living unfinished peers");
            cm.Ended.Add(other);
            Must(Read().GetProperty("fight").GetProperty("pendingSeats").GetArrayLength()==0,"ready peer still pending");
            cm.Ended.Clear();
            var feral=new MegaCrit.Sts2.Core.Models.Powers.FeralPower{Owner=me.Creature,DisplayAmount=1};
            feral.Title.value="野性";me.Creature.Powers.Add(feral);
            var kunai=new MegaCrit.Sts2.Core.Models.Relics.Kunai{ShowCounter=true,DisplayAmount=2};
            me.Relics.Add(kunai);hand.Model.Type="Attack";hand.Model.Cost=0;
            var oldSerial=Proof().GetProperty("serial").GetInt32();
            Must(Send(Play())=="submitted","attack for native return");
            history.Add(new CardPlayFinishedEntry{CardPlay=Finish(me)});
            Must(Proof().GetProperty("serial").GetInt32()==oldSerial,"finished without matching start");
            history.Add(new CardPlayStartedEntry{CardPlay=Finish(me)});
            history.Add(new BlockGainedEntry{Receiver=me.Creature,Amount=2});
            me.Creature.Block+=2;feral.DisplayAmount=0;kunai.DisplayAmount=0;
            history.Add(new PowerReceivedEntry{Amount=1,Power=new MegaCrit.Sts2.Core.Models.Powers.DexterityPower{
                Type=PowerType.Buff,Owner=me.Creature}});
            history.Add(new CardPlayFinishedEntry{CardPlay=Finish(me)});
            var active=Proof();
            Must(active.GetProperty("serial").GetInt32()==oldSerial+1&&active.GetProperty("started").GetBoolean()&&
                active.GetProperty("feral").GetString()=="野性"&&active.GetProperty("isolated").GetBoolean()&&
                active.GetProperty("blockGain").GetInt32()==2&&active.GetProperty("buffs").GetArrayLength()==1,
                "same physical card in hand with isolated native proc receipts");
            history.Add(new BlockGainedEntry{Receiver=me.Creature,Amount=2});
            Must(!Proof().GetProperty("isolated").GetBoolean(),"unrelated late proc credited");
            me.Relics.Remove(kunai);me.Creature.Powers.Remove(feral);hand.Model.Type="Skill";hand.Model.Cost=1;
        }
        var expired=Get("end") with {Deadline=0};Must(Send(expired)=="expired","expired");
        end.fault=true;var fault=Get("end");Must(Send(fault)=="unknown" && Send(GetUnknown(fault))=="stale" && end.clicks==2,"unknown retried");
        static Request GetUnknown(Request r)=>new Request(r.Token,0,0,0,true,r.Option);
        end.fault=false;
        me.Cards.Clear();board.Ui.ActiveHolders.Clear();Use("end",end);
        var p=new P{Owner=me}; var jar=new PotionHolder{Model=p};
        me.slots.Add(null);me.slots.Add(p);game.Holders.Add(jar);
        var pots=Read();
        Stale("use",()=>p.IsQueued=true);p.IsQueued=false;
        Stale("use",()=>p.Owner=other);p.Owner=me;
        Must(Send(Get("use"))=="submitted" && p.uses==1 && p.selected==board.node.Entity,"enemy potion");
        p.TargetType="Self";
        Must(Send(Get("use"))=="submitted" && p.selected==me.Creature,"self potion");
        p.custom=false;Must(Index(Menu(),"use")==0,"custom disabled");p.custom=true;
        Stale("use",()=>RunManager.Instance.IsPotionUseLocked=true);RunManager.Instance.IsPotionUseLocked=false;
        p.throwRule=true;Must(Index(Menu(),"end")>0&&Index(Menu(),"discard")==0,"potion group isolated");p.throwRule=false;
        p.Usage=PotionUsage.Automatic;Must(Index(Menu(),"use")==0,"automatic potion");
        Stale("discard",()=>me.slots.Reverse());me.slots.Reverse();
        Must(manager.discards.Count==0&&jar.locks==0,"stale slot cannot discard");
        Must(Send(Get("discard"))=="submitted"&&jar.drops==0&&jar.locks==1,"not visual-only discard");
        Must(manager.discards.Single() is {Slot:1,Combat:true} action && action.Owner==me,"queue local slot");
        var deck=Snapshot.ReadDeck();game.Holders.Clear();cm.End(run.CurrentRoom);
        run.IsGameOver=true;
        var terminal=Read();
        Must(terminal.GetProperty("status").GetString()=="outside"&&terminal.TryGetProperty("recap",out _)&&
            !terminal.TryGetProperty("menu",out _),"terminal report must not grant a new turn");
        run.IsGameOver=false;
        var recap=Read().GetProperty("recap");
        var rows=recap.GetProperty("rows");
        Must(rows[0].GetProperty("knockdowns").GetInt32()==1&&rows[0].GetProperty("buffs").GetInt32()==1&&
            rows[0].GetProperty("blockGiven").GetInt32()==13&&rows[1].GetProperty("absorbed").GetInt32()==8&&
            rows[1].GetProperty("hpUp").GetInt32()==6&&rows[1].GetProperty("damage").GetInt32()==20,"battle attribution");
        run.Players.Reverse();Must(Read().GetProperty("recap").ValueKind==JsonValueKind.Null,"recap crossed seat");run.Players.Reverse();
        var map=NMapScreen.Instance;Top(map);map.IsOpen=true;
        var place=new NMapPoint();place.Point.coord=(1,2);
        var next=new NMapPoint{State=MapPointState.Untravelable};next.Point.coord=(2,3);next.Point.PointType="RestSite";
        var hidden=new NMapPoint{visible=false};hidden.Point.PointType="Boss";
        map.children.AddRange(new[]{place,next,hidden});place.Point.Children.Add(next.Point);place.Point.Children.Add(hidden.Point);
        var far=new NNormalMapPoint{State=MapPointState.Untravelable};far.Point.coord=(3,1);far.Point.PointType="Elite";
        far.Mark.parent=far;far.Mark.visible=false;
        map.children.Add(far);next.Point.Children.Add(far.Point);
        run.CurrentMapCoord=(1,2);
        var route=Read();
        var atlas=route.GetProperty("menu").GetProperty("atlas");
        Must(!atlas[2].GetProperty("marked").GetBoolean(),"invisible quest icon");
        far.Mark.visible=true;
        var markedRoute=Read();
        Must(markedRoute.GetProperty("menu").GetProperty("atlas")[2].GetProperty("marked").GetBoolean(),"visible distant quest icon");
        far.Mark.A=0;Must(!Menu().GetProperty("atlas")[2].GetProperty("marked").GetBoolean(),"transparent quest icon");
        Must(atlas.GetArrayLength()==3 && atlas[0].GetProperty("here").GetBoolean(),"atlas visible points");
        Must(atlas[0].GetProperty("to").GetArrayLength()==1 &&
             atlas[1].GetProperty("to")[0].GetString()=="3:1","atlas links");
        map.IsTravelEnabled=false;
        Must(Index(Menu(),"map")==0 && Menu().GetProperty("atlas").GetArrayLength()==3,"view only atlas");
        map.IsTravelEnabled=true;
        Stale("map",()=>far.Point.PointType="Shop");far.Point.PointType="Elite";
        Must(Index(Menu(),"map",2)==0,"unreachable map");
        Stale("map",()=>place.State=MapPointState.Traveled);place.State=MapPointState.Travelable;
        Stale("map",()=>manager.vote=new Vote{mapGenerationCount=2,coord=(1,2)});
        Stale("map",()=>map.IsDebugTravelEnabled=true);map.IsDebugTravelEnabled=false;
        Stale("map",()=>map.onScreen=false);map.onScreen=true;
        Use("map",place);Must(next.clicks+hidden.clicks==0,"foreign node");
        map.IsOpen=false;
        var reward=new NRewardsScreen();Top(reward,true);
        var take=new NRewardButton();take.Reward.Player=me;
        var foreign=new NRewardButton();foreign.Reward.Player=other;
        var skip=new NProceedButton{IsSkip=true};reward.children.AddRange(new Button[]{foreign,take,skip});
        var loot=Read();Must(Index(Menu(),"take",2)==0,"foreign reward");
        p.Usage=PotionUsage.CombatOnly;p.throwRule=true;game.Holders.Add(jar);
        Must(Index(Menu(),"take")>0&&Index(Menu(),"use")==0,"reward while holding combat potion");
        game.Holders.Clear();p.throwRule=false;
        Stale("take",()=>take.Reward.SuccessfullySelected=true);take.Reward.SuccessfullySelected=false;
        var savedHp=other.Creature.CurrentHp;
        other.Creature.CurrentHp=18;
        var chosen=Get("take");other.Creature.CurrentHp=20;
        Must(Send(chosen)=="submitted","unrelated teammate healing invalidated local reward");
        Stale("take",()=>other.Creature.CurrentHp=0);
        other.Creature.CurrentHp=savedHp;
        Stale("take",()=>me.Gold++);me.Gold--;
        Use("take",take);Use("skip",skip);
        var drafts=new NCardRewardSelectionScreen();Top(drafts,true);
        var c1=new NCardHolder();var c2=new NCardHolder();var c3=new NCardHolder();
        c1.Model.Title="甲牌";c2.Model.Title="乙牌";c3.Model.Title="丙牌";
        var alt=new NCardRewardAlternativeButton();alt.children.Add(new Label{Text="跳过"});
        drafts.children.AddRange(new Node[]{c1,c2,c3,alt});
        Stale("select",()=>c1.wired=false);c1.wired=true;
        Stale("select",()=>c1.Hitbox.IsEnabled=false);c1.Hitbox.IsEnabled=true;
        Stale("select",()=>c1.Model=new CardModel{Title="甲牌"});
        // New identity receives a new position, even if it has the same title.
        drafts=new NCardRewardSelectionScreen();Top(drafts,true);drafts.children.AddRange(new Node[]{c1,c2,c3,alt});
        Stale("select",()=>drafts.children.Reverse());
        Must(Send(Get("select",2))=="submitted" && c2.selected==1 && c1.selected+c3.selected+c1.presses+c2.presses+c3.presses==0 &&
            c1.Hitbox.clicks+c2.Hitbox.clicks+c3.Hitbox.clicks+alt.clicks==0,"reward must select holder, not hitbox");
        Use("alternative",alt);
        var picks=Read();
        JsonElement transformBefore,transformAfter;
        {
            var transform=new NDeckTransformSelectScreen();Top(transform,true);
            var pane=transform.preview=new Control{parent=transform};
            var faces=new MegaCrit.Sts2.Core.Nodes.Cards.NTransformPreview{parent=pane};
            var before=faces.before=new Control{parent=faces};
            var after=faces.after=new Control{parent=faces};
            var original=new NPreviewCardHolder{parent=before,Model=new CardModel{Title="打击"}};
            var carousel=new NPreviewCardHolder{parent=after,Model=new CardModel{Title="轮播甲"}};
            carousel.Hitbox.MouseFilter=Control.MouseFilterEnum.Ignore;
            var confirm=new NConfirmButton{parent=pane};
            transform.children.Add(pane);pane.children.AddRange(new Node[]{faces,confirm});
            faces.children.AddRange(new Node[]{before,after});
            before.children.Add(original);after.children.Add(carousel);
            transformBefore=Read();
            var choice=Get("confirm");
            carousel.Model=new CardModel{Title="轮播乙"};
            Must(Send(choice)=="submitted"&&confirm.clicks==1,"rotating example invalidated transform confirmation");
            Must(Send(new Request(choice.Token,0,0,0,true,choice.Option))=="stale"&&confirm.clicks==1,"one-shot transform confirmation");
            transformAfter=Read();
            string Info()=>string.Join(" ",Menu().GetProperty("info").EnumerateArray().Select(x=>x.GetString()));
            var fixedInfo=Info();
            Must(fixedInfo.Contains("打击")&&!fixedInfo.Contains("轮播乙"),"example shown as a guaranteed result");
            carousel.Model=new CardModel{Title="轮播丙"};
            Must(Info()==fixedInfo&&Index(Menu(),"select")==0,"carousel changed displayed decision");
            Stale("confirm",()=>original.Model=new CardModel{Title="打击"});
            Stale("confirm",()=>original.Model=new CardModel{Title="防御"});
            Stale("confirm",()=>original.visible=false);original.visible=true;
            Stale("confirm",()=>confirm.IsEnabled=false);confirm.IsEnabled=true;
            Stale("confirm",()=>pane.children[1]=new NConfirmButton{parent=pane});
            pane.children[1]=confirm;
            Stale("confirm",()=>after.children.Add(new NPreviewCardHolder{parent=after}));
            after.children.RemoveAt(1);
            Stale("confirm",()=>carousel.Hitbox.MouseFilter=Control.MouseFilterEnum.Stop);
            Must(Info().Contains("轮播丙"),"fixed replacement suppressed");
            Stale("confirm",()=>carousel.Model=new CardModel{Title="固定替换牌"});
            carousel.Hitbox.MouseFilter=Control.MouseFilterEnum.Ignore;
            Stale("confirm",()=>faces.after=null);
            Stale("confirm",()=>carousel.Model=new CardModel{Title="预览结构不明"});
            Must(confirm.clicks==1,"unexpected repeated transform click");
        }
        var page=new NChooseABundleSelectionScreen();Top(page,true);
        var bundle=new MegaCrit.Sts2.Core.Nodes.Cards.NCardBundle();
        page.children.Add(bundle);bundle.Bundle.Add(c1.Model);bundle.CardNodes.Add(c1);
        Must(Send(Get("select"))=="submitted"&&bundle.clicked==1,"bundle click");
        Stale("select",()=>c1.visible=false);
        Must(Index(Menu(),"select")==0,"hidden bundle preview");
        c1.visible=true;
        var two=new NRewardsScreen();Top(two,true);
        for(int j=0;j<2;j++)two.children.Add(new NRewardButton{Reward=new MegaCrit.Sts2.Core.Rewards.CardReward{Player=me}});
        Must(Send(Get("take",2))=="submitted","second group");
        Top(drafts,true);
        Must(Menu().GetProperty("choices").EnumerateArray().Any(c=>c.GetProperty("text").GetString().Contains("返回奖励列表")),"alternative returns");
        Top(two,true);
        Must(Menu().GetProperty("choices")[1].GetProperty("text").GetString().Contains("已查看"),"viewed group");
        var grid=new NDeckUpgradeSelectScreen();Top(grid,true);
        var ok=new NConfirmButton();grid.children.AddRange(new Node[]{c1,ok});
        Stale("confirm",()=>c1.IsShowingUpgradedCard=true);
        Must(Send(Get("select"))=="submitted" && c1.presses==1 && c1.Hitbox.clicks==0,"grid native select");
        Use("confirm",ok);
        var layer=grid.preview=new CanvasItem{parent=grid};grid.children.Add(layer);
        var accept=new NConfirmButton{parent=layer};layer.children.Add(new NCardHolder{parent=layer});layer.children.Add(accept);
        Must(Index(Menu(),"select")==0&&Index(Menu(),"confirm",2)==0,"no duplicate preview choices");
        Use("confirm",accept);
        var upgrade=new NDeckUpgradeSelectScreen();upgrade.Multi(2);Top(upgrade,true);
        var same1=new NCardHolder();var same2=new NCardHolder();
        upgrade.children.AddRange(new Node[]{same1,same2});
        var gridBefore=Read();
        var oldPick=Get("select");upgrade.Pick(same1.Model);
        Must(Send(oldPick)=="stale","selection changed under ticket");
        var gridOne=Read();
        Must(Index(Menu(),"select",2)==0,"selected card must not toggle off");
        var sameScreen=Get("select");
        other.Creature.CurrentHp++;
        Must(Send(sameScreen)=="submitted"&&same2.presses==1,"unrelated live recovery changed local grid");
        upgrade.Pick(same2.Model);
        upgrade.preview=new CanvasItem{parent=upgrade};upgrade.children.Add(upgrade.preview);
        var ok2=new NConfirmButton{parent=upgrade.preview};upgrade.preview.children.Add(ok2);
        var gridTwo=Read();
        Must(Index(Menu(),"select")==0&&Index(Menu(),"confirm")==1,"confirm is distinct");
        Use("confirm",ok2);
        var multi=new NDeckCardSelectScreen();Top(multi,true);
        var simple=new NSimpleCardSelectScreen();Top(simple,true);
        var cheese1=new NCardHolder();var cheese2=new NCardHolder();
        simple.children.AddRange(new Node[]{cheese1,cheese2});
        var cheeseBefore=Read();
        var cheesePick=Get("select");
        Must(Send(cheesePick)=="submitted"&&cheese1.presses==1,"simple choose one");
        simple.Pick(cheese1.Model);simple.children.Reverse();
        var cheeseOne=Read();Must(Index(Menu(),"select",2)==0,"simple duplicates");
        simple.Pick(cheese2.Model);var confirmSimple=new NConfirmButton();simple.children.Add(confirmSimple);
        var cheeseTwo=Read();Must(Index(Menu(),"select")==0&&Index(Menu(),"confirm")==1,"simple ready");
        var enchant=new NDeckEnchantSelectScreen();Top(enchant,true);
        enchant.children.AddRange(new Node[]{cheese1,cheese2});
        var enchantFirst=Read();
        enchant.Pick(cheese1.Model);cheese1.Bound=cheese1.Model;
        cheese1.Model=new CardModel{CloneOf=cheese1.Bound,IsEnchantmentPreview=true};
        var enchanted=Read();
        Must(Index(enchanted.GetProperty("menu"),"select",2)==0&&
            enchanted.GetProperty("menu").GetProperty("choices")[0].GetProperty("pickId").GetInt32()==2,"preview toggle");
        enchant.Pick(new CardModel());
        Must(Index(Menu(),"select")==0&&Index(Menu(),"confirm")==0,"unseen multi choice");
        Top(multi,true);
        var panel=multi.preview=new CanvasItem{parent=multi,visible=false};
        var under=new NConfirmButton();var cancel=new NBackButton{parent=panel};
        var apply=new NConfirmButton{parent=panel};
        multi.children.AddRange(new Node[]{c1,c2,under,new NBackButton(),panel});
        panel.children.AddRange(new Node[]{new NCardHolder{parent=panel},new NCardHolder{parent=panel},apply,cancel});
        Stale("select",()=>c1.CardHighlight.Material.width=1);
        Must(Menu().GetProperty("choices").EnumerateArray().Count(row=>row.GetProperty("text").GetString().StartsWith("〔高亮〕"))==1,
            "only visible outline, not every visible node");
        Stale("select",()=>panel.visible=true);
        var shown=Menu();
        Must(Index(shown,"select")==0&&Index(shown,"confirm",2)==0&&Index(shown,"back",2)==0&&
            shown.GetProperty("info").EnumerateArray().Count(row=>row.GetString().StartsWith("预览（不可点）"))==2,"double removal preview");
        Use("confirm",apply);Use("back",cancel);Must(under.clicks==0,"no click through preview");
        var merchant=game.MerchantRoom=new NMerchantRoom();Top(merchant);
        Stale("shop",()=>merchant.MerchantButton.IsEnabled=false);merchant.MerchantButton.IsEnabled=true;
        Use("shop",merchant.MerchantButton);var inv=merchant.Inventory;inv.IsOpen=true;Top(inv);
        var stock=new Slot{Entry=new MerchantCardEntry{Player=me}};
        var remove=new Slot{Entry=new MerchantCardRemovalEntry{Player=me}};
        var locked=new Slot{Entry=new MerchantPotionEntry{Player=other}};
        inv.slots.AddRange(new[]{stock,remove,locked});
        var close=new NBackButton();inv.children.Add(close);
        var shop=Read();Must(Index(Menu(),"buy",2)==0,"other shop");
        Stale("buy",()=>stock.Entry.Cost++);Stale("buy",()=>stock.Entry=new MerchantCardEntry{Player=me,Cost=51});
        Stale("buy",()=>me.Gold=1);me.Gold=87;
        Must(Send(Get("buy"))=="submitted" && stock.purchases==1 && remove.purchases==0,"shop buy");
        Must(Send(Get("remove"))=="submitted" && remove.purchases==1 && stock.Hitbox.clicks+remove.Hitbox.clicks==0,"shop remove");
        Use("back",close);
        var fire=game.RestSiteRoom=new NRestSiteRoom();Top(fire);
        var rest=new NRestSiteButton();fire.children.Add(rest);
        Stale("rest",()=>rest.Option.IsEnabled=false);rest.Option.IsEnabled=true;
        Use("rest",rest);
        rest.Option=new MegaCrit.Sts2.Core.Entities.RestSite.MendRestSiteOption();
        rest.afterClick=()=>NTargetManager.Instance.IsInSelection=true;
        Use("rest",rest);
        Must(Send(Get("back"))=="submitted"&&!NTargetManager.Instance.IsInSelection,"cancel mend");
        Use("rest",rest);
        fire.visitor=new NRestSiteRoom.Visitor{Player=other};
        Must(Send(Get("rest"))=="submitted"&&NTargetManager.Instance.hovered==fire.visitor&&!NTargetManager.Instance.IsInSelection,"mend teammate");
        Use("rest",rest);Stale("rest",()=>fire.visitor=new NRestSiteRoom.Visitor{Player=other});
        Stale("back",()=>NTargetManager.Instance.LastTargetingFinishedFrame++);
        Must(NTargetManager.Instance.IsInSelection,"foreign selection");
        NTargetManager.Instance.CancelTargeting();
        var evt=game.EventRoom=new NEventRoom();Top(evt);
        var b=new EventButton();b.Event.IsShared=true;evt.OptionButtons.Add(b);
        Stale("event",()=>b.Option.IsLocked=true);b.Option.IsLocked=false;
        Stale("event",()=>b.Event.Description.value="新的事件");
        var story=Read();Use("event",b);
        JsonElement sphereBig,sphereSmall,sphereNext,sphereDone;
        {
            var sphere=new NCrystalSphereScreen();Top(sphere,true);
            var fog=sphere.Slot("Cells",new Control());
            var art=sphere.Slot("Items",new Control());
            art.children.Add(new Label{Text="不能读的雾下物品"});
            var left=sphere.Slot("DivinationsLeft",new Label{Text="剩余占卜：3"});
            var done=sphere.Slot("ProceedButton",new NProceedButton{IsEnabled=false,visible=false});
            var big=sphere.Slot("BigDivinationButton",new NDivinationButton());
            var small=sphere.Slot("SmallDivinationButton",new NDivinationButton());
            big.outline=new Control{parent=big};small.outline=new Control{parent=small,visible=false};
            void Mode(bool large){big.outline.visible=large;small.outline.visible=!large;}
            small.afterClick=()=>Mode(false);big.afterClick=()=>Mode(true);
            var cells=new NCrystalSphereCell[11,11];
            // Game creates a transparent hover layer in column-major order.
            for(int x=0;x<11;++x)for(int y=0;y<11;++y){
                var tile=cells[x,y]=new NCrystalSphereCell{parent=fog,A=0,Entity={X=x,Y=y}};
                fog.children.Add(tile);
                if(x==0&&y==0)tile.Reveal();
            }
            var target=cells[6,3];
            sphereBig=Read();
            Must(Index(Menu(),"event",121)>0,"no crystal sphere grid");
            Request Pick(){
                var v=Menu();int index=0;
                foreach(var r in v.GetProperty("choices").EnumerateArray()){
                    index++;
                    if(r.GetProperty("text").GetString()=="占卜格 行4列7")
                        return new Request(v.GetProperty("ticket").GetString(),0,0,0,true,index);
                }
                throw new Exception("missing crystal sphere target");
            }
            void Reject(Action change){var q=Pick();change();Must(Send(q)=="stale","stale sphere input");}
            Reject(()=>Mode(false));Mode(true);
            Reject(()=>left.Text="剩余占卜：2");left.Text="剩余占卜：3";
            Reject(()=>target.Reveal());target.Entity.IsHidden=true;target.MouseFilter=Control.MouseFilterEnum.Stop;
            Reject(()=>target.IsEnabled=false);target.IsEnabled=true;
            Reject(()=>target.released=false);target.released=true;
            Reject(()=>target.Entity=new(){X=6,Y=3});
            Reject(()=>target.Entity.X=7);target.Entity.X=6;
            Reject(()=>art.visible=false);art.visible=true;
            Reject(()=>left.Text="剩余占卜：？");
            Must(Index(Menu(),"event")==0,"charges unclear");left.Text="剩余占卜：3";
            Reject(()=>small.outline.visible=true);
            Must(Index(Menu(),"event",3)==0,"ambiguous mode may not spend a charge");Mode(true);
            Reject(()=>done.visible=done.IsEnabled=true);
            Must(Index(Menu(),"proceed")==0,"premature proceed");done.visible=done.IsEnabled=false;
            Reject(()=>root.top=evt);Top(sphere,true);
            Reject(()=>NModalContainer.Instance.OpenModal=new object());NModalContainer.Instance.OpenModal=null;
            Reject(()=>fog.children.Remove(target));fog.children.Add(target);
            Must(fog.children.Cast<NCrystalSphereCell>().All(c=>c.clicks==0),"spent a divination on stale input");
            Use("event",small);
            sphereSmall=Read();
            Must(Index(Menu(),"proceed")==0&&target.clicks==0,"switch must not scry");
            target.afterClick=()=>{target.Reveal();left.Text="剩余占卜：2";};
            var pick=Pick();
            Must(Send(pick)=="submitted"&&target.clicks==1,"wrong scry cell");
            Must(Send(new Request(pick.Token,0,0,0,true,pick.Option))=="stale","scry replay");
            sphereNext=Read();
            Must(Index(Menu(),"event",121)==0&&fog.children.Cast<NCrystalSphereCell>().Sum(t=>t.clicks)==1,"repeat scry");
            Use("event",big);
            left.Text="剩余占卜：0";
            Must(Menu().GetProperty("choices").GetArrayLength()==0,"no charges");
            done.visible=done.IsEnabled=true;
            left.visible=small.visible=big.visible=false;
            sphereDone=Read();
            Must(Index(Menu(),"event")==0,"scry after finish");
            Use("proceed",done);
            Must(b.clicks==1,"replayed payment");
        }
        var chest=game.TreasureRoom=new NTreasureRoom();Top(chest);
        var box=new NTreasureButton();var relic=new NTreasureRoomRelicHolder();chest.children.AddRange(new Button[]{box,relic});
        Use("chest",box);Use("relic",relic);
        manager.CurrentRelics.Add(relic.Model);
        relic.VoteContainer.Players.AddRange(run.Players);manager.picks[other]=0;
        string Caption(){var m=Menu();return m.GetProperty("choices")[Index(m,"relic")-1].GetProperty("text").GetString();}
        Must(Caption().Contains("已投：1号位"),"visible vote");
        Stale("relic",()=>manager.picks[me]=0);
        Must(Caption().Contains("已投：1号位、2号位"),"contested relic");
        relic.VoteContainer.visible=false;
        Must(Caption().Contains("投票未核见"),"hidden votes");
        var unknown=new CanvasItem();unknown.children.Add(new NProceedButton());Top(unknown,true);
        Must(Menu().GetProperty("choices").GetArrayLength()==0,"unknown overlay");
        Snapshot.PlayerOn=false;
        return JsonSerializer.Serialize(new {ready,pots,deck,route,loot,picks,transformBefore,transformAfter,shop,story,
            sphereBig,sphereSmall,sphereNext,sphereDone,noArrow,proof,recap,terminal,gridBefore,gridOne,gridTwo,
            priorFollow,follow,pileOne,markedRoute,cheeseBefore,cheeseOne,cheeseTwo,enchantFirst,enchanted},Json);
    }
}
}
