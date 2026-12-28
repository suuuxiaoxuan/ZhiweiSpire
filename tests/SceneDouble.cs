// Data-only doubles to exercise our C# projection and the actual JSON boundary.
// No game assembly, game logic, real player, files, sockets or engine instance.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;

namespace MegaCrit.Sts2.Core.Models.Monsters{ public class Osty{} }
namespace Godot {
    public class TextureRect:CanvasItem {public object Texture=new();}
    public enum MouseButton{Left}
    public class InputEventMouseButton{public MouseButton ButtonIndex;public bool Pressed;}
    public class Node {
        public List<Node> children = new();
        public List<Node> GetChildren() => children;
        public Node parent;
        public Node GetParent() => parent;
        public bool IsAncestorOf(Node child){
            for(var n=child.parent;n!=null;n=n.parent) if(n==this)return true;
            return false;
        }
        public virtual T GetNodeOrNull<T>(string path) where T:Node => null;
    }
    public class CanvasItem:Node {
        public bool visible = true;
        public bool IsVisibleInTree()=>visible;
        public CanvasItem SelfModulate=>this;
        public CanvasItem Modulate=>this;
        public float A=1;
    }
    public class GodotObject {public static bool IsInstanceValid(object o)=>o!=null;}
    public class GD { public static void PrintErr(string s)=>throw new Exception(s); }
    public class Callable {public static Callable From(Action a)=>new(); public void CallDeferred()=>throw new Exception();}
    public enum Error {Ok,Failed}
    public class OS {public static string GetExecutablePath()=>"";public static string[] GetCmdlineArgs()=>Array.Empty<string>();public static string[] GetCmdlineUserArgs()=>Array.Empty<string>();}
    public class Engine {public static object GetMainLoop()=>new SceneTree();}
    public class FakeBox {
        public float X=200;
        public FakeBox GetGlobalRect()=>this;
        public FakeBox GetCenter()=>this;
        public FakeBox Size=>new(){X=width};
        public float width=40;
    }
    public class SceneTree {
        public static class SignalName {public const int ProcessFrame=1;}
        public Error Connect(int id,Callable c)=>throw new Exception();
        public Action TreeExiting;
        public SceneTree Root=>this;public void AddChild(Node n){}
    }
}
namespace MegaCrit.Sts2.Core.Modding {public class ModInitializerAttribute:Attribute{public ModInitializerAttribute(string s){}}}
namespace MegaCrit.Sts2.Core.Localization {public class LocManager {public static LocManager Instance=new();public string Language=>"zhs";}}
namespace MegaCrit.Sts2.Core.Nodes {public partial class NRun {public static NRun Instance=new();}}
namespace MegaCrit.Sts2.Core.Nodes.Orbs {
    public class NOrbManager:CanvasItem{public bool IsLocal=true;}
    public class NOrb:CanvasItem{public OrbModel Model;public Vector2 GlobalPosition; }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.CardSelection {public partial class NCardRewardSelectionScreen:CanvasItem{}}
namespace MegaCrit.Sts2.Core.Nodes.Screens.Map {public partial class NMapScreen:CanvasItem {public static NMapScreen Instance=new(); public bool IsOpen;}}
namespace MegaCrit.Sts2.Core.Nodes.Screens.Overlays {public class NOverlayStack {public static NOverlayStack Instance=new();public object overlay; public object Peek()=>overlay;}}
namespace MegaCrit.Sts2.Core.Entities.UI {public enum ModelVisibility {Visible,Locked}}
namespace MegaCrit.Sts2.Core.Multiplayer.Game {
    public enum NetGameType {Client,Host,Singleplayer}
    public class Network:INetGameService {}
}
namespace MegaCrit.Sts2.Core.Context {
    public class LocalContext {
        public static Player GetMe(RunState r)=>r.Players.FirstOrDefault(IsMe);
        public static Player GetMe(CombatState b)=>GetMe(b.RunState);
        public static bool IsMe(Player p)=>p!=null&&p.NetId==2;
        public static bool IsMine(CardModel c)=>c.mine;
    }
}
namespace MegaCrit.Sts2.Core.HoverTips {
    public interface IHoverTip {PowerModel CanonicalModel{get;} string Id{get;}}
    public struct HoverTip:IHoverTip {
        public PowerModel CanonicalModel {get;set;}
        public string Id=>"SYNTHETIC";public string Description,Title;
    }
    public class HoverTipFactory {public static IHoverTip FromKeyword(CardKeyword k)=>throw new Exception();}
}
namespace MegaCrit.Sts2.Core.Entities.Cards {
    public enum CardTag {Shoot}
    public enum CardKeyword {None}
    public enum PileType {Hand,None}
    public class CardModel {
        public string Title="合成手牌",Type="Skill",TargetType="AnyEnemy";
        public CardModel CloneOf;
        public bool IsEnchantmentPreview;
        public bool mine=true,HasStarCostX,CostsX;
        public int CurrentStarCost=-1;
        public CardModel EnergyCost=>this;
        public int Cost=1,plays;
        public bool play=true, aiming=true, accepted=true, fault;
        public Creature playedOn;
        public int GetAmountToSpend()=>Cost;
        public bool targetValid=true;
        public bool IsValidTarget(Creature c)=>targetValid;
        public bool CanPlayTargeting(Creature c)=>aiming;
        public bool TryManualPlay(Creature c) {
            plays++;
            playedOn=c;
            if(fault)throw new InvalidOperationException();
            return accepted;
        }
        public int GetStarCostWithModifiers()=>0;
        public bool CanPlay()=>play;
        public string GetDescriptionForPile(PileType p)=>"施加易伤";
        public List<IHoverTip> HoverTips=new();
        public List<CardKeyword> Keywords=new();
        public List<CardTag> Tags=new();
        public CardModel Model=>this;
    }
}
namespace MegaCrit.Sts2.Core.Models {
    public class Text {public string value; public string GetFormattedText()=>value;}
    public class OrbQueue {public int Capacity; public List<OrbModel> Orbs=new();}
    public class OrbModel {public Text Title=new(){value="雷"}; public decimal PassiveVal=3,EvokeVal=8;public Player Owner;}
    public class PowerModel {
        public Creature Applier;
        public MegaCrit.Sts2.Core.Entities.Powers.PowerType Type;
        public Creature Owner;
        public string Id=>"SYNTHETIC"; public bool IsVisible=true;
        public Text Title=new(){value="易伤"},SmartDescription=new(){value="本次 2"},DynamicDescription=new();
        public int DisplayAmount=2;public bool ShowCounter;
        public HoverTip GetDumbHoverTip(int? n)=>new(){CanonicalModel=this,Title=Title.value,Description="规则说明（测试）"};
        public List<IHoverTip> HoverTips=new(),HoverTipsExcludingRelic=new(),ExtraHoverTips=new();
    }
}
namespace MegaCrit.Sts2.Core.MonsterMoves.Intents {
    public enum IntentType {Hidden,Unknown,Attack}
    public class Intent {
        public IntentType IntentType=IntentType.Attack;
        public HoverTip GetHoverTip(object v,Creature c)=>new(){Title="攻击",Description="意图明文"};
        public Text GetIntentLabel(object v,Creature c)=>new(){value="7"};
    }
}
namespace MegaCrit.Sts2.Core.Entities.Creatures {
    public enum HpDisplay{Normal,InfiniteWithNumbers,InfiniteWithoutNumbers}
    public class Creature {
        public event Action<int,int> CurrentHpChanged;
        public void SetHp(int hp){var old=CurrentHp;CurrentHp=hp;CurrentHpChanged?.Invoke(old,hp);}
        public bool IsHittable=true,IsAlive=true,ShouldAlwaysShowStarCounter;
        public HpDisplay HpDisplay;
        public int CurrentHp=31,MaxHp=40,Block;
        public Player PetOwner;public Creature Monster=>this;
        public List<PowerModel> Powers=new();
        public Text Title=new(){value="合成角色"};
        public List<Intent> Intents=new(){new Intent()};
        public bool AllowIntent=true;
        public Creature NextMove=>AllowIntent?this:throw new Exception("hidden intent touched");
    }
}
namespace MegaCrit.Sts2.Core.Entities.Players {
    public partial class Player {
        public ulong NetId;public int Gold;
        public Creature Character=new(),Creature=new();
        public List<PowerModel> Potions=new(),Relics=new();
        public Creature pet;public Creature GetPet<T>()=>pet;public Player local;
        public int AvailableArrowCount;
        public OrbQueue OrbQueue=new();
        public Player PlayerCombatState=>local??throw new Exception("remote hand touched");
        public PlayerTurnPhase Phase=PlayerTurnPhase.Play;
        public int Energy=2,MaxEnergy=3,Stars;
        public Player Hand=>this; public Player DrawPile=>this; public Player DiscardPile=>this; public Player ExhaustPile=>this;
        public List<CardModel> Cards=new();
    }
}
namespace MegaCrit.Sts2.Core.Entities.Powers {public enum PowerType{Buff,Debuff}}
namespace MegaCrit.Sts2.Core.Models.Relics { public class PenNib:PowerModel{} public class Kunai:PowerModel{} }
namespace MegaCrit.Sts2.Core.Models.Powers {
    public class KnockdownPower:PowerModel{public int Amount;}
    public class FeralPower:PowerModel{} public class DexterityPower:PowerModel{} public class StrengthPower:PowerModel{}
}
namespace MegaCrit.Sts2.Core.ValueProps {public class ValueProp {public bool attack;public bool IsPoweredAttack()=>attack;}}
namespace MegaCrit.Sts2.Core.Combat.History {
    public class CombatHistoryEntry{}
    public class CombatHistory {
        public event Action Changed;
        public List<CombatHistoryEntry> Entries=new();
        public void Add(CombatHistoryEntry entry){Entries.Add(entry);Changed?.Invoke();}
    }
}
namespace MegaCrit.Sts2.Core.Combat.History.Entries {
    public class CardPlay { public bool IsAutoPlay,IsLastInSeries=true;public CardModel Card;public Player Player;public Creature Target; }
    public class CardPlayStartedEntry:CombatHistoryEntry {public CardPlay CardPlay;}
    public class CardPlayFinishedEntry:CombatHistoryEntry {public CardPlay CardPlay;}
    public class OrbChanneledEntry:CombatHistoryEntry {public OrbModel Orb;}
    public class DamageReceivedEntry:CombatHistoryEntry {
        public MegaCrit.Sts2.Core.ValueProps.ValueProp Props=new();
        public Creature Dealer,Receiver;
        public CardModel CardSource;public bool WasTargetKilled;
        public DamageReceivedEntry Result=>this;public int BlockedDamage,UnblockedDamage,OverkillDamage;
    }
    public class BlockGainedEntry:CombatHistoryEntry {public int Amount;public CardPlay CardPlay;public Creature Receiver;}
    public class PowerReceivedEntry:CombatHistoryEntry {public decimal Amount;public PowerModel Power;public Creature Applier;}
}
namespace MegaCrit.Sts2.Core.Combat {
    public enum CombatSide{Player,Enemy}
    public enum PlayerTurnPhase{Play}
    public class CombatState {
        public RunState RunState;
        public CombatSide CurrentSide=CombatSide.Player;
        public int RoundNumber=1;
        public List<Creature> Enemies=new(),PlayerCreatures=new();
        public List<Creature> HittableEnemies=>Enemies;
    }
    public class CombatManager {
        public History.CombatHistory History=new();
        public event Action<MegaCrit.Sts2.Core.Rooms.CombatRoom> CombatEnded;
        public void End(MegaCrit.Sts2.Core.Rooms.CombatRoom room){IsInProgress=false;CombatEnded?.Invoke(room);}
        public static CombatManager Instance=new();
        public CombatState battle;
        public bool IsInProgress=true,IsStarting,IsOverOrEnding,EndingPlayerTurnPhaseOne,EndingPlayerTurnPhaseTwo,IsEnemyTurnStarted,IsPaused,PlayerActionsDisabled;
        public CombatState DebugOnlyGetState()=>battle;
        public bool IsPartOfPlayerTurn(Player who)=>true;
        public bool IsExecutingCardOrPotionEffect(Player who)=>false;
        public HashSet<Player> Ended=new();
        public bool IsPlayerReadyToEndTurn(Player p)=>Ended.Contains(p);
    }
}
namespace MegaCrit.Sts2.Core.Rooms {public class CombatRoom{public CombatState CombatState;public string RoomType="Monster";}}
namespace MegaCrit.Sts2.Core.GameActions {public class PlayCardAction{public Player Player;}}
namespace MegaCrit.Sts2.Core.Runs {
    public class RunState{public List<Player> Players=new();public int CurrentActIndex,TotalFloor=3;public CombatRoom CurrentRoom;public bool IsGameOver;public (int row,int col)? CurrentMapCoord;}
    public partial class RunManager {
        public bool IsPotionUseLocked;
        public RunManager ActionExecutor=>this;
        public bool IsRunning,IsPaused;
        public object CurrentlyRunningAction;
        public static RunManager Instance=new();public Network NetService=new();public RunState run=new();public RunState DebugOnlyGetState()=>run;}
}
namespace MegaCrit.Sts2.Core.Nodes.Cards.Holders {
    public partial class NCardHolder:CanvasItem {public NCardHolder CardNode=>this;public CardModel Model=new();public ModelVisibility Visibility=ModelVisibility.Visible;}
}
namespace MegaCrit.Sts2.Core.Nodes.Combat {
    public class NIntent:CanvasItem{}
    public class NTargetManager {
        public Node hovered; public bool AllowedToTargetNode(Node x)=>x!=null;
        public void OnNodeHovered(Node x){hovered=x;}
        public void _Input(InputEventMouseButton e){if(hovered!=null&&!e.Pressed)CancelTargeting();}public static NTargetManager Instance=new();public bool IsInSelection;public long LastTargetingFinishedFrame;public void CancelTargeting(){IsInSelection=false;LastTargetingFinishedFrame++;}}
    public class NHealthBar:CanvasItem {
        public CanvasItem HpBarContainer=new(), label=new();
        public NHealthBar(){HpBarContainer.parent=this;label.parent=HpBarContainer;}
        public override T GetNodeOrNull<T>(string path) => path=="%HpLabel"?label as T:null;
    }
    public class NCreatureStateDisplay:CanvasItem {
        public NHealthBar bar=new();
        public NCreatureStateDisplay(){bar.parent=this;}
        public override T GetNodeOrNull<T>(string path) => path=="%HealthBar"?bar as T:null;
    }
    public class NCreature:CanvasItem {
        public FakeBox Hitbox=new();public Creature Entity=new();public CanvasItem IntentContainer=new();
        public NCreatureStateDisplay display=new();
        public NHealthBar bar {get=>display.bar; set=>display.bar=value;}
        public NCreature(){display.parent=this;}
        public override T GetNodeOrNull<T>(string path) => path=="%HealthBar"?display as T:null;
    }
    public class NCombatUi:CanvasItem {
        public MegaCrit.Sts2.Core.Nodes.GodotExtensions.NClickableControl EndTurnButton=new();
        public static bool IsDebugHidingIntent,IsDebugHidingHpBar;
        public NCombatUi Hand=>this; public bool IsInCardSelection,InCardPlay;
        public List<NCardHolder> ActiveHolders=new();
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Rooms {
    public class NCombatRoom:CanvasItem {
        public static NCombatRoom Instance=new(); public NCombatUi Ui=new();
        public NCreature node=new();
        public Dictionary<Creature,NCreature> extra=new();
        public NCreature GetCreatureNode(Creature c)=>extra.GetValueOrDefault(c,node);
    }
}
namespace MegaCrit.Sts2.Core.Nodes.CommonUi {
    public class NModalContainer {public static NModalContainer Instance=new();public object OpenModal;}
}
namespace ZhiweiSpire {
    internal sealed class ConfirmUi {
        public static Action<bool> respond;
        public static string shown;
        public void Show(string text,Action<bool> decide){shown=text;respond=decide;}
        public void Close(){respond=null;}
    }
    public static class Scenes {
        static List<object> frames=new();
        static void Read()=>frames.Add(Snapshot.Read());
        public static string Check() {
            var manager=RunManager.Instance;
            var run=manager.run;
            var me=new Player {NetId=2};
            me.local=me;
            var other=new Player {NetId=1};
            run.Players.AddRange(new[]{other,me});
            var battle=CombatManager.Instance.battle=new CombatState{RunState=run};
            run.CurrentRoom=new CombatRoom{CombatState=battle};
            var board=NCombatRoom.Instance;
            var helper=new NCreature();me.pet=helper.Entity;me.pet.PetOwner=me;
            board.extra[me.pet]=helper;
            var foe=board.node.Entity;
            foe.Powers.Add(new PowerModel());
            foe.Powers.Add(new PowerModel{IsVisible=false,Title=new Text{value="不可见状态"}});
            battle.Enemies.Add(foe);
            board.node.IntentContainer.children.Add(new NIntent());
            var mine=new NCardHolder(); var locked=new NCardHolder {Visibility=ModelVisibility.Locked};
            locked.Model.Title="未揭示卡牌";
            var foreign=new NCardHolder();
            foreign.Model.Title="他人手牌";
            foreign.Model.mine=false;
            mine.Model.HoverTips.Add(foe.Powers[0].GetDumbHoverTip(null));
            board.Ui.ActiveHolders.AddRange(new[]{mine,locked,foreign});
            me.Cards.AddRange(new[]{mine.Model,locked.Model});
            Read();
            helper.visible=false;
            board.node.IntentContainer.visible=false;foe.AllowIntent=false;
            foe.HpDisplay=HpDisplay.InfiniteWithoutNumbers;
            Read();
            board.node.IntentContainer.visible=true;foe.AllowIntent=true;foe.Intents[0].IntentType=IntentType.Hidden;Read();
            other.NetId=2;Read();other.NetId=1;
            me.NetId=3;Read();me.NetId=2;
            manager.NetService.IsConnected=false;Read();manager.NetService.IsConnected=true;
            manager.NetService.NetId=1;Read();manager.NetService.NetId=2;
            board.node.visible=false;Read();
            var reward=new MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCardRewardSelectionScreen();
            MegaCrit.Sts2.Core.Nodes.Screens.Overlays.NOverlayStack.Instance.overlay=reward;
            reward.children.Add(new NCardHolder {Model=new CardModel{Title="可见奖励"}});
            reward.children.Add(locked);
            Read();
            MegaCrit.Sts2.Core.Nodes.Screens.Overlays.NOverlayStack.Instance.overlay=null;
            board.node.visible=true;foe.HpDisplay=HpDisplay.Normal;
            foe.CurrentHp=421;foe.MaxHp=456;foe.Block=37;
            var bar=board.node.bar;
            NCombatUi.IsDebugHidingHpBar=true;Read();NCombatUi.IsDebugHidingHpBar=false;
            bar.visible=false;Read();bar.visible=true;
            bar.HpBarContainer.visible=false;Read();bar.HpBarContainer.visible=true;
            bar.label.A=0;Read();bar.label.A=1;
            board.node.bar=null;Read();board.node.bar=bar;
            board.node.bar=new NCreature().bar;Read();board.node.bar=bar;
            var label=bar.label;bar.label=null;Read();
            bar.label=new NCreature().bar.label;Read();bar.label=label;
            me.Character.Title.value="Claude大小姐";other.Character.Title.value="Claude大小姐";
            Read();
            return JsonSerializer.Serialize(frames,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase});
        }
    }
}
