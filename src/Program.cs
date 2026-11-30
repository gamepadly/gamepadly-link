using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;

namespace GamepadlyLink
{
    internal static class Program
    {
        private static readonly bool IsZh =
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);

        private static string T(string zh, string en) { return IsZh ? zh : en; }

        private static Icon CreateAppIcon(out IntPtr rawHandle)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                // Minimal Apple-style dark rounded icon with #007AFF pulse accent
                using (var bgBrush = new SolidBrush(Color.FromArgb(28, 28, 30)))
                {
                    g.FillEllipse(bgBrush, 1, 1, 30, 30);
                }

                using (var pen = new Pen(Color.FromArgb(10, 132, 255), 2.5f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawLines(pen, new[]
                    {
                        new Point(6, 17), new Point(10, 17), new Point(13, 9),
                        new Point(16, 23), new Point(19, 12), new Point(22, 17), new Point(26, 17)
                    });
                }

                rawHandle = bmp.GetHicon();
                return Icon.FromHandle(rawHandle);
            }
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        [STAThread]
        public static void Main(string[] args)
        {
            bool headless = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--headless") headless = true;
            }

            bool createdNew;
            using (var mutex = new Mutex(true, "Global\\GamepadlyLink_v2_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    if (!headless)
                    {
                        MessageBox.Show(
                            T("Gamepadly Link 已在系统托盘运行中（127.0.0.1:5178）。", "Gamepadly Link is already running in the system tray (127.0.0.1:5178)."),
                            "Gamepadly Link",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information
                        );
                    }
                    return;
                }

                using (var server = new LocalBridgeServer(5178))
                {
                    server.Start();

                    if (headless)
                    {
                        Console.WriteLine("Gamepadly Link v" + SecurityPolicy.AppVersion + " listening on 127.0.0.1:5178");
                        Thread.Sleep(Timeout.Infinite);
                        return;
                    }

                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);

                    var menu = new ContextMenuStrip();
                    var titleItem = new ToolStripMenuItem("Gamepadly Link v" + SecurityPolicy.AppVersion + " (127.0.0.1:5178)") { Enabled = false };
                    var statusItem = new ToolStripMenuItem(T("正在检测 DualSense USB 声卡…", "Checking DualSense USB audio…")) { Enabled = false };
                    var openTester = new ToolStripMenuItem(T("打开 PS5 在线测试台 (gamepadly.com)", "Open PS5 Tester (gamepadly.com)"), null, (s, e) =>
                    {
                        OpenUrl(IsZh ? "https://gamepadly.com/zh/ps5-controller-tester" : "https://gamepadly.com/ps5-controller-tester");
                    });
                    var openCompanion = new ToolStripMenuItem(T("打开 4 声道触觉调试页", "Open 4-Channel Haptics Hub"), null, (s, e) =>
                    {
                        OpenUrl(IsZh ? "https://gamepadly.com/zh/companion" : "https://gamepadly.com/companion");
                    });
                    var openSound = new ToolStripMenuItem(T("打开 Windows 声音面板 (设置四声道)", "Open Windows Sound Panel (Quadraphonic)"), null, (s, e) =>
                    {
                        try { Process.Start("control.exe", "mmsys.cpl,,0"); } catch { }
                    });
                    var exitItem = new ToolStripMenuItem(T("退出 Gamepadly Link", "Quit Gamepadly Link"), null, (s, e) =>
                    {
                        Application.Exit();
                    });

                    menu.Items.Add(titleItem);
                    menu.Items.Add(statusItem);
                    menu.Items.Add(new ToolStripSeparator());
                    menu.Items.Add(openTester);
                    menu.Items.Add(openCompanion);
                    menu.Items.Add(openSound);
                    menu.Items.Add(new ToolStripSeparator());
                    menu.Items.Add(exitItem);

                    menu.Opening += (s, e) =>
                    {
                        try
                        {
                            var ds = WasapiHelper.SelectEndpoint("");
                            if (ds == null)
                            {
                                statusItem.Text = T("未检测到 DualSense USB 音频设备", "No DualSense USB audio device found");
                            }
                            else if (ds.Channels >= 4)
                            {
                                statusItem.Text = string.Format(
                                    T("已就绪 ({0}ch · {1}Hz): {2}", "Ready ({0}ch · {1}Hz): {2}"),
                                    ds.Channels, ds.SampleRate, ds.Name
                                );
                            }
                            else
                            {
                                statusItem.Text = string.Format(
                                    T("当前仅 {0}ch 立体声 — 请在声音面板改为四声道", "Stereo ({0}ch) — Set Quadraphonic in Sound Panel"),
                                    ds.Channels
                                );
                            }
                        }
                        catch
                        {
                            statusItem.Text = T("音频设备枚举异常", "Audio endpoint enumeration failed");
                        }
                    };

                    IntPtr rawIconHandle;
                    using (var icon = CreateAppIcon(out rawIconHandle))
                    using (var tray = new NotifyIcon())
                    {
                        try
                        {
                            tray.Icon = icon;
                            tray.Text = T("Gamepadly Link — 4 声道 WASAPI 触觉伴侣", "Gamepadly Link — 4ch WASAPI Haptics Companion");
                            tray.ContextMenuStrip = menu;
                            tray.Visible = true;
                            tray.DoubleClick += (s, e) =>
                            {
                                OpenUrl(IsZh ? "https://gamepadly.com/zh/companion" : "https://gamepadly.com/companion");
                            };
                            tray.ShowBalloonTip(
                                2500,
                                T("Gamepadly Link v" + SecurityPolicy.AppVersion + " 已运行", "Gamepadly Link v" + SecurityPolicy.AppVersion + " Running"),
                                T("4 声道事件驱动 WASAPI 桥接就绪 (127.0.0.1:5178)", "4-channel event-driven WASAPI bridge ready (127.0.0.1:5178)"),
                                ToolTipIcon.Info
                            );

                            Application.Run();
                            tray.Visible = false;
                        }
                        finally
                        {
                            if (rawIconHandle != IntPtr.Zero) NativeWin32.DestroyIcon(rawIconHandle);
                        }
                    }
                }
            }
        }
    }
}
