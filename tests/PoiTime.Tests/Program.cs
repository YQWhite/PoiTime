using System.Diagnostics;
using System.Net;
using System.Text.Json;
using PoiTime.Portable;
using ReportTimePlayer;

int passed = 0;
int failed = 0;
var noon = new DateTime(2026, 12, 19, 12, 0, 0);
await Test("Legacy configuration and compact random JSON", () =>
{
    using var f = new Fixture();
    File.WriteAllText(f.Library.ConfigPath, "{\"id\":\"080a\"}");
    Equal("080a", f.Library.LoadConfig().id);
    Equal(false, f.Library.LoadConfig().randomVoices);
    File.WriteAllText(f.Library.ConfigPath, "{\"id\":\"\",\"randomVoices\":true}");
    Equal(true, f.Library.LoadConfig().randomVoices);
});
await Test("Missing global config creates compatible defaults", () =>
{
    using var f = new Fixture();
    Equal("144", f.Library.LoadConfig().id);
    Equal(false, f.Library.LoadConfig().randomVoices);
});
await Test("Corrupt and null global config fail without overwriting data", () =>
{
    using var f = new Fixture();
    foreach (string json in new[] { "{", "null" })
    {
        File.WriteAllText(f.Library.ConfigPath, json);
        Throws<Exception>(() => f.Library.LoadConfig());
        Equal(json, File.ReadAllText(f.Library.ConfigPath));
    }
});
await Test("IDs reject path traversal and absolute paths", () =>
{
    foreach (string id in new[] { "../outside", "..", "/tmp/a", "a/b", "a\\b", "", "a\nb" })
        Throws<ArgumentException>(() => VoiceLibrary.ValidateId(id));
    foreach (string id in new[] { "080a", "144", "test-pack_1" }) VoiceLibrary.ValidateId(id);
});
await Test("Catalog skips corrupt packs and filters missing or invalid entries", () =>
{
    using var f = new Fixture();
    var p = f.Pack("a", 12);
    p.Config.voices.AddRange(new[] {
        new VoiceAnnouncement { hour = 25, minute = 0, fileName = "12.mp3" },
        new VoiceAnnouncement { hour = 12, minute = 61, fileName = "12.mp3" },
        new VoiceAnnouncement { hour = 12, minute = 0, fileName = "missing.mp3" }, null,
        new VoiceAnnouncement { hour = 12, minute = 0, fileName = "\0invalid.mp3" },
        new VoiceAnnouncement { hour = 12, minute = 0, fileName = "../outside.mp3" }
    });
    f.Save(p);
    Directory.CreateDirectory(Path.Combine(f.Root, "voices", "bad"));
    File.WriteAllText(Path.Combine(f.Root, "voices", "bad", "config.json"), "{");
    var warnings = new List<string>();
    var packs = f.Library.LoadPacks(warnings.Add);
    Equal(1, packs.Count);
    Equal(1, packs[0].Config.voices.Count);
    Equal(1, warnings.Count);
});
await Test("Hourly random chooses once per hour and uses the corresponding hour file", () =>
{
    using var f = new Fixture();
    f.Pack("a", 12, 13); f.Pack("b", 12, 13);
    int draws = 0;
    var s = new AnnouncementScheduler(new Config { randomVoices = true }, f.Library.LoadPacks(), n => draws++ % n);
    Equal(f.File("a", 12), s.TakeDueVoice(noon));
    Equal(null, s.TakeDueVoice(noon.AddSeconds(1)));
    s.SelectForHour(noon.AddMinutes(45));
    Equal("a", s.CurrentPack.Id);
    Equal(1, draws);
    Equal(f.File("b", 13), s.TakeDueVoice(noon.AddHours(1)));
    Equal(2, draws);
});
await Test("Random candidates must have the current hourly file", () =>
{
    using var f = new Fixture();
    f.Pack("missing", 13); f.Pack("good", 12); f.Pack("deleted", 12);
    File.Delete(f.File("deleted", 12));
    int candidates = 0;
    var s = new AnnouncementScheduler(new Config { randomVoices = true }, f.Library.LoadPacks(), n => { candidates = n; return 0; });
    Equal(f.File("good", 12), s.TakeDueVoice(noon));
    Equal(1, candidates);
});
await Test("Random empty library and unavailable hours are safe", () =>
{
    using var f = new Fixture();
    var s = new AnnouncementScheduler(new Config { randomVoices = true }, f.Library.LoadPacks(), _ => throw new Exception("Unexpected draw"));
    Equal(null, s.TakeDueVoice(noon));
    f.Pack("a", 13);
    s.Reload(new Config { randomVoices = true }, f.Library.LoadPacks());
    Equal(null, s.TakeDueVoice(noon));
});
await Test("Single pack may repeat across hours", () =>
{
    using var f = new Fixture(); f.Pack("a", 12, 13);
    var s = new AnnouncementScheduler(new Config { randomVoices = true }, f.Library.LoadPacks());
    Equal(f.File("a", 12), s.TakeDueVoice(noon));
    Equal(f.File("a", 13), s.TakeDueVoice(noon.AddHours(1)));
});
await Test("Daily and midnight rollover are not blocked by deduplication", () =>
{
    using var f = new Fixture(); f.Pack("a", 0, 12, 23);
    var s = new AnnouncementScheduler(new Config { id = "a" }, f.Library.LoadPacks());
    Equal(f.File("a", 12), s.TakeDueVoice(noon));
    Equal(null, s.TakeDueVoice(noon.AddSeconds(1)));
    Equal(f.File("a", 23), s.TakeDueVoice(noon.Date.AddHours(23)));
    Equal(f.File("a", 0), s.TakeDueVoice(noon.Date.AddDays(1)));
    Equal(f.File("a", 12), s.TakeDueVoice(noon.AddDays(1)));
    Equal(f.File("a", 12), s.TakeDueVoice(noon.AddDays(2)));
});
await Test("Fixed mode retains custom minutes and tolerates delayed ticks", () =>
{
    using var f = new Fixture(); var p = f.Pack("a", 12);
    p.Config.voices[0].minute = 30; f.Save(p);
    var s = new AnnouncementScheduler(new Config { id = "a" }, f.Library.LoadPacks());
    Equal(null, s.TakeDueVoice(noon));
    Equal(f.File("a", 12), s.TakeDueVoice(noon.AddMinutes(30).AddSeconds(59)));
    Equal(null, s.TakeDueVoice(noon.AddMinutes(31)));
});
await Test("Reload keeps the hourly choice and deduplication", () =>
{
    using var f = new Fixture(); f.Pack("a", 12); f.Pack("b", 12);
    int draws = 0;
    var config = new Config { randomVoices = true };
    var s = new AnnouncementScheduler(config, f.Library.LoadPacks(), _ => { draws++; return 1; });
    Equal(f.File("b", 12), s.TakeDueVoice(noon));
    s.Reload(new Config { randomVoices = true }, f.Library.LoadPacks());
    Equal(null, s.TakeDueVoice(noon.AddSeconds(5)));
    Equal("b", s.CurrentPack.Id);
    Equal(1, draws);
    s.Reload(new Config { id = "a" }, f.Library.LoadPacks());
    Equal(null, s.TakeDueVoice(noon.AddSeconds(6)));
    Equal("a", s.CurrentPack.Id);
});
await Test("Special voice date and persistent once-only marker", () =>
{
    using var f = new Fixture(); var p = f.Pack("a", 12);
    p.Config.special = new SpecialAnnouncement { date = "2026-12-19", fileName = "12.mp3" };
    Equal(null, SpecialVoice.TakeDueVoice(p, noon.AddDays(-1)));
    Equal(f.File("a", 12), SpecialVoice.TakeDueVoice(p, noon));
    Equal(null, SpecialVoice.TakeDueVoice(p, noon));
    f.Save(p);
    Equal(null, SpecialVoice.TakeDueVoice(f.Library.LoadPacks()[0], noon));
});
await Test("Missing special file does not create a played marker", () =>
{
    using var f = new Fixture(); var p = f.Pack("a", 12);
    p.Config.special = new SpecialAnnouncement { date = "2026-12-19", fileName = "missing.mp3" };
    Equal(null, SpecialVoice.TakeDueVoice(p, noon));
    Equal(false, File.Exists(Path.Combine(p.Folder, "lastSpecialPlayed.txt")));
});
await Test("Audio arguments preserve spaces, Unicode, and shell metacharacters", () =>
{
    string file = Path.GetFullPath("语音 pack $() & quoted ' name.mp3");
    foreach (string platform in new[] { "linux", "macos" })
    {
        var info = AudioPlayer.CreateStartInfo(platform, file);
        Equal(false, info.UseShellExecute);
        Equal(file, info.ArgumentList.Last());
        Equal(platform == "linux" ? 5 : 1, info.ArgumentList.Count);
    }
    Throws<PlatformNotSupportedException>(() => AudioPlayer.CreateStartInfo("windows", file));
});
await AsyncTest("Download creates all 24 files and a compatible config", async () =>
{
    using var f = new Fixture(); using var handler = new FakeHttp(); using var client = new HttpClient(handler);
    await VoiceDownloader.DownloadAsync(f.Library, "080a", "时雨", client, default);
    var p = f.Library.LoadPacks().Single();
    Equal(24, handler.Requests.Count); Equal(24, p.Config.voices.Count); Equal("时雨", p.Config.name);
    Equal(true, handler.Requests[0].EndsWith("080a-0000.mp3"));
    Equal(true, handler.Requests[23].EndsWith("080a-2300.mp3"));
    Equal(false, Directory.GetDirectories(Path.Combine(f.Root, "voices")).Any(p => Path.GetFileName(p).StartsWith(".download-")));
});
await AsyncTest("Failed download removes only its staging data and preserves existing packs", async () =>
{
    using var f = new Fixture(); f.Pack("existing", 12);
    using var handler = new FakeHttp { FailAt = 3 }; using var client = new HttpClient(handler);
    await ThrowsAsync<HttpRequestException>(() => VoiceDownloader.DownloadAsync(f.Library, "new", "New", client, default));
    Equal(true, File.Exists(f.File("existing", 12)));
    Equal(false, Directory.Exists(Path.Combine(f.Root, "voices", "new")));
    Equal(1, Directory.GetDirectories(Path.Combine(f.Root, "voices")).Length);
    await ThrowsAsync<IOException>(() => VoiceDownloader.DownloadAsync(f.Library, "existing", "Old", client, default));
});
await AsyncTest("Cancellation cleans partial downloads", async () =>
{
    using var f = new Fixture(); using var handler = new FakeHttp(); using var client = new HttpClient(handler);
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
    await ThrowsAsync<OperationCanceledException>(() => VoiceDownloader.DownloadAsync(f.Library, "new", "New", client, cancelled.Token));
    Equal(0, Directory.GetDirectories(Path.Combine(f.Root, "voices")).Length);
});
await AsyncTest("CLI help, list, select, random, dry run, and error exit codes", async () =>
{
    using var f = new Fixture();
    var p = f.Pack("080a", DateTime.Now.Hour);
    p.Config.voices[0].minute = DateTime.Now.Minute; f.Save(p);
    Equal(0, (await Cli(f, "help")).Code);
    var list = await Cli(f, "list"); Equal(0, list.Code); Contains("080a", list.Output);
    Equal(0, (await Cli(f, "select", "080a")).Code);
    Equal("080a", f.Library.LoadConfig().id);
    var run = await Cli(f, "run", "--once", "--dry-run");
    Equal(0, run.Code); Contains("[080a]", run.Output);
    Equal(0, (await Cli(f, "random", "on")).Code); Equal(true, f.Library.LoadConfig().randomVoices);
    Equal(0, (await Cli(f, "random", "off")).Code); Equal(false, f.Library.LoadConfig().randomVoices);
    Equal(1, (await Cli(f, "select", "../outside")).Code);
    Equal(1, (await Cli(f, "run", "--bad")).Code);
    Equal(1, (await Cli(f, "unknown")).Code);
});
await AsyncTest("CLI refuses a second host for the same data directory", async () =>
{
    using var f = new Fixture(); f.Pack("a", DateTime.Now.Hour);
    f.Library.SaveConfig(new Config { id = "a" });
    using var first = StartCli(f, "run", "--dry-run");
    try
    {
        string line = await first.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Contains("PoiTime", line);
        Equal(1, (await Cli(f, "run", "--once", "--dry-run")).Code);
    }
    finally { first.Kill(entireProcessTree: true); await first.WaitForExitAsync(); }
    Equal(0, (await Cli(f, "run", "--once", "--dry-run")).Code);
});

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

Task Test(string name, Action action) => AsyncTest(name, () => { action(); return Task.CompletedTask; });
async Task AsyncTest(string name, Func<Task> action)
{
    try { await action(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; Console.Error.WriteLine("FAIL " + name + ": " + ex); }
}
static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected ?? (object)"<null>"}, got {actual ?? (object)"<null>"}");
}
static void Contains(string expected, string actual)
{
    if (actual == null || !actual.Contains(expected)) throw new Exception("Missing output: " + expected + " in " + actual);
}
static void Throws<T>(Action action) where T : Exception
{
    try { action(); } catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}
static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
{
    try { await action(); } catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}
static Process StartCli(Fixture f, params string[] args)
{
    var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    info.ArgumentList.Add(typeof(PoiTime.Portable.Program).Assembly.Location);
    info.ArgumentList.Add("--data-dir"); info.ArgumentList.Add(f.Root);
    foreach (string arg in args) info.ArgumentList.Add(arg);
    return Process.Start(info);
}
static async Task<(int Code, string Output)> Cli(Fixture f, params string[] args)
{
    using var process = StartCli(f, args);
    var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
    catch { process.Kill(entireProcessTree: true); throw; }
    return (process.ExitCode, await output + await error);
}

sealed class Fixture : IDisposable
{
    public string Root { get; } = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
    public VoiceLibrary Library { get; }
    public Fixture() { Directory.CreateDirectory(Root); Library = new VoiceLibrary(Root); }
    public VoicePack Pack(string id, params int[] hours)
    {
        string folder = Path.Combine(Root, "voices", id); Directory.CreateDirectory(folder);
        var p = new VoicePack(id, folder, new VoiceFolderConfig
        {
            name = id, voiceCount = hours.Length,
            voices = hours.Select(h => new VoiceAnnouncement { hour = h, minute = 0, fileName = h + ".mp3" }).ToList()
        });
        foreach (int hour in hours) System.IO.File.WriteAllBytes(File(id, hour), new byte[] { 1, 2, 3 });
        Save(p); return p;
    }
    public string File(string id, int hour) => Path.Combine(Root, "voices", id, hour + ".mp3");
    public void Save(VoicePack p) => System.IO.File.WriteAllText(Path.Combine(p.Folder, "config.json"), JsonSerializer.Serialize(p.Config));
    public void Dispose() => Directory.Delete(Root, recursive: true);
}
sealed class FakeHttp : HttpMessageHandler
{
    public int FailAt { get; set; } = -1;
    public List<string> Requests { get; } = new();
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        Requests.Add(request.RequestUri.AbsoluteUri);
        return Task.FromResult(new HttpResponseMessage(Requests.Count == FailAt ? HttpStatusCode.NotFound : HttpStatusCode.OK)
        { Content = new ByteArrayContent(new byte[] { 0x49, 0x44, 0x33 }) });
    }
}
