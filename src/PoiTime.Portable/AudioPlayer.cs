using System.Diagnostics;

namespace PoiTime.Portable;

public static class AudioPlayer
{
    public static ProcessStartInfo CreateStartInfo(string platform, string file)
    {
        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        if (platform == "macos") info.FileName = "/usr/bin/afplay";
        else if (platform == "linux")
        {
            info.FileName = "ffplay";
            foreach (string arg in new[] { "-nodisp", "-autoexit", "-loglevel", "error" })
                info.ArgumentList.Add(arg);
        }
        else throw new PlatformNotSupportedException("Windows 请使用原有 PoiTime.exe 托盘版；跨平台版音频支持 macOS 和 Linux。");
        // Pass a full path as one argument. Never run file names through a shell.
        info.ArgumentList.Add(Path.GetFullPath(file));
        return info;
    }

    public static async Task PlayAsync(string file, CancellationToken cancellation)
    {
        string platform = OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : "windows";
        using var process = new Process { StartInfo = CreateStartInfo(platform, file) };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new IOException("无法启动音频播放器。Linux 请安装 FFmpeg（含 ffplay）；macOS 需要 /usr/bin/afplay。", ex);
        }
        var error = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            await process.WaitForExitAsync(cancellation);
            string detail = await error;
            if (process.ExitCode != 0) throw new IOException($"音频播放失败 ({process.ExitCode}): {detail.Trim()}");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}
