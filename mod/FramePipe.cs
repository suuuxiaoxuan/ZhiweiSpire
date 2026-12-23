#nullable enable
using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZhiweiSpire;

// One connection requests one frame. InOut is required by Node/libuv on Windows.
// The server never reads a byte and has no command parser, path or HTTP endpoint.
internal sealed class FramePipe
{
    internal const string Name = "ZhiweiSpire.Visible.v1";
    private static readonly JsonSerializerOptions Options = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 16,
        // Preserve UTF-8 instead of doubling the size of CJK tooltip text.
        // Still escape control characters; the framing and byte limit stay fixed.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    };
    private TaskCompletionSource<object>? pending;

    // Called by the scene thread. Nothing reads the game during idle frames.
    internal void Frame(Func<object> capture)
    {
        if (Volatile.Read(ref pending) == null) return;
        var ticket = Interlocked.Exchange(ref pending, null);
        if (ticket == null || ticket.Task.IsCompleted) return;
        try { ticket.TrySetResult(capture()); }
        catch (Exception) { ticket.TrySetResult(Stop("transition")); }
    }

    internal static object Stop(string status) => new { v = 1, status };

    internal async Task Serve(string pipeName, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                var ticket = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                Interlocked.Exchange(ref pending, ticket);
                object data;
                try { data = await ticket.Task.WaitAsync(TimeSpan.FromMilliseconds(1650), stop).ConfigureAwait(false); }
                catch (TimeoutException) { data = Stop("timeout"); }
                finally { Interlocked.CompareExchange(ref pending, null, ticket); }
                // All game objects have already been projected to detached values.
                var bytes = JsonSerializer.SerializeToUtf8Bytes(data, Options);
                if (bytes.Length > 256 * 1024)
                    bytes = JsonSerializer.SerializeToUtf8Bytes(Stop("oversize"), Options);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(750);
                await pipe.WriteAsync(bytes, deadline.Token).ConfigureAwait(false);
                await pipe.WriteAsync(new byte[] { 10 }, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                if (stop.IsCancellationRequested) return;
                await Task.Delay(300, stop).ConfigureAwait(false);
            }
        }
    }
}
