using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LogiGroupPTZ.Services;

public sealed class SingleInstancePipe : IDisposable
{
    public const string PipeName = "LogiGroupPTZ_ControlPipe_v1";
    public const string MutexName = "LogiGroupPTZ_SingleInstance_v1";

    // Returns true if this process now owns the single-instance mutex (held until exit).
    // False means another instance is already running.
    public static bool TryAcquireSingleInstance(out Mutex mutex)
    {
        mutex = new Mutex(false, MutexName);
        try
        {
            return mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }
    private readonly CancellationTokenSource _cts = new();
    private Func<string[], Task<CliResult>>? _handler;

    public void StartServer(Func<string[], Task<CliResult>> handler)
    {
        _handler = handler;
        _ = Task.Run(ListenLoopAsync);
    }

    private async Task ListenLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(_cts.Token);
                using var reader = new StreamReader(server);
                using var writer = new StreamWriter(server) { AutoFlush = true };

                string? line = await reader.ReadLineAsync(_cts.Token);
                if (!string.IsNullOrEmpty(line) && _handler != null)
                {
                    string[] args = JsonSerializer.Deserialize<string[]>(line) ?? Array.Empty<string>();
                    CliResult res = await _handler(args);
                    await writer.WriteLineAsync(JsonSerializer.Serialize(res));
                }
            }
            catch (OperationCanceledException) { break; }
            catch { await Task.Delay(100); }
        }
    }

    public static bool TryForwardToRunningInstance(string[] args, out CliResult? result)
    {
        result = null;
        // Retry while the running instance finishes starting its pipe server.
        for (int attempt = 0; attempt < 25; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
                client.Connect(200);
                using var writer = new StreamWriter(client) { AutoFlush = true };
                using var reader = new StreamReader(client);

                writer.WriteLine(JsonSerializer.Serialize(args));
                string? resp = reader.ReadLine();
                if (!string.IsNullOrEmpty(resp))
                    result = JsonSerializer.Deserialize<CliResult>(resp);
                return true;
            }
            catch
            {
                Thread.Sleep(200);
            }
        }
        return false;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}

public sealed record CliResult(int ExitCode, string Message);
