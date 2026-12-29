using System.Net.Sockets;
using System.Security.Authentication;

namespace DOFLauncher.RemoteHost;

internal static class LaunchPreparation
{
    // Start independent local tasks only after account verification. Neither task can launch a game.
    internal static async Task<T> ReadyAsync<T>(Func<CancellationToken, Task> ready,
        Func<CancellationToken, Task<T>> register, CancellationToken ct) where T : IAsyncDisposable
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task Check()
        {
            try { await ready(stop.Token); }
            catch { stop.Cancel(); throw; }
        }
        async Task<T> Register()
        {
            try { return await register(stop.Token); }
            catch { stop.Cancel(); throw; }
        }
        var ping = Check();
        var lease = Register();
        try
        {
            await Task.WhenAll(ping, lease);
            ct.ThrowIfCancellationRequested();
            return await lease;
        }
        catch
        {
            if (lease.IsCompletedSuccessfully) await lease.Result.DisposeAsync();
            throw;
        }
    }
}

// Owned by exactly one local registration. A slow/failed warm-up never blocks a real connection.
internal sealed class OneShotConnection<T> where T : class, IDisposable
{
    readonly object gate = new();
    bool started, taken;
    T? item;
    long expiresAt;
    CancellationToken stop;

    internal async Task PrepareAsync(Func<CancellationToken, Task<T>> connect, TimeSpan lifetime, CancellationToken ct)
    {
        lock (gate)
        {
            if (started || taken || ct.IsCancellationRequested) return;
            started = true;
            stop = ct;
            expiresAt = Environment.TickCount64 + (long)lifetime.TotalMilliseconds;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(lifetime);
        T? pending = null;
        try
        {
            pending = await connect(timeout.Token);
            lock (gate)
            {
                if (taken || timeout.IsCancellationRequested) return;
                item = pending;
                pending = null;
            }
            await Task.Delay(Timeout.Infinite, timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or
            OperationCanceledException or ObjectDisposedException) { /* Normal verified connect remains available. */ }
        finally
        {
            T? unused;
            lock (gate) { unused = item; item = null; }
            unused?.Dispose();
            pending?.Dispose();
        }
    }

    internal T? Take()
    {
        lock (gate)
        {
            taken = true;
            if (stop.IsCancellationRequested || Environment.TickCount64 >= expiresAt) return null;
            T? result = item;
            item = null;
            return result;
        }
    }
}
