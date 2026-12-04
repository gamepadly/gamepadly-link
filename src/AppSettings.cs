using System;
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
        private string _language = LangAuto;
        private bool _autoCheckUpdates = true;
        private bool _syncSystemVolume = true;

        public AppSettings(string settingsPath)
        {
            _settingsPath = settingsPath;
        }

        public string Language
        {
            get { return _language; }
            set { _language = NormalizeLanguage(value); }
        }

        public bool AutoCheckUpdates
        {
            get { return _autoCheckUpdates; }
            set { _autoCheckUpdates = value; }
        }

        public bool SyncSystemVolume
        {
            get { return _syncSystemVolume; }
            set { _syncSystemVolume = value; }
        }

        public bool IsZh
        {
            get
            {
                if (_language == LangZh) return true;
                if (_language == LangEn) return false;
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
                string dir = Path.GetDirectoryName(_settingsPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string content =
                    "# Gamepadly Link user preferences\r\n" +
                    "language=" + _language + "\r\n" +
                    "autoCheckUpdates=" + (_autoCheckUpdates ? "true" : "false") + "\r\n" +
                    "syncSystemVolume=" + (_syncSystemVolume ? "true" : "false") + "\r\n";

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
