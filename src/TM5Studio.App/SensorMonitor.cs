using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace Studio;

public sealed class SensorMonitor
{
    readonly Func<ProcessStartInfo, Process> launch;
    public SensorMonitor() : this(info => Process.Start(info)!) { }
    internal SensorMonitor(Func<ProcessStartInfo, Process> launch) => this.launch = launch;
    CancellationTokenSource? active;
    public bool Polling => active != null;
    internal long LastSampleTick { get; private set; }
    public Reading[] Latest { get; private set; } = [];
    public string Status { get; private set; } = "";
    public event Action? Changed;

    public void Stop() => active?.Cancel();

    public async Task ToggleAsync()
    {
        if (Polling) { Stop(); return; }
        using var cancel = new CancellationTokenSource();
        active = cancel;
        var id = Guid.NewGuid();
        try
        {
            Latest = [];
            Status = "Поиск доступных датчиков…";
            Changed?.Invoke();
            using var pipe = new NamedPipeServerStream(Sensors.Pipe(id), PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var info = new ProcessStartInfo(Environment.ProcessPath!, $"--sensors {id:N} {HelperAccount.Current}")
                { UseShellExecute = true, Verb = "runas" };
            using var process = launch(info);
            cancel.CancelAfter(TimeSpan.FromSeconds(90));
            var connection = pipe.WaitForConnectionAsync(cancel.Token);
            var exit = process.WaitForExitAsync(cancel.Token);
            if (await Task.WhenAny(connection, exit) == exit)
            {
                await exit;
                Status = process.ExitCode == HelperAccount.Mismatch ? HelperAccount.Message : "Помощник датчиков завершился до подключения.";
                return;
            }
            await connection;
            using var input = new StreamReader(pipe);
            while (await input.ReadLineAsync(cancel.Token) is string line)
            {
                cancel.CancelAfter(TimeSpan.FromSeconds(30));
                LastSampleTick = MemCoreTrace.GetTickCount64();
                Latest = JsonSerializer.Deserialize<Reading[]>(line) ?? [];
                Status = "";
                Changed?.Invoke();
            }
            Status = "Процесс опроса завершился.";
        }
        catch (OperationCanceledException) { Status = "Опрос остановлен или время ожидания истекло."; }
        catch (Exception ex) { Status = "Опрос недоступен. " + ex.Message; }
        finally
        {
            cancel.Cancel();
            active = null;
            Latest = [];
            Changed?.Invoke();
        }
    }
}
