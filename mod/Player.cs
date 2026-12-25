#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Request = ZhiweiSpire.ProposalPipe.Request;

namespace ZhiweiSpire;

internal static partial class Snapshot
{
    // A card-only install (including a peer with just the DLL/manifest) cannot
    // become a full player just because it picked up a newer binary.
    internal static bool PlayerOn { get; set; }
    internal static bool PlayerOptIn(string executable)
    {
        try
        {
            if (!Path.IsPathFullyQualified(executable)) return false;
            var file = new FileInfo(Path.Combine(Path.GetDirectoryName(executable)!,"mods","ZhiweiSpire","ZhiweiSpire.player"));
            return file.Exists && file.Length == 9 && (file.Attributes & FileAttributes.ReparsePoint)==0 &&
                File.ReadAllText(file.FullName)=="player-v1";
        }
        catch { return false; }
    }

    private sealed record Row(string Kind, string Text, Tip[] Tips, int? RewardId=null);
    private sealed class RewardTag { public int Id; public bool Viewed; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object,RewardTag> Rewards=new();
    private static int rewardSerial;
    private static RewardTag RewardIdentity(object item)=>Rewards.GetValue(item,_=>new(){Id=++rewardSerial});
    private sealed class Menu
    {
        public readonly List<object> Keys = new();
        public readonly List<string> Info = new();
        public object? Atlas;
        public readonly List<Row> Rows = new();
        public readonly List<Action> Actions = new();
        public PlayScope? Scope;
        public int? Arrows;
        public bool RewardPage;
        public bool StopPlay;
        public bool HasActions => Actions.Count>0;
        public bool Blocked;
        public void Stop(string why)
        {
            Blocked=StopPlay=true;
            Actions.Clear(); Rows.Clear(); Info.Clear(); Info.Add(why);
        }
        public void Add(string kind,string text,object node,object subject,Action send,Tip[]? tips=null,int? rewardId=null)
        {
            if(Blocked || string.IsNullOrWhiteSpace(text))return;
            if(Rows.Count>=256){Stop("可选项过多，请手动操作。");return;}
            Keys.Add(node); Keys.Add(subject);
            Rows.Add(new Row(kind,text,tips??Array.Empty<Tip>(),rewardId));
            Actions.Add(send);
        }
        public object Export(string? token) => new {ticket=HasActions?token:null,info=Info,choices=Rows,atlas=Atlas};
    }

    private sealed record MenuPermit(string Token,object[] Keys,byte[] Board,long Deadline,PlayScope? Scope,int End);
    private static MenuPermit? options;
    internal static object ReadDeck()
    {
        if(!PlayerOn || Mode!=PlayMode.Direct)return FramePipe.Stop("outside");
        options=null; latest=null;
        return Capture(null,out _,out _,true);
    }
    // Compare the whole visible board except live teammates' fluctuating HP,
    // only for a local reward. Keep seat order, life/death, page, item and keys.
    private static bool SameRewardBoard(byte[] oldBoard, byte[] now, int index,Menu menu){
        if(!menu.RewardPage || index<0 || index>=menu.Rows.Count ||
           menu.Rows[index].Kind is not ("select" or "take" or "alternative" or "proceed" or "skip" or "confirm" or "back"))return false;
        static string Key(byte[] bytes){
            var root=System.Text.Json.Nodes.JsonNode.Parse(bytes)!;
            int seat=root["seat"]!.GetValue<int>();
            foreach(var p in root["party"]!.AsArray()){
                var s=p!["stats"];
                if(p["seat"]!.GetValue<int>()!=seat && s?["hp"]?.GetValue<int>() is >0)s["hp"]=1;
            }
            return root.ToJsonString();
        }
        return Key(oldBoard)==Key(now);
    }
    private static void OfferOption(Request req)
    {
        if (!PlayerOn || Mode!=PlayMode.Direct || !req.Direct || prompt!=null ||
            options is not { } old || old.Token!=req.Token)
        { req.Reply.TrySetResult("stale"); return; }
        // Card and menu receipts spend the same decision, even for a refusal.
        options=null; latest=null;
        string Submit()
        {
            if(req.Card!=0 || req.Enemy!=0 || req.Player!=0 || req.Option<1 || req.Option>256)return "invalid";
            if(!req.Active || Environment.TickCount64>=old.Deadline)return "expired";
            var board=Capture(req.Token,out _,out var current);
            if(current==null || !current.HasActions)return "stale";
            if(old.End==req.Option && old.Scope!=null){
                int i=req.Option-1;
                if(!Matches(old.Scope,current.Scope) || i>=current.Rows.Count || current.Rows[i].Kind!="end" ||
                    !ReferenceEquals(old.Keys[i*2],current.Keys[i*2]) ||
                    !ReferenceEquals(old.Keys[i*2+1],current.Keys[i*2+1]))return "stale";
            } else {
                if(!SameActors(old.Keys,current.Keys.ToArray()))return "stale";
                var bytes=JsonSerializer.SerializeToUtf8Bytes(board);
                if(!old.Board.AsSpan().SequenceEqual(bytes)&&!SameRewardBoard(old.Board,bytes,req.Option-1,current))return "stale";
            }
            if(req.Option>current.Actions.Count)return "invalid";
            if(Environment.TickCount64>=old.Deadline || !req.TryCommit())return "expired";
            // Invoke the freshly bound control only once, never an old delegate.
            // The engine may now enter another async screen. This is NOT settlement.
            try { current.Actions[req.Option-1](); return "submitted"; }
            catch { return "unknown"; }
        }
        try { req.Reply.TrySetResult(Submit()); }
        catch { req.Reply.TrySetResult("stale"); }
    }
}
