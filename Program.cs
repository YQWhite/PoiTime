using System;
using System.IO;
using System.Text.Json;
using System.Collections.Generic;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Drawing;         // 用于托盘图标
using NAudio.Wave;            // 用于音频播放
using Microsoft.VisualBasic;  // 用于 InputBox
using System.Threading;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Net.Http;
using System.Threading.Tasks;
using System.Linq;

namespace ReportTimePlayer
{
    // 自定义 ApplicationContext，无前台窗口，使用托盘图标
    public class ReportTimeContext : ApplicationContext
    {
        public async Task DownloadSingleFile(HttpClient client, string fileName, string targetFolder)
        {
            const string baseUrl = "https://zh.kcwiki.cn/wiki/Special:Redirect/file";
            string fileUrl = $"{baseUrl}/{fileName}";
            string savePath = Path.Combine(targetFolder, fileName);

            try
            {
                using (var response = await client.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    using (var stream = await response.Content.ReadAsStreamAsync())
                    using (var fileStream = new FileStream(savePath, FileMode.Create))
                    {
                        await stream.CopyToAsync(fileStream);
                    }
                }
            }
            catch
            {
                if (File.Exists(savePath)) File.Delete(savePath);
                throw;
            }
        }
        private System.Windows.Forms.Timer timer;
        private readonly VoiceLibrary library = new VoiceLibrary(AppDomain.CurrentDomain.BaseDirectory);
        private AnnouncementScheduler scheduler;
        private bool randomMode;
        private string currentId = "144";
        private NotifyIcon notifyIcon;
        private readonly string configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
        private VoiceFolderConfig voiceFolderConfig;
        public async Task CheckAndDownloadVoicePackage(string newId)
        {
            VoiceLibrary.ValidateId(newId);
            string targetFolder = Path.Combine(library.Root, "voices", newId);
            if (File.Exists(Path.Combine(targetFolder, "config.json"))) return;
            string shipName = Interaction.InputBox("请输入舰娘名称：", "语音包名称", "未知舰娘");
            if (string.IsNullOrWhiteSpace(shipName)) throw new OperationCanceledException("用户取消了名称输入");
            MessageBox.Show("语音包配置文件缺失，正在下载完整语音包", "PoiTime!");
            await DownloadVoiceFiles(newId, targetFolder);
            CreateConfigFile(newId, targetFolder, shipName);
        }
        private async Task DownloadVoiceFiles(string shipId, string targetFolder)
        {
            const string baseUrl = "https://zh.kcwiki.cn/wiki/Special:Redirect/file";
            var tasks = new List<Task>();

            Directory.CreateDirectory(targetFolder);

            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(30);

                for (int hour = 0; hour < 24; hour++)
                {
                    string fileName = $"{shipId}-{hour:D2}00.mp3";
                    string fileUrl = $"{baseUrl}/{fileName}";
                    string savePath = Path.Combine(targetFolder, fileName);

                    tasks.Add(DownloadFileAsync(client, fileUrl, savePath));
                }

                await Task.WhenAll(tasks);
            }
        }
        private async Task DownloadFileAsync(HttpClient client, string url, string savePath)
        {
            try
            {
                using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();

                    using (var stream = await response.Content.ReadAsStreamAsync())
                    using (var fileStream = new FileStream(savePath, FileMode.Create))
                    {
                        await stream.CopyToAsync(fileStream);
                    }
                }
            }
            catch
            {
                File.Delete(savePath); // 清理部分下载的文件
                throw;
            }
        }
        public void CreateConfigFile(string shipId, string targetFolder, string name)
        {
            var config = new VoiceFolderConfig
            {
                voiceCount = 24,
                name = name,
                voices = Enumerable.Range(0, 24).Select(hour => new VoiceAnnouncement
                {
                    hour = hour,
                    minute = 0,
                    fileName = $"{shipId}-{hour:D2}00.mp3"
                }).ToList()
            };

            string configJson = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(targetFolder, "config.json"), configJson);
        }
        public ReportTimeContext(bool registerAutoRun = true)
        {
            InitializeTrayIcon();
            LoadGlobalConfig();
            if (registerAutoRun) SetAutoRun();

            // 新增：检测并播放特殊语音（仅在指定日期首次运行时播放）
            CheckAndPlaySpecialAnnouncement();

            // 定时器每 1000 毫秒检测一次系统时间
            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += Timer_Elapsed;
            timer.Start();
        }

        /// <summary>
        /// 初始化托盘图标及右键菜单
        /// </summary>
        private void InitializeTrayIcon()
        {
            notifyIcon = new NotifyIcon();

            // 图标初始化（保持原有逻辑）
            string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "favicon.ico");
            notifyIcon.Icon = File.Exists(iconPath) ? new Icon(iconPath) : SystemIcons.Application;
            notifyIcon.Text = $"PoiTime! (当前ID：{currentId})";
            notifyIcon.Visible = true;

            // 创建现代化菜单
            var contextMenu = new ContextMenuStrip();
            contextMenu.Font = new Font("微软雅黑", 9, FontStyle.Regular); // Win11默认字体
            contextMenu.ShowImageMargin = false;
            contextMenu.Padding = new Padding(2);
            contextMenu.Renderer = new WinUIMenuRenderer();

            // 菜单项配置
            var menuItems = new ToolStripItem[]
            {
                CreateMenuItem("修改语音包", "\uE8AC", (sender, e) => ChangeId()),
                CreateMenuItem("重载配置", "\uE117", (sender, e) => ReloadAllConfig()),
                new ToolStripSeparator(),
                CreateMenuItem("退出", "\uE8BB", (sender, e) => ExitApplication())
            };

            contextMenu.Items.AddRange(menuItems);
            notifyIcon.ContextMenuStrip = contextMenu;
        }

        private ToolStripMenuItem CreateMenuItem(string text, string iconChar, EventHandler handler)
        {
            var item = new ToolStripMenuItem(text);
            item.Click += handler;
            item.Image = CreateIconImage(iconChar);
            item.Padding = new Padding(6, 4, 12, 4); // 增加横向间距
            return item;
        }

        private Bitmap CreateIconImage(string iconChar)
        {
            var bmp = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(bmp))
            using (Font font = new Font("Segoe MDL2 Assets", 10))
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                TextRenderer.DrawText(g, iconChar, font, new Point(0, 2),
                    Color.FromArgb(0, 102, 204), TextFormatFlags.NoPadding);
            }
            return bmp;
        }

        // 现代化渲染器（WinUI风格）
        private class WinUIMenuRenderer : ToolStripProfessionalRenderer
        {
            public WinUIMenuRenderer() : base(new WinUIColorTable()) { }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Selected ?
                    Color.White : Color.FromArgb(30, 30, 30);
                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = e.Item.Selected ? Color.White : Color.DimGray;
                base.OnRenderArrow(e);
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                // 隐藏默认边框
            }
        }

        private class WinUIColorTable : ProfessionalColorTable
        {
            public override Color MenuBorder => Color.Transparent;
            public override Color MenuItemBorder => Color.Transparent;
            public override Color MenuItemSelected => Color.FromArgb(0, 102, 204);
            public override Color MenuItemSelectedGradientBegin => Color.FromArgb(0, 102, 204);
            public override Color MenuItemSelectedGradientEnd => Color.FromArgb(0, 102, 204);
            public override Color ImageMarginGradientBegin => Color.White;
            public override Color ImageMarginGradientEnd => Color.White;
            public override Color SeparatorDark => Color.FromArgb(240, 240, 240);
        }

        /// <summary>
        /// 加载全局配置（config.json），确定当前舰娘ID并更新语音文件夹路径，
        /// 同时加载该文件夹内的舰娘语音配置（包括name与 special 项）
        /// </summary>
        private bool LoadGlobalConfig()
        {
            try
            {
                var config = library.LoadConfig();
                var packs = library.LoadPacks(message =>
                    notifyIcon.ShowBalloonTip(3000, "语音配置错误", message, ToolTipIcon.Warning));
                if (scheduler == null) scheduler = new AnnouncementScheduler(config, packs);
                else scheduler.Reload(config, packs);
                randomMode = config.randomVoices;
                scheduler.SelectForHour(DateTime.Now);
                UpdateCurrentPack();
                if (scheduler.CurrentPack == null)
                    notifyIcon.ShowBalloonTip(3000, "语音配置缺失",
                        "当前时段没有可用语音包，请下载语音包或重载配置。", ToolTipIcon.Warning);
                return true;
            }
            catch (Exception ex)
            {
                notifyIcon.ShowBalloonTip(3000, "配置错误", "读取配置出错：" + ex.Message, ToolTipIcon.Error);
                return false;
            }
        }

        private void UpdateCurrentPack()
        {
            var pack = scheduler?.CurrentPack;
            voiceFolderConfig = pack?.Config;
            currentId = pack?.Id ?? "无可用语音包";
            string suffix = randomMode ? "（每小时随机）" : "";
            string name = voiceFolderConfig?.name ?? currentId;
            int maxNameLength = 63 - "PoiTime! ()".Length - suffix.Length;
            if (name.Length > maxNameLength) name = name.Substring(0, maxNameLength);
            notifyIcon.Text = $"PoiTime! ({name}{suffix})";
        }

        private List<string> GetAvailableVoicePackIds()
        {
            return library.LoadPacks().Where(p => p.Config.voices.Count > 0).Select(p => p.Id).ToList();
        }

        /// <summary>
        /// 重载所有配置：全局配置与舰娘语音配置
        /// 修改后的提示为“成功加载&lt;舰娘名称&gt;语音包”
        /// </summary>
        private void ReloadAllConfig()
        {
            if (!LoadGlobalConfig()) return;
            string shipName = voiceFolderConfig?.name ?? currentId;
            string modeInfo = randomMode ? "（每小时随机）" : "";
            MessageBox.Show($"成功加载{shipName}语音包{modeInfo}", "PoiTime!"); 
            notifyIcon.ShowBalloonTip(2000, "重载配置", $"成功加载{shipName}语音包", ToolTipIcon.Info);
        }

        /// <summary>
        /// 修改舰娘ID，并更新全局配置，然后重载配置
        /// </summary>
        private async void ChangeId()
        {
            var voicePacks = GetAvailableVoicePacks();

            using (var selector = new VoicePackSelector(voicePacks, this))
            {
                if (selector.ShowDialog() == DialogResult.OK)
                {
                    string newId = selector.SelectedId;
                    await ProcessIdChange(newId);
                }
                else
                {
                    notifyIcon.ShowBalloonTip(2000, "操作取消", "已取消修改语音包操作", ToolTipIcon.Info);
                }
            }
        }


        // 新增方法：获取所有本地语音包
        public Dictionary<string, string> GetAvailableVoicePacks()
        {
            var packs = new Dictionary<string, string>();
            string voicesRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "voices");

            if (!Directory.Exists(voicesRoot)) return packs;

            foreach (var dir in Directory.GetDirectories(voicesRoot))
            {
                string id = Path.GetFileName(dir);
                string configPath = Path.Combine(dir, "config.json");

                if (File.Exists(configPath))
                {
                    try
                    {
                        var config = JsonSerializer.Deserialize<VoiceFolderConfig>(File.ReadAllText(configPath));
                        packs[id] = config?.name ?? "未知语音包";
                    }
                    catch
                    {
                        packs[id] = "配置错误";
                    }
                }
                else
                {
                    packs[id] = "无配置文件";
                }
            }
            return packs;
        }

        // 提取原ChangeId中的处理逻辑
        private async Task ProcessIdChange(string newId)
        {
            try
            {
                bool isRandomMode = newId == "RANDOM";
                
                if (isRandomMode)
                {
                    if (GetAvailableVoicePackIds().Count == 0)
                        throw new InvalidOperationException("请先下载至少一个可用语音包。");
                }
                else await CheckAndDownloadVoicePackage(newId);

                Config newConfig = new Config 
                { 
                    id = isRandomMode ? "" : newId,  // 随机模式时清空ID
                    randomVoices = isRandomMode       // 设置随机模式标志
                };
                
                string json = JsonSerializer.Serialize(newConfig);
                File.WriteAllText(configPath, json);
                ReloadAllConfig();
            }
            catch (Exception ex)
            {
                notifyIcon.ShowBalloonTip(3000, "更新失败", $"无法更新语音包: {ex.Message}", ToolTipIcon.Error);
            }
        }

        /// <summary>
        /// 设置程序开机自启动（写入注册表 HKCU\Software\Microsoft\Windows\CurrentVersion\Run）
        /// </summary>
        private void SetAutoRun()
        {
            try
            {
                string exePath = Application.ExecutablePath;
                RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                rk.SetValue("ReportTimePlayer", "\"" + exePath + "\"");
                rk.Dispose();
            }
            catch (Exception ex)
            {
                notifyIcon.ShowBalloonTip(3000, "自启设置错误", "设置开机自启失败：" + ex.Message, ToolTipIcon.Error);
            }
        }

        /// <summary>
        /// 定时器事件处理，每秒检测系统时间，根据舰娘语音配置在指定时间播放对应语音
        /// </summary>
        private void Timer_Elapsed(object sender, EventArgs e)
        {
            if (scheduler == null) return;
            string filePath = scheduler.TakeDueVoice(DateTime.Now);
            UpdateCurrentPack();
            if (filePath != null) PlayFile(filePath);
        }

        private void PlayFile(string filePath)
        {
            Mp3FileReader reader = null;
            WaveOutEvent output = null;
            try
            {
                reader = new Mp3FileReader(filePath);
                output = new WaveOutEvent();
                var ownedReader = reader;
                var ownedOutput = output;
                output.PlaybackStopped += (s, e) =>
                {
                    ownedOutput.Dispose();
                    ownedReader.Dispose();
                };
                output.Init(reader);
                output.Play();
            }
            catch (Exception ex)
            {
                output?.Dispose();
                reader?.Dispose();
                notifyIcon.ShowBalloonTip(3000, "播放错误", ex.Message, ToolTipIcon.Error);
            }
        }

        private void CheckAndPlaySpecialAnnouncement()
        {
            try
            {
                string file = SpecialVoice.TakeDueVoice(scheduler?.CurrentPack, DateTime.Today);
                if (file != null) PlayFile(file);
            }
            catch (Exception ex)
            {
                notifyIcon.ShowBalloonTip(3000, "特殊语音错误", ex.Message, ToolTipIcon.Error);
            }
        }

        /// <summary>
        /// 退出程序：停止定时器、隐藏托盘图标、退出应用
        /// </summary>
        private void ExitApplication()
        {
            timer.Stop();
            timer.Dispose();
            notifyIcon.Visible = false;
            notifyIcon.Dispose();
            Application.Exit();
        }

        /// <summary>
        /// 重写 Dispose 方法，确保释放托盘图标和定时器资源
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer?.Dispose();
                notifyIcon?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    static class Program
    {
        /// <summary>
        /// 应用程序的主入口点
        /// </summary>
        [STAThread]
        static void Main()
        {
            bool createdNew;

            // 创建 Mutex 安全对象，并允许所有用户访问
            MutexSecurity mSec = new MutexSecurity();
            SecurityIdentifier everyoneSid = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            MutexAccessRule rule = new MutexAccessRule(everyoneSid, MutexRights.FullControl, AccessControlType.Allow);
            mSec.AddAccessRule(rule);

            // 使用 Global 前缀确保跨进程、跨权限的唯一性
            using (Mutex mutex = new Mutex(true, "Global\\ReportTimePlayerMutex", out createdNew, mSec))
            {
                if (!createdNew)
                {
                    MessageBox.Show("程序已经在运行中！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new ReportTimeContext());
            }
        }
    }
    public class VoicePackSelector : Form
    {
        private CheckBox chkRandomMode;
        private ReportTimeContext _context;
        private ListView listView;
        private string selectedId;
        private Button btnDownload;
    
        public string SelectedId => selectedId;
    
        public VoicePackSelector(Dictionary<string, string> voicePacks, ReportTimeContext context)
        {
            _context = context;
            InitializeComponents(voicePacks);
        }
    
        private void InitializeComponents(Dictionary<string, string> voicePacks)
        {
            // 初始化控件
            this.Text = "选择语音包";
            this.Size = new Size(420, 390);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = new Font("微软雅黑", 10);
    
            // 列表视图
            listView = new ListView
            {
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                Size = new Size(380, 250),
                Location = new Point(10, 10)
            };
            listView.Columns.Add("ID", 100);
            listView.Columns.Add("语音包名称", 260);
            listView.MouseDoubleClick += ListView_MouseDoubleClick;
    
            // 填充数据
            foreach (var pack in voicePacks)
            {
                var item = new ListViewItem(pack.Key);
                item.SubItems.Add(pack.Value);
                listView.Items.Add(item);
            }
    
            // 随机模式复选框初始化
            chkRandomMode = new CheckBox
            {
                Text = "每小时随机角色",
                AutoSize = true,
                Location = new Point(20, 270)
            };
    
            // 下载按钮初始化
            btnDownload = new Button
            {
                Text = "下载新语音包",
                Size = new Size(120, 30),
                Location = new Point(260, 270),
                Font = new Font("微软雅黑", 9)
            };
            btnDownload.Click += BtnDownload_Click;

            var confirm = new Button
            {
                Text = "确定", Size = new Size(100, 30), Location = new Point(280, 310)
            };
            confirm.Click += (sender, e) => ConfirmSelection();
            this.AcceptButton = confirm;
    
            // 添加控件到窗体
            this.Controls.Add(listView);
            this.Controls.Add(chkRandomMode);
            this.Controls.Add(btnDownload);
            this.Controls.Add(confirm);
        }
    
        private void ListView_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            ConfirmSelection();
        }

        private void ConfirmSelection()
        {
            if (!chkRandomMode.Checked && listView.SelectedItems.Count == 0) return;
            selectedId = chkRandomMode.Checked ? "RANDOM" : listView.SelectedItems[0].Text;
            this.DialogResult = DialogResult.OK;
            this.Close();
        }
    
        private void BtnDownload_Click(object sender, EventArgs e)
        {
            string newId = Interaction.InputBox("请输入语音包ID：", "下载新语音包", "144");
            if (string.IsNullOrWhiteSpace(newId)) return;
            try { VoiceLibrary.ValidateId(newId); }
            catch (ArgumentException ex) { MessageBox.Show(ex.Message, "无效 ID"); return; }

            string shipName = Interaction.InputBox("请输入语音包名称：", "语音包名称", "未知语音包");
            if (string.IsNullOrWhiteSpace(shipName)) return;
    
            var downloadForm = new DownloadProgressForm(_context, newId, shipName);
            if (downloadForm.ShowDialog() == DialogResult.OK)
            {
                // 刷新列表
                this.listView.Items.Clear();
                var updatedPacks = _context.GetAvailableVoicePacks();
                foreach (var pack in updatedPacks)
                {
                    var item = new ListViewItem(pack.Key);
                    item.SubItems.Add(pack.Value);
                    listView.Items.Add(item);
                }
            }
        }
    }
    public class DownloadProgressForm : Form
    {
        private ProgressBar progressBar;
        private Label lblStatus;
        private ReportTimeContext _context;
        private string _shipId;
        private string _shipName;

        public DownloadProgressForm(ReportTimeContext context, string shipId, string shipName)
        {
            _context = context;
            _shipId = shipId;
            _shipName = shipName;
            InitializeComponents();
            StartDownload();
        }

        private void InitializeComponents()
        {
            this.Text = "下载语音包";
            this.Size = new Size(300, 150);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;

            progressBar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 24,
                Value = 0,
                Size = new Size(260, 20),
                Location = new Point(10, 20)
            };

            lblStatus = new Label
            {
                Text = "准备下载...",
                Location = new Point(10, 50),
                Size = new Size(260, 20)
            };

            this.Controls.Add(progressBar);
            this.Controls.Add(lblStatus);
        }

        private async void StartDownload()
        {
            try
            {
                string targetFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "voices", _shipId);
                Directory.CreateDirectory(targetFolder);

                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(30);
                    for (int hour = 0; hour < 24; hour++)
                    {
                        string fileName = $"{_shipId}-{hour:D2}00.mp3";
                        await _context.DownloadSingleFile(client, fileName, targetFolder);
                        progressBar.Value++;
                        lblStatus.Text = $"正在下载 {fileName} ({progressBar.Value}/24)";
                    }
                }

                _context.CreateConfigFile(_shipId, targetFolder, _shipName);
                // 移除以下错误行
                // if (chkRandomMode.Checked) selectedId = "RANDOM";
                this.DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"下载失败: {ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                this.DialogResult = DialogResult.Cancel;
            }
            finally
            {
                this.Close();
            }
        }
    }
}
