#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Events.Custom.CrystalSphere;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Nodes.TreasureRooms;
using MegaCrit.Sts2.Core.Runs;

namespace ZhiweiSpire;

internal static partial class Snapshot
{
    // Only descend through the currently exposed screen. No arbitrary input,
    // UI path, debug travel, saved outcomes or network commands on the wire.
    private static IEnumerable<T> Visible<T>(Node root) where T:Node
    {
        if (root is CanvasItem canvas && !Shown(canvas)) yield break;
        if (root is T control) { yield return control; yield break; }
        foreach (Node child in root.GetChildren())
            foreach (var found in Visible<T>(child)) yield return found;
    }
    private static string Caption(Node root)
    {
        IEnumerable<string> Read(Node node)
        {
            if (node is NCardHolder || node is CanvasItem c && !Shown(c)) yield break;
            if (node is Label label) { yield return label.Text; yield break; }
            if (node is RichTextLabel rich) { yield return rich.GetParsedText(); yield break; }
            foreach (Node child in node.GetChildren())
                foreach (var text in Read(child)) yield return text;
        }
        return string.Join(" · ",Read(root).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct().Take(6));
    }

    private static bool Enabled(NClickableControl? control) =>
        control!=null && Shown(control) && control.IsEnabled;
    private static void Button(Menu m,NClickableControl? button,object model,string kind,string text,Tip[]? tips=null)
    {
        if(button==null || !Enabled(button) || string.IsNullOrWhiteSpace(text))return;
        m.Add(kind,text,button,model,()=>button.ForceClick(),tips);
    }
    // A card and a shop slot are NOT their hitboxes. ForceClick emits only
    // Released. Send the native select action to that specific front control,
    // letting it check clickability and perform its own selection. No global
    // input, alternate action, direct model mutation or fallback click.
    private static void SelectControl(Action<InputEvent> receive)
    {
        using var press=new InputEventAction{Action=MegaInput.select,Pressed=true,Strength=1f};
        if(!press.IsActionPressed(MegaInput.select))throw new InvalidOperationException();
        receive(press);
    }
    private static void CardOption(Menu m,NCardHolder holder,CardModel card,string text,Tip[]? tips=null,bool reward=false,int? pickId=null)
    {
        if(!Shown(holder) || !Enabled(holder.Hitbox) || !holder.HasConnections(NCardHolder.SignalName.Pressed))return;
        m.Keys.Add(holder.Hitbox);
        m.Add("select",text,holder,card,()=>{
            // Reward selection listens to the holder signal, not a release
            // on its child. Do not emit AltPressed (inspect) or confirm twice.
            if(!reward)SelectControl(holder._GuiInput);
            else if(holder.EmitSignal(NCardHolder.SignalName.Pressed,holder)!=Error.Ok)
                throw new InvalidOperationException();
        },tips,pickId:pickId);
    }
    private static void Proceed(Menu m,NProceedButton? button)
    {
        if(button==null || !Enabled(button))return;
        Button(m,button,button,button.IsSkip?"skip":"proceed",
            (button.IsSkip?"跳过剩余选项并继续":"继续")+" "+Caption(button));
    }
    private static string Face(Card c) =>
        c.Name+" "+(c.Cost.Length==0?"?":c.Cost)+"费"+(c.Star==null?"":" "+c.Star+"星")+" "+c.Body;

    // A vote is not a receipt for the relic. Read the foreground vote strip
    // only; do not use child order, account identifiers or another hand.
    private static string Votes(RunState run,NTreasureRoomRelicHolder holder)
    {
        if(run.Players.Count<=1)return "";
        const string missing="〔投票未核见〕";
        try {
            var sync=RunManager.Instance.TreasureRoomRelicSynchronizer;
            var strip=holder.VoteContainer;
            int index=holder.Index;
            if(!Shown(strip) || sync?.CurrentRelics is not {} items || index<0 || index>=items.Count ||
               !ReferenceEquals(items[index],holder.Relic.Model))return missing;
            var seats=new List<string>();
            for(int i=0;i<run.Players.Count;i++){
                var player=run.Players[i];
                var vote=sync.GetPlayerVote(player);
                if(vote.voteReceived && vote.index==index){
                    if(!strip.Players.Any(p=>ReferenceEquals(player,p)))return missing;
                    seats.Add((i+1)+"号位");
                }
            }
            return seats.Count==0?"〔暂无可见票〕":"〔已投："+string.Join("、",seats)+"〕";
        }catch{return missing;}
    }

    private static RewardTag? openingCards;
    private static WeakReference<object>? cardRoom;
    private static bool multipleGroups;
    private static void Bundles(Menu m,MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NChooseABundleSelectionScreen screen){
        m.Info.Add("可见卡包（选一整组）");
        var bundles=Visible<MegaCrit.Sts2.Core.Nodes.Cards.NCardBundle>(screen).OrderBy(x=>x.GlobalPosition.X).ToArray();
        int i=0;
        foreach(var group in bundles){
            ++i;
            if(!Enabled(group.Hitbox)||!group.HasConnections(MegaCrit.Sts2.Core.Nodes.Cards.NCardBundle.SignalName.Clicked))continue;
            var shown=group.CardNodes.Where(n=>Shown(n)&&n.Visibility==ModelVisibility.Visible&&n.Model!=null).ToArray();
            if(shown.Length==0||shown.Length!=group.Bundle.Count||
               !group.Bundle.All(c=>shown.Count(n=>ReferenceEquals(n.Model,c))==1))continue;
            var cards=shown.Select(n=>Describe(n.Model!,false,false)).ToArray();
            foreach(var n in shown)m.Keys.Add(n.Model!);
            m.Add("select","卡包"+i+" · "+string.Join(" / ",cards.Select(Face)),group,group.Hitbox,()=>{
                if(group.EmitSignal(MegaCrit.Sts2.Core.Nodes.Cards.NCardBundle.SignalName.Clicked,group)!=Error.Ok)
                    throw new InvalidOperationException();
            },cards.SelectMany(c=>c.Tips).Distinct().Take(24).ToArray());
        }
        foreach(var ok in Visible<NConfirmButton>(screen))Button(m,ok,screen,"confirm","确认卡包 "+Caption(ok));
        foreach(var back in Visible<NBackButton>(screen))Button(m,back,screen,"back","返回 "+Caption(back));
        if(!m.HasActions)m.Info.Add("卡包尚未完整显示或无法核对，请人工查看。");
    }
    private static NRestSiteRoom? mendRoom;
    private static Player? mendPlayer;
    private static NTargetManager? mendTarget;
    private static object? mendFrame;
    private static Menu NewMenu(RunState run,Player me,object room,object? overlay,bool map)
    {
        if(cardRoom==null||!cardRoom.TryGetTarget(out var previous)||!ReferenceEquals(previous,room)){cardRoom=new(room);openingCards=null;multipleGroups=false;}
        var m=new Menu();
        m.Keys.Add(run);m.Keys.Add(me);m.Keys.Add(room);
        foreach(var p in run.Players){m.Keys.Add(p);m.Keys.Add(p.Creature);}
        try
        {
            if(NModalContainer.Instance?.OpenModal!=null ||
               NRun.Instance?.GlobalUi?.CapstoneContainer?.CurrentCapstoneScreen!=null ||
               ActiveScreenContext.Instance?.GetCurrentScreen() is not CanvasItem top || !Shown(top))
            { m.Stop("界面被遮挡、正在瞄准或尚未就绪。");return m; }
            m.Keys.Add(top);
            if(NTargetManager.Instance is {IsInSelection:true} targeting)
            {
                if(!map && overlay==null && top is NRestSiteRoom site &&
                    ReferenceEquals(site,NRun.Instance?.RestSiteRoom) && ReferenceEquals(site,mendRoom) &&
                    ReferenceEquals(me,mendPlayer) && ReferenceEquals(targeting,mendTarget) &&
                    Equals(mendFrame,targeting.LastTargetingFinishedFrame))
                {
                    m.StopPlay=true;
                    m.Info.Add("营地愈合：选队友，尚未确认治疗；没有可见选项时可取消。");
                    foreach(var ally in run.Players){
                        if(ReferenceEquals(ally,me))continue;
                        var actor=site.GetCharacterForPlayer(ally);
                        if(actor==null || !Shown(actor) || !ReferenceEquals(actor.Player,ally) ||
                           !targeting.AllowedToTargetNode(actor))continue;
                        int n=run.Players.ToList().IndexOf(ally)+1;
                        m.Add("rest",$"愈合 {n}号位",actor,ally,()=>{
                            if(!targeting.IsInSelection||!targeting.AllowedToTargetNode(actor))throw new InvalidOperationException();
                            targeting.OnNodeHovered(actor);
                            if(!targeting.IsInSelection||!targeting.AllowedToTargetNode(actor))throw new InvalidOperationException();
                            targeting._Input(new InputEventMouseButton{ButtonIndex=MouseButton.Left,Pressed=false});
                            if(targeting.IsInSelection)throw new InvalidOperationException();
                            mendRoom=null;mendPlayer=null;mendTarget=null;mendFrame=null;
                        });
                    }
                    m.Add("back","取消本次愈合选人",targeting,site,()=>{mendRoom=null;mendPlayer=null;mendTarget=null;mendFrame=null;targeting.CancelTargeting();});
                }
                else m.Stop("界面被遮挡、正在瞄准或尚未就绪。");
                return m;
            }
            mendRoom=null;mendPlayer=null;mendTarget=null;mendFrame=null;
            if(map)
            {
                if(top is NMapScreen screen && ReferenceEquals(screen,NMapScreen.Instance))
                    MapOptions(m,screen,run);
                else m.Stop("地图不在前台。");
                return m;
            }
            if(overlay!=null)
            {
                if(!ReferenceEquals(overlay,top)){m.Stop("等待前台界面稳定。");return m;}
                if(top is NCrystalSphereScreen sphere)CrystalSphereMenu(m,sphere);
                else if(top is NRewardsScreen prizes)
                {
                    m.RewardPage=true;
                    m.Info.Add("战后奖励（每项分别决定）");
                    multipleGroups=Visible<NRewardButton>(prizes).Count(b=>Enabled(b)&&b.Reward is MegaCrit.Sts2.Core.Rewards.CardReward card &&
                        !card.SuccessfullySelected&&ReferenceEquals(card.Player,me))>1;
                    foreach(var b in Visible<NRewardButton>(prizes))
                    {
                        if(prizes.IsComplete || !Enabled(b) || b.Reward is not {} reward || !ReferenceEquals(reward.Player,me) ||
                           reward.SuccessfullySelected)continue;
                        // Do not read a card-reward's cards until its selection screen opens.
                        var name=Format(()=>reward.Description.GetFormattedText());
                        if(name.Length>0){
                            var tag=RewardIdentity(reward);
                            var cards=reward is MegaCrit.Sts2.Core.Rewards.CardReward;
                            m.Add("take",name+(tag.Viewed?"〔已查看〕":""),b,reward,()=>{
                                openingCards=cards?tag:null;
                                b.ForceClick();
                            },Tips(()=>reward.HoverTips),tag.Id);
                        }
                    }
                    foreach(var b in Visible<NProceedButton>(prizes))Proceed(m,b);
                    Potions(m,me,run,null);
                }
                else if(top is NChooseABundleSelectionScreen bundles)Bundles(m,bundles);
                else if(top is NCardRewardSelectionScreen or NChooseACardSelectionScreen or NCardGridSelectionScreen){
                    if(top is NCardRewardSelectionScreen){
                        m.RewardPage=true;
                        if(openingCards!=null){openingCards.Viewed=true;openingCards=null;}
                    }
                    SelectCards(m,top);
                }
                else m.Stop("当前覆盖页不支持操作，未触及下层房间。");
                return m;
            }
            var game=NRun.Instance!;
            if(top is NCombatRoom combat && ReferenceEquals(combat,NCombatRoom.Instance))return m;
            // Even when a room underneath is still alive, don't play cards through this screen.
            m.StopPlay=true;
            if(top is NEventRoom evt && ReferenceEquals(evt,game.EventRoom))
            {
                var buttons=evt.Layout?.OptionButtons;
                if(buttons==null){m.Stop("特殊事件需手动。");return m;}
                bool first=true;
                foreach(var b in buttons)
                {
                    if(!Shown(b) || b.Option is not {} opt || b.Event is not {} story)continue;
                    if(first)
                    {
                        m.Keys.Add(story);
                        m.Info.Add((story.IsShared?"共同事件（投自己的一票）":"事件")+" "+
                            Format(()=>story.Title.GetFormattedText())+"："+Format(()=>story.Description?.GetFormattedText()??""));
                        first=false;
                    }
                    var title=Format(()=>opt.Title.GetFormattedText());
                    if(title.Length==0) title=Caption(b);
                    if(title.Length==0)continue;
                    string text=title+" "+Format(()=>opt.Description.GetFormattedText());
                    if(opt.IsLocked || !Enabled(b) || opt.WasChosen)m.Info.Add("不可选："+text);
                    else Button(m,b,opt,opt.IsProceed?"proceed":"event",text,Tips(()=>opt.HoverTips));
                }
            }
            else if(top is NRestSiteRoom fire && ReferenceEquals(fire,game.RestSiteRoom))
            {
                m.Info.Add("营地");
                foreach(var b in Visible<NRestSiteButton>(fire))
                    if(Enabled(b) && b.Option is {} option && option.IsEnabled){
                        var label=Format(()=>option.Title.GetFormattedText())+" "+Format(()=>option.Description.GetFormattedText());
                        if(option.GetType().FullName=="MegaCrit.Sts2.Core.Entities.RestSite.MendRestSiteOption")
                            m.Add("rest",label+"〔可选队友或返回〕",b,option,()=>{
                                b.ForceClick();
                                if(NTargetManager.Instance is {IsInSelection:true} t){
                                    mendFrame=t.LastTargetingFinishedFrame;mendTarget=t;mendRoom=fire;mendPlayer=me;
                                }
                            });
                        else Button(m,b,option,"rest",label);
                    }
                Proceed(m,fire.ProceedButton);
            }
            else if(game.MerchantRoom is {} shop && (ReferenceEquals(shop,top)||ReferenceEquals(shop.Inventory,top)))
            {
                if(shop.Inventory is { IsOpen:true } inv && Shown(inv))
                    Shop(m,me,inv);
                else if(ReferenceEquals(top,shop))
                {
                    // A hitbox can be transparent while the merchant artwork is visible.
                    // Only accept the active room's own enabled button, never a background shop.
                    var merchant=shop.MerchantButton;
                    if(merchant!=null && GodotObject.IsInstanceValid(merchant) && merchant.IsEnabled &&
                       !merchant.IsLocalPlayerDead && me.Creature.IsAlive && shop.IsAncestorOf(merchant) &&
                       merchant.IsVisibleInTree() && !shop.Inventory.IsOpen &&
                       (Shown(merchant) || (merchant.GetNodeOrNull<CanvasItem>("%MerchantVisual") is {} visual &&
                         merchant.IsAncestorOf(visual) && Shown(visual))))
                        m.Add("shop","找商人查看商品",merchant,shop,()=>merchant.ForceClick());
                    else m.Info.Add("未核见可交互商人；前进是离店，不是打开货架。");
                    Proceed(m,shop.ProceedButton);
                }
            }
            else if(game.TreasureRoom is {} chest && (ReferenceEquals(chest,top)||
                    top is NTreasureRoomRelicCollection && chest.IsAncestorOf(top)))
            {
                foreach(var b in Visible<NTreasureButton>(top))Button(m,b,chest,"chest","打开宝箱");
                foreach(var b in Visible<NTreasureRoomRelicHolder>(top))
                {
                    if(!Shown(b.Relic)||b.Relic?.Model is not {} relic)continue;
                    var caption=Format(()=>relic.Title.GetFormattedText())+Votes(run,b);
                    if(!Enabled(b)){m.Info.Add("宝箱遗物（不可选）："+caption);continue;}
                    Button(m,b,relic,"relic","选择宝箱遗物："+caption+" "+
                        Format(()=>relic.DynamicDescription.GetFormattedText()),Tips(()=>relic.HoverTipsExcludingRelic));
                }
                if(ReferenceEquals(chest,top))Proceed(m,chest.ProceedButton);
            }
            else {m.Stop("仅能读取概况，当前界面请手动。");return m;}
            Potions(m,me,run,null);
        }
        catch {m.Stop("暂时无法核实前台选项，请重看或手动。");}
        return m;
    }

    private static void MapOptions(Menu m,NMapScreen screen,RunState run)
    {
        m.StopPlay=true;
        if(screen.IsTraveling || screen.IsDebugTravelEnabled)
        {m.Stop("地图仅查看或正在移动，不点路线。");return;}
        var sync=RunManager.Instance.MapSelectionSynchronizer;
        var all=Visible<NMapPoint>(screen).Where(p=>p.Point!=null).ToArray();
        string Kind(MapPoint p) => p.PointType.ToString() switch{
                "Unknown"=>"?","Shop"=>"商店","Treasure"=>"宝箱","RestSite"=>"营地",
                "Monster"=>"普通战","Elite"=>"精英","Boss"=>"首领","Ancient"=>"先古之民",_=>"未标明"};
        // Only the icon drawn on the public map. Never inspect Point.Quests,
        // the contents of '?' rooms, or the location stored by a quest model.
        var marked=all.Where(QuestIconShown).Select(n=>n.Point).ToHashSet();
        string Place(MapPoint p) => $"行{p.coord.row}列{p.coord.col}·{Kind(p)}"+(marked.Contains(p)?"★任务标记":"");
        // Scrollable icons are readable, not necessarily clickable. Never walk
        // through an undisplayed point, or inspect the outcome of a '?' room.
        var drawn=all.OrderBy(n=>n.Point.coord.row).ThenBy(n=>n.Point.coord.col).ToArray();
        if(drawn.Length is >0 and <=256 &&
           drawn.Select(n=>n.Point.coord).Distinct().Count()==drawn.Length)
        {
            var current=run.CurrentMapCoord;
            m.Atlas=drawn.Select(n=>new {
                row=n.Point.coord.row,col=n.Point.coord.col,kind=Kind(n.Point),
                visited=n.State==MapPointState.Traveled,marked=marked.Contains(n.Point),
                here=current is {} c && c.row==n.Point.coord.row && c.col==n.Point.coord.col,
                to=drawn.Where(dest=>n.Point.Children.Contains(dest.Point))
                    .Select(dest=>$"{dest.Point.coord.row}:{dest.Point.coord.col}").ToArray()
            }).ToArray();
        }
        if(!screen.IsTravelEnabled){m.Stop("仅查看地图，不点路线。");return;}
        bool multi=run.Players.Count>1;
        m.Info.Add(multi?"联机路线：只投自己的票":"路线：选择本次前进位置");
        if(multi && sync!=null)
        {
            m.Keys.Add(sync);
            for(int i=0;i<run.Players.Count;i++)
            {
                var vote=sync.GetVote(run.Players[i]);
                if(vote is {} v && v.mapGenerationCount==sync.MapGenerationCount)
                    m.Info.Add($"{i+1}号位已投 行{v.coord.row}列{v.coord.col}");
            }
        }
        foreach(var p in all.Where(p=>p.State==MapPointState.Travelable && Enabled(p) && screen.IsNodeOnScreen(p))
            .OrderBy(p=>p.Point.coord.row).ThenBy(p=>p.Point.coord.col))
        {
            var children=all.Where(n=>p.Point.Children.Contains(n.Point)).OrderBy(n=>n.Point.coord.col).Select(n=>Place(n.Point));
            var links=string.Join("、",children);
            // Operate only on the normal map button, not TravelToMapCoord or a forced team move.
            Button(m,p,p.Point,"map",Place(p.Point)+(links.Length>0?" → "+links:""));
        }
    }

    private static void Shop(Menu m,Player me,NMerchantInventory inventory)
    {
        m.Info.Add("商店；删牌先选服务，再在下一页明确选牌");
        foreach(var slot in inventory.GetAllSlots())
        {
            if(!Shown(slot) || slot.Entry is not {} e || !ReferenceEquals(e.Player,me) || !e.IsStocked)continue;
            string what; Tip[] tips=Array.Empty<Tip>(); object item=e;
            switch(e)
            {
                case MerchantCardEntry card when card.CreationResult?.Card is {} model:
                    var face=Describe(model,false,false);
                    what=Face(face);tips=face.Tips;item=model;break;
                case MerchantRelicEntry {Model:{} relic}:
                    item=relic;
                    what=Format(()=>relic.Title.GetFormattedText())+" "+Format(()=>relic.DynamicDescription.GetFormattedText());
                    tips=Tips(()=>relic.HoverTipsExcludingRelic);break;
                case MerchantPotionEntry {Model:{} potion}:
                    item=potion;
                    what=Format(()=>potion.Title.GetFormattedText())+" "+Format(()=>potion.DynamicDescription.GetFormattedText());
                    tips=Tips(()=>potion.ExtraHoverTips);break;
                case MerchantCardRemovalEntry: what="删牌服务";break;
                default:continue;
            }
            if(string.IsNullOrWhiteSpace(what))continue;
            string text=e.Cost+" 金："+what;
            if(!e.EnoughGold || !Enabled(slot.Hitbox) || e is MerchantPotionEntry && !me.HasOpenPotionSlots)
            {m.Info.Add("暂不可购："+text);continue;}
            m.Keys.Add(item);m.Keys.Add(slot.Hitbox);
            m.Add(e is MerchantCardRemovalEntry?"remove":"buy",text,slot,e,()=>SelectControl(slot._GuiInput),tips);
        }
        foreach(var back in Visible<NBackButton>(inventory))
            Button(m,back,inventory,"back","收起商店");
    }

    private static bool QuestIconShown(NMapPoint point){
        if(point is not NNormalMapPoint normal)return false;
        try{
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            return typeof(NNormalMapPoint).GetField("_questIcon",flags)?.GetValue(normal) is TextureRect icon &&
                normal.IsAncestorOf(icon) && Shown(icon) && icon.Texture!=null;
        }catch{return false;}
    }
    // The highlight node itself stays visible even when its outline is off.
    // Report only the rendered cue, never infer a selected count from it.
    private static bool OutlineShown(NCardHolder holder)
    {
        try
        {
            var outline=holder.CardNode?.CardHighlight;
            if(!Shown(outline)||outline?.Material is not ShaderMaterial shader)return false;
            using var width=shader.GetShaderParameter("width");
            return width.VariantType==Variant.Type.Float && width.AsDouble()>0.01;
        }
        catch {return false;}
    }
    // The paid event and its puzzle are different screens. The puzzle only
    // binds the front overlay's controls; never inspect the artwork under fog.
    private static void CrystalSphereMenu(Menu m,NCrystalSphereScreen screen)
    {
        m.StopPlay=true;
        T? Part<T>(string path) where T:CanvasItem =>
            screen.GetNodeOrNull<T>(path) is {} c && screen.IsAncestorOf(c)?c:null;
        var proceed=Part<NProceedButton>("%ProceedButton");
        var big=Part<NDivinationButton>("%BigDivinationButton");
        var small=Part<NDivinationButton>("%SmallDivinationButton");
        var count=Part<CanvasItem>("%DivinationsLeft");
        if(proceed==null || big==null || small==null || count==null || ReferenceEquals(big,small)){
            m.Stop("水晶球：未能核实占卜控件。");return;
        }
        if(Enabled(proceed)){
            if(Shown(big)||Shown(small)||Shown(count)||proceed.IsSkip ||
               !proceed.HasConnections(NClickableControl.SignalName.Released)){
                m.Stop("水晶球：未能核实结束状态。");return;
            }
            m.Info.Add("水晶球｜占卜结束");
            Proceed(m,proceed);return;
        }
        var grid=Part<CanvasItem>("%Cells");
        if(grid==null || !Shown(grid) || !Shown(Part<CanvasItem>("%Items")) ||
           !Shown(count) || !Shown(big) || !Shown(small)){
            m.Info.Add("水晶球：等待格盘显示或结算。");return;
        }
        var numbers=System.Text.RegularExpressions.Regex.Matches(Caption(count),"[0-9]+");
        if(numbers.Count!=1 || !int.TryParse(numbers[0].Value,out var left)){
            m.Stop("水晶球：未能核实剩余次数。");return;
        }
        if(left==0){m.Info.Add("水晶球：等待占卜结束。");return;}
        var large=big.GetNodeOrNull<CanvasItem>("%Outline");
        var fine=small.GetNodeOrNull<CanvasItem>("%Outline");
        if(large==null || fine==null || !big.IsAncestorOf(large) || !small.IsAncestorOf(fine)){
            m.Stop("水晶球：未能核实占卜模式。");return;
        }
        // SetActive changes outline visibility, not the hover tween's opacity.
        var active=large.IsVisibleInTree()==fine.IsVisibleInTree()?"待选择":large.IsVisibleInTree()?"大":"小";
        m.Keys.AddRange(new object[]{grid,count,big,small,large,fine});
        m.Info.Add($"水晶球｜余{left}次｜当前：{active}占卜");
        m.Info.Add("大：中心及周围一圈；小：单格。切换不耗次数；每次点格消耗一次。只报雾格，不读雾下物品。");
        void Switch(NDivinationButton button,string mode){
            if(active!=mode && button.HasConnections(NClickableControl.SignalName.Released))
                Button(m,button,screen,"event","切换占卜："+mode);
        }
        Switch(big,"大");Switch(small,"小");
        if(active=="待选择")return;

        // v0.115.0 creates 11x11 controls, X right and Y down. The cell
        // itself is a transparent hover highlight even while clickable.
        // Check the shown grid, tree visibility, fog and matching hit policy.
        const int width=11;
        var cells=new NCrystalSphereCell?[width*width];
        foreach(var c in grid.GetChildren().OfType<NCrystalSphereCell>()){
            if(!c.IsVisibleInTree() || c.Entity is not {} e ||
               (uint)e.X>=width || (uint)e.Y>=width || cells[e.Y*width+e.X]!=null ||
               c.MouseFilter!=(e.IsHidden?Control.MouseFilterEnum.Stop:Control.MouseFilterEnum.Ignore)){
                m.Stop("水晶球：未能核实格子位置或雾面。");return;
            }
            cells[e.Y*width+e.X]=c;
        }
        foreach(var c in cells){
            if(c==null){m.Stop("水晶球：未能核实完整格盘。");return;}
            var e=c.Entity;
            if(!e.IsHidden)continue;
            if(!c.IsEnabled || !c.HasConnections(NClickableControl.SignalName.Released)){
                m.Stop("水晶球：雾格尚未就绪。");return;
            }
            // Released is wired to OnCellReleased. Never also emit MouseReleased.
            m.Add("event",$"占卜格 行{e.Y+1}列{e.X+1}",c,e,c.ForceClick);
        }
    }

    // v0.115.0: the random transform animation reassigns *models* in
    // noninteractive %After holders. A fixed replacement is still a real
    // preview. Do not generalize this exception to other card selection UIs.
    private static (NCardHolder[] Before,NCardHolder[] After)? TransformSlots(CanvasItem root)
    {
        var panels=Visible<MegaCrit.Sts2.Core.Nodes.Cards.NTransformPreview>(root).Take(2).ToArray();
        if(panels.Length!=1)return null;
        var panel=panels[0];
        var before=panel.GetNodeOrNull<Control>("%Before");
        var after=panel.GetNodeOrNull<Control>("%After");
        if(before==null || after==null || ReferenceEquals(before,after) ||
           !panel.IsAncestorOf(before) || !panel.IsAncestorOf(after) ||
           before.IsAncestorOf(after) || after.IsAncestorOf(before) ||
           !Shown(before) || !Shown(after))return null;
        var inputs=Visible<NCardHolder>(before).ToArray();
        var outputs=Visible<NCardHolder>(after).ToArray();
        if(inputs.Length==0 || inputs.Length!=outputs.Length ||
            inputs.Any(h=>h is not NPreviewCardHolder ||
                h.CardNode is not {Visibility:ModelVisibility.Visible,Model:not null} face || !Shown(face)) ||
            outputs.Any(h=>h is not NPreviewCardHolder || h.Hitbox==null))return null;
        return (inputs,outputs);
    }
    // Read only the local selection of a known foreground grid. A hover
    // outline, preview copy, text prompt or successful click is not evidence.
    private sealed class PickPage {
        public readonly string Id=Guid.NewGuid().ToString("N");
        public readonly Roster Numbers=new();
        public readonly HashSet<CardModel> Seen=new(ReferenceEqualityComparer.Instance);
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CanvasItem,PickPage> pickPages=new();
    // Upgrade/enchant hover may replace the rendered face. Only connect a
    // preview to a previously visible source by an explicit same-holder
    // reference. Never collapse real copies by their title or template.
    private static CardModel PickIdentity(PickPage page,NCardHolder holder,CardModel visible){
        if((holder.IsShowingUpgradedCard || visible.IsEnchantmentPreview) &&
           visible.CloneOf is {} original && page.Seen.Contains(original) &&
           ReferenceEquals(holder.CardModel,original))return original;
        return visible;
    }
    private static GridState? Selection(CanvasItem screen,bool preview,out bool multiple){
        multiple=false;
        if(screen is not (NDeckUpgradeSelectScreen or NDeckCardSelectScreen or NDeckTransformSelectScreen or NDeckEnchantSelectScreen
            or NSimpleCardSelectScreen or NCombatPileCardSelectScreen))return null;
        try{
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            var type=screen.GetType();
            if(type.GetField("_prefs",flags)?.GetValue(screen) is not MegaCrit.Sts2.Core.CardSelection.CardSelectorPrefs prefs ||
               prefs.MaxSelect<2)return null;
            multiple=true;
            if(prefs.MaxSelect>256 || prefs.MinSelect<0 || prefs.MinSelect>prefs.MaxSelect ||
               type.GetField("_selectedCards",flags)?.GetValue(screen) is not IEnumerable<CardModel> cards)return null;
            var page=pickPages.GetValue(screen,_=>new PickPage());
            if(!preview)foreach(var holder in Visible<NCardHolder>(screen))
                if(holder.CardNode is {Visibility:ModelVisibility.Visible,Model:{} model} shown && Shown(shown))
                    page.Seen.Add(PickIdentity(page,holder,model));
            var bound=cards.Take(prefs.MaxSelect+1).ToArray();
            if(bound.Length>prefs.MaxSelect || bound.Any(c=>!page.Seen.Contains(c)) ||
                bound.Distinct(ReferenceEqualityComparer.Instance).Count()!=bound.Length)return null;
            var items=bound.Select(c=>new Picked(page.Numbers.CardNumber(c),Format(()=>c.Title))).OrderBy(x=>x.Instance).ToArray();
            if(items.Any(x=>string.IsNullOrWhiteSpace(x.Name)))return null;
            return new GridState(page.Id,prefs.MinSelect,prefs.MaxSelect,preview,items);
        }catch{return null;}
    }
    private static void SelectCards(Menu m,CanvasItem screen)
    {
        m.ChoicePage=screen is NCardGridSelectionScreen;
        var context=screen switch{
            NCombatPileCardSelectScreen=>"战斗牌堆选牌",NSimpleCardSelectScreen=>"从当前列表选牌",
            NDeckUpgradeSelectScreen=>"升级牌",NDeckTransformSelectScreen=>"变化牌",
            NDeckEnchantSelectScreen=>"附魔",NDeckCardSelectScreen=>"选择牌组中的牌",
            NCardRewardSelectionScreen=>"领取奖励牌", _=>"选择卡牌"};
        m.Info.Add(context+"："+Caption(screen));
        var grid=screen is NCardGridSelectionScreen?screen.GetNodeOrNull<CanvasItem>("%CardGrid"):null;
        // The confirmation layer reuses interactive-looking holders. Never
        // offer those copies, or the underlying grid while that layer is up.
        var previewPaths=screen switch{
            NDeckUpgradeSelectScreen=>new[]{"%UpgradeSinglePreviewContainer","%UpgradeMultiPreviewContainer"},
            NDeckEnchantSelectScreen=>new[]{"%EnchantSinglePreviewContainer","%EnchantMultiPreviewContainer"},
            NDeckTransformSelectScreen or NDeckCardSelectScreen=>new[]{"%PreviewContainer"},
            _=>Array.Empty<string>()};
        var previews=previewPaths.Select(path=>screen.GetNodeOrNull<CanvasItem>(path))
            .Where(p=>p!=null&&screen.IsAncestorOf(p)&&Shown(p)).ToArray();
        if(previews.Length>1){m.Stop("尚未核实唯一预览，请稍后重看。");return;}
        bool preview=previews.Length==1;
        m.Grid=Selection(screen,preview,out bool multiple);
        if(multiple && m.Grid==null){m.Stop("多选进度未能核实，请重读或人工查看，不重复点选。");return;}
        if(m.Grid is {} selection){
            m.Info.Add($"已选 {selection.Selected.Length}/{selection.Max}（至少 {selection.Min}）"+
                (selection.Selected.Length==0?"":"："+string.Join("、",selection.Selected.Select(x=>$"{x.Name}#{x.Instance}")))+
                (preview?"；等待确认，尚未办理":"；选中不等于确认"));
        }
        if(preview)m.Info.Add("预览中；下层牌组不可点，仅核对后确认或返回。");
        var transform=preview && screen is NDeckTransformSelectScreen ? TransformSlots(previews[0]!) : null;
        if(transform is {} bound){
            m.Keys.Add(previews[0]!);
            // Pin the original ordered selection even for two copies with
            // identical faces. Do not bind the card painted by the carousel.
            foreach(var source in bound.Before){
                m.Keys.Add(source);
                m.Keys.Add(source.CardNode!.Model!);
            }
        }
        int i=0;
        var holders=screen is NCardRewardSelectionScreen page ? RewardHolders(page,m) : Visible<NCardHolder>(screen);
        foreach(var holder in holders)
        {
            if(transform is {} slots && slots.After.Contains(holder) &&
                holder.Hitbox.MouseFilter==Control.MouseFilterEnum.Ignore){
                m.Keys.Add(holder);
                m.Keys.Add(holder.Hitbox);
                m.Info.Add("变化结果：轮换示例，不是确定结果。");
                continue;
            }
            if(holder.CardNode is not { Visibility:ModelVisibility.Visible, Model:{} card } node || !Shown(node))continue;
            ++i;
            // A preview/selection can change even if the remaining active
            // buttons look identical. Bind it without ever clicking a preview.
            m.Keys.Add(holder);m.Keys.Add(card);
            var face=Describe(card,false,false);
            if(face.Name.Length==0)continue;
            if(preview){
                if(previews[0]!.IsAncestorOf(holder)){
                    var label=transform is {} pair && pair.Before.Contains(holder)?"待变化原牌（不可点）：":"预览（不可点）：";
                    m.Info.Add(label+Face(face));
                }
                continue;
            }
            if(grid!=null && (!screen.IsAncestorOf(grid)||!grid.IsAncestorOf(holder)))continue;
            if(!Enabled(holder.Hitbox))
            {
                if(screen is not NCardRewardSelectionScreen)m.Info.Add("当前展示（不可点）："+Face(face));
                continue;
            }
            var text=screen is NCardRewardSelectionScreen?$"奖励牌{i} · {face.Name}":Face(face);
            if(screen is NDeckCardSelectScreen && OutlineShown(holder))text="〔高亮〕"+text;
            if(screen is not NCardRewardSelectionScreen && holder.IsShowingUpgradedCard)text+="（显示升级面）";
            int? pick=null;
            if(m.Grid is {} status){
                var sourcePage=pickPages.GetValue(screen,_=>new PickPage());
                var source=PickIdentity(sourcePage,holder,card);
                m.Keys.Add(source);
                pick=sourcePage.Numbers.CardNumber(source);
                if(status.Selected.Any(x=>x.Instance==pick)){
                    // Do not expose a toggle-off action as another select.
                    m.Info.Add($"已选 #{pick} · "+face.Name+"（不重复点）");
                    continue;
                }
                if(status.Selected.Length>=status.Max)continue;
                text=$"#{pick} · "+text;
            }
            CardOption(m,holder,card,text,face.Tips,screen is NCardRewardSelectionScreen,pick);
        }
        var controls=preview?previews[0]!:screen;
        foreach(var alt in Visible<NCardRewardAlternativeButton>(controls))
        {
            var text=Caption(alt);
            if(screen is NCardRewardSelectionScreen&&multipleGroups&&
                (text.Contains("跳过")||text.Equals("Skip",StringComparison.OrdinalIgnoreCase)))
                text="返回奖励列表（多组；不代表已跳过全部）";
            Button(m,alt,screen,"alternative",text);
        }
        foreach(var skip in Visible<NChoiceSelectionSkipButton>(controls))
            Button(m,skip,screen,"skip","跳过 "+Caption(skip));
        foreach(var ok in Visible<NConfirmButton>(controls))
            Button(m,ok,screen,"confirm","确认当前选择 "+Caption(ok));
        foreach(var back in Visible<NBackButton>(controls))
            Button(m,back,screen,"back","返回 "+Caption(back));
    }

    private static void CombatOptions(Menu m,Player me,NCombatRoom room,CombatState battle,Foe[] enemies,
        bool playing,bool selecting,bool partial,CardModel[] cards)
    {
        if(m.Blocked || m.StopPlay)return;
        try
        {
            m.Keys.Add(battle);m.Keys.AddRange(cards);
            foreach(var e in enemies){m.Keys.Add(e.Entity);m.Keys.Add(e.Node);}
            var hand=room.Ui.Hand;
            var manager=RunManager.Instance;
            var cm=CombatManager.Instance;
            var run=manager.DebugOnlyGetState()!;
            for(int i=0;i<run.Players.Count;i++)
                if(cm.IsPlayerReadyToEndTurn(run.Players[i]))m.Info.Add($"{i+1}号位已结束回合");
            if(me.Character is Fool && Visible<NFoolCombatUi>(room.Ui).Any()){
                m.Info.Add("旋律："+MelodyCmd.MelodyCount(me));
                if(Visible<NFoolArrowUi>(room.Ui).Any()&&me.PlayerCombatState is {} local){
                    m.Arrows=local.AvailableArrowCount;
                    m.Info.Add("可用箭矢："+m.Arrows);
                }
            }
            if(cm.IsPaused || !me.Creature.IsAlive || hand.InCardPlay || !Shown(hand))return;
            if(selecting)
            {
                m.ChoicePage=true;
                m.Info.Add("手牌选择中，非打出");
                int i=0;
                foreach(var holder in hand.ActiveHolders)
                {
                    if(holder.CardNode is not {Visibility:ModelVisibility.Visible, Model:{} model} card ||
                        !Shown(card) || !cards.Any(c=>ReferenceEquals(c,model)))continue;
                    CardOption(m,holder,model,"选手牌 "+(++i)+" · "+Format(()=>model.Title));
                }
                foreach(var button in Visible<NConfirmButton>(room.Ui))
                    Button(m,button,hand,"confirm","确认手牌选择 "+Caption(button));
                return;
            }
            if(!playing || partial || !Ready(manager,cm,me,hand.InCardPlay))return;
            Button(m,room.Ui.EndTurnButton,me,"end","结束本机回合");
            Potions(m,me,run,enemies);
        }
        catch {m.Stop("当前操作界面尚未核实。");}
    }

    private static void Potions(Menu m,Player me,RunState run,Foe[]? enemies)
    {
        if(m.Blocked)return;
        var extra=new Menu();
        try { PotionRows(extra,me,run,enemies); }
        catch (Exception) { m.Info.Add("药水栏未能核实；未提供药水操作。"); return; }
        if(extra.Blocked || m.Rows.Count+extra.Rows.Count>256) {m.Info.Add("药水操作过多，未提供。");return;}
        m.Keys.AddRange(extra.Keys);m.Actions.AddRange(extra.Actions);m.Rows.AddRange(extra.Rows);
    }
    private static void PotionRows(Menu m,Player me,RunState run,Foe[]? enemies)
    {
        if(!me.CanUseOrRemovePotions || !me.Creature.IsAlive || RunManager.Instance.IsPotionUseLocked ||
           NRun.Instance?.GlobalUi?.TopBar?.PotionContainer?.Holders is not {} holders)return;
        foreach(var holder in holders)
        {
            if(!Enabled(holder) || !holder.HasPotion || !Shown(holder.Potion) ||
                holder.Potion?.Model is not {} potion || !ReferenceEquals(potion.Owner,me) || potion.IsQueued ||
                potion.HasBeenRemovedFromState)continue;
            int slot=me.GetPotionSlotIndex(potion);
            if(slot<0 || !ReferenceEquals(me.GetPotionAtSlotIndex(slot),potion))continue;
            string name=Format(()=>potion.Title.GetFormattedText());
            if(name.Length==0)continue;
            name=$"药水{slot+1} {name}";
            // DiscardPotion on the holder only animates the UI. Use the same
            // synchronized slot action as the game's discard popup instead.
            m.Add("discard","丢弃"+name,holder,potion,()=>{
                var queue=RunManager.Instance.ActionQueueSynchronizer;
                var action=new MegaCrit.Sts2.Core.GameActions.DiscardPotionGameAction(
                    me,(uint)slot,CombatManager.Instance.IsInProgress);
                holder.DisableUntilPotionRemoved();
                queue.RequestEnqueue(action);
            });
            // IsPotionUsable dereferences a popup which doesn't exist until clicked.
            // Re-evaluate the game's public popup rule, including combat/selection guards.
            if(potion.Usage!=PotionUsage.AnyTime && !(potion.Usage==PotionUsage.CombatOnly && enemies!=null))continue;
            var cm=CombatManager.Instance;
            if(enemies==null && cm.IsInProgress || cm.PlayerActionsDisabled ||
               !NPotionPopup.CanEnableUseButton(potion.Usage,enemies!=null,potion.PassesCustomUsabilityCheck))continue;
            var target=potion.TargetType.ToString();
            bool Can(MegaCrit.Sts2.Core.Entities.Creatures.Creature? t)=>potion.IsValidTarget(t);
            void Use(MegaCrit.Sts2.Core.Entities.Creatures.Creature? t,string label)
            {
                if(!Can(t))return;
                if(t!=null)m.Keys.Add(t);
                m.Add("use","使用"+name+label,holder,potion,()=>potion.EnqueueManualUse(t));
            }
            if(target=="AnyEnemy" && enemies!=null)
            {
                foreach(var e in enemies.Where(e=>e.Targetable && e.Name.Length>0))
                    Use(e.Entity,$" → 敌{e.Id} {e.Name}");
            }
            else if(target is "AnyAlly" or "AnyPlayer")
            {
                for(int i=0;i<run.Players.Count;i++)
                    if(run.Players[i].Creature.IsAlive)Use(run.Players[i].Creature,$" → {i+1}号位");
            }
            else if(target=="Self")Use(me.Creature," → 自己");
            else if(target is "None" or "AllEnemies" or "RandomEnemy" or "AllAllies")
                Use(null,"");
        }
    }
}
