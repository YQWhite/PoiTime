using ReportTimePlayer;
using System.Runtime.InteropServices;

namespace PoiTime.Portable;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        using var terminate = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(
            PosixSignal.SIGTERM, context => { context.Cancel = true; cancellation.Cancel(); });
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        try { return await ExecuteAsync(args, cancellation.Token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return 0; }
        catch (Exception ex)
        {
            Console.Error.WriteLine("PoiTime: " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> ExecuteAsync(string[] args, CancellationToken cancellation)
    {
        var remaining = args.ToList();
        string root = AppContext.BaseDirectory;
        if (remaining.Count > 0 && remaining[0] == "--data-dir")
        {
            if (remaining.Count < 2) throw new ArgumentException("--data-dir 需要目录参数。");
            root = remaining[1];
            remaining.RemoveRange(0, 2);
        }
        string command = remaining.Count == 0 ? "help" : remaining[0];
        remaining = remaining.Skip(1).ToList();
        if (command == "help" || command == "--help" || command == "-h")
        {
            Console.WriteLine("""
                PoiTime 跨平台报时（macOS / Linux，.NET 10）
                PoiTime.Portable [--data-dir DIR] COMMAND
                  list                    列出本地语音包
                  select ID               选择固定角色
                  random on|off           开关每小时随机角色
                  download ID NAME        从 kcwiki 下载 24 条整点语音
                  run [--once] [--dry-run] 常驻报时；Ctrl+C 退出
                默认数据目录为程序目录，沿用 config.json 和 voices/<id>/。
                run 每 5 秒重载配置，--once 检查一次后退出，--dry-run 只记录而不播放。
                macOS 使用系统 afplay；Linux 需安装含 ffplay 的 FFmpeg。
                """);
            return 0;
        }

        var library = new VoiceLibrary(root);
        switch (command)
        {
            case "list":
                RequireCount(remaining, 0);
                foreach (var pack in library.LoadPacks(Console.Error.WriteLine))
                    Console.WriteLine($"{pack.Id}\t{pack.Config.name}\t{pack.Config.voices.Count} 条可用语音");
                return 0;
            case "select":
                RequireCount(remaining, 1);
                VoiceLibrary.ValidateId(remaining[0]);
                if (!library.LoadPacks().Any(p => p.Id == remaining[0] && p.Config.voices.Count > 0))
                    throw new ArgumentException("未找到可用的本地语音包，请先 download。");
                library.SaveConfig(new Config { id = remaining[0], randomVoices = false });
                return 0;
            case "random":
                RequireCount(remaining, 1);
                if (remaining[0] != "on" && remaining[0] != "off") throw new ArgumentException("请使用 random on 或 random off。");
                var config = library.LoadConfig();
                config.randomVoices = remaining[0] == "on";
                if (!config.randomVoices && string.IsNullOrWhiteSpace(config.id)) config.id = "144";
                library.SaveConfig(config);
                return 0;
            case "download":
                RequireCount(remaining, 2);
                using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                    await VoiceDownloader.DownloadAsync(library, remaining[0], remaining[1], client, cancellation);
                Console.WriteLine("下载完成。");
                return 0;
            case "run":
                if (remaining.Any(a => a != "--once" && a != "--dry-run")) throw new ArgumentException("未知 run 参数。");
                await RunAsync(library, remaining.Contains("--once"), remaining.Contains("--dry-run"), cancellation);
                return 0;
            default: throw new ArgumentException("未知命令，请运行 help。");
        }
    }

    private static void RequireCount(List<string> args, int count)
    {
        if (args.Count != count) throw new ArgumentException("命令参数数量不正确，请运行 help。");
    }

    private static async Task RunAsync(VoiceLibrary library, bool once, bool dryRun, CancellationToken cancellation)
    {
        Directory.CreateDirectory(library.Root);
        // An exclusive file handle works on Windows, Linux and macOS. Do not delete it on exit:
        // unlinking a locked file could allow a second inode/instance on Unix.
        using var instance = new FileStream(Path.Combine(library.Root, ".poitime.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var packs = library.LoadPacks(Console.Error.WriteLine);
        if (!packs.Any(p => p.Config.voices.Count > 0)) throw new IOException("没有可用语音包，请先 download 或复制 voices 目录。");
        var scheduler = new AnnouncementScheduler(library.LoadConfig(), packs);
        scheduler.SelectForHour(DateTime.Now);
        Console.WriteLine($"PoiTime 正在运行，数据目录：{library.Root}");
        string special = dryRun ? null : SpecialVoice.TakeDueVoice(scheduler.CurrentPack, DateTime.Today);
        if (special != null) await PlayAsync(special);
        DateTime nextReload = DateTime.UtcNow.AddSeconds(5);
        do
        {
            cancellation.ThrowIfCancellationRequested();
            if (DateTime.UtcNow >= nextReload)
            {
                try
                {
                    var options = library.LoadConfig();
                    var updated = library.LoadPacks(Console.Error.WriteLine);
                    scheduler.Reload(options, updated);
                }
                catch (Exception ex) { Console.Error.WriteLine("重载失败，继续使用上次配置：" + ex.Message); }
                nextReload = DateTime.UtcNow.AddSeconds(5);
            }
            string file = scheduler.TakeDueVoice(DateTime.Now);
            if (file != null) await PlayAsync(file);
            if (!once) await Task.Delay(1000, cancellation);
        } while (!once);

        async Task PlayAsync(string file)
        {
            Console.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{scheduler.CurrentPack.Id}] {file}");
            if (dryRun) return;
            try { await AudioPlayer.PlayAsync(file, cancellation); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if (once) throw;
                Console.Error.WriteLine(ex.Message);
            }
        }
    }
}
