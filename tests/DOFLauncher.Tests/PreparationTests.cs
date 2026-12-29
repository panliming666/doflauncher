using DOFLauncher.RemoteHost;

internal static class PreparationTests
{
    sealed class Lease : IDisposable, IAsyncDisposable
    {
        public int Disposals;
        public void Dispose() => Interlocked.Increment(ref Disposals);
        public ValueTask DisposeAsync() { Dispose(); return default; }
    }

    static void Check(bool value)
    {
        if (!value) throw new Exception("unexpected connection state");
    }

    internal static async Task Run(Func<string, Func<Task>, Task> test)
    {
        await test("组件就绪与频道登记并行，等待两者全部完成", async () => {
            var ping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var lease = new Lease();
            bool registered = false;
            var task = LaunchPreparation.ReadyAsync(_ => ping.Task, _ => {
                registered = true; return Task.FromResult(lease);
            }, default);
            Check(registered && !task.IsCompleted);
            ping.SetResult();
            await using var result = await task.WaitAsync(TimeSpan.FromSeconds(2));
            Check(result == lease && lease.Disposals == 0);
        });
        await test("组件检查失败时注销已经登记的频道", async () => {
            var ping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var lease = new Lease();
            var task = LaunchPreparation.ReadyAsync(_ => ping.Task, _ => Task.FromResult(lease), default);
            ping.SetException(new IOException("ping failed"));
            try { await task; throw new Exception("unexpected success"); }
            catch (IOException) { Check(lease.Disposals == 1); }
        });
        await test("频道登记失败时中止组件等待并保留错误", async () => {
            try {
                await LaunchPreparation.ReadyAsync(ct => Task.Delay(Timeout.Infinite,ct),
                    _ => Task.FromException<Lease>(new IOException("registration failed")),default)
                    .WaitAsync(TimeSpan.FromSeconds(2));
                throw new Exception("unexpected success");
            }
            catch(IOException e) { Check(e.Message=="registration failed"); }
        });
        await test("预连接按实例隔离，只能领取一次，交付后不由缓存释放", async () => {
            using var end = new CancellationTokenSource();
            var a = new OneShotConnection<Lease>();
            var b = new OneShotConnection<Lease>();
            var x = new Lease();
            var y = new Lease();
            var ttl = TimeSpan.FromSeconds(3);
            var first = a.PrepareAsync(_ => Task.FromResult(x),ttl,end.Token);
            var other = b.PrepareAsync(_ => Task.FromResult(y),ttl,end.Token);
            await a.PrepareAsync(_ => throw new Exception("second warmup"),ttl,end.Token);
            Check(a.Take()==x && a.Take()==null);
            end.Cancel();
            await Task.WhenAll(first,other);
            Check(x.Disposals==0 && y.Disposals==1 && b.Take()==null);
            x.Dispose();
        });
        await test("预连接超时或失败可直接回到正常连接", async () => {
            var a = new OneShotConnection<Lease>();
            var x = new Lease();
            await a.PrepareAsync(_=>Task.FromResult(x),TimeSpan.FromMilliseconds(40),default);
            Check(a.Take()==null && x.Disposals==1);
            var b = new OneShotConnection<Lease>();
            await b.PrepareAsync(_=>throw new IOException(),TimeSpan.FromSeconds(1),default);
            Check(b.Take()==null);
        });
        await test("实际请求先到不阻塞，迟到的预连接立即回收", async () => {
            var a = new OneShotConnection<Lease>();
            var wait = new TaskCompletionSource<Lease>(TaskCreationOptions.RunContinuationsAsynchronously);
            var x = new Lease();
            var t = a.PrepareAsync(_=>wait.Task,TimeSpan.FromSeconds(10),default);
            Check(a.Take()==null);
            wait.SetResult(x);
            await t.WaitAsync(TimeSpan.FromSeconds(1));
            Check(x.Disposals==1 && a.Take()==null);
        });
    }
}
