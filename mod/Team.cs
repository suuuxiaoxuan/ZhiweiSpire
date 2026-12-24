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
    public string? Name;
    public string Text;
    public void Serialize(PacketWriter w){
        if(!Talk.Valid(Text)||!Talk.Nick(Name))throw new ArgumentException();
        var bytes=Talk.Utf.GetBytes(Text);
        var nick=Talk.Utf.GetBytes(Name??"");
        w.WriteBool(Ai); w.WriteByte((byte)nick.Length,8);
        if(nick.Length!=0)w.WriteBytes(nick,nick.Length);
        w.WriteByte((byte)bytes.Length,8); w.WriteBytes(bytes,bytes.Length);
    }
    public void Deserialize(PacketReader r){
        Ai=r.ReadBool();
        Name=null;Text="";
        int count=r.ReadByte(8);
        if(count>48)return;
        if(count>0){
            var nick=new byte[count];r.ReadBytes(nick,count);
            try{Name=Talk.Utf.GetString(nick);}catch(System.Text.DecoderFallbackException){return;}
            if(!Talk.Nick(Name))return;
        }
        int n=r.ReadByte(8);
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
    static Button? toggle;
    static RichTextLabel? history;
    static Control? panel;
    static int painted,seen;
    static bool dragging;
    static bool loaded;
    static Vector2 offset;
    static readonly string Location=System.IO.Path.Combine(System.Environment.GetFolderPath(
        System.Environment.SpecialFolder.LocalApplicationData),"ZhiweiSpire","chat-position.txt");
    static Vector2 anchor=new(18,98);
    static void Position(bool save=false){
        if(panel==null)return;
        var area=panel.GetViewportRect().Size;
        if(dragging)anchor=panel.GetGlobalMousePosition()-offset;
        panel.Position=new Vector2(Math.Clamp(anchor.X,0,Math.Max(0,area.X-(form?.Visible==true?630:176))),
            Math.Clamp(anchor.Y,0,Math.Max(0,area.Y-(form?.Visible==true?345:80))));
        if(save)try{
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Location)!);
            System.IO.File.WriteAllText(Location,((int)panel.Position.X)+","+((int)panel.Position.Y));
        }catch{ /* Position is optional; no conversation data on disk. */ }
    }
    static bool paused;
    static long redraw;
    static string Room=>run==null?"":Snapshot.Tag(run);
    static void Clear(){
        var old=net;net=null;run=null;box=new();seat=0;paused=false;
        try{old?.UnregisterMessageHandler<TeamLine>(OnLine);}catch{}
        if(GodotObject.IsInstanceValid(layer))layer!.QueueFree();
        layer=null;editor=null;bubble=null;form=null;toggle=null;history=null;panel=null;dragging=false;painted=seen=0;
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
            if(box.Append(from,msg.Ai,msg.Text,System.Environment.TickCount64,msg.Name))redraw=0;
        }catch{}
    }
    public static object Read(){
        if(!Live()||paused)return FramePipe.Stop("outside");
        return new {v=1,status="ok",run=Room,seat,size=roster.Length,lines=box.Rows.ToArray()};
    }
    static string Send(string text,bool ai,string? name=null){
        if(!Live()||paused||!Talk.Nick(name)||!Talk.Valid(text))return "blocked";
        if(!box.Ready(seat,System.Environment.TickCount64))return "slow";
        try{
            net!.SendMessage(new TeamLine{Text=text,Ai=ai,Name=name});
            box.Append(seat,ai,text,System.Environment.TickCount64,name);redraw=0;return "submitted";
        }catch{return "unknown";}
    }
    public static string Speak(ProposalPipe.Request r){
        if(!Snapshot.PlayerOn||!r.Direct||!Live()||r.Token!=Room||r.Player!=seat||r.Card!=roster.Length||r.Say==null)return "stale";
        if(!r.TryCommit())return "expired";
        return Send(r.Say,true,r.Nick);
    }
    static string Show(Talk.Line x)=>$"P{x.Seat}{(x.Name.Length>0?" · "+x.Name:"")}{(x.Ai?" [AI]":"")}　{x.Text}";
    static void Draw(){
        long now=System.Environment.TickCount64;
        Position();
        if(bubble==null||history==null||toggle==null||form==null||now<redraw)return;
        redraw=now+300;
        int last=box.Rows.LastOrDefault()?.Id??0;
        if(form.Visible){
            if(last!=painted){
                history.Text=string.Join("\n",box.Rows.Select(Show));
                painted=last;
            }
            seen=last;
        }
        int unread=box.Rows.Count(x=>x.Id>seen&&x.Seat!=seat);
        toggle.Text=form.Visible?"收起":unread>0?$"队聊 ({unread})":"队聊";
        bubble.Text=string.Join("\n",box.Rows.Where(x=>now-x.At<14000).TakeLast(3).Select(Show));
        bubble.Visible=bubble.Text.Length>0&&!paused&&!form.Visible;
        history.Visible=form.Visible;
    }
    static void Mount(SceneTree tree){
        layer=new CanvasLayer{Layer=95};tree.Root.AddChild(layer);
        var own=layer;
        try{
            if(!loaded&&System.IO.File.Exists(Location)&&new System.IO.FileInfo(Location).Length<=32 &&
                System.IO.File.ReadAllText(Location).Split(',') is [var left,var top] &&
                int.TryParse(left,out int x)&&int.TryParse(top,out int y))anchor=new Vector2(x,y);
        }catch{}
        loaded=true;
        panel=new Control{Position=anchor,MouseFilter=Control.MouseFilterEnum.Ignore};
        layer.AddChild(panel);
        var bar=new HBoxContainer();panel.AddChild(bar);
        var grab=new Button{Text="拖动",FocusMode=Control.FocusModeEnum.None};
        bar.AddChild(grab);
        grab.ButtonDown+=()=>{if(layer!=own||panel==null)return;offset=panel.GetGlobalMousePosition()-panel.Position;dragging=true;};
        grab.ButtonUp+=()=>{if(layer!=own||!dragging)return;Position(true);dragging=false;};
        toggle=new Button{Text="队聊",FocusMode=Control.FocusModeEnum.None};bar.AddChild(toggle);
        var paper=new Panel{Position=new Vector2(0,48),Size=new Vector2(626,282),Visible=false};
        panel.AddChild(paper);
        history=new RichTextLabel{Position=new Vector2(10,6),Size=new Vector2(606,216),
            BbcodeEnabled=false,ScrollActive=true,ScrollFollowing=true,FocusMode=Control.FocusModeEnum.None};
        paper.AddChild(history);
        form=new HBoxContainer{Visible=false,Position=new Vector2(8,228)};paper.AddChild(form);
        var nick=new LineEdit{PlaceholderText="昵称",MaxLength=16,CustomMinimumSize=new Vector2(105,40)};
        form.AddChild(nick);
        editor=new LineEdit{PlaceholderText="本局队友和 AI 可见",MaxLength=80,CustomMinimumSize=new Vector2(310,40)};
        form.AddChild(editor);
        var send=new Button{Text="发送",FocusMode=Control.FocusModeEnum.None};form.AddChild(send);
        var mute=new Button{Text="静音",ToggleMode=true,FocusMode=Control.FocusModeEnum.None};form.AddChild(mute);
        bubble=new Label{Position=new Vector2(0,48),Size=new Vector2(500,1),AutowrapMode=TextServer.AutowrapMode.WordSmart,
            MouseFilter=Control.MouseFilterEnum.Ignore};
        bubble.AddThemeFontSizeOverride("font_size",21);
        bubble.AddThemeColorOverride("font_outline_color",Colors.Black);bubble.AddThemeConstantOverride("outline_size",6);
        panel.AddChild(bubble);
        void Toggle(){
            if(layer!=own||form==null||editor==null)return;
            paper.Visible=form.Visible=!form.Visible;
            if(!form.Visible){editor.ReleaseFocus();nick.ReleaseFocus();}
            redraw=0;Draw();
        }
        toggle.Pressed+=Toggle;
        mute.Toggled+=on=>{if(layer!=own)return;paused=on;send.Disabled=on;editor.Editable=!on;redraw=0;};
        void Post(string value){
            if(layer!=own||editor==null||form==null||!form.Visible)return;
            var result=Send(value.Trim(),false,nick.Text.Trim());
            if(result=="submitted"||result=="unknown"){
                send.Text=result=="unknown"?"未确认":"发送";editor.Clear();editor.ReleaseFocus();redraw=0;
            }else send.Text=result=="slow"?"稍后":"检查文字";
        }
        editor.TextSubmitted+=Post;send.Pressed+=()=>Post(editor.Text);
    }
    static long next;
    public static void Tick(){
        try{
            var now=System.Environment.TickCount64;
            if(dragging)Position();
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
