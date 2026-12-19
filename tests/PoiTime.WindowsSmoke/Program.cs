using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using ReportTimePlayer;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string config = Path.Combine(root, "config.json");
        string voices = Path.Combine(root, "voices");
        // Smoke fixtures live only beside this test executable, never in the application data.
        if (File.Exists(config) || Directory.Exists(voices))
            throw new InvalidOperationException("Smoke test output directory must have no existing user data.");
        Directory.CreateDirectory(Path.Combine(voices, "080a"));
        File.WriteAllText(config, "{\"id\":\"080a\"}");
        File.WriteAllBytes(Path.Combine(voices, "080a", "voice.mp3"), new byte[] { 1 });
        File.WriteAllText(Path.Combine(voices, "080a", "config.json"),
            "{\"name\":\"" + new string('雨', 100) + "\",\"voices\":[{\"hour\":" +
            DateTime.Now.Hour + ",\"minute\":0,\"fileName\":\"voice.mp3\"}]}");
        try
        {
            Application.EnableVisualStyles();
            using (var context = new ReportTimeContext(registerAutoRun: false))
            {
                var timer = (Timer)Field(context, "timer");
                Check(timer.Enabled && timer.Interval == 1000, "WinForms UI timer is active");
                timer.Stop();
                var icon = (NotifyIcon)Field(context, "notifyIcon");
                Check(icon.Visible && icon.Text.Length <= 63, "Tray icon and long-name tooltip");
                Check((string)Field(context, "currentId") == "080a", "Legacy fixed pack loaded");
                Check(context.GetAvailableVoicePacks().ContainsKey("080a"), "Pack list available");
                using (var selector = new VoicePackSelector(context.GetAvailableVoicePacks(), context))
                {
                    selector.Show(); Application.DoEvents();
                    selector.Controls.OfType<CheckBox>().Single().Checked = true;
                    selector.Controls.OfType<Button>().Single(b => b.Text == "确定").PerformClick();
                    Check(selector.DialogResult == DialogResult.OK && selector.SelectedId == "RANDOM",
                        "Hourly random selection needs no double-click or selected row");
                }
                using (var selector = new VoicePackSelector(context.GetAvailableVoicePacks(), context))
                {
                    selector.Show(); Application.DoEvents();
                    selector.Controls.OfType<ListView>().Single().Items[0].Selected = true;
                    selector.Controls.OfType<Button>().Single(b => b.Text == "确定").PerformClick();
                    Check(selector.DialogResult == DialogResult.OK && selector.SelectedId == "080a", "Fixed selection");
                }
                using (var selector = new VoicePackSelector(new Dictionary<string, string>(), context))
                    Check(selector.Controls.OfType<Button>().Any(b => b.Text == "下载新语音包"), "First-run downloader remains reachable");
                File.WriteAllText(config, "{\"id\":\"\",\"randomVoices\":true}");
                typeof(ReportTimeContext).GetMethod("LoadGlobalConfig", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(context, null);
                Check((bool)Field(context, "randomMode") && icon.Text.Contains("每小时随机"), "Compact random configuration reload");
                var scheduler = (AnnouncementScheduler)Field(context, "scheduler");
                DateTime due = DateTime.Today.AddHours(DateTime.Now.Hour);
                Check(scheduler.TakeDueVoice(due) != null && scheduler.TakeDueVoice(due.AddSeconds(1)) == null &&
                    scheduler.TakeDueVoice(due.AddDays(1)) != null, ".NET Framework hourly and next-day deduplication");
            }
            Console.WriteLine("9 Windows smoke checks passed; startup registry was not modified.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetType().FullName + ": " + ex.Message);
            return 1;
        }
        finally
        {
            File.Delete(config);
            Directory.Delete(voices, recursive: true);
        }
    }
    private static object Field(object value, string name) => value.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(value);
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }
}
