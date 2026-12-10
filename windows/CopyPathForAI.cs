using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("CopyPathForAI")]
[assembly: System.Reflection.AssemblyDescription("Windows 右键复制完整路径小工具 (AI 助手专用)")]
[assembly: System.Reflection.AssemblyProduct("CopyPathForAI")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace CopyPathForAI
{
    internal static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int StrCmpLogicalW(string psz1, string psz2);

        [DllImport("shell32.dll")]
        public static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        public const int SHCNE_ASSOCCHANGED = 0x08000000;
        public const uint SHCNF_IDLIST = 0x0000;
    }

    internal enum PathFormatMode
    {
        Plain = 0,        // D:\folder\file.txt
        ForwardSlash = 1, // D:/folder/file.txt
        Backtick = 2,     // `D:\folder\file.txt`
        AtPrefix = 3,     // @D:\folder\file.txt
        Quoted = 4        // "D:\folder\file.txt"
    }

    internal sealed class AppConfig
    {
        public PathFormatMode FormatMode;
        public string MenuTitle;

        public AppConfig()
        {
            FormatMode = PathFormatMode.Plain;
            MenuTitle = "复制完整路径";
        }

        public static string GetConfigPath()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(exeDir, "config.ini");
        }

        public static AppConfig Load()
        {
            AppConfig cfg = new AppConfig();
            string path = GetConfigPath();
            if (!File.Exists(path))
            {
                return cfg;
            }

            try
            {
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";"))
                        continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                        continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    if (string.Equals(key, "FormatMode", StringComparison.OrdinalIgnoreCase))
                    {
                        PathFormatMode parsed;
                        if (Enum.TryParse<PathFormatMode>(val, true, out parsed))
                        {
                            cfg.FormatMode = parsed;
                        }
                    }
                    else if (string.Equals(key, "MenuTitle", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrEmpty(val))
                        {
                            cfg.MenuTitle = val;
                        }
                    }
                }
            }
            catch
            {
                // 读取配置失败时回退默认设置，保证右键复制永不报错
            }

            return cfg;
        }

        public void Save()
        {
            string path = GetConfigPath();
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# CopyPathForAI 配置文件");
            sb.AppendLine("FormatMode=" + FormatMode.ToString());
            sb.AppendLine("MenuTitle=" + (string.IsNullOrWhiteSpace(MenuTitle) ? "复制完整路径" : MenuTitle.Trim()));
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        public string FormatSinglePath(string rawPath)
        {
            if (rawPath == null)
                return string.Empty;

            string p = rawPath.Trim();
            switch (FormatMode)
            {
                case PathFormatMode.ForwardSlash:
                    return p.Replace('\\', '/');
                case PathFormatMode.Backtick:
                    return "`" + p + "`";
                case PathFormatMode.AtPrefix:
                    return p.IndexOf(' ') >= 0 ? "@\"" + p + "\"" : "@" + p;
                case PathFormatMode.Quoted:
                    return "\"" + p + "\"";
                case PathFormatMode.Plain:
                default:
                    return p;
            }
        }

        public string FormatPaths(List<string> rawPaths)
        {
            List<string> formatted = new List<string>(rawPaths.Count);
            for (int i = 0; i < rawPaths.Count; i++)
            {
                formatted.Add(FormatSinglePath(rawPaths[i]));
            }
            return string.Join(Environment.NewLine, formatted.ToArray());
        }
    }

    internal static class RegistryInstaller
    {
        public const string VerbKeyName = "CopyPathForAI";

        // 覆盖：所有文件(*)、文件夹(Directory)、文件夹/桌面空白处(Directory\Background)、磁盘根目录(Drive)
        private static readonly string[][] Targets = new string[][]
        {
            new string[] { @"Software\Classes\*\shell\" + VerbKeyName, "%1", "true" },
            new string[] { @"Software\Classes\Directory\shell\" + VerbKeyName, "%V", "true" },
            new string[] { @"Software\Classes\Directory\Background\shell\" + VerbKeyName, "%V", "false" },
            new string[] { @"Software\Classes\Drive\shell\" + VerbKeyName, "%1", "true" }
        };

        public static void Install(string exePath, string menuTitle)
        {
            string title = string.IsNullOrWhiteSpace(menuTitle) ? "复制完整路径" : menuTitle.Trim();
            string iconSpec = "\"" + exePath + "\",0";

            for (int i = 0; i < Targets.Length; i++)
            {
                string subKeyPath = Targets[i][0];
                string placeholder = Targets[i][1];
                bool multiSelect = string.Equals(Targets[i][2], "true", StringComparison.OrdinalIgnoreCase);

                using (RegistryKey verbKey = Registry.CurrentUser.CreateSubKey(subKeyPath))
                {
                    if (verbKey != null)
                    {
                        verbKey.SetValue("", title, RegistryValueKind.String);
                        verbKey.SetValue("MUIVerb", title, RegistryValueKind.String);
                        verbKey.SetValue("Icon", iconSpec, RegistryValueKind.String);
                        if (multiSelect)
                        {
                            // 允许选中超过 15 个文件时依然显示右键菜单
                            verbKey.SetValue("MultiSelectModel", "Player", RegistryValueKind.String);
                        }

                        using (RegistryKey cmdKey = verbKey.CreateSubKey("command"))
                        {
                            if (cmdKey != null)
                            {
                                string cmd = "\"" + exePath + "\" --copy \"" + placeholder + "\"";
                                cmdKey.SetValue("", cmd, RegistryValueKind.String);
                            }
                        }
                    }
                }
            }

            NativeMethods.SHChangeNotify(NativeMethods.SHCNE_ASSOCCHANGED, NativeMethods.SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
        }

        public static void Uninstall()
        {
            for (int i = 0; i < Targets.Length; i++)
            {
                try
                {
                    Registry.CurrentUser.DeleteSubKeyTree(Targets[i][0], false);
                }
                catch
                {
                }
            }

            try
            {
                string batchFile = BatchCopier.GetBatchFilePath();
                if (File.Exists(batchFile))
                {
                    File.Delete(batchFile);
                }
            }
            catch
            {
            }

            NativeMethods.SHChangeNotify(NativeMethods.SHCNE_ASSOCCHANGED, NativeMethods.SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
        }

        // 返回值: 0 = 未安装, 1 = 已安装且路径一致, 2 = 已安装但程序路径已移动
        public static int GetInstallStatus(string currentExePath)
        {
            try
            {
                string checkPath = Targets[0][0] + @"\command";
                using (RegistryKey cmdKey = Registry.CurrentUser.OpenSubKey(checkPath, false))
                {
                    if (cmdKey == null)
                        return 0;
                    object val = cmdKey.GetValue("");
                    if (val == null)
                        return 0;
                    string cmd = val.ToString();
                    string expectedPrefix = "\"" + currentExePath + "\"";
                    if (cmd.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
                        return 1;
                    return 2;
                }
            }
            catch
            {
                return 0;
            }
        }
    }

    internal static class BatchCopier
    {
        private const string MutexName = @"Local\CopyPathForAI_BatchMutex_v1";
        private const long BatchWindowMs = 450;

        public static string GetBatchFilePath()
        {
            return Path.Combine(Path.GetTempPath(), "CopyPathForAI_batch.dat");
        }

        public static void HandleCopy(string targetPath)
        {
            if (string.IsNullOrEmpty(targetPath))
                return;

            long mySeq = 0;
            int myCount = 1;

            using (Mutex mutex = new Mutex(false, MutexName))
            {
                bool locked = false;
                try
                {
                    try
                    {
                        locked = mutex.WaitOne(3000);
                    }
                    catch (AbandonedMutexException)
                    {
                        locked = true;
                    }

                    long nowTicks = DateTime.UtcNow.Ticks;
                    long prevTicks = 0;
                    long prevSeq = 0;
                    List<string> paths = ReadBatchFile(out prevTicks, out prevSeq);

                    long elapsedMs = (nowTicks - prevTicks) / TimeSpan.TicksPerMillisecond;
                    if (prevTicks == 0 || elapsedMs > BatchWindowMs || elapsedMs < 0)
                    {
                        paths.Clear();
                        prevSeq = 0;
                    }

                    bool exists = false;
                    for (int i = 0; i < paths.Count; i++)
                    {
                        if (string.Equals(paths[i], targetPath, StringComparison.OrdinalIgnoreCase))
                        {
                            exists = true;
                            break;
                        }
                    }
                    if (!exists)
                    {
                        paths.Add(targetPath);
                    }

                    mySeq = prevSeq + 1;
                    myCount = paths.Count;
                    WriteBatchFile(nowTicks, mySeq, paths);
                }
                finally
                {
                    if (locked)
                    {
                        mutex.ReleaseMutex();
                    }
                }

                // 短暂合并窗口：单文件仅等待 40ms，多选文件等待 65ms，确保多选时仅最后到达的进程写入一次剪贴板
                Thread.Sleep(myCount > 1 ? 65 : 40);

                List<string> finalPaths = null;
                bool locked2 = false;
                try
                {
                    try
                    {
                        locked2 = mutex.WaitOne(3000);
                    }
                    catch (AbandonedMutexException)
                    {
                        locked2 = true;
                    }

                    long latestTicks;
                    long latestSeq;
                    List<string> currentPaths = ReadBatchFile(out latestTicks, out latestSeq);
                    if (latestSeq == mySeq && currentPaths.Count > 0)
                    {
                        finalPaths = currentPaths;
                    }
                }
                finally
                {
                    if (locked2)
                    {
                        mutex.ReleaseMutex();
                    }
                }

                if (finalPaths != null)
                {
                    if (finalPaths.Count > 1)
                    {
                        finalPaths.Sort(delegate(string a, string b)
                        {
                            return NativeMethods.StrCmpLogicalW(a, b);
                        });
                    }

                    AppConfig cfg = AppConfig.Load();
                    string clipboardText = cfg.FormatPaths(finalPaths);
                    SetClipboardTextRobust(clipboardText);
                }
            }
        }

        private static List<string> ReadBatchFile(out long ticks, out long seq)
        {
            ticks = 0;
            seq = 0;
            List<string> result = new List<string>();
            string file = GetBatchFilePath();
            if (!File.Exists(file))
                return result;

            try
            {
                string[] lines = File.ReadAllLines(file, Encoding.UTF8);
                if (lines.Length == 0)
                    return result;

                string[] header = lines[0].Split('|');
                if (header.Length >= 2)
                {
                    long.TryParse(header[0], out ticks);
                    long.TryParse(header[1], out seq);
                }

                for (int i = 1; i < lines.Length; i++)
                {
                    if (!string.IsNullOrWhiteSpace(lines[i]))
                    {
                        result.Add(lines[i]);
                    }
                }
            }
            catch
            {
            }

            return result;
        }

        private static void WriteBatchFile(long ticks, long seq, List<string> paths)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.Append(ticks.ToString()).Append('|').AppendLine(seq.ToString());
                for (int i = 0; i < paths.Count; i++)
                {
                    sb.AppendLine(paths[i]);
                }
                File.WriteAllText(GetBatchFilePath(), sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        private static void SetClipboardTextRobust(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            try
            {
                Clipboard.SetDataObject(text, true, 15, 20);
            }
            catch
            {
                for (int i = 0; i < 10; i++)
                {
                    try
                    {
                        Clipboard.SetText(text, TextDataFormat.UnicodeText);
                        return;
                    }
                    catch
                    {
                        Thread.Sleep(25);
                    }
                }
            }
        }
    }

    internal sealed class SettingsForm : Form
    {
        private readonly string _exePath;
        private AppConfig _config;
        private Label _statusBadge;
        private TextBox _menuTitleBox;
        private RadioButton _rbPlain;
        private RadioButton _rbForward;
        private RadioButton _rbBacktick;
        private RadioButton _rbAtPrefix;
        private RadioButton _rbQuoted;
        private TextBox _previewBox;
        private Button _btnInstall;
        private Button _btnUninstall;
        private Button _btnTest;

        public SettingsForm(string exePath)
        {
            _exePath = exePath;
            _config = AppConfig.Load();
            InitializeUi();
            LoadConfigToUi();
            RefreshStatusUi();
        }

        private void InitializeUi()
        {
            Text = "右键复制完整路径 - AI 助手设置";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = true;
            BackColor = Color.FromArgb(248, 250, 252);
            Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(520, 470);

            try
            {
                Icon = Icon.ExtractAssociatedIcon(_exePath);
            }
            catch
            {
            }

            // 顶部标题栏卡片
            Panel headerPanel = new Panel();
            headerPanel.BackColor = Color.White;
            headerPanel.Location = new Point(0, 0);
            headerPanel.Size = new Size(520, 74);
            Controls.Add(headerPanel);

            Label titleLabel = new Label();
            titleLabel.Text = "复制完整路径 (发给 AI 专用)";
            titleLabel.Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold);
            titleLabel.ForeColor = Color.FromArgb(15, 23, 42);
            titleLabel.AutoSize = true;
            titleLabel.Location = new Point(22, 14);
            headerPanel.Controls.Add(titleLabel);

            Label subLabel = new Label();
            subLabel.Text = "支持单文件、多选文件、文件夹、桌面与文件夹空白处右键一键复制";
            subLabel.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular);
            subLabel.ForeColor = Color.FromArgb(100, 116, 139);
            subLabel.AutoSize = true;
            subLabel.Location = new Point(23, 43);
            headerPanel.Controls.Add(subLabel);

            _statusBadge = new Label();
            _statusBadge.AutoSize = true;
            _statusBadge.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            _statusBadge.Location = new Point(375, 18);
            headerPanel.Controls.Add(_statusBadge);

            // 右键菜单名称
            Label lblTitle = new Label();
            lblTitle.Text = "右键菜单文字：";
            lblTitle.AutoSize = true;
            lblTitle.ForeColor = Color.FromArgb(30, 41, 59);
            lblTitle.Location = new Point(24, 92);
            Controls.Add(lblTitle);

            _menuTitleBox = new TextBox();
            _menuTitleBox.Location = new Point(135, 89);
            _menuTitleBox.Size = new Size(360, 26);
            _menuTitleBox.TextChanged += delegate { UpdatePreview(); };
            Controls.Add(_menuTitleBox);

            // 格式选择组
            GroupBox grpFormat = new GroupBox();
            grpFormat.Text = "复制到剪贴板的路径格式";
            grpFormat.ForeColor = Color.FromArgb(30, 41, 59);
            grpFormat.Location = new Point(22, 128);
            grpFormat.Size = new Size(476, 185);
            Controls.Add(grpFormat);

            _rbPlain = CreateRadio("纯路径（推荐，无引号，直接粘贴到 AI 对话框继续打字）", 18, 28);
            _rbForward = CreateRadio("正斜杠路径（D:/a/b.py，适合代码、终端与跨平台工具）", 18, 58);
            _rbBacktick = CreateRadio("Markdown 行内代码（`D:\\a\\b.py`，适合网页版 AI 聊天）", 18, 88);
            _rbAtPrefix = CreateRadio("带 @ 引用前缀（@D:\\a\\b.py，适合支持 @ 引用文件的编辑器）", 18, 118);
            _rbQuoted = CreateRadio("带双引号（\"D:\\a\\b.py\"，适合含空格的传统命令行参数）", 18, 148);

            grpFormat.Controls.Add(_rbPlain);
            grpFormat.Controls.Add(_rbForward);
            grpFormat.Controls.Add(_rbBacktick);
            grpFormat.Controls.Add(_rbAtPrefix);
            grpFormat.Controls.Add(_rbQuoted);

            // 预览框
            Label lblPreview = new Label();
            lblPreview.Text = "效果预览（多选文件时自动按自然顺序换行排列）：";
            lblPreview.AutoSize = true;
            lblPreview.ForeColor = Color.FromArgb(71, 85, 105);
            lblPreview.Location = new Point(22, 325);
            Controls.Add(lblPreview);

            _previewBox = new TextBox();
            _previewBox.Multiline = true;
            _previewBox.ReadOnly = true;
            _previewBox.BackColor = Color.White;
            _previewBox.ForeColor = Color.FromArgb(15, 23, 42);
            _previewBox.Font = new Font("Consolas", 9.5F, FontStyle.Regular);
            _previewBox.Location = new Point(22, 349);
            _previewBox.Size = new Size(476, 52);
            Controls.Add(_previewBox);

            // 底部操作按钮
            _btnInstall = new Button();
            _btnInstall.Text = "保存并安装/更新右键菜单";
            _btnInstall.BackColor = Color.FromArgb(37, 99, 235);
            _btnInstall.ForeColor = Color.White;
            _btnInstall.FlatStyle = FlatStyle.Flat;
            _btnInstall.FlatAppearance.BorderSize = 0;
            _btnInstall.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            _btnInstall.Location = new Point(22, 415);
            _btnInstall.Size = new Size(215, 38);
            _btnInstall.Cursor = Cursors.Hand;
            _btnInstall.Click += OnInstallClick;
            Controls.Add(_btnInstall);

            _btnTest = new Button();
            _btnTest.Text = "测试复制";
            _btnTest.BackColor = Color.White;
            _btnTest.ForeColor = Color.FromArgb(30, 41, 59);
            _btnTest.FlatStyle = FlatStyle.Flat;
            _btnTest.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            _btnTest.Location = new Point(249, 415);
            _btnTest.Size = new Size(115, 38);
            _btnTest.Cursor = Cursors.Hand;
            _btnTest.Click += OnTestClick;
            Controls.Add(_btnTest);

            _btnUninstall = new Button();
            _btnUninstall.Text = "卸载右键菜单";
            _btnUninstall.BackColor = Color.White;
            _btnUninstall.ForeColor = Color.FromArgb(185, 28, 28);
            _btnUninstall.FlatStyle = FlatStyle.Flat;
            _btnUninstall.FlatAppearance.BorderColor = Color.FromArgb(252, 165, 165);
            _btnUninstall.Location = new Point(376, 415);
            _btnUninstall.Size = new Size(122, 38);
            _btnUninstall.Cursor = Cursors.Hand;
            _btnUninstall.Click += OnUninstallClick;
            Controls.Add(_btnUninstall);
        }

        private RadioButton CreateRadio(string text, int x, int y)
        {
            RadioButton rb = new RadioButton();
            rb.Text = text;
            rb.AutoSize = true;
            rb.Location = new Point(x, y);
            rb.CheckedChanged += delegate { UpdatePreview(); };
            return rb;
        }

        private void LoadConfigToUi()
        {
            _menuTitleBox.Text = _config.MenuTitle;
            switch (_config.FormatMode)
            {
                case PathFormatMode.ForwardSlash:
                    _rbForward.Checked = true;
                    break;
                case PathFormatMode.Backtick:
                    _rbBacktick.Checked = true;
                    break;
                case PathFormatMode.AtPrefix:
                    _rbAtPrefix.Checked = true;
                    break;
                case PathFormatMode.Quoted:
                    _rbQuoted.Checked = true;
                    break;
                case PathFormatMode.Plain:
                default:
                    _rbPlain.Checked = true;
                    break;
            }
            UpdatePreview();
        }

        private AppConfig CollectConfigFromUi()
        {
            AppConfig cfg = new AppConfig();
            cfg.MenuTitle = string.IsNullOrWhiteSpace(_menuTitleBox.Text) ? "复制完整路径" : _menuTitleBox.Text.Trim();
            if (_rbForward.Checked) cfg.FormatMode = PathFormatMode.ForwardSlash;
            else if (_rbBacktick.Checked) cfg.FormatMode = PathFormatMode.Backtick;
            else if (_rbAtPrefix.Checked) cfg.FormatMode = PathFormatMode.AtPrefix;
            else if (_rbQuoted.Checked) cfg.FormatMode = PathFormatMode.Quoted;
            else cfg.FormatMode = PathFormatMode.Plain;
            return cfg;
        }

        private void UpdatePreview()
        {
            AppConfig cfg = CollectConfigFromUi();
            List<string> sample = new List<string>();
            sample.Add(@"D:\学术文件夹\论文1\main.tex");
            sample.Add(@"D:\学术文件夹\图片1.jpg");
            _previewBox.Text = cfg.FormatPaths(sample);
        }

        private void RefreshStatusUi()
        {
            int status = RegistryInstaller.GetInstallStatus(_exePath);
            if (status == 1)
            {
                _statusBadge.Text = "● 右键菜单已启用";
                _statusBadge.ForeColor = Color.FromArgb(22, 163, 74);
            }
            else if (status == 2)
            {
                _statusBadge.Text = "● 位置已变更，请更新";
                _statusBadge.ForeColor = Color.FromArgb(217, 119, 6);
            }
            else
            {
                _statusBadge.Text = "○ 右键菜单未安装";
                _statusBadge.ForeColor = Color.FromArgb(100, 116, 139);
            }
        }

        private void OnInstallClick(object sender, EventArgs e)
        {
            try
            {
                _config = CollectConfigFromUi();
                _config.Save();
                RegistryInstaller.Install(_exePath, _config.MenuTitle);
                RefreshStatusUi();
                MessageBox.Show(
                    "右键菜单「" + _config.MenuTitle + "」已生效！\n\n现在在任意文件、多选文件、文件夹或空白处点右键即可直接复制完整路径。",
                    "安装成功",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("安装失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnTestClick(object sender, EventArgs e)
        {
            try
            {
                _config = CollectConfigFromUi();
                _config.Save();
                string formatted = _config.FormatSinglePath(_exePath);
                Clipboard.SetDataObject(formatted, true, 10, 20);
                MessageBox.Show(
                    "已复制到剪贴板：\n\n" + formatted + "\n\n你可以直接在 AI 对话框按 Ctrl+V 粘贴。",
                    "测试成功",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("复制失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnUninstallClick(object sender, EventArgs e)
        {
            try
            {
                RegistryInstaller.Uninstall();
                RefreshStatusUi();
                MessageBox.Show("已从系统右键菜单中清理卸载。", "卸载完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("卸载失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string exePath = Application.ExecutablePath;
            string argsPart = GetArgumentsPart(Environment.CommandLine);

            // 1. 高频静默路径复制模式（零窗口、零闪烁）
            if (argsPart.StartsWith("--copy", StringComparison.OrdinalIgnoreCase))
            {
                string targetPath = argsPart.Substring(6).Trim();
                if (targetPath.Length >= 2 && targetPath[0] == '"' && targetPath[targetPath.Length - 1] == '"')
                {
                    targetPath = targetPath.Substring(1, targetPath.Length - 2);
                }

                if (!string.IsNullOrEmpty(targetPath))
                {
                    BatchCopier.HandleCopy(targetPath);
                }
                return 0;
            }

            // 2. 命令行静默安装/卸载模式
            if (args != null && args.Length > 0)
            {
                bool silent = HasFlag(args, "--silent");
                if (HasFlag(args, "--install"))
                {
                    AppConfig cfg = AppConfig.Load();
                    cfg.Save();
                    RegistryInstaller.Install(exePath, cfg.MenuTitle);
                    if (!silent)
                    {
                        NativeMethods.SetProcessDPIAware();
                        MessageBox.Show("右键菜单「" + cfg.MenuTitle + "」已安装生效！", "CopyPathForAI", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    return 0;
                }

                if (HasFlag(args, "--uninstall"))
                {
                    RegistryInstaller.Uninstall();
                    if (!silent)
                    {
                        NativeMethods.SetProcessDPIAware();
                        MessageBox.Show("右键菜单已清理卸载。", "CopyPathForAI", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    return 0;
                }
            }

            // 3. 双击打开可视化设置与一键安装面板
            try
            {
                NativeMethods.SetProcessDPIAware();
            }
            catch
            {
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SettingsForm(exePath));
            return 0;
        }

        private static bool HasFlag(string[] args, string flag)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string GetArgumentsPart(string cmdLine)
        {
            if (string.IsNullOrEmpty(cmdLine))
                return string.Empty;

            string s = cmdLine.TrimStart();
            if (s.Length == 0)
                return string.Empty;

            if (s[0] == '"')
            {
                int endQuote = s.IndexOf('"', 1);
                if (endQuote < 0)
                    return string.Empty;
                return s.Substring(endQuote + 1).TrimStart();
            }
            else
            {
                int space = s.IndexOfAny(new char[] { ' ', '\t' });
                if (space < 0)
                    return string.Empty;
                return s.Substring(space + 1).TrimStart();
            }
        }
    }
}
