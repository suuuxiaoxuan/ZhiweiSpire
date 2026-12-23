#nullable enable
using System;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
namespace ZhiweiSpire;
internal static class Talk
{
    public const int MaxBytes=240;
    internal static readonly UTF8Encoding Utf=new(false,true);
    public static bool Valid(string? s){
        try{return s!=null && s.Length>0 && s==s.Trim() && s.EnumerateRunes().Count()<=80 &&
            !Regex.IsMatch(s,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]") && Utf.GetByteCount(s)<=MaxBytes;}
        catch(ArgumentException){return false;}
    }
    public static string? Decode(string data){
        try{var text=Utf.GetString(Convert.FromBase64String(data));return Valid(text)?text:null;}
        catch(FormatException){return null;}catch(ArgumentException){return null;}
    }
    public sealed record Line(int Id,int Seat,bool Ai,string Text,long At);
    public sealed class Inbox{
        public readonly Queue<Line> Rows=new();
        private int serial;
        private readonly Dictionary<int,long> last=new();
        public bool Ready(int seat,long now)=>seat is >=1 and <=4 && (!last.TryGetValue(seat,out var before)||now-before>=1500);
        public bool Append(int seat,bool ai,string text,long now){
            if(!Valid(text)||!Ready(seat,now))return false;
            last[seat]=now; Rows.Enqueue(new Line(++serial,seat,ai,text,now));
            if(Rows.Count>16)Rows.Dequeue();return true;
        }
    }
}