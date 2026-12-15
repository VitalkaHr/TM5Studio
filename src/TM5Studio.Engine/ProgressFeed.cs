using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace Studio;

// Optional, one-way status channel. The stop event is independent of this stream.
public static class ProgressFeed
{
    static string Name(Guid id) => "TM5Studio.Progress." + id.ToString("N");

    public static async Task Receive(Guid id, Action<TestProgress?> update, CancellationToken token)
    {
        try
        {
            using var server = new NamedPipeServerStream(Name(id), PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await server.WaitForConnectionAsync(token);
            using var reader = new StreamReader(server);
            while (await reader.ReadLineAsync(token) is string line)
            {
                if (token.IsCancellationRequested) break;
                update(JsonSerializer.Deserialize<TestProgress>(line));
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or JsonException)
        { /* Log monitoring remains available. */ }
        finally { if (!token.IsCancellationRequested) update(null); }
    }

    internal static async Task Publish(Guid id, int pid, CancellationToken token)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", Name(id), PipeDirection.Out,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await client.ConnectAsync(2000, token).ConfigureAwait(false);
            using var process = Process.GetProcessById(pid);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            while (!token.IsCancellationRequested && !process.HasExited)
            {
                var value = Tm5Window.Read(process);
                await writer.WriteLineAsync(JsonSerializer.Serialize(value).AsMemory(), token).ConfigureAwait(false);
                await Task.Delay(750, token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException
            or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        { /* Never interrupt a running memory test if its window disappears. */ }
    }
}
