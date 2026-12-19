using System.Text.Json;
using ReportTimePlayer;

namespace PoiTime.Portable;

public static class VoiceDownloader
{
    public static async Task DownloadAsync(VoiceLibrary library, string id, string name,
        HttpClient client, CancellationToken cancellation)
    {
        VoiceLibrary.ValidateId(id);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请输入角色名称。");
        string root = Path.Combine(library.Root, "voices");
        Directory.CreateDirectory(root);
        string target = Path.Combine(root, id);
        if (Directory.Exists(target)) throw new IOException("语音包目录已存在，请先备份或移走该目录。");
        string staging = Path.Combine(root, ".download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var voices = new List<VoiceAnnouncement>();
            for (int hour = 0; hour < 24; hour++)
            {
                string file = $"{id}-{hour:D2}00.mp3";
                using var response = await client.GetAsync(
                    "https://zh.kcwiki.cn/wiki/Special:Redirect/file/" + file,
                    HttpCompletionOption.ResponseHeadersRead, cancellation);
                response.EnsureSuccessStatusCode();
                await using (var output = File.Create(Path.Combine(staging, file)))
                    await response.Content.CopyToAsync(output, cancellation);
                if (new FileInfo(Path.Combine(staging, file)).Length == 0)
                    throw new IOException("下载到了空语音文件：" + file);
                voices.Add(new VoiceAnnouncement { hour = hour, minute = 0, fileName = file });
            }
            var config = new VoiceFolderConfig { name = name, voiceCount = 24, voices = voices };
            await File.WriteAllTextAsync(Path.Combine(staging, "config.json"),
                JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }), cancellation);
            Directory.Move(staging, target);
        }
        finally
        {
            // Only this invocation's freshly created staging directory can be removed.
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }
}
