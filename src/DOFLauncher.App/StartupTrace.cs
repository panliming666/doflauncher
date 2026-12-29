using DOFLauncher.Core;
using System.Globalization;
using System.Text;

namespace DOFLauncher;

// Diagnostic only. Never use trace data to authorize a connection or decide
// whether to kill/restart anything. Do not copy player or packet log content.
internal enum BootStage { Process, Images, ImageIndex, Script, Sound, Interface, Channel, Connected, PreparingGame, Game }

internal sealed class StartupTrace(string root, int pid, DateTime startedUtc, long brokerOffset)
{
    const int Limit = 128 * 1024;
    string? clientLog;
    BootStage stage;

    internal static long BrokerLength(string root)
    {
        try { return new FileInfo(PathPolicy.Resolve(root, "客户端/runtime/remote-broker.log", true)).Length; }
        catch (Exception e) when (Missing(e)) { return 0; }
    }

    internal static bool Missing(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException;

    static string Read(string file, long offset)
    {
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (f.Length < offset) return "";
        f.Position = offset;
        byte[] b = new byte[Math.Min(Limit, f.Length - offset)];
        int n = f.ReadAtLeast(b, b.Length, throwOnEndOfStream:false);
        return Encoding.UTF8.GetString(b,0,n);
    }

    internal BootStage Poll()
    {
        void Advance(BootStage next) { if (next > stage) stage = next; }
        try
        {
            if (stage < BootStage.PreparingGame)
            {
                if (clientLog == null)
                {
                    string directory = PathPolicy.Resolve(root,"客户端/runtime/Logs",true);
                    foreach (var file in Directory.EnumerateFiles(directory,$"*-p{pid}-client.log"))
                    {
                        string name = Path.GetFileName(file);
                        if (!DateTime.TryParseExact(name.Split('-')[0], "yyyyMMdd'T'HHmmssfffffff'Z'",
                            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal, out var utc)
                            || utc < startedUtc.AddSeconds(-1) || utc > DateTime.UtcNow.AddSeconds(1)) continue;
                        clientLog = name;
                        break;
                    }
                }
                if (clientLog != null)
                {
                    var log = Read(PathPolicy.Resolve(root,"客户端/runtime/Logs/" + clientLog,true),0);
                    if (log.Contains("INIT NPK>> NPK Initial Start")) Advance(BootStage.Images);
                    if (log.Contains("INIT NPK>> NPK Initial Step1 Finish")) Advance(BootStage.ImageIndex);
                    if (log.Contains("INIT>> Image Packs are Finished")) Advance(BootStage.Script);
                    if (log.Contains("INIT>> RDAR System is Finished")) Advance(BootStage.Sound);
                    if (log.Contains("INIT>> AudioManager is Finished")) Advance(BootStage.Interface);
                    if (log.Contains("INIT>> initRDAR is Finished")) Advance(BootStage.Channel);
                    if (log.Contains("CHANNEL INFORM>>>> try connect normal channel")) Advance(BootStage.PreparingGame);
                }
            }
        }
        catch (Exception e) when (Missing(e)) { }
        try
        {
            var data = Read(PathPolicy.Resolve(root,"客户端/runtime/remote-broker.log",true),brokerOffset);
            foreach (var line in data.Split('\n'))
            {
                int at = line.IndexOf("opened port=",StringComparison.Ordinal);
                if (at < 0 || !line.Contains($" owner={pid} bridge=", StringComparison.Ordinal)) continue;
                var port = line[(at+12)..].Split(' ')[0];
                if (port == "7001") Advance(BootStage.Connected);
                else if (int.TryParse(port,out int number) && (number == 10019 || number is >= 20000 and <= 20018 || number == 20181))
                    Advance(BootStage.Game);
            }
        }
        catch (Exception e) when (Missing(e)) { }
        return stage;
    }
}
