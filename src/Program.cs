using System;
using System.Collections.Generic;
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
            string renderSitesPreviewPath = null;
            string renderConsentPreviewPath = null;
            string renderPreviewLang = "en";
            string renderSampleOrigin = "https://gamepadly.github.io";
            bool hasUriArg = false;
            string rawUriArg = null;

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
                else if (arg.StartsWith("--render-sites-preview=", StringComparison.OrdinalIgnoreCase))
                {
                    renderSitesPreviewPath = arg.Substring("--render-sites-preview=".Length).Trim('"');
                }
                else if (arg.StartsWith("--render-consent-preview=", StringComparison.OrdinalIgnoreCase))
                {
                    renderConsentPreviewPath = arg.Substring("--render-consent-preview=".Length).Trim('"');
                }
                else if (arg.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))
                {
                    renderPreviewLang = arg.Substring("--lang=".Length).Trim();
                }
                else if (arg.StartsWith("--origin=", StringComparison.OrdinalIgnoreCase))
                {
                    renderSampleOrigin = arg.Substring("--origin=".Length).Trim('"');
                }
                else if (arg.Equals("--uri", StringComparison.OrdinalIgnoreCase))
                {
                    hasUriArg = true;
                    if (i + 1 < args.Length)
                    {
                        rawUriArg = args[++i];
                    }
                }
                else if (arg.StartsWith("--uri=", StringComparison.OrdinalIgnoreCase))
                {
                    hasUriArg = true;
                    rawUriArg = arg.Substring("--uri=".Length).Trim('"');
                }
            }

            if (!string.IsNullOrWhiteSpace(renderPreviewPath))
            {
                bool previewZh = renderPreviewLang.Equals("zh", StringComparison.OrdinalIgnoreCase);
                TrayPopoverRenderer.RenderPreviewPng(renderPreviewPath, previewZh);
                return;
            }

            if (!string.IsNullOrWhiteSpace(renderSitesPreviewPath))
            {
                bool previewZh = renderPreviewLang.Equals("zh", StringComparison.OrdinalIgnoreCase);
                TrayPopoverRenderer.RenderSitesPreviewPng(renderSitesPreviewPath, previewZh);
                return;
            }

            if (!string.IsNullOrWhiteSpace(renderConsentPreviewPath))
            {
                bool previewZh = renderPreviewLang.Equals("zh", StringComparison.OrdinalIgnoreCase);
                OriginConsentRenderer.RenderPreviewPng(renderConsentPreviewPath, previewZh, renderSampleOrigin);
                return;
            }

            ProtocolLaunchAction uriAction = ProtocolLaunchAction.None;
            if (hasUriArg)
            {
                uriAction = InstallManager.ParseProtocolUri(rawUriArg);
                if (uriAction == ProtocolLaunchAction.Invalid)
                {
                    // Strictly reject unknown or malformed protocol arguments
                    return;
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
            if (!headless && !portable && InstallManager.PathsEqual(currentExePath, InstallManager.CanonicalExePath))
            {
                // Ensures protocol & Start Menu shortcut are also registered immediately after in-place auto-update
                InstallManager.EnsureDesktopIntegrations(currentExePath);
            }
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
                    hasMutex = mutex.WaitOne(waitPid > 0 ? 3000 : 0, false);
                }
                catch (AbandonedMutexException)
                {
                    hasMutex = true;
                }

                if (!hasMutex)
                {
                    if (uriAction == ProtocolLaunchAction.StartSilent)
                    {
                        // Already running on 127.0.0.1:5178 — exit silently without stealing browser focus
                        return;
                    }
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
                    Action<List<string>> persistAllowedOrigins = (origins) =>
                    {
                        settings.SetAllowedOrigins(origins);
                        settings.Save();
                    };

                    if (headless)
                    {
                        using (var headlessServer = new LocalBridgeServer(
                            5178,
                            () => settings.SyncSystemVolume,
                            settings.GetAllowedOriginsSnapshot(),
                            persistAllowedOrigins,
                            null,
                            null))
                        {
                            headlessServer.Start();
                            Console.WriteLine("Gamepadly Link v" + SecurityPolicy.AppVersion + " listening on 127.0.0.1:5178 (protocol v" + SecurityPolicy.ProtocolVersion + ")");
                            Thread.Sleep(Timeout.Infinite);
                        }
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

                        OriginConsentPromptDelegate requestOriginConsent = (normalizedOrigin, originKind, isClientDisconnected) =>
                        {
                            if (stopBg.WaitOne(0) || uiDispatcher.IsDisposed || !uiDispatcher.IsHandleCreated)
                            {
                                return OriginConsentDecision.TimedOutOrDismissed;
                            }

                            OriginConsentDecision result = OriginConsentDecision.TimedOutOrDismissed;
                            OriginConsentDialog activeDialog = null;

                            using (var doneEvent = new ManualResetEvent(false))
                            {
                                bool scheduled = false;
                                try
                                {
                                    uiDispatcher.BeginInvoke(new Action(() =>
                                    {
                                        if (stopBg.WaitOne(0))
                                        {
                                            doneEvent.Set();
                                            return;
                                        }

                                        try
                                        {
                                            if (popover != null && !popover.IsDisposed && popover.Visible)
                                            {
                                                popover.HidePopover();
                                            }

                                            var dlg = new OriginConsentDialog(
                                                normalizedOrigin,
                                                originKind,
                                                () => settings.IsZh,
                                                isClientDisconnected
                                            );
                                            activeDialog = dlg;
                                            dlg.FormClosed += (s, e) =>
                                            {
                                                result = dlg.Decision;
                                                activeDialog = null;
                                                try { dlg.Dispose(); } catch { }
                                                try { doneEvent.Set(); } catch { }
                                            };
                                            dlg.ShowNearTray();
                                        }
                                        catch
                                        {
                                            result = OriginConsentDecision.TimedOutOrDismissed;
                                            try { doneEvent.Set(); } catch { }
                                        }
                                    }));
                                    scheduled = true;
                                }
                                catch
                                {
                                    scheduled = false;
                                }

                                if (!scheduled)
                                {
                                    return OriginConsentDecision.TimedOutOrDismissed;
                                }

                                int waitIdx = WaitHandle.WaitAny(new WaitHandle[] { stopBg, doneEvent }, 50000);
                                if (waitIdx != 1)
                                {
                                    OriginConsentDialog stale = activeDialog;
                                    if (stale != null)
                                    {
                                        runOnUi(() =>
                                        {
                                            try
                                            {
                                                if (!stale.IsDisposed) stale.Close();
                                            }
                                            catch { }
                                        });
                                    }
                                    return waitIdx == 0
                                        ? OriginConsentDecision.ClientDisconnected
                                        : OriginConsentDecision.TimedOutOrDismissed;
                                }
                            }

                            return result;
                        };

                        Action notifyAuthChanged = () =>
                        {
                            runOnUi(() =>
                            {
                                if (popover != null && !popover.IsDisposed)
                                {
                                    popover.RefreshView();
                                }
                            });
                        };

                        using (var server = new LocalBridgeServer(
                            5178,
                            () => settings.SyncSystemVolume,
                            settings.GetAllowedOriginsSnapshot(),
                            persistAllowedOrigins,
                            requestOriginConsent,
                            notifyAuthChanged))
                        {
                            server.Start();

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

#if DEV_ORIGINS
                            const bool isDevBuild = true;
#else
                            const bool isDevBuild = false;
#endif

                            Func<PopoverViewState> buildPopoverState = () =>
                            {
                                EndpointInfo ds = null;
                                try { ds = WasapiHelper.SelectEndpoint(""); } catch { }
                                return new PopoverViewState
                                {
                                    IsZh = settings.IsZh,
                                    LanguageMode = settings.Language,
                                    SyncSystemVolume = settings.SyncSystemVolume,
                                    AutoCheckUpdates = settings.AutoCheckUpdates,
                                    AppVersion = SecurityPolicy.AppVersion,
                                    IsDevBuild = isDevBuild,
                                    HasDevice = ds != null,
                                    Channels = ds != null ? ds.Channels : 0,
                                    SampleRate = ds != null ? ds.SampleRate : 0,
                                    DeviceName = ds != null ? ds.Name : "",
                                    HasActiveStream = server.HasActiveStream,
                                    ActiveStreamOrigin = server.ActiveStreamOrigin,
                                    AuthorizedOrigins = server.GetAuthorizedThirdPartyOrigins(),
                                    UpdateState = updateState,
                                    AvailableVersion = availableRelease != null ? availableRelease.Version : ""
                                };
                            };

                            using (var icon = LoadBrandTrayIcon())
                            using (var tray = new NotifyIcon())
                            using (var langPickerPopup = new ContextMenuStrip())
                            {
                                var popLangAuto = new ToolStripMenuItem("");
                                var popLangZh = new ToolStripMenuItem("简体中文");
                                var popLangEn = new ToolStripMenuItem("English");
                                langPickerPopup.Items.Add(popLangAuto);
                                langPickerPopup.Items.Add(popLangZh);
                                langPickerPopup.Items.Add(popLangEn);

                                Action refreshUi = () =>
                                {
                                    tray.Text = SafeTrayTooltip(settings.T(
                                        "Gamepadly Link — 4 声道 WASAPI 触觉伴侣",
                                        "Gamepadly Link — 4ch WASAPI Haptics Companion"
                                    ));
                                    popLangAuto.Text = settings.T("跟随系统 (Auto)", "Follow System (Auto)");
                                    popLangAuto.Checked = (settings.Language == AppSettings.LangAuto);
                                    popLangZh.Checked = (settings.Language == AppSettings.LangZh);
                                    popLangEn.Checked = (settings.Language == AppSettings.LangEn);
                                    if (popover != null && !popover.IsDisposed) popover.RefreshView();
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
                                        "\n\n注意：当前为本地开发版（-Dev），更新后将替换为正式版（本地开发来源将通过托盘确认授权）。",
                                        "\n\nNote: This is a local dev build (-Dev). Updating will replace it with the production release (local dev origins require tray approval)."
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
                                    refreshUi();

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
                                                refreshUi();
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
                                    refreshUi();

                                    var checkThread = new Thread(() =>
                                    {
                                        UpdateCheckResult res = UpdateManager.CheckForUpdate();
                                        runOnUi(() =>
                                        {
                                            if (stopBg.WaitOne(0)) return;

                                            if (!res.Success)
                                            {
                                                updateState = (availableRelease != null) ? PopoverUpdateState.UpdateAvailable : PopoverUpdateState.Idle;
                                                refreshUi();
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
                                                refreshUi();

                                                if (interactive)
                                                {
                                                    if (settings.ShouldNotifyUpdate(res.Release.Version))
                                                    {
                                                        settings.LastNotifiedUpdateVersion = res.Release.Version;
                                                        settings.Save();
                                                    }
                                                    promptAndInstallUpdate(res.Release);
                                                }
                                                else if (settings.AutoCheckUpdates && settings.ShouldNotifyUpdate(res.Release.Version))
                                                {
                                                    settings.LastNotifiedUpdateVersion = res.Release.Version;
                                                    settings.Save();
                                                    balloonTriggersUpdate = true;
                                                    tray.ShowBalloonTip(
                                                        4000,
                                                        string.Format(
                                                            settings.T("Gamepadly Link 发现新版本 v{0}", "Gamepadly Link v{0} Available"),
                                                            res.Release.Version
                                                        ),
                                                        settings.T(
                                                            "点击此提示或托盘图标，即可校验并原地更新。",
                                                            "Click here or the tray icon to verify and update in place."
                                                        ),
                                                        ToolTipIcon.Info
                                                    );
                                                }
                                            }
                                            else
                                            {
                                                availableRelease = null;
                                                updateState = PopoverUpdateState.Idle;
                                                refreshUi();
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

                                Action<string> setLanguage = (lang) =>
                                {
                                    settings.Language = lang;
                                    settings.Save();
                                    refreshUi();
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

                                Action syncAutoUpdateTimer = null;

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
                                    else if (actionId == "open_sound")
                                    {
                                        try { Process.Start("control.exe", "mmsys.cpl,,0"); } catch { }
                                    }
                                    else if (actionId == "open_lang_picker")
                                    {
                                        if (popover != null && !popover.IsDisposed)
                                        {
                                            refreshUi();
                                            popover.BeginModalDialog();
                                            Point anchor = popover.GetHitAnchorBottomLeft("open_lang_picker");
                                            langPickerPopup.Show(popover, anchor);
                                        }
                                    }
                                    else if (actionId == "toggle_sync_volume")
                                    {
                                        settings.SyncSystemVolume = !settings.SyncSystemVolume;
                                        settings.Save();
                                        refreshUi();
                                    }
                                    else if (actionId == "toggle_auto_update")
                                    {
                                        bool wasEnabled = settings.AutoCheckUpdates;
                                        settings.AutoCheckUpdates = !wasEnabled;
                                        settings.Save();
                                        if (syncAutoUpdateTimer != null) syncAutoUpdateTimer();
                                        refreshUi();
                                        if (!wasEnabled && settings.AutoCheckUpdates && availableRelease == null)
                                        {
                                            triggerUpdateCheck(false);
                                        }
                                    }
                                    else if (actionId == "check_update")
                                    {
                                        triggerUpdateCheck(true);
                                    }
                                    else if (actionId.StartsWith("revoke_origin:", StringComparison.Ordinal))
                                    {
                                        string targetOrigin = actionId.Substring("revoke_origin:".Length);
                                        server.RevokeOrigin(targetOrigin);
                                        refreshUi();
                                    }
                                    else if (actionId == "revoke_all_origins")
                                    {
                                        server.RevokeAllThirdPartyOrigins();
                                        refreshUi();
                                    }
                                    else if (actionId == "quit")
                                    {
                                        Application.Exit();
                                    }
                                };

                                using (var autoUpdateTimer = new System.Windows.Forms.Timer { Interval = 12 * 60 * 60 * 1000 })
                                using (popover = new TrayPopoverForm(buildPopoverState, handlePopoverAction))
                                {
                                    autoUpdateTimer.Tick += (s, e) =>
                                    {
                                        if (settings.AutoCheckUpdates && !stopBg.WaitOne(0))
                                        {
                                            triggerUpdateCheck(false);
                                        }
                                    };
                                    syncAutoUpdateTimer = () =>
                                    {
                                        if (settings.AutoCheckUpdates)
                                        {
                                            if (!autoUpdateTimer.Enabled) autoUpdateTimer.Start();
                                        }
                                        else
                                        {
                                            if (autoUpdateTimer.Enabled) autoUpdateTimer.Stop();
                                        }
                                    };
                                    syncAutoUpdateTimer();

                                    tray.Icon = icon;
                                    refreshUi();
                                    tray.Visible = true;

                                    // Both left-click and right-click open the same unified control panel anchored above the clicked tray icon
                                    tray.MouseUp += (s, e) =>
                                    {
                                        if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right)
                                        {
                                            popover.ToggleFromTray(Cursor.Position);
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

                                    // Silent background start when awakened by gamepadly-link://start so browser keeps focus
                                    if (uriAction != ProtocolLaunchAction.StartSilent)
                                    {
                                        popover.ShowNearTray();
                                    }

                                    if (settings.AutoCheckUpdates && !justUpdated)
                                    {
                                        var startupCheck = new Thread(() =>
                                        {
                                            if (stopBg.WaitOne(5000)) return;
                                            runOnUi(() =>
                                            {
                                                if (settings.AutoCheckUpdates) triggerUpdateCheck(false);
                                            });
                                        });
                                        startupCheck.IsBackground = true;
                                        startupCheck.Start();
                                    }

                                    Application.Run();

                                    stopBg.Set();
                                    autoUpdateTimer.Stop();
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
