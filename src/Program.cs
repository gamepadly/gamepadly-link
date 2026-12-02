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
            NativeWin32.EnableDpiAwareness();
            try { NativeWin32.SetCurrentProcessExplicitAppUserModelID(InstallManager.AppUserModelId); } catch { }

            bool headless = false;
            bool portable = false;
            bool noRelocate = false;
            bool justUpdated = false;
            int waitPid = 0;
            string renderPreviewPath = null;
            string renderPreviewLang = "en";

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
                else if (arg.StartsWith("--render-preview=", StringComparison.OrdinalIgnoreCase))
                {
                    renderPreviewPath = arg.Substring("--render-preview=".Length).Trim('"');
                }
                else if (arg.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))
                {
                    renderPreviewLang = arg.Substring("--lang=".Length).Trim();
                }
            }

            if (!string.IsNullOrWhiteSpace(renderPreviewPath))
            {
                bool previewZh = renderPreviewLang.Equals("zh", StringComparison.OrdinalIgnoreCase);
                TrayPopoverRenderer.RenderPreviewPng(renderPreviewPath, previewZh);
                return;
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
                    if (!headless && !InstallManager.TrySignalShowUi())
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
                        using (var showUiEvent = new EventWaitHandle(false, EventResetMode.ManualReset, InstallManager.ShowUiEventName))
                        using (var uiDispatcher = new Control())
                        {
                            shutdownEvent.Reset();
                            showUiEvent.Reset();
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

                            PopoverUpdateState updateState = PopoverUpdateState.Idle;
                            ReleaseInfo availableRelease = null;
                            bool balloonTriggersUpdate = false;
                            TrayPopoverForm popover = null;

                            // Listen for graceful shutdown requests OR second-launch "show panel" signals
                            var ipcWatcher = new Thread(() =>
                            {
                                var handles = new WaitHandle[] { stopBg, shutdownEvent, showUiEvent };
                                while (true)
                                {
                                    try
                                    {
                                        int idx = WaitHandle.WaitAny(handles);
                                        if (idx == 0) break;
                                        if (idx == 1)
                                        {
                                            shutdownEvent.Reset();
                                            runOnUi(() => Application.Exit());
                                            break;
                                        }
                                        if (idx == 2)
                                        {
                                            showUiEvent.Reset();
                                            runOnUi(() =>
                                            {
                                                if (popover != null && !popover.IsDisposed)
                                                {
                                                    popover.ShowNearTray();
                                                }
                                            });
                                        }
                                    }
                                    catch
                                    {
                                        break;
                                    }
                                }
                            });
                            ipcWatcher.IsBackground = true;
                            ipcWatcher.Start();

                            var menu = new ContextMenuStrip();
                            var boldFont = new Font(menu.Font, FontStyle.Bold);
                            var regularFont = menu.Font;

#if DEV_ORIGINS
                            const bool isDevBuild = true;
                            string versionLabel = "Gamepadly Link v" + SecurityPolicy.AppVersion + " [Dev] (127.0.0.1:5178)";
#else
                            const bool isDevBuild = false;
                            string versionLabel = "Gamepadly Link v" + SecurityPolicy.AppVersion + " (127.0.0.1:5178)";
#endif

                            var titleItem = new ToolStripMenuItem(versionLabel) { Enabled = false };
                            var statusItem = new ToolStripMenuItem("") { Enabled = false };
                            var showPanelItem = new ToolStripMenuItem("") { Font = boldFont };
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
                            menu.Items.Add(showPanelItem);
                            menu.Items.Add(openTester);
                            menu.Items.Add(openLinkHub);
                            menu.Items.Add(openSound);
                            menu.Items.Add(new ToolStripSeparator());
                            menu.Items.Add(updateItem);
                            menu.Items.Add(autoCheckItem);
                            menu.Items.Add(langMenu);
                            menu.Items.Add(new ToolStripSeparator());
                            menu.Items.Add(exitItem);

                            Func<PopoverViewState> buildPopoverState = () =>
                            {
                                EndpointInfo ds = null;
                                try { ds = WasapiHelper.SelectEndpoint(""); } catch { }
                                return new PopoverViewState
                                {
                                    IsZh = settings.IsZh,
                                    LanguageMode = settings.Language,
                                    AutoCheckUpdates = settings.AutoCheckUpdates,
                                    AppVersion = SecurityPolicy.AppVersion,
                                    IsDevBuild = isDevBuild,
                                    HasDevice = ds != null,
                                    Channels = ds != null ? ds.Channels : 0,
                                    SampleRate = ds != null ? ds.SampleRate : 0,
                                    DeviceName = ds != null ? ds.Name : "",
                                    HasActiveStream = server.HasActiveStream,
                                    UpdateState = updateState,
                                    AvailableVersion = availableRelease != null ? availableRelease.Version : ""
                                };
                            };

                            using (var icon = LoadBrandTrayIcon())
                            using (var tray = new NotifyIcon())
                            using (var langPickerPopup = new ContextMenuStrip())
                            using (boldFont)
                            {
                                Action refreshUpdateUi = () =>
                                {
                                    if (updateState == PopoverUpdateState.Checking)
                                    {
                                        updateItem.Text = settings.T("正在检查更新…", "Checking for updates…");
                                        updateItem.Enabled = false;
                                        updateItem.Font = regularFont;
                                    }
                                    else if (updateState == PopoverUpdateState.Downloading && availableRelease != null)
                                    {
                                        updateItem.Text = string.Format(
                                            settings.T("正在下载并校验 v{0}…", "Downloading & verifying v{0}…"),
                                            availableRelease.Version
                                        );
                                        updateItem.Enabled = false;
                                        updateItem.Font = regularFont;
                                    }
                                    else if (updateState == PopoverUpdateState.UpdateAvailable && availableRelease != null)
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

                                    if (popover != null && !popover.IsDisposed) popover.RefreshView();
                                };

                                Action applyLocalization = () =>
                                {
                                    statusItem.Text = FormatDualSenseStatus(settings);
                                    showPanelItem.Text = settings.T("打开控制面板", "Open Control Panel");
                                    openTester.Text = settings.T("打开 PS5 在线测试台 (gamepadly.com)", "Open PS5 Tester (gamepadly.com)");
                                    openLinkHub.Text = settings.T("打开 4 声道触觉调试页", "Open 4-Channel Haptics Hub");
                                    openSound.Text = settings.T("打开 Windows 声音面板 (设置四声道)", "Open Windows Sound Panel (Quadraphonic)");
                                    autoCheckItem.Text = settings.T("启动时自动检查更新", "Auto-check on Startup");
                                    autoCheckItem.Checked = settings.AutoCheckUpdates;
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
                                    refreshUpdateUi();
                                };

                                Func<string, string, MessageBoxButtons, MessageBoxIcon, DialogResult> showDialogSafe = (text, caption, buttons, mbIcon) =>
                                {
                                    if (popover != null && !popover.IsDisposed) popover.BeginModalDialog();
                                    try
                                    {
                                        return MessageBox.Show(text, caption, buttons, mbIcon);
                                    }
                                    finally
                                    {
                                        if (popover != null && !popover.IsDisposed) popover.EndModalDialog();
                                    }
                                };

                                Action<ReleaseInfo> promptAndInstallUpdate = (release) =>
                                {
                                    if (release == null || updateState == PopoverUpdateState.Downloading) return;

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

                                    DialogResult choice = showDialogSafe(
                                        msg,
                                        settings.T("Gamepadly Link 更新", "Gamepadly Link Update"),
                                        MessageBoxButtons.YesNo,
                                        MessageBoxIcon.Information
                                    );
                                    if (choice != DialogResult.Yes) return;

                                    updateState = PopoverUpdateState.Downloading;
                                    availableRelease = release;
                                    refreshUpdateUi();

                                    var dlThread = new Thread(() =>
                                    {
                                        string stagedPath = currentExePath + ".new";
                                        string err;
                                        bool ok = UpdateManager.DownloadAndVerifyRelease(release, stagedPath, settings, out err);

                                        runOnUi(() =>
                                        {
                                            if (!ok)
                                            {
                                                updateState = PopoverUpdateState.UpdateAvailable;
                                                refreshUpdateUi();
                                                DialogResult openBrowser = showDialogSafe(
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
                                    if (updateState == PopoverUpdateState.Checking || updateState == PopoverUpdateState.Downloading) return;

                                    if (interactive && updateState == PopoverUpdateState.UpdateAvailable && availableRelease != null)
                                    {
                                        promptAndInstallUpdate(availableRelease);
                                        return;
                                    }

                                    updateState = PopoverUpdateState.Checking;
                                    refreshUpdateUi();

                                    var checkThread = new Thread(() =>
                                    {
                                        UpdateCheckResult res = UpdateManager.CheckForUpdate();
                                        runOnUi(() =>
                                        {
                                            if (stopBg.WaitOne(0)) return;

                                            if (!res.Success)
                                            {
                                                updateState = (availableRelease != null) ? PopoverUpdateState.UpdateAvailable : PopoverUpdateState.Idle;
                                                refreshUpdateUi();
                                                if (interactive)
                                                {
                                                    DialogResult openBrowser = showDialogSafe(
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
                                                updateState = PopoverUpdateState.UpdateAvailable;
                                                refreshUpdateUi();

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
                                                            "点击此提示或打开托盘面板，即可校验并原地更新。",
                                                            "Click here or open the tray panel to verify and update in place."
                                                        ),
                                                        ToolTipIcon.Info
                                                    );
                                                }
                                            }
                                            else
                                            {
                                                availableRelease = null;
                                                updateState = PopoverUpdateState.Idle;
                                                refreshUpdateUi();
                                                if (interactive)
                                                {
                                                    showDialogSafe(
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

                                var popLangAuto = new ToolStripMenuItem("");
                                var popLangZh = new ToolStripMenuItem("简体中文");
                                var popLangEn = new ToolStripMenuItem("English");
                                langPickerPopup.Items.Add(popLangAuto);
                                langPickerPopup.Items.Add(popLangZh);
                                langPickerPopup.Items.Add(popLangEn);

                                Action<string> setLanguage = (lang) =>
                                {
                                    settings.Language = lang;
                                    settings.Save();
                                    applyLocalization();
                                    popLangAuto.Text = settings.T("跟随系统 (Auto)", "Follow System (Auto)");
                                    popLangAuto.Checked = (settings.Language == AppSettings.LangAuto);
                                    popLangZh.Checked = (settings.Language == AppSettings.LangZh);
                                    popLangEn.Checked = (settings.Language == AppSettings.LangEn);
                                };

                                popLangAuto.Click += (s, e) => setLanguage(AppSettings.LangAuto);
                                popLangZh.Click += (s, e) => setLanguage(AppSettings.LangZh);
                                popLangEn.Click += (s, e) => setLanguage(AppSettings.LangEn);

                                langPickerPopup.Closed += (s, e) =>
                                {
                                    if (popover != null && !popover.IsDisposed)
                                    {
                                        popover.EndModalDialog();
                                        if (e.CloseReason == ToolStripDropDownCloseReason.AppFocusChange)
                                        {
                                            popover.HidePopover();
                                        }
                                        else if (popover.Visible)
                                        {
                                            popover.Activate();
                                        }
                                    }
                                };

                                Action<string> handlePopoverAction = (actionId) =>
                                {
                                    if (actionId == "close" || actionId == "hide")
                                    {
                                        if (popover != null) popover.HidePopover();
                                    }
                                    else if (actionId == "refresh")
                                    {
                                        if (popover != null) popover.RefreshView();
                                    }
                                    else if (actionId == "open_tester")
                                    {
                                        OpenUrl(settings.IsZh ? "https://gamepadly.com/zh/ps5-controller-tester" : "https://gamepadly.com/ps5-controller-tester");
                                    }
                                    else if (actionId == "open_hub")
                                    {
                                        OpenUrl(settings.IsZh ? "https://gamepadly.com/zh/link" : "https://gamepadly.com/link");
                                    }
                                    else if (actionId == "open_sound")
                                    {
                                        try { Process.Start("control.exe", "mmsys.cpl,,0"); } catch { }
                                    }
                                    else if (actionId == "open_lang_picker")
                                    {
                                        if (popover != null && !popover.IsDisposed)
                                        {
                                            popLangAuto.Text = settings.T("跟随系统 (Auto)", "Follow System (Auto)");
                                            popLangAuto.Checked = (settings.Language == AppSettings.LangAuto);
                                            popLangZh.Checked = (settings.Language == AppSettings.LangZh);
                                            popLangEn.Checked = (settings.Language == AppSettings.LangEn);
                                            popover.BeginModalDialog();
                                            Point anchor = popover.GetHitAnchorBottomLeft("open_lang_picker");
                                            langPickerPopup.Show(popover, anchor);
                                        }
                                    }
                                    else if (actionId == "toggle_auto_update")
                                    {
                                        settings.AutoCheckUpdates = !settings.AutoCheckUpdates;
                                        settings.Save();
                                        applyLocalization();
                                    }
                                    else if (actionId == "check_update")
                                    {
                                        triggerUpdateCheck(true);
                                    }
                                    else if (actionId == "quit")
                                    {
                                        Application.Exit();
                                    }
                                };

                                using (popover = new TrayPopoverForm(buildPopoverState, handlePopoverAction))
                                {
                                    showPanelItem.Click += (s, e) => popover.ShowNearTray();
                                    openTester.Click += (s, e) => handlePopoverAction("open_tester");
                                    openLinkHub.Click += (s, e) => handlePopoverAction("open_hub");
                                    openSound.Click += (s, e) => handlePopoverAction("open_sound");
                                    updateItem.Click += (s, e) => triggerUpdateCheck(true);
                                    autoCheckItem.Click += (s, e) =>
                                    {
                                        settings.AutoCheckUpdates = autoCheckItem.Checked;
                                        settings.Save();
                                        popover.RefreshView();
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

                                    tray.MouseUp += (s, e) =>
                                    {
                                        if (e.Button == MouseButtons.Left)
                                        {
                                            popover.ToggleFromTray();
                                        }
                                    };
                                    tray.BalloonTipClicked += (s, e) =>
                                    {
                                        if (balloonTriggersUpdate && availableRelease != null)
                                        {
                                            balloonTriggersUpdate = false;
                                            promptAndInstallUpdate(availableRelease);
                                        }
                                        else
                                        {
                                            popover.ShowNearTray();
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
                                            settings.T("点击托盘图标可打开控制面板。", "Click the tray icon to open the control panel."),
                                            ToolTipIcon.Info
                                        );
                                    }

                                    // Present the sleek control panel right away on launch so users see live status immediately
                                    popover.ShowNearTray();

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
                                    popover.HidePopover();
                                    tray.Visible = false;
                                }
                            }
                        }
                    }
                }
                finally
                {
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
