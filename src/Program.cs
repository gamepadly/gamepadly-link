using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace GamepadlyLink
{
    internal static class Program
    {
        private enum UpdateUiState
        {
            Idle,
            Checking,
            UpdateAvailable,
            Downloading
        }

        private static Icon LoadBrandTrayIcon()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream stream = asm.GetManifestResourceStream("gamepadly-link.ico"))
                {
                    if (stream != null)
                    {
                        return new Icon(stream, SystemInformation.SmallIconSize);
                    }
                }
            }
            catch { }

            try
            {
                Icon assoc = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (assoc != null) return assoc;
            }
            catch { }

            return SystemIcons.Application;
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        private static string SafeTrayTooltip(string text)
        {
            if (string.IsNullOrEmpty(text)) return "Gamepadly Link";
            return text.Length <= 63 ? text : text.Substring(0, 63);
        }

        private static string FormatDualSenseStatus(AppSettings settings)
        {
            try
            {
                var ds = WasapiHelper.SelectEndpoint("");
                if (ds == null)
                {
                    return settings.T("未检测到 DualSense USB 音频设备", "No DualSense USB audio device found");
                }
                if (ds.Channels >= 4)
                {
                    return string.Format(
                        settings.T("已就绪 ({0}ch · {1}Hz): {2}", "Ready ({0}ch · {1}Hz): {2}"),
                        ds.Channels, ds.SampleRate, ds.Name
                    );
                }
                return string.Format(
                    settings.T("当前仅 {0}ch 立体声 — 请在声音面板改为四声道", "Stereo ({0}ch) — Set Quadraphonic in Sound Panel"),
                    ds.Channels
                );
            }
            catch
            {
                return settings.T("音频设备枚举异常", "Audio endpoint enumeration failed");
            }
        }

        [STAThread]
        public static void Main(string[] args)
        {
            try { NativeWin32.SetCurrentProcessExplicitAppUserModelID(InstallManager.AppUserModelId); } catch { }

            bool headless = false;
            bool portable = false;
            bool noRelocate = false;
            bool justUpdated = false;
            int waitPid = 0;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i] ?? "";
                if (arg.Equals("--headless", StringComparison.OrdinalIgnoreCase)) headless = true;
                else if (arg.Equals("--portable", StringComparison.OrdinalIgnoreCase)) portable = true;
                else if (arg.Equals("--no-relocate", StringComparison.OrdinalIgnoreCase)) noRelocate = true;
                else if (arg.Equals("--updated", StringComparison.OrdinalIgnoreCase)) justUpdated = true;
                else if (arg.StartsWith("--wait-pid=", StringComparison.OrdinalIgnoreCase))
                {
                    int parsedPid;
                    if (int.TryParse(arg.Substring("--wait-pid=".Length), out parsedPid) && parsedPid > 0)
                    {
                        waitPid = parsedPid;
                    }
                }
            }

            if (!headless)
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
            }

            AppSettings settings = AppSettings.Load(InstallManager.SettingsPath);

            // Production GUI runs migrate to %LocalAppData%\Gamepadly\Link\GamepadlyLink.exe BEFORE
            // registering any NotifyIcon so Windows Taskbar never creates duplicate entries per version.
            if (InstallManager.EnsureCanonicalLocationIfNeeded(portable, headless, noRelocate, settings) == RelocationOutcome.ExitCurrentProcess)
            {
                return;
            }

            string currentExePath = InstallManager.NormalizePath(Application.ExecutablePath);
            InstallManager.CleanupStaleUpdateFilesAsync(currentExePath, waitPid);

            string stagedUpdateToApply = null;
            string pendingRelaunchUrlOnFailure = null;
            bool relaunchAfterSwap = false;

            bool createdNew;
            using (var mutex = new Mutex(false, InstallManager.SingleInstanceMutexName, out createdNew))
            {
                bool hasMutex = false;
                try
                {
                    // Brief wait allows seamless handoff when relaunching right after an in-place update
                    hasMutex = mutex.WaitOne(waitPid > 0 ? 3000 : 0, false);
                }
                catch (AbandonedMutexException)
                {
                    hasMutex = true;
                }

                if (!hasMutex)
                {
                    if (!headless)
                    {
                        MessageBox.Show(
                            settings.T(
                                "Gamepadly Link 已在系统托盘运行中（127.0.0.1:5178）。",
                                "Gamepadly Link is already running in the system tray (127.0.0.1:5178)."
                            ),
                            "Gamepadly Link",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information
                        );
                    }
                    return;
                }

                try
                {
                    using (var server = new LocalBridgeServer(5178))
                    {
                        server.Start();

                        if (headless)
                        {
                            Console.WriteLine("Gamepadly Link v" + SecurityPolicy.AppVersion + " listening on 127.0.0.1:5178");
                            Thread.Sleep(Timeout.Infinite);
                            return;
                        }

                        using (var stopBg = new ManualResetEvent(false))
                        using (var shutdownEvent = new EventWaitHandle(false, EventResetMode.ManualReset, InstallManager.ShutdownEventName))
                        using (var uiDispatcher = new Control())
                        {
                            // Clear any stale signal and materialize hidden UI handle for cross-thread Invoke
                            shutdownEvent.Reset();
                            IntPtr _dispatcherHandle = uiDispatcher.Handle;

                            Action<Action> runOnUi = (action) =>
                            {
                                try
                                {
                                    if (!uiDispatcher.IsDisposed && uiDispatcher.IsHandleCreated)
                                    {
                                        uiDispatcher.BeginInvoke(action);
                                    }
                                }
                                catch { }
                            };

                            // Listen for graceful shutdown requests from newer manually-launched builds
                            var shutdownWatcher = new Thread(() =>
                            {
                                try
                                {
                                    int idx = WaitHandle.WaitAny(new WaitHandle[] { stopBg, shutdownEvent });
                                    if (idx == 1)
                                    {
                                        shutdownEvent.Reset();
                                        runOnUi(() => Application.Exit());
                                    }
                                }
                                catch { }
                            });
                            shutdownWatcher.IsBackground = true;
                            shutdownWatcher.Start();

                            UpdateUiState updateState = UpdateUiState.Idle;
                            ReleaseInfo availableRelease = null;
                            bool balloonTriggersUpdate = false;

                            var menu = new ContextMenuStrip();
                            var boldFont = new Font(menu.Font, FontStyle.Bold);
                            var regularFont = menu.Font;

#if DEV_ORIGINS
                            string versionLabel = "Gamepadly Link v" + SecurityPolicy.AppVersion + " [Dev] (127.0.0.1:5178)";
#else
                            string versionLabel = "Gamepadly Link v" + SecurityPolicy.AppVersion + " (127.0.0.1:5178)";
#endif

                            var titleItem = new ToolStripMenuItem(versionLabel) { Enabled = false };
                            var statusItem = new ToolStripMenuItem("") { Enabled = false };
                            var openTester = new ToolStripMenuItem("");
                            var openLinkHub = new ToolStripMenuItem("");
                            var openSound = new ToolStripMenuItem("");

                            var updateItem = new ToolStripMenuItem("");
                            var autoCheckItem = new ToolStripMenuItem("")
                            {
                                CheckOnClick = true,
                                Checked = settings.AutoCheckUpdates
                            };

                            var langMenu = new ToolStripMenuItem("");
                            var langAutoItem = new ToolStripMenuItem("");
                            var langZhItem = new ToolStripMenuItem("简体中文");
                            var langEnItem = new ToolStripMenuItem("English");
                            langMenu.DropDownItems.Add(langAutoItem);
                            langMenu.DropDownItems.Add(langZhItem);
                            langMenu.DropDownItems.Add(langEnItem);

                            var exitItem = new ToolStripMenuItem("");

                            menu.Items.Add(titleItem);
                            menu.Items.Add(statusItem);
                            menu.Items.Add(new ToolStripSeparator());
                            menu.Items.Add(openTester);
                            menu.Items.Add(openLinkHub);
                            menu.Items.Add(openSound);
                            menu.Items.Add(new ToolStripSeparator());
                            menu.Items.Add(updateItem);
                            menu.Items.Add(autoCheckItem);
                            menu.Items.Add(langMenu);
                            menu.Items.Add(new ToolStripSeparator());
                            menu.Items.Add(exitItem);

                            using (var icon = LoadBrandTrayIcon())
                            using (var tray = new NotifyIcon())
                            using (boldFont)
                            {
                                Action refreshUpdateItem = () =>
                                {
                                    if (updateState == UpdateUiState.Checking)
                                    {
                                        updateItem.Text = settings.T("正在检查更新…", "Checking for updates…");
                                        updateItem.Enabled = false;
                                        updateItem.Font = regularFont;
                                    }
                                    else if (updateState == UpdateUiState.Downloading && availableRelease != null)
                                    {
                                        updateItem.Text = string.Format(
                                            settings.T("正在下载并校验 v{0}…", "Downloading & verifying v{0}…"),
                                            availableRelease.Version
                                        );
                                        updateItem.Enabled = false;
                                        updateItem.Font = regularFont;
                                    }
                                    else if (updateState == UpdateUiState.UpdateAvailable && availableRelease != null)
                                    {
                                        updateItem.Text = string.Format(
                                            settings.T("● 更新到 v{0}…", "● Update to v{0}…"),
                                            availableRelease.Version
                                        );
                                        updateItem.Enabled = true;
                                        updateItem.Font = boldFont;
                                    }
                                    else
                                    {
                                        updateItem.Text = settings.T("检查更新…", "Check for Updates…");
                                        updateItem.Enabled = true;
                                        updateItem.Font = regularFont;
                                    }
                                };

                                Action applyLocalization = () =>
                                {
                                    statusItem.Text = FormatDualSenseStatus(settings);
                                    openTester.Text = settings.T("打开 PS5 在线测试台 (gamepadly.com)", "Open PS5 Tester (gamepadly.com)");
                                    openLinkHub.Text = settings.T("打开 4 声道触觉调试页", "Open 4-Channel Haptics Hub");
                                    openSound.Text = settings.T("打开 Windows 声音面板 (设置四声道)", "Open Windows Sound Panel (Quadraphonic)");
                                    autoCheckItem.Text = settings.T("启动时自动检查更新", "Auto-check on Startup");
                                    langMenu.Text = settings.T("语言 (Language)", "Language (语言)");
                                    langAutoItem.Text = settings.T("跟随系统 (Auto)", "Follow System (Auto)");
                                    exitItem.Text = settings.T("退出 Gamepadly Link", "Quit Gamepadly Link");

                                    langAutoItem.Checked = (settings.Language == AppSettings.LangAuto);
                                    langZhItem.Checked = (settings.Language == AppSettings.LangZh);
                                    langEnItem.Checked = (settings.Language == AppSettings.LangEn);

                                    tray.Text = SafeTrayTooltip(settings.T(
                                        "Gamepadly Link — 4 声道 WASAPI 触觉伴侣",
                                        "Gamepadly Link — 4ch WASAPI Haptics Companion"
                                    ));
                                    refreshUpdateItem();
                                };

                                Action<ReleaseInfo> promptAndInstallUpdate = (release) =>
                                {
                                    if (release == null || updateState == UpdateUiState.Downloading) return;

                                    string msg = string.Format(
                                        settings.T(
                                            "发现新版本 v{0}（当前 v{1}）。\n\n是否立即下载、校验 SHA-256 并原地更新？\n更新期间将短暂重启（约 2 秒），任务栏托盘设置会保持不变。",
                                            "A new version v{0} is available (current: v{1}).\n\nDownload, verify SHA-256, and update in place now?\nGamepadly Link will restart briefly (~2 seconds) while keeping your taskbar tray entry."
                                        ),
                                        release.Version,
                                        SecurityPolicy.AppVersion
                                    );

                                    if (server.HasActiveStream)
                                    {
                                        msg += settings.T(
                                            "\n\n提示：当前存在活跃的 4 声道触觉连接，更新重启后在网页重新点击连接即可。",
                                            "\n\nNote: A 4-channel haptics stream is currently active; click Connect on the page again after restart."
                                        );
                                    }

#if DEV_ORIGINS
                                    msg += settings.T(
                                        "\n\n注意：当前为本地开发版（-Dev），更新后将替换为正式版（仅允许 gamepadly.com 来源）。",
                                        "\n\nNote: This is a local dev build (-Dev). Updating will replace it with the production release (gamepadly.com origins only)."
                                    );
#endif

                                    DialogResult choice = MessageBox.Show(
                                        msg,
                                        settings.T("Gamepadly Link 更新", "Gamepadly Link Update"),
                                        MessageBoxButtons.YesNo,
                                        MessageBoxIcon.Information
                                    );
                                    if (choice != DialogResult.Yes) return;

                                    updateState = UpdateUiState.Downloading;
                                    availableRelease = release;
                                    refreshUpdateItem();

                                    var dlThread = new Thread(() =>
                                    {
                                        string stagedPath = currentExePath + ".new";
                                        string err;
                                        bool ok = UpdateManager.DownloadAndVerifyRelease(release, stagedPath, settings, out err);

                                        runOnUi(() =>
                                        {
                                            if (!ok)
                                            {
                                                updateState = UpdateUiState.UpdateAvailable;
                                                refreshUpdateItem();
                                                DialogResult openBrowser = MessageBox.Show(
                                                    string.Format(
                                                        settings.T(
                                                            "自动更新失败：{0}\n\n是否打开 GitHub Release 页面手动下载？",
                                                            "Automatic update failed: {0}\n\nOpen the GitHub Releases page in your browser?"
                                                        ),
                                                        err
                                                    ),
                                                    settings.T("Gamepadly Link 更新", "Gamepadly Link Update"),
                                                    MessageBoxButtons.YesNo,
                                                    MessageBoxIcon.Warning
                                                );
                                                if (openBrowser == DialogResult.Yes)
                                                {
                                                    OpenUrl(release.HtmlUrl ?? UpdateManager.ReleasesPageUrl);
                                                }
                                                return;
                                            }

                                            // Exit UI loop cleanly so tray icon, port 5178, and mutex are released before swap
                                            stagedUpdateToApply = stagedPath;
                                            pendingRelaunchUrlOnFailure = release.HtmlUrl ?? UpdateManager.ReleasesPageUrl;
                                            relaunchAfterSwap = true;
                                            Application.Exit();
                                        });
                                    });
                                    dlThread.IsBackground = true;
                                    dlThread.Start();
                                };

                                Action<bool> triggerUpdateCheck = (interactive) =>
                                {
                                    if (updateState == UpdateUiState.Checking || updateState == UpdateUiState.Downloading) return;

                                    // If user clicks an already-discovered update banner, prompt immediately
                                    if (interactive && updateState == UpdateUiState.UpdateAvailable && availableRelease != null)
                                    {
                                        promptAndInstallUpdate(availableRelease);
                                        return;
                                    }

                                    updateState = UpdateUiState.Checking;
                                    refreshUpdateItem();

                                    var checkThread = new Thread(() =>
                                    {
                                        UpdateCheckResult res = UpdateManager.CheckForUpdate();
                                        runOnUi(() =>
                                        {
                                            if (stopBg.WaitOne(0)) return;

                                            if (!res.Success)
                                            {
                                                updateState = (availableRelease != null) ? UpdateUiState.UpdateAvailable : UpdateUiState.Idle;
                                                refreshUpdateItem();
                                                if (interactive)
                                                {
                                                    DialogResult openBrowser = MessageBox.Show(
                                                        string.Format(
                                                            settings.T(
                                                                "检查更新失败：{0}\n\n是否打开 GitHub Releases 页面查看最新版本？",
                                                                "Could not check for updates: {0}\n\nOpen the GitHub Releases page in your browser?"
                                                            ),
                                                            res.ErrorMessage
                                                        ),
                                                        settings.T("Gamepadly Link 更新", "Gamepadly Link Update"),
                                                        MessageBoxButtons.YesNo,
                                                        MessageBoxIcon.Warning
                                                    );
                                                    if (openBrowser == DialogResult.Yes)
                                                    {
                                                        OpenUrl(UpdateManager.ReleasesPageUrl);
                                                    }
                                                }
                                                return;
                                            }

                                            if (res.UpdateAvailable && res.Release != null)
                                            {
                                                availableRelease = res.Release;
                                                updateState = UpdateUiState.UpdateAvailable;
                                                refreshUpdateItem();

                                                if (interactive)
                                                {
                                                    promptAndInstallUpdate(res.Release);
                                                }
                                                else
                                                {
                                                    balloonTriggersUpdate = true;
                                                    tray.ShowBalloonTip(
                                                        4000,
                                                        string.Format(
                                                            settings.T("Gamepadly Link 发现新版本 v{0}", "Gamepadly Link v{0} Available"),
                                                            res.Release.Version
                                                        ),
                                                        settings.T(
                                                            "点击此提示或右键托盘菜单，即可校验并原地更新。",
                                                            "Click here or open the tray menu to verify and update in place."
                                                        ),
                                                        ToolTipIcon.Info
                                                    );
                                                }
                                            }
                                            else
                                            {
                                                availableRelease = null;
                                                updateState = UpdateUiState.Idle;
                                                refreshUpdateItem();
                                                if (interactive)
                                                {
                                                    MessageBox.Show(
                                                        string.Format(
                                                            settings.T("当前已是最新版本（v{0}）。", "You're already up to date (v{0})."),
                                                            SecurityPolicy.AppVersion
                                                        ),
                                                        settings.T("Gamepadly Link 更新", "Gamepadly Link Update"),
                                                        MessageBoxButtons.OK,
                                                        MessageBoxIcon.Information
                                                    );
                                                }
                                            }
                                        });
                                    });
                                    checkThread.IsBackground = true;
                                    checkThread.Start();
                                };

                                openTester.Click += (s, e) =>
                                {
                                    OpenUrl(settings.IsZh ? "https://gamepadly.com/zh/ps5-controller-tester" : "https://gamepadly.com/ps5-controller-tester");
                                };
                                openLinkHub.Click += (s, e) =>
                                {
                                    OpenUrl(settings.IsZh ? "https://gamepadly.com/zh/link" : "https://gamepadly.com/link");
                                };
                                openSound.Click += (s, e) =>
                                {
                                    try { Process.Start("control.exe", "mmsys.cpl,,0"); } catch { }
                                };
                                updateItem.Click += (s, e) => triggerUpdateCheck(true);
                                autoCheckItem.Click += (s, e) =>
                                {
                                    settings.AutoCheckUpdates = autoCheckItem.Checked;
                                    settings.Save();
                                };

                                Action<string> setLanguage = (lang) =>
                                {
                                    settings.Language = lang;
                                    settings.Save();
                                    applyLocalization();
                                };
                                langAutoItem.Click += (s, e) => setLanguage(AppSettings.LangAuto);
                                langZhItem.Click += (s, e) => setLanguage(AppSettings.LangZh);
                                langEnItem.Click += (s, e) => setLanguage(AppSettings.LangEn);

                                exitItem.Click += (s, e) => Application.Exit();

                                menu.Opening += (s, e) =>
                                {
                                    statusItem.Text = FormatDualSenseStatus(settings);
                                };

                                tray.Icon = icon;
                                tray.ContextMenuStrip = menu;
                                applyLocalization();
                                tray.Visible = true;

                                tray.DoubleClick += (s, e) =>
                                {
                                    OpenUrl(settings.IsZh ? "https://gamepadly.com/zh/link" : "https://gamepadly.com/link");
                                };
                                tray.BalloonTipClicked += (s, e) =>
                                {
                                    if (balloonTriggersUpdate && availableRelease != null)
                                    {
                                        balloonTriggersUpdate = false;
                                        promptAndInstallUpdate(availableRelease);
                                    }
                                };

                                balloonTriggersUpdate = false;
                                if (justUpdated)
                                {
                                    tray.ShowBalloonTip(
                                        3000,
                                        string.Format(
                                            settings.T("Gamepadly Link 已更新至 v{0}", "Gamepadly Link Updated to v{0}"),
                                            SecurityPolicy.AppVersion
                                        ),
                                        settings.T("4 声道事件驱动 WASAPI 桥接就绪 (127.0.0.1:5178)", "4-channel event-driven WASAPI bridge ready (127.0.0.1:5178)"),
                                        ToolTipIcon.Info
                                    );
                                }
                                else
                                {
                                    tray.ShowBalloonTip(
                                        2500,
                                        string.Format(
                                            settings.T("Gamepadly Link v{0} 已运行", "Gamepadly Link v{0} Running"),
                                            SecurityPolicy.AppVersion
                                        ),
                                        settings.T("4 声道事件驱动 WASAPI 桥接就绪 (127.0.0.1:5178)", "4-channel event-driven WASAPI bridge ready (127.0.0.1:5178)"),
                                        ToolTipIcon.Info
                                    );
                                }

                                // Non-blocking background update check 5 seconds after startup
                                if (settings.AutoCheckUpdates && !justUpdated)
                                {
                                    var startupCheck = new Thread(() =>
                                    {
                                        if (stopBg.WaitOne(5000)) return;
                                        runOnUi(() => triggerUpdateCheck(false));
                                    });
                                    startupCheck.IsBackground = true;
                                    startupCheck.Start();
                                }

                                Application.Run();

                                stopBg.Set();
                                tray.Visible = false;
                            }
                        }
                    }
                }
                finally
                {
                    // Perform atomic binary swap while still holding mutex (after server & tray closed),
                    // then release mutex right before spawning the updated executable.
                    if (relaunchAfterSwap && !string.IsNullOrEmpty(stagedUpdateToApply))
                    {
                        try
                        {
                            InstallManager.AtomicSwapBinary(currentExePath, stagedUpdateToApply);
                        }
                        catch (Exception ex)
                        {
                            relaunchAfterSwap = false;
                            try { if (File.Exists(stagedUpdateToApply)) File.Delete(stagedUpdateToApply); } catch { }
                            DialogResult openBrowser = MessageBox.Show(
                                string.Format(
                                    settings.T(
                                        "替换程序文件失败（当前目录可能无写入权限）：{0}\n\n是否打开 GitHub Release 页面手动下载？",
                                        "Could not replace the executable (directory may be read-only): {0}\n\nOpen the GitHub Releases page in your browser?"
                                    ),
                                    ex.Message
                                ),
                                settings.T("Gamepadly Link 更新", "Gamepadly Link Update"),
                                MessageBoxButtons.YesNo,
                                MessageBoxIcon.Warning
                            );
                            if (openBrowser == DialogResult.Yes)
                            {
                                OpenUrl(pendingRelaunchUrlOnFailure ?? UpdateManager.ReleasesPageUrl);
                            }
                        }
                    }

                    try { mutex.ReleaseMutex(); } catch { }
                }
            }

            if (relaunchAfterSwap)
            {
                try
                {
                    string relaunchArgs = "--no-relocate --updated --wait-pid=" + Process.GetCurrentProcess().Id;
                    if (portable) relaunchArgs += " --portable";
                    InstallManager.LaunchDetached(currentExePath, relaunchArgs);
                }
                catch { }
            }
        }
    }
}
