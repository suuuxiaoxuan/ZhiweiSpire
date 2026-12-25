#nullable disable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using ZhiweiSpire;

namespace Godot {
 public class CanvasLayer:Node{public int Layer;public bool Visible;public void AddChild(Node n){} public void QueueFree(){}}
 public struct Vector2{public float X,Y; public Vector2(float x,float y){X=x;Y=y;}
 public static Vector2 operator -(Vector2 a,Vector2 b)=>new(a.X-b.X,a.Y-b.Y);}
 public class Panel:Control{}
 public class Rect{public Vector2 Size=new(1920,1080);}
 public class TextServer{public enum AutowrapMode{WordSmart}}
 public class Colors{public static int Black=1;}
 public class Control:CanvasItem{
  public enum FocusModeEnum{None}public enum MouseFilterEnum{Stop,Pass,Ignore}
  public FocusModeEnum FocusMode; public MouseFilterEnum MouseFilter;
  public Vector2 Size,Position,CustomMinimumSize;
  public Rect GetViewportRect()=>new();public Vector2 GetGlobalMousePosition()=>new(); public TextServer.AutowrapMode AutowrapMode;
  public void AddThemeFontSizeOverride(string k,int x){}public void AddThemeColorOverride(string k,int x){}public void AddThemeConstantOverride(string k,int x){}
  public bool Visible; public void AddChild(Node n){}
 }
 public class HBoxContainer:Control{}
 public class Button:Control{public string Text;public bool ToggleMode,Disabled;public Action Pressed,ButtonDown,ButtonUp;public Action<bool> Toggled;}
 public class LineEdit:Control{public string PlaceholderText,Text; public int MaxLength;public bool Editable;public Action<string> TextSubmitted;
 public void GrabFocus(){}public void ReleaseFocus(){}public void Clear(){}}
}
namespace MegaCrit.Sts2.Core.Logging{public enum LogLevel{VeryDebug}}
namespace MegaCrit.Sts2.Core.Multiplayer.Transport{public enum NetTransferMode{Reliable}}
namespace MegaCrit.Sts2.Core.Multiplayer.Serialization {
 public interface INetMessage{}
 public class PacketWriter{
 public List<byte> bytes=new();public void WriteBool(bool x)=>bytes.Add((byte)(x?1:0));
 public void WriteByte(byte x,int n)=>bytes.Add(x);public void WriteBytes(byte[] x,int n)=>bytes.AddRange(x.Take(n));}
 public class PacketReader{public Queue<byte> bytes;public bool ReadBool()=>bytes.Dequeue()!=0;
 public byte ReadByte(int n)=>bytes.Dequeue();public void ReadBytes(byte[] x,int n){for(int i=0;i<n;i++)x[i]=bytes.Dequeue();}}
 public static class MessageTypes{public static int TypeToId<T>()=>1;public static bool TryGetMessageType(int i,out Type t){t=typeof(TeamLine);return true;}}
}
namespace MegaCrit.Sts2.Core.Multiplayer.Game{
 public class INetGameService{
 public ulong NetId=2;public bool IsConnected=true,IsGameLoading; public NetGameType Type=NetGameType.Client;
 public Action<TeamLine,ulong> receive;public TeamLine sent;
 public void SendMessage(TeamLine msg){sent=msg;}
 public void RegisterMessageHandler<T>(Action<TeamLine,ulong> h)=>receive=h;
 public void UnregisterMessageHandler<T>(Action<TeamLine,ulong> h)=>receive=null;
 }
}
namespace ZhiweiSpire{
 public class TeamCases{
 public static void Check(){
  void Assert(bool ok){if(!ok)throw new Exception("team contract");}
  var mgr=RunManager.Instance;var run=mgr.run;
  run.Players.AddRange(new[]{new Player{NetId=1},new Player{NetId=2}});
  Team.Tick();var net=mgr.NetService;
  var msg=new TeamLine{Text="看见灵魂啦！",Name="队友",Ai=false};var w=new PacketWriter();msg.Serialize(w);
  var copy=new TeamLine();copy.Deserialize(new PacketReader{bytes=new(w.bytes)});
  Assert(copy.Text==msg.Text&&copy.Name=="队友"&&!copy.Ai);net.receive(copy,77);net.receive(copy,1);net.receive(copy,1);
  JsonElement Lines()=>JsonSerializer.SerializeToElement(Team.Read()).GetProperty("lines");
  Assert(Lines().GetArrayLength()==1&&Lines()[0].GetProperty("Seat").GetInt32()==1);
  var encoded=Convert.ToBase64String(Talk.Utf.GetBytes("我来挂易伤"));
  var line="S1 "+Snapshot.Tag(run)+" 2 2 "+encoded+"\n";
  Assert(ProposalPipe.Parse(line,false)==null && ProposalPipe.Parse(line.Replace(encoded,"AA=="),true)==null);
  var q=ProposalPipe.Parse(line,true);Snapshot.PlayerOn=true;
  Assert(Team.Speak(q with {Player=1})=="stale");
  Assert(Team.Speak(q)=="submitted" && net.sent.Ai && net.sent.Text=="我来挂易伤");
  Assert(Team.Speak(q)=="expired"&&Team.Speak(ProposalPipe.Parse(line,true))=="slow");
  Assert(Lines().GetArrayLength()==2);
  Assert(!Talk.Valid(new string('文',81))&&!Talk.Valid("a\nb"));
  var inbox=new Talk.Inbox();for(int i=0;i<130;i++)Assert(inbox.Append(2,false,"a",i*2000,"甲"));
  Assert(inbox.Rows.Count==128&&inbox.Rows.Peek().Id==3);
  Assert(inbox.Append(2,false,"b",300000,"乙") && inbox.Rows.Peek().Name=="甲" && inbox.Rows.Last().Name=="乙");
  Assert(!Talk.Nick("伪造 [AI]")&&!Talk.Nick("xx\nyy")&&!Talk.Nick(new string('x',17)));
  var named=line.Replace("S1 ","S2 ").Replace(encoded,Convert.ToBase64String(Talk.Utf.GetBytes("甲"))+" "+encoded);
  Assert(ProposalPipe.Parse(named,true).Nick=="甲"&&ProposalPipe.Parse(named,false)==null);
  run.Players.Clear();Snapshot.PlayerOn=false;
 }
 }
}
