using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GamepadlyLink
{
    internal enum RelocationOutcome
    {
        ContinueHere,
        ExitCurrentProcess
    }

    internal enum ProtocolLaunchAction
    {
        None,
        Invalid,
        StartSilent,
        OpenPanel
    }

    internal static class InstallManager
    {
        public const string AppUserModelId = "Gamepadly.Link";
        public const string ProtocolScheme = "gamepadly-link";
        public const string SingleInstanceMutexName = "Global\\GamepadlyLink_v2_SingleInstance";
        public const string ShutdownEventName = "Local\\GamepadlyLink_v2_Shutdown";
        public const string ShowUiEventName = "Local\\GamepadlyLink_v2_ShowUi";

        public static string AppDataDir
        {
            get
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(localAppData, "Gamepadly", "Link");
            }
        }

        public static string CanonicalExePath
        {
            get { return Path.Combine(AppDataDir, "GamepadlyLink.exe"); }
        }

        public static string SettingsPath
        {
            get { return Path.Combine(AppDataDir, "settings.ini"); }
        }

        public static string StartMenuShortcutPath
        {
            get
            {
                string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                return Path.Combine(programs, "Gamepadly Link.lnk");
            }
        }

        public static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                return Path.GetFullPath(path).TrimEnd('\\', '/');
            }
            catch
            {
                return path.Trim();
            }
        }

        public static bool PathsEqual(string a, string b)
        {
            return string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);
        }

        public static bool TryParseSemVer(string raw, out int major, out int minor, out int patch)
        {
            major = 0;
            minor = 0;
            patch = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(1);
            }
            // Reject prerelease tags (e.g. 0.2.0-beta.1) as stable version matches
            if (s.IndexOf('-') >= 0) return false;
            int plusIdx = s.IndexOf('+');
            if (plusIdx >= 0) s = s.Substring(0, plusIdx);

            string[] parts = s.Split('.');
            if (parts.Length < 2 || parts.Length > 4) return false;

            if (!int.TryParse(parts[0], out major) || major < 0) return false;
            if (!int.TryParse(parts[1], out minor) || minor < 0) return false;
            if (parts.Length >= 3)
            {
                if (!int.TryParse(parts[2], out patch) || patch < 0) return false;
            }
            return true;
        }

        /// <summary>
        /// Compares two SemVer strings. Returns &gt; 0 if left &gt; right, 0 if equal, &lt; 0 if left &lt; right.
        /// </summary>
        public static int CompareVersions(string left, string right)
        {
            int lMaj, lMin, lPat;
            int rMaj, rMin, rPat;
            bool lOk = TryParseSemVer(left, out lMaj, out lMin, out lPat);
            bool rOk = TryParseSemVer(right, out rMaj, out rMin, out rPat);
            if (!lOk && !rOk) return 0;
            if (!lOk) return -1;
            if (!rOk) return 1;

            if (lMaj != rMaj) return lMaj.CompareTo(rMaj);
            if (lMin != rMin) return lMin.CompareTo(rMin);
            return lPat.CompareTo(rPat);
        }

        public static string ReadFileVersion(string exePath)
        {
            try
            {
                if (!File.Exists(exePath)) return "";
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(info.FileVersion))
                {
                    int maj, min, pat;
                    if (TryParseSemVer(info.FileVersion, out maj, out min, out pat))
                    {
                        if (maj > 0 || min > 0 || pat > 0)
                        {
                            return maj + "." + min + "." + pat;
                        }
                    }
                }
                if (!string.IsNullOrWhiteSpace(info.ProductVersion))
                {
                    int maj, min, pat;
                    if (TryParseSemVer(info.ProductVersion, out maj, out min, out pat))
                    {
                        if (maj > 0 || min > 0 || pat > 0)
                        {
                            return maj + "." + min + "." + pat;
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        public static ProtocolLaunchAction ParseProtocolUri(string rawUri)
        {
            if (string.IsNullOrWhiteSpace(rawUri)) return ProtocolLaunchAction.Invalid;
            string s = rawUri.Trim();
            if (s.Length > 64) return ProtocolLaunchAction.Invalid;

            // Strictly disallow query params, fragments, or unexpected characters
            if (s.IndexOf('?') >= 0 || s.IndexOf('#') >= 0 || s.IndexOf(' ') >= 0)
            {
                return ProtocolLaunchAction.Invalid;
            }

            string prefix = ProtocolScheme + "://";
            if (!s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return ProtocolLaunchAction.Invalid;
            }

            string rest = s.Substring(prefix.Length).TrimEnd('/').ToLowerInvariant();
            if (rest.Length == 0 || rest == "start" || rest == "launch")
            {
                return ProtocolLaunchAction.StartSilent;
            }
            if (rest == "open")
            {
                return ProtocolLaunchAction.OpenPanel;
            }
            return ProtocolLaunchAction.Invalid;
        }

        /// <summary>
        /// Registers the user-scope custom URI protocol HKCU\Software\Classes\gamepadly-link (zero admin rights)
        /// pointing to the fixed canonical executable so gamepadly.com can wake up Link on demand.
        /// </summary>
        public static void EnsureUriProtocolRegistration(string targetExe)
        {
#if DEV_ORIGINS
            return;
#else
            if (string.IsNullOrWhiteSpace(targetExe)) return;
            try
            {
                string keyPath = @"Software\Classes\" + ProtocolScheme;
                using (RegistryKey root = Registry.CurrentUser.CreateSubKey(keyPath))
                {
                    if (root == null) return;
                    root.SetValue("", "URL:Gamepadly Link Protocol", RegistryValueKind.String);
                    root.SetValue("URL Protocol", "", RegistryValueKind.String);

                    using (RegistryKey iconKey = root.CreateSubKey("DefaultIcon"))
                    {
                        if (iconKey != null)
                        {
                            iconKey.SetValue("", "\"" + targetExe + "\",0", RegistryValueKind.String);
                        }
                    }

                    using (RegistryKey cmdKey = root.CreateSubKey(@"shell\open\command"))
                    {
                        if (cmdKey != null)
                        {
                            cmdKey.SetValue("", "\"" + targetExe + "\" --uri \"%1\"", RegistryValueKind.String);
                        }
                    }
                }
            }
            catch
            {
                // Best-effort protocol registration; never block startup
            }
#endif
        }

        public static void EnsureDesktopIntegrations(string canonicalExe)
        {
#if !DEV_ORIGINS
            if (string.IsNullOrWhiteSpace(canonicalExe)) return;
            EnsureStartMenuShortcut(canonicalExe);
            EnsureUriProtocolRegistration(canonicalExe);
#endif
        }

        public static bool IsAnotherInstanceRunning()
        {
            bool createdNew;
            try
            {
                using (var probe = new Mutex(false, SingleInstanceMutexName, out createdNew))
                {
                    if (createdNew) return false;
                    // Mutex already exists; try acquiring with 0ms timeout to see if held
                    bool acquired = false;
                    try
                    {
                        acquired = probe.WaitOne(0, false);
                    }
                    catch (AbandonedMutexException)
                    {
                        acquired = true;
                    }
                    if (acquired)
                    {
                        try { probe.ReleaseMutex(); } catch { }
                        return false;
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool TrySignalShowUi()
        {
            try
            {
                using (EventWaitHandle ev = EventWaitHandle.OpenExisting(ShowUiEventName))
                {
                    ev.Set();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Signals a running v0.2.0+ instance to gracefully shut down and waits for the mutex to release.
        /// Returns true if no instance is running afterward; false if an older or busy instance is still holding the mutex.
        /// </summary>
        public static bool TryRequestRunningInstanceShutdown(int timeoutMs)
        {
            if (!IsAnotherInstanceRunning()) return true;

            bool eventSignaled = false;
            try
            {
                using (EventWaitHandle ev = EventWaitHandle.OpenExisting(ShutdownEventName))
                {
                    ev.Set();
                    eventSignaled = true;
                }
            }
            catch
            {
                eventSignaled = false;
            }

            int waitTotal = eventSignaled ? timeoutMs : 500;
            int elapsed = 0;
            while (elapsed < waitTotal)
            {
                Thread.Sleep(100);
                elapsed += 100;
                if (!IsAnotherInstanceRunning()) return true;
            }

            return !IsAnotherInstanceRunning();
        }

        /// <summary>
        /// Ensures production GUI launches always run from %LocalAppData%\Gamepadly\Link\GamepadlyLink.exe
        /// BEFORE registering any NotifyIcon, so Windows 11 Taskbar settings never accumulate duplicate entries
        /// like "GamepadlyLink (1).exe".
        /// </summary>
        public static RelocationOutcome EnsureCanonicalLocationIfNeeded(bool portable, bool headless, bool noRelocate, AppSettings settings)
        {
#if DEV_ORIGINS
            return RelocationOutcome.ContinueHere;
#else
            if (portable || headless || noRelocate) return RelocationOutcome.ContinueHere;

            string currentExe = NormalizePath(Application.ExecutablePath);
            string canonicalExe = NormalizePath(CanonicalExePath);
            if (string.IsNullOrEmpty(currentExe) || string.IsNullOrEmpty(canonicalExe))
            {
                return RelocationOutcome.ContinueHere;
            }
            if (PathsEqual(currentExe, canonicalExe))
            {
                EnsureDesktopIntegrations(canonicalExe);
                return RelocationOutcome.ContinueHere;
            }

            try
            {
                Directory.CreateDirectory(AppDataDir);

                bool canonicalExists = File.Exists(canonicalExe);
                string canonicalVersion = canonicalExists ? ReadFileVersion(canonicalExe) : "";
                bool shouldCopy = !canonicalExists ||
                                  string.IsNullOrEmpty(canonicalVersion) ||
                                  CompareVersions(SecurityPolicy.AppVersion, canonicalVersion) > 0;

                if (shouldCopy)
                {
                    if (!TryRequestRunningInstanceShutdown(5000))
                    {
                        MessageBox.Show(
                            settings.T(
                                "检测到旧版 Gamepadly Link 正在运行。\n\n请先右键系统托盘退出旧版，再重新运行本程序。\n（完成本次迁移后，后续版本支持托盘一键原地更新，无需手动退出。）",
                                "An older version of Gamepadly Link is currently running.\n\nPlease quit it from the system tray first, then run this file again.\n(After this one-time migration, future updates will apply in place automatically.)"
                            ),
                            "Gamepadly Link",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information
                        );
                        return RelocationOutcome.ExitCurrentProcess;
                    }

                    string stagedNew = canonicalExe + ".new";
                    try
                    {
                        File.Copy(currentExe, stagedNew, true);
                        AtomicSwapBinary(canonicalExe, stagedNew);
                    }
                    catch
                    {
                        try { if (File.Exists(stagedNew)) File.Delete(stagedNew); } catch { }
                        // Fall back to running from current path if AppData copy fails unexpectedly
                        return RelocationOutcome.ContinueHere;
                    }

                    EnsureDesktopIntegrations(canonicalExe);

                    string relaunchArgs = "--no-relocate --wait-pid=" + Process.GetCurrentProcess().Id;
                    if (canonicalExists) relaunchArgs += " --updated";
                    LaunchDetached(canonicalExe, relaunchArgs);
                    return RelocationOutcome.ExitCurrentProcess;
                }
                else
                {
                    // Canonical exe already exists and is same or newer version
                    EnsureDesktopIntegrations(canonicalExe);
                    if (IsAnotherInstanceRunning())
                    {
                        if (!TrySignalShowUi())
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
                        return RelocationOutcome.ExitCurrentProcess;
                    }

                    LaunchDetached(canonicalExe, "--no-relocate");
                    return RelocationOutcome.ExitCurrentProcess;
                }
            }
            catch
            {
                return RelocationOutcome.ContinueHere;
            }
#endif
        }

        /// <summary>
        /// Replaces targetExe in-place with stagedNewExe using NTFS rename-while-running semantics.
        /// Rolls back automatically if placing the new binary fails.
        /// </summary>
        public static void AtomicSwapBinary(string targetExe, string stagedNewExe)
        {
            if (string.IsNullOrWhiteSpace(targetExe) || !File.Exists(stagedNewExe))
            {
                throw new FileNotFoundException("Staged update binary not found.", stagedNewExe);
            }

            string oldExe = targetExe + ".old";
            try { if (File.Exists(oldExe)) File.Delete(oldExe); } catch { }

            bool movedOriginal = false;
            if (File.Exists(targetExe))
            {
                if (File.Exists(oldExe))
                {
                    oldExe = targetExe + ".old." + DateTime.UtcNow.Ticks;
                }
                File.Move(targetExe, oldExe);
                movedOriginal = true;
            }

            try
            {
                File.Move(stagedNewExe, targetExe);
            }
            catch
            {
                if (movedOriginal && File.Exists(oldExe) && !File.Exists(targetExe))
                {
                    try { File.Move(oldExe, targetExe); } catch { }
                }
                throw;
            }
        }

        public static void LaunchDetached(string exePath, string arguments)
        {
            var psi = new ProcessStartInfo(exePath, arguments ?? "");
            psi.UseShellExecute = false;
            psi.WorkingDirectory = Path.GetDirectoryName(exePath) ?? "";
            Process.Start(psi);
        }

        public static void CleanupStaleUpdateFilesAsync(string currentExePath, int waitPid)
        {
            var t = new Thread(() =>
            {
                try
                {
                    if (waitPid > 0 && waitPid != Process.GetCurrentProcess().Id)
                    {
                        try
                        {
                            using (Process oldProc = Process.GetProcessById(waitPid))
                            {
                                oldProc.WaitForExit(5000);
                            }
                        }
                        catch { }
                    }

                    string dir = Path.GetDirectoryName(currentExePath);
                    string fileName = Path.GetFileName(currentExePath);
                    if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName) || !Directory.Exists(dir))
                    {
                        return;
                    }

                    for (int attempt = 0; attempt < 12; attempt++)
                    {
                        bool anyRemaining = false;
                        try
                        {
                            string[] oldFiles = Directory.GetFiles(dir, fileName + ".old*");
                            for (int i = 0; i < oldFiles.Length; i++)
                            {
                                try { File.Delete(oldFiles[i]); }
                                catch { anyRemaining = true; }
                            }

                            string newFile = Path.Combine(dir, fileName + ".new");
                            if (File.Exists(newFile))
                            {
                                try { File.Delete(newFile); }
                                catch { anyRemaining = true; }
                            }
                        }
                        catch { }

                        if (!anyRemaining) break;
                        Thread.Sleep(250);
                    }
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        public static void EnsureStartMenuShortcut(string targetExe)
        {
            try
            {
                string shortcutPath = StartMenuShortcutPath;
                string shortcutDir = Path.GetDirectoryName(shortcutPath);
                if (!string.IsNullOrEmpty(shortcutDir))
                {
                    Directory.CreateDirectory(shortcutDir);
                }

                IShellLinkW link = (IShellLinkW)new ShellLinkCoClass();
                try
                {
                    link.SetPath(targetExe);
                    link.SetWorkingDirectory(Path.GetDirectoryName(targetExe) ?? "");
                    link.SetDescription("Gamepadly Link — 4-Channel WASAPI Haptics Companion");
                    link.SetIconLocation(targetExe, 0);

                    IPersistFile file = (IPersistFile)link;
                    file.Save(shortcutPath, false);
                }
                finally
                {
                    NativeWin32.SafeReleaseCom(link);
                }
            }
            catch
            {
                // Best-effort convenience shortcut; never block startup
            }
        }

        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLinkCoClass { }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }
    }
}
