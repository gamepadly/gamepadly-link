using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace GamepadlyLink
{
    internal sealed class AppSettings
    {
        public const string LangAuto = "auto";
        public const string LangZh = "zh";
        public const string LangEn = "en";

        private readonly string _settingsPath;
        private readonly object _lock = new object();
        private string _language = LangAuto;
        private bool _autoCheckUpdates = true;
        private bool _syncSystemVolume = true;
        private string _lastNotifiedUpdateVersion = "";
        private readonly List<string> _allowedOrigins = new List<string>();

        public AppSettings(string settingsPath)
        {
            _settingsPath = settingsPath;
        }

        public string Language
        {
            get { lock (_lock) { return _language; } }
            set { lock (_lock) { _language = NormalizeLanguage(value); } }
        }

        public bool AutoCheckUpdates
        {
            get { lock (_lock) { return _autoCheckUpdates; } }
            set { lock (_lock) { _autoCheckUpdates = value; } }
        }

        public bool SyncSystemVolume
        {
            get { lock (_lock) { return _syncSystemVolume; } }
            set { lock (_lock) { _syncSystemVolume = value; } }
        }

        public string LastNotifiedUpdateVersion
        {
            get { lock (_lock) { return _lastNotifiedUpdateVersion; } }
            set { lock (_lock) { _lastNotifiedUpdateVersion = NormalizeNotifiedVersion(value); } }
        }

        public static string NormalizeNotifiedVersion(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            int maj, min, pat;
            return InstallManager.TryParseSemVer(raw, out maj, out min, out pat)
                ? (maj + "." + min + "." + pat)
                : "";
        }

        public bool ShouldNotifyUpdate(string availableVersion)
        {
            int maj, min, pat;
            if (!InstallManager.TryParseSemVer(availableVersion, out maj, out min, out pat))
            {
                return false;
            }
            string last = LastNotifiedUpdateVersion;
            if (string.IsNullOrEmpty(last))
            {
                return true;
            }
            return InstallManager.CompareVersions(availableVersion, last) > 0;
        }

        public List<string> GetAllowedOriginsSnapshot()
        {
            lock (_lock)
            {
                return new List<string>(_allowedOrigins);
            }
        }

        public void SetAllowedOrigins(IEnumerable<string> origins)
        {
            lock (_lock)
            {
                _allowedOrigins.Clear();
                if (origins == null) return;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string raw in origins)
                {
                    string normalized;
                    OriginClass kind;
                    if (SecurityPolicy.TryNormalizeOrigin(raw, 5178, out normalized, out kind) &&
                        (kind == OriginClass.ThirdPartyHttps || kind == OriginClass.LocalLoopback))
                    {
                        if (_allowedOrigins.Count < SecurityPolicy.MaxRememberedOrigins && seen.Add(normalized))
                        {
                            _allowedOrigins.Add(normalized);
                        }
                    }
                }
            }
        }

        public bool IsZh
        {
            get
            {
                string lang = Language;
                if (lang == LangZh) return true;
                if (lang == LangEn) return false;
                return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
            }
        }

        public string T(string zh, string en)
        {
            return IsZh ? zh : en;
        }

        public static string NormalizeLanguage(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return LangAuto;
            string v = raw.Trim().ToLowerInvariant();
            if (v == LangZh || v == "zh-cn" || v == "zh-hans" || v == "zh-tw") return LangZh;
            if (v == LangEn || v == "en-us" || v == "en-gb") return LangEn;
            return LangAuto;
        }

        public static AppSettings Load(string settingsPath)
        {
            var settings = new AppSettings(settingsPath);
            try
            {
                if (!File.Exists(settingsPath)) return settings;
                string[] lines = File.ReadAllLines(settingsPath, Encoding.UTF8);
                var loadedOrigins = new List<string>();
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = line.Substring(eq + 1).Trim();

                    if (key == "language")
                    {
                        settings._language = NormalizeLanguage(val);
                    }
                    else if (key == "autocheckupdates")
                    {
                        bool parsed;
                        if (bool.TryParse(val, out parsed))
                        {
                            settings._autoCheckUpdates = parsed;
                        }
                    }
                    else if (key == "syncsystemvolume")
                    {
                        bool parsed;
                        if (bool.TryParse(val, out parsed))
                        {
                            settings._syncSystemVolume = parsed;
                        }
                    }
                    else if (key == "lastnotifiedupdateversion")
                    {
                        settings._lastNotifiedUpdateVersion = NormalizeNotifiedVersion(val);
                    }
                    else if (key == "allowedorigin")
                    {
                        loadedOrigins.Add(val);
                    }
                }
                if (loadedOrigins.Count > 0)
                {
                    settings.SetAllowedOrigins(loadedOrigins);
                }
            }
            catch
            {
                // Ignore corrupt or unreadable settings and fall back to defaults
            }
            return settings;
        }

        public void Save()
        {
            try
            {
                string content;
                lock (_lock)
                {
                    var sb = new StringBuilder();
                    sb.Append("# Gamepadly Link user preferences\r\n");
                    sb.Append("language=").Append(_language).Append("\r\n");
                    sb.Append("autoCheckUpdates=").Append(_autoCheckUpdates ? "true" : "false").Append("\r\n");
                    sb.Append("syncSystemVolume=").Append(_syncSystemVolume ? "true" : "false").Append("\r\n");
                    if (!string.IsNullOrEmpty(_lastNotifiedUpdateVersion))
                    {
                        sb.Append("lastNotifiedUpdateVersion=").Append(_lastNotifiedUpdateVersion).Append("\r\n");
                    }
                    for (int i = 0; i < _allowedOrigins.Count; i++)
                    {
                        sb.Append("allowedOrigin=").Append(_allowedOrigins[i]).Append("\r\n");
                    }
                    content = sb.ToString();
                }

                string dir = Path.GetDirectoryName(_settingsPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string tmpPath = _settingsPath + ".tmp";
                File.WriteAllText(tmpPath, content, new UTF8Encoding(false));
                if (File.Exists(_settingsPath))
                {
                    File.Delete(_settingsPath);
                }
                File.Move(tmpPath, _settingsPath);
            }
            catch
            {
                // Never fail UI actions if disk write fails
            }
        }
    }
}
