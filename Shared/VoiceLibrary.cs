using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReportTimePlayer
{
    public class Config
    {
        public string id { get; set; } = "144";
        public bool randomVoices { get; set; }
    }

    public class VoiceAnnouncement
    {
        public int hour { get; set; }
        public int minute { get; set; }
        public string fileName { get; set; }
    }

    public class SpecialAnnouncement
    {
        public string date { get; set; }
        public string fileName { get; set; }
    }

    public class VoiceFolderConfig
    {
        public int voiceCount { get; set; }
        public string name { get; set; }
        public List<VoiceAnnouncement> voices { get; set; }
        public SpecialAnnouncement special { get; set; }
    }

    public sealed class VoicePack
    {
        public string Id { get; }
        public string Folder { get; }
        public VoiceFolderConfig Config { get; }
        public VoicePack(string id, string folder, VoiceFolderConfig config)
        {
            Id = id;
            Folder = folder;
            Config = config;
        }

        public string ResolveFile(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            try
            {
                if (Path.IsPathRooted(fileName)) return null;
                // Accept pack-relative subdirectories, but never leave the pack directory.
                string root = Path.GetFullPath(Folder) + Path.DirectorySeparatorChar;
                string path = Path.GetFullPath(Path.Combine(Folder, fileName));
                var comparison = Path.DirectorySeparatorChar == '\\'
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                return path.StartsWith(root, comparison) ? path : null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return null;
            }
        }

        public bool IsPlayable(VoiceAnnouncement voice)
        {
            return voice != null && voice.hour >= 0 && voice.hour < 24 &&
                voice.minute >= 0 && voice.minute < 60 && File.Exists(ResolveFile(voice.fileName));
        }
    }

    public sealed class VoiceLibrary
    {
        public string Root { get; }
        public string ConfigPath => Path.Combine(Root, "config.json");
        public VoiceLibrary(string root) { Root = Path.GetFullPath(root); }

        public static void ValidateId(string id)
        {
            if (id == null || !Regex.IsMatch(id, @"\A[A-Za-z0-9_-]+\z"))
                throw new ArgumentException("语音包 ID 只能包含字母、数字、下划线和连字符。");
        }

        public Config LoadConfig()
        {
            if (!File.Exists(ConfigPath))
            {
                var defaults = new Config();
                SaveConfig(defaults);
                return defaults;
            }
            var config = JsonSerializer.Deserialize<Config>(File.ReadAllText(ConfigPath));
            if (config == null) throw new InvalidDataException("全局配置不能为空。");
            if (!config.randomVoices) ValidateId(config.id);
            return config;
        }

        public void SaveConfig(Config config)
        {
            if (!config.randomVoices) ValidateId(config.id);
            Directory.CreateDirectory(Root);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config,
                new JsonSerializerOptions { WriteIndented = true }));
        }

        public List<VoicePack> LoadPacks(Action<string> warning = null)
        {
            var result = new List<VoicePack>();
            string voices = Path.Combine(Root, "voices");
            if (!Directory.Exists(voices)) return result;
            foreach (string dir in Directory.GetDirectories(voices).OrderBy(p => p, StringComparer.Ordinal))
            {
                string configPath = Path.Combine(dir, "config.json");
                if (!File.Exists(configPath)) continue;
                try
                {
                    string id = Path.GetFileName(dir);
                    ValidateId(id);
                    var config = JsonSerializer.Deserialize<VoiceFolderConfig>(File.ReadAllText(configPath));
                    if (config == null) throw new InvalidDataException("语音配置不能为空。");
                    var pack = new VoicePack(id, dir, config);
                    // Invalid entries are ignored independently, so a partial pack stays useful.
                    config.voices = (config.voices ?? new List<VoiceAnnouncement>())
                        .Where(v => pack.IsPlayable(v)).ToList();
                    result.Add(pack);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                    ex is JsonException || ex is ArgumentException || ex is NotSupportedException)
                {
                    warning?.Invoke(configPath + ": " + ex.Message);
                }
            }
            return result;
        }
    }

    // Called on one event loop (WinForms UI thread or the portable host loop).
    public sealed class AnnouncementScheduler
    {
        private readonly Func<int, int> choose;
        private Config options;
        private List<VoicePack> packs;
        private DateTime? selectedHour;
        private readonly HashSet<DateTime> playedMinutes = new HashSet<DateTime>();
        public VoicePack CurrentPack { get; private set; }

        public AnnouncementScheduler(Config options, List<VoicePack> packs, Func<int, int> choose = null)
        {
            var random = new Random();
            this.choose = choose ?? (count => random.Next(count));
            Reload(options, packs);
        }

        public void Reload(Config config, List<VoicePack> availablePacks)
        {
            bool sameMode = options != null && options.randomVoices == config.randomVoices && options.id == config.id;
            string previousId = CurrentPack?.Id;
            options = config;
            packs = availablePacks;
            CurrentPack = sameMode ? packs.FirstOrDefault(p => p.Id == previousId) : null;
            if (!sameMode || CurrentPack == null) selectedHour = null;
            // Keep played minutes when reloading or switching packs: no duplicate announcements.
        }

        public void SelectForHour(DateTime now)
        {
            var hour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
            if (selectedHour == hour) return;
            selectedHour = hour;
            if (options.randomVoices)
            {
                var eligible = packs.Where(p => p.Config.voices.Any(v =>
                    v.hour == now.Hour && v.minute == 0 && p.IsPlayable(v))).ToList();
                CurrentPack = eligible.Count == 0 ? null : eligible[choose(eligible.Count)];
            }
            else CurrentPack = packs.FirstOrDefault(p => p.Id == options.id);
        }

        public string TakeDueVoice(DateTime now)
        {
            SelectForHour(now);
            var minute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
            // Retain two days of deduplication, including clock changes within that window.
            playedMinutes.RemoveWhere(t => t < now.Date.AddDays(-2));
            if (playedMinutes.Contains(minute) || CurrentPack == null) return null;
            var voice = CurrentPack.Config.voices.FirstOrDefault(v => v.hour == now.Hour &&
                v.minute == now.Minute && CurrentPack.IsPlayable(v));
            if (voice == null) return null;
            playedMinutes.Add(minute);
            return CurrentPack.ResolveFile(voice.fileName);
        }
    }

    public static class SpecialVoice
    {
        public static string TakeDueVoice(VoicePack pack, DateTime today)
        {
            var special = pack?.Config.special;
            DateTime date;
            if (special == null || !DateTime.TryParse(special.date, out date) || date.Date != today.Date)
                return null;
            string file = pack.ResolveFile(special.fileName);
            if (!File.Exists(file)) return null;
            string record = Path.Combine(pack.Folder, "lastSpecialPlayed.txt");
            string key = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (File.Exists(record) && File.ReadAllText(record).Trim() == key) return null;
            File.WriteAllText(record, key);
            return file;
        }
    }
}
