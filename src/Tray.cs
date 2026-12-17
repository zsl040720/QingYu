using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("轻屿")]
[assembly: AssemblyDescription("轻屿 · 桌面设备岛")]
[assembly: AssemblyProduct("轻屿")]
[assembly: AssemblyCompany("轻屿")]
[assembly: AssemblyCopyright("轻屿 2026")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0.0")]

namespace QingYu
{
    internal sealed class Tray : ApplicationContext
    {
        private const string Title = "轻屿";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "QingYuDeviceIsland";

        private readonly Controller controller;
        private readonly DeviceIsland island;
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly ToolStripMenuItem caption = new ToolStripMenuItem("轻屿 · 等待 BS2 Pro");
        private readonly ToolStripMenuItem startup = new ToolStripMenuItem("开机启动");
        private readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 1000 };
        private bool closed;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main()
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            try
            {
                bool first;
                using (var instance = new Mutex(false, @"Local\QingYu.DeviceIsland", out first))
                {
                    if (!first)
                    {
                        MessageBox.Show("轻屿已在运行。请在任务栏右侧点击薄荷绿风扇图标，显示设备岛。", Title,
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    string tuning = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "QingYu", "tuning.json");
                    // 退出时先停托盘及窗口，再让控制器交还风扇。
                    using (var core = new Controller(new Cooler(), tuning, OfficialRunning))
                    using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("qingyu.ico"))
                    using (var icon = new Icon(stream, SystemInformation.SmallIconSize))
                    using (var island = new DeviceIsland(core))
                    using (var context = new Tray(core, island, icon))
                    {
                        core.Start();
                        island.Show();
                        context.ShowIcon();
                        Application.Run(context);
                    }
                }
            }
            catch (Exception ex)
            {
                ShowError("轻屿已停止，请重新启动。\n" + ex.GetBaseException().Message);
            }
        }

        private static bool OfficialRunning()
        {
            foreach (string name in new[] { "FlydigiSpaceStation", "SpaceStationService" })
            {
                Process[] list = Process.GetProcessesByName(name);
                foreach (var process in list) process.Dispose();
                if (list.Length > 0) return true;
            }
            return false;
        }

        private Tray(Controller core, DeviceIsland window, Icon icon)
        {
            controller = core;
            island = window;
            island.Icon = icon;
            island.FormClosing += OnIslandClosing;
            caption.Enabled = false;
            menu.Items.Add(caption);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("显示设备岛", null, delegate { island.Reveal(); });
            menu.Items.Add(startup);
            startup.Click += ToggleStartup;
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出轻屿", null, delegate { ExitThread(); });
            menu.Opening += delegate { RefreshCaption(); CheckStartup(); };
            clock.Tick += delegate { RefreshCaption(); };
            tray.Icon = icon;
            tray.Text = caption.Text;
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object sender, MouseEventArgs args) {
                if (args.Button == MouseButtons.Left) island.Reveal();
            };
        }

        private void ShowIcon()
        {
            tray.Visible = true;
            clock.Start();
            SystemEvents.SessionEnding += SessionEnding;
        }

        private void SessionEnding(object sender, SessionEndingEventArgs args)
        {
            if (!args.Cancel) ExitThread();
        }

        private static void ShowError(string message)
        {
            MessageBox.Show(message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void RefreshCaption()
        {
            string value = controller.Caption();
            if (string.IsNullOrEmpty(value) || caption.Text == value) return;
            caption.Text = value;
            tray.Text = value.Length <= 63 ? value : value.Substring(0, 63);
        }

        private void OnIslandClosing(object sender, FormClosingEventArgs args)
        {
            if (closed || args.CloseReason != CloseReason.UserClosing) return;
            args.Cancel = true;
            island.Hide();
        }

        private static string StartupCommand { get { return "\"" + Application.ExecutablePath + "\""; } }

        private void CheckStartup()
        {
            // 仅打开菜单时读取；查看状态和程序启动均不创建注册表项。
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    string command = key == null ? null : key.GetValue(RunName) as string;
                    startup.Checked = string.Equals(command, StartupCommand, StringComparison.OrdinalIgnoreCase);
                    startup.Enabled = true;
                    startup.Text = "开机启动";
                }
            }
            catch (Exception)
            {
                startup.Checked = false;
                startup.Enabled = false;
                startup.Text = "开机启动（无法读取）";
            }
        }

        private void ToggleStartup(object sender, EventArgs args)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (key == null) throw new UnauthorizedAccessException("无法访问当前用户的启动项。");
                    if (startup.Checked)
                    {
                        if (string.Equals(key.GetValue(RunName) as string, StartupCommand, StringComparison.OrdinalIgnoreCase))
                            key.DeleteValue(RunName, false);
                    }
                    else key.SetValue(RunName, StartupCommand, RegistryValueKind.String);
                }
            }
            catch (Exception ex) { ShowError("未能更改开机启动。\n" + ex.Message); }
            CheckStartup();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !closed)
            {
                closed = true;
                island.FormClosing -= OnIslandClosing;
                SystemEvents.SessionEnding -= SessionEnding;
                clock.Stop();
                clock.Dispose();
                tray.Visible = false;
                tray.Dispose();
                menu.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
