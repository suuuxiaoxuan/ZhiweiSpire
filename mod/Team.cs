#nullable enable
using System;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Runs;
namespace ZhiweiSpire;

// Registered by MessageTypes at game startup; all peers need the same version.
public struct TeamLine : INetMessage {
    public bool ShouldBroadcast=>true;
    public bool ShouldBuffer=>false;
    public NetTransferMode Mode=>NetTransferMode.Reliable;
    public LogLevel LogLevel=>LogLevel.VeryDebug;
    public bool Ai;
    public string Text;
    public void Serialize(PacketWriter w){
        if(!Talk.Valid(Text))throw new ArgumentException();
        var bytes=Talk.Utf.GetBytes(Text);
        w.WriteBool(Ai); w.WriteByte((byte)bytes.Length,8); w.WriteBytes(bytes,bytes.Length);
    }
    public void Deserialize(PacketReader r){
        Ai=r.ReadBool();int n=r.ReadByte(8);
        Text="";
        if(n>Talk.MaxBytes||n==0)return;
        var bytes=new byte[n];r.ReadBytes(bytes,n);
        try{Text=Talk.Utf.GetString(bytes);}catch(System.Text.DecoderFallbackException){}
    }
}

internal static class Team {
    static INetGameService? net;
    static RunState? run;
    static int seat;
    static ulong[] roster=Array.Empty<ulong>();
    static Talk.Inbox box=new();
    static CanvasLayer? layer;
    static Label? bubble;
    static LineEdit? editor;
    static HBoxContainer? form;
    static bool paused;
    static long redraw;
    static string Room=>run==null?"":Snapshot.Tag(run);
    static void Clear(){
        var old=net;net=null;run=null;box=new();seat=0;paused=false;
        try{old?.UnregisterMessageHandler<TeamLine>(OnLine);}catch{}
        if(GodotObject.IsInstanceValid(layer))layer!.QueueFree();
        layer=null;editor=null;bubble=null;form=null;
    }
    static bool Live(){
        var manager=RunManager.Instance;
        if(net==null||run==null||!ReferenceEquals(manager.NetService,net)||!ReferenceEquals(manager.DebugOnlyGetState(),run)
           ||!net.IsConnected||net.IsGameLoading||run.IsGameOver||seat<1||seat>roster.Length||
           roster[seat-1]!=net.NetId||run.Players.Count!=roster.Length)return false;
        for(int i=0;i<roster.Length;i++)if(run.Players[i].NetId!=roster[i])return false;
        return true;
    }
    static void OnLine(TeamLine msg,ulong sender){
        try{
            if(!Live()||sender==net!.NetId||paused)return;
            int from=Array.IndexOf(roster,sender)+1;
            if(box.Append(from,msg.Ai,msg.Text,System.Environment.TickCount64))redraw=0;
        }catch{}
    }
    public static object Read(){
        if(!Live()||paused)return FramePipe.Stop("outside");
        return new {v=1,status="ok",run=Room,seat,size=roster.Length,lines=box.Rows.ToArray()};
    }
    static string Send(string text,bool ai){
        if(!Live()||paused||!Talk.Valid(text))return "blocked";
        if(!box.Ready(seat,System.Environment.TickCount64))return "slow";
        try{
            net!.SendMessage(new TeamLine{Text=text,Ai=ai});
            box.Append(seat,ai,text,System.Environment.TickCount64);redraw=0;return "submitted";
        }catch{return "unknown";}
    }
    public static string Speak(ProposalPipe.Request r){
        if(!Snapshot.PlayerOn||!r.Direct||!Live()||r.Token!=Room||r.Player!=seat||r.Card!=roster.Length||r.Say==null)return "stale";
        if(!r.TryCommit())return "expired";
        return Send(r.Say,true);
    }
    static void Draw(){
        long now=System.Environment.TickCount64;
        if(bubble==null||now<redraw)return;
        redraw=now+300;
        var text=string.Join("\n",box.Rows.Where(x=>now-x.At<14000).TakeLast(3)
          .Select(x=>$"{x.Seat}P{(x.Ai?" · AI":"")}　{x.Text}"));
        bubble.Text=text; bubble.Visible=text.Length>0&&!paused;
    }
    static void Mount(SceneTree tree){
        layer=new CanvasLayer{Layer=95};tree.Root.AddChild(layer);
        var bar=new HBoxContainer{Position=new Vector2(18,98)};
        layer.AddChild(bar);
        var button=new Button{Text="队聊",FocusMode=Control.FocusModeEnum.None};bar.AddChild(button);
        form=new HBoxContainer{Visible=false};bar.AddChild(form);
        editor=new LineEdit{PlaceholderText="发给本局队友和 AI · 最多80字",MaxLength=80,CustomMinimumSize=new Vector2(380,40)};
        form.AddChild(editor);
        var send=new Button{Text="发送"};form.AddChild(send);
        var mute=new Button{Text="静音",ToggleMode=true};form.AddChild(mute);
        bubble=new Label{Position=new Vector2(18,150),Size=new Vector2(500,1),AutowrapMode=TextServer.AutowrapMode.WordSmart,
            MouseFilter=Control.MouseFilterEnum.Ignore};
        bubble.AddThemeFontSizeOverride("font_size",21);
        bubble.AddThemeColorOverride("font_outline_color",Colors.Black);bubble.AddThemeConstantOverride("outline_size",6);
        layer.AddChild(bubble);
        var own=layer;
        button.Pressed+=()=>{if(layer!=own)return;form.Visible=!form.Visible;if(form.Visible)editor.GrabFocus();else editor.ReleaseFocus();};
        mute.Toggled+=on=>{if(layer!=own)return;paused=on;send.Disabled=on;editor.Editable=!on;redraw=0;};
        void Post(string value){
            if(layer!=own||editor==null||form==null)return;
            var result=Send(value.Trim(),false);
            if(result=="submitted"||result=="unknown"){send.Text="发送";editor.Clear();editor.ReleaseFocus();form.Visible=false;}
            else send.Text=result=="slow"?"稍后再发":"检查文字";
        }
        editor.TextSubmitted+=Post;send.Pressed+=()=>Post(editor.Text);
    }
    static long next;
    public static void Tick(){
        try{
            var now=System.Environment.TickCount64;
            if(now<next)return;
            next=now+160;
            var mgr=RunManager.Instance;var state=mgr.DebugOnlyGetState();var svc=mgr.NetService;
            if(net!=null&&!Live()){if(svc==net&&state==run&&net.IsConnected&&net.IsGameLoading){if(layer!=null)layer.Visible=false;return;}Clear();}
            if(net==null){
                if(state==null||state.IsGameOver||svc==null||svc.Type is not (NetGameType.Client or NetGameType.Host)
                  ||svc.IsGameLoading||!svc.IsConnected||state.Players.Count is <2 or >4||Engine.GetMainLoop() is not SceneTree tree)return;
                var me=LocalContext.GetMe(state);
                if(me==null||!LocalContext.IsMe(me)||me.NetId!=svc.NetId)return;
                var ids=state.Players.Select(p=>p.NetId).ToArray();
                if(ids.Distinct().Count()!=ids.Length||!ids.Contains(svc.NetId))return;
                if(!MessageTypes.TryGetMessageType(MessageTypes.TypeToId<TeamLine>(),out var type)||type!=typeof(TeamLine))return;
                run=state;net=svc;roster=ids;seat=Array.IndexOf(ids,svc.NetId)+1;
                net.RegisterMessageHandler<TeamLine>(OnLine);
                Mount(tree);
            }
            if(layer!=null)layer.Visible=true;
            Draw();
        }catch{Clear();next=System.Environment.TickCount64+5000;}
    }
}