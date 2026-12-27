#nullable enable
using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ZhiweiSpire;

// One request per connection. The game chooses which endpoint to expose at
// startup. A confirmation-mode request cannot be upgraded by any wire field.
internal sealed class ProposalPipe
{
    internal const string Name = "ZhiweiSpire.Propose.v1";
    internal const string DirectName = "ZhiweiSpire.Direct.v1";
    internal sealed record Request(string Token, int Card, int Enemy, int Player, bool Direct = false, int Option = 0)
    {
        internal string? Reason {get;private set;}
        internal string Mismatch(string code){Reason=code;return "stale";}
        internal string? Nick {get;init;}
        internal string? Say {get;init;}
        internal readonly TaskCompletionSource<string> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal long Deadline { get; init; } = Environment.TickCount64 + (Direct ? 2000 : 30000);
        // CAS is the boundary between withdrawal and submitting to the engine.
        // Once committed, a timeout may be indeterminate, never "did not play".
        private int state; // pending / committed / withdrawn
        internal bool Active => Volatile.Read(ref state) == 0 && !Reply.Task.IsCompleted && Environment.TickCount64 < Deadline;
        internal bool TryCommit() => Active && Interlocked.CompareExchange(ref state, 1, 0) == 0;
        internal void Withdraw(string status)
        {
            int previous = Interlocked.CompareExchange(ref state, 2, 0);
            Reply.TrySetResult(previous == 1 ? "unknown" : status);
        }
    }

    internal bool ChatOnly {get;init;}
    private Request? pending;
    internal Request? Take() => Interlocked.Exchange(ref pending, null);

    internal static Request? Parse(string line, bool direct = false)
    {
        if (direct)
        {
            if(line.StartsWith("S2 ",StringComparison.Ordinal)){
                var named=Regex.Match(line,@"\AS2 ([a-f0-9]{32}) ([2-4]) ([1-4]) ([A-Za-z0-9+/=]{4,64}) ([A-Za-z0-9+/=]{4,320})\n\z");
                if(!named.Success || Talk.Decode(named.Groups[4].Value) is not {} nick || !Talk.Nick(nick) ||
                   Talk.Decode(named.Groups[5].Value) is not {} content)return null;
                return new Request(named.Groups[1].Value,int.Parse(named.Groups[2].Value),0,int.Parse(named.Groups[3].Value),true){Say=content,Nick=nick};
            }
            if(line.StartsWith("S1 ",StringComparison.Ordinal)){
                var say=Regex.Match(line,@"\AS1 ([a-f0-9]{32}) ([2-4]) ([1-4]) ([A-Za-z0-9+/=]{4,320})\n\z");
                if(!say.Success || Talk.Decode(say.Groups[4].Value) is not {} text)return null;
                return new Request(say.Groups[1].Value,int.Parse(say.Groups[2].Value),0,int.Parse(say.Groups[3].Value),true){Say=text};
            }
            if (line.StartsWith("A1 ", StringComparison.Ordinal))
            {
                var option=Regex.Match(line, @"\AA1 ([a-f0-9]{32}) ([1-9][0-9]{0,2})\n\z");
                if (!option.Success || int.Parse(option.Groups[2].Value)>256) return null;
                return new Request(option.Groups[1].Value,0,0,0,true,int.Parse(option.Groups[2].Value));
            }
            if (!line.StartsWith("D1 ", StringComparison.Ordinal)) return null;
            line = line[3..];
        }
        var m = Regex.Match(line, @"\A([a-f0-9]{32}) ([1-9]|[12][0-9]|3[0-2]) (0|[1-9][0-9]{0,5}) ([0-4])\n\z");
        if (!m.Success || (m.Groups[3].Value != "0" && m.Groups[4].Value != "0")) return null;
        return new Request(m.Groups[1].Value, int.Parse(m.Groups[2].Value),
            int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value), direct);
    }

    private async Task<string> Receive(NamedPipeServerStream pipe, CancellationToken stop, bool direct, Action<string?> explain)
    {
        using var read = CancellationTokenSource.CreateLinkedTokenSource(stop);
        read.CancelAfter(1500);
        byte[] buffer = new byte[448];
        int length = 0;
        while (length < buffer.Length)
        {
            int n = await pipe.ReadAsync(buffer.AsMemory(length), read.Token).ConfigureAwait(false);
            if (n == 0) return "invalid";
            length += n;
            if (Array.IndexOf(buffer, (byte)10, 0, length) >= 0) break;
        }
        var req = Parse(Encoding.ASCII.GetString(buffer, 0, length), direct);
        if (req == null || ChatOnly && req.Say==null) return "invalid";
        using var monitor = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var registration = stop.Register(() => req.Withdraw("cancelled"));
        var closed = pipe.ReadAsync(new byte[1].AsMemory(), monitor.Token).AsTask();
        Interlocked.Exchange(ref pending, req);
        try
        {
            var winner = await Task.WhenAny(req.Reply.Task, closed, Task.Delay(direct ? 2400 : 31000, monitor.Token)).ConfigureAwait(false);
            if (winner != req.Reply.Task) req.Withdraw(winner == closed ? "cancelled" : "expired");
            var result=await req.Reply.Task.ConfigureAwait(false);
            if(result=="stale")explain(req.Reason??"token");
            return result;
        }
        finally
        {
            Interlocked.CompareExchange(ref pending, null, req);
            monitor.Cancel();
            try { await closed.ConfigureAwait(false); } catch (Exception e) when (e is IOException or OperationCanceledException) { }
        }
    }

    internal async Task Serve(string pipeName, CancellationToken stop, bool direct = false)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                string? reason=null;
                var status = await Receive(pipe, stop, direct, value=>reason=value).ConfigureAwait(false);
                using var write = CancellationTokenSource.CreateLinkedTokenSource(stop);
                write.CancelAfter(900);
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { v = 1, status, reason }) + "\n"),
                    write.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException)
            {
                if (stop.IsCancellationRequested) return;
                await Task.Delay(200, stop).ConfigureAwait(false);
            }
        }
    }
}
