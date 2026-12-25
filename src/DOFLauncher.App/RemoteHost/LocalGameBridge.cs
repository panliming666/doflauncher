using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace DOFLauncher.RemoteHost;

// The bridge only starts the selected local client; it never receives the account password.
internal sealed class LocalGameBridge:IDisposable
{
    private const string LocalHost="127.0.0.1";
    private const int ChannelPort=7001;
    private readonly Process component;
    private readonly HttpClient http;
    private readonly int port;
    private readonly string gamePath;
    private int? launchedGamePid;
    internal bool IsRunning=>!component.HasExited;
    internal int ProcessId=>IsRunning?component.Id:throw new IOException("本机组件已退出。");
    internal int? LaunchedGamePid
    {
        get
        {
            if(launchedGamePid.HasValue)return launchedGamePid;
            using var owner=RemoteProcessIdentity.Open(component.Id,component.StartInfo.FileName);
            int? found=null;
            foreach(var candidate in Process.GetProcessesByName("DNF"))
            {
                using(candidate)
                try
                {
                    using var child=RemoteProcessIdentity.Open(candidate.Id,gamePath);
                    if(!child.IsChildOf(owner))continue;
                    if(found.HasValue)throw new IOException("本次组件创建了多个游戏，无法确认启动结果。");
                    found=candidate.Id;
                }
                catch(Exception ex) when(RemoteProcessIdentity.Unavailable(ex)||ex is InvalidDataException) { }
            }
            return launchedGamePid=found;
        }
        private set { launchedGamePid=value; }
    }
    internal LocalGameBridge(string program,string directory,string client,IEnumerable<string>? serverSecrets=null)
    {
        gamePath=Path.GetFullPath(Path.Combine(client,"DNF.exe"));
        RemoteLaunchPaths.RequireRegularFile(program);
        RemoteLaunchPaths.RequireRegularFile(Path.ChangeExtension(program,".dll"));
        using(var reservation=new TcpListener(IPAddress.Loopback,0))
        {
            reservation.ExclusiveAddressUse=true;
            reservation.Start();
            port=((IPEndPoint)reservation.LocalEndpoint).Port;
        }
        var info=new ProcessStartInfo(program)
        {
            UseShellExecute=false,WorkingDirectory=directory,CreateNoWindow=true,
            WindowStyle=ProcessWindowStyle.Hidden,ArgumentList={"--port",port.ToString()}
        };
        info.Environment.Remove("CN100_MYSQL_CONNECTION");
        foreach(string key in serverSecrets??Array.Empty<string>())info.Environment.Remove(key);
        info.Environment.Remove("DNF_MULTI_CLIENT");
        component=Process.Start(info)??throw new IOException("本机组件未启动。");
        http=new HttpClient(new SocketsHttpHandler {
            UseProxy=false,AllowAutoRedirect=false,UseCookies=false,
            ConnectTimeout=TimeSpan.FromSeconds(2)
        })
        {
            BaseAddress=new Uri($"http://{LocalHost}:{port}/"),
            Timeout=TimeSpan.FromSeconds(15),MaxResponseContentBufferSize=65536
        };
        http.DefaultRequestHeaders.ConnectionClose=true;
    }

    internal async Task ReadyAsync(CancellationToken cancel)
    {
        using var ready=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        ready.CancelAfter(TimeSpan.FromSeconds(12));
        while(!component.HasExited)
        {
            await Task.Delay(120,ready.Token);
            try
            {
                using var ping=await http.GetAsync("api/ping",ready.Token);
                if(ping.IsSuccessStatusCode&&!component.HasExited)
                {
                    using var json=JsonDocument.Parse(await ping.Content.ReadAsByteArrayAsync(ready.Token));
                    if(HasOk(json.RootElement))return;
                }
            }
            catch(HttpRequestException){ }
        }
        throw new IOException("本机游戏组件已退出。");
    }

    private static bool HasOk(JsonElement root)
        => root.ValueKind==JsonValueKind.Object &&
            ((root.TryGetProperty("ok",out var ok)||root.TryGetProperty("Ok",out ok))
                &&ok.ValueKind==JsonValueKind.True);

    internal async Task<bool> LaunchAsync(string account,string clientDir,CancellationToken cancel)
    {
        if(component.HasExited)throw new IOException("本机组件已退出。");
        byte[] json=JsonSerializer.SerializeToUtf8Bytes(new {clientDir,account,host=LocalHost,port=ChannelPort});
        try
        {
            using var body=new ByteArrayContent(json);
            body.Headers.ContentType=new MediaTypeHeaderValue("application/json");
            using var response=await http.PostAsync("api/launch",body,cancel);
            using var parsed=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel));
            bool accepted=response.IsSuccessStatusCode&&HasOk(parsed.RootElement);
            if(accepted && (parsed.RootElement.TryGetProperty("pid",out var pid)||parsed.RootElement.TryGetProperty("Pid",out pid)) &&
                pid.TryGetInt32(out int id) && id>0)
            {
                using var owner=RemoteProcessIdentity.Open(component.Id,component.StartInfo.FileName);
                using var game=RemoteProcessIdentity.Open(id,gamePath);
                if(!game.IsChildOf(owner)||launchedGamePid is int found&&found!=id)
                    throw new IOException("本机组件返回的游戏进程归属不一致。");
                LaunchedGamePid=id;
            }
            return accepted;
        }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    public void Dispose()
    {
        http.Dispose();
        // 仅回收本次创建的短时组件，绝不结束游戏或其他启动器创建的实例。
        try
        {
            if(!component.HasExited)
            {
                component.Kill(entireProcessTree:false);
                component.WaitForExit(2500);
            }
        }
        catch(InvalidOperationException){ }
        finally { component.Dispose(); }
    }
}
