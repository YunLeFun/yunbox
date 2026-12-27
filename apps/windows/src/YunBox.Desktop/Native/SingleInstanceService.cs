using System.IO.Pipes;
using System.Text;

namespace YunBox.Desktop.Native;

/// <summary>Ensures a single main window instance and forwards <c>--repository</c> activations.</summary>
public sealed class SingleInstanceService : IDisposable
{
    private const string PipeName = "YunLeFun.YunBox.Desktop.SingleInstance.v1";
    private Mutex? _mutex;
    private CancellationTokenSource? _cts;
    private bool _isPrimary;

    public bool IsPrimary => _isPrimary;

    public bool TryAcquireOrForward(string? repositoryPath)
    {
        _mutex = new Mutex(initiallyOwned: true, $@"Local\{PipeName}", out var createdNew);
        _isPrimary = createdNew;
        if (createdNew) return true;

        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(timeout: 800);
            var payload = Encoding.UTF8.GetBytes(repositoryPath ?? "");
            client.Write(payload, 0, payload.Length);
            client.Flush();
        }
        catch
        {
            // Existing instance might be closing or busy.
        }
        return false;
    }

    public void StartListening(Action<string?> onActivate)
    {
        if (!_isPrimary) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var ms = new MemoryStream();
                    await server.CopyToAsync(ms, token).ConfigureAwait(false);
                    var text = Encoding.UTF8.GetString(ms.ToArray()).Trim();
                    onActivate(string.IsNullOrEmpty(text) ? null : text);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(150, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }, token);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        if (_isPrimary)
        {
            try { _mutex?.ReleaseMutex(); } catch { }
        }
        _mutex?.Dispose();
    }
}
