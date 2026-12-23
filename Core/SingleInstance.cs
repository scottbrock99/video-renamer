using System.IO.Pipes;
using System.Text;

namespace VideoRenamer.Core;

/// <summary>
/// Keeps one copy of the app running. A second launch (for example "Open with" on another PDF)
/// hands its file to the running copy over a named pipe and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    const string Id = "VideoRenamer-3F9A1C27";
    static string PipeName => $"{Id}-{Environment.UserName}";

    readonly Mutex mutex;
    readonly CancellationTokenSource cts = new();
    public bool IsFirst { get; }

    /// <summary>Raised on a background thread with the paths ("" = just show the window).</summary>
    public event Action<string>? MessageReceived;

    public SingleInstance()
    {
        mutex = new Mutex(true, $@"Local\{Id}", out bool first);
        IsFirst = first;
    }

    public void StartListening() => _ = Task.Run(ListenAsync);

    async Task ListenAsync()
    {
        while (!cts.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(cts.Token);
                using var reader = new StreamReader(server, Encoding.UTF8);
                string msg = await reader.ReadToEndAsync(cts.Token);
                MessageReceived?.Invoke(msg.Trim());
            }
            catch (OperationCanceledException) { return; }
            catch { await Task.Delay(200); }
        }
    }

    /// <summary>Sends a file path (or "") to the running copy. Returns false if it couldn't be reached.</summary>
    public static bool SendToRunning(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(2000);
            var bytes = Encoding.UTF8.GetBytes(message);
            client.Write(bytes, 0, bytes.Length);
            return true;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        cts.Cancel();
        if (IsFirst) { try { mutex.ReleaseMutex(); } catch { } }
        mutex.Dispose();
    }
}
