using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace GamepadlyLink
{
    internal sealed class ReleaseInfo
    {
        public string Version;
        public string TagName;
        public string HtmlUrl;
        public string ExeDownloadUrl;
        public string ChecksumsDownloadUrl;
    }

    internal sealed class UpdateCheckResult
    {
        public bool Success;
        public bool UpdateAvailable;
        public ReleaseInfo Release;
        public string ErrorMessage;
    }

    internal static class UpdateManager
    {
        public const string ReleasesPageUrl = "https://github.com/gamepadly/gamepadly-link/releases/latest";
        private const string LatestReleaseApiUrl = "https://api.github.com/repos/gamepadly/gamepadly-link/releases/latest";
        private const string ExpectedRepoPrefix = "https://github.com/gamepadly/gamepadly-link/";
        private const string ExpectedTagPrefix = "https://github.com/gamepadly/gamepadly-link/releases/tag/";
        private const string ExeAssetName = "GamepadlyLink.exe";
        private const string ChecksumsAssetName = "SHA256SUMS.txt";
        private const int MaxRedirects = 5;
        private const int MaxNetworkAttempts = 3;
        private const int MaxApiBytes = 512 * 1024;
        private const int MaxChecksumsBytes = 64 * 1024;
        private const int MaxBinaryBytes = 10 * 1024 * 1024;
        private const int MinBinaryBytes = 4096;

        public static void EnsureModernTls()
        {
            // Enable TLS 1.2 (3072) and TLS 1.3 (12288) on .NET Framework 4.x
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288;
            }
            catch
            {
                try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            }
        }

        public static bool IsAllowedApiUri(Uri uri)
        {
            if (uri == null) return false;
            if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return false;
            return uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsAllowedDownloadUri(Uri uri)
        {
            if (uri == null) return false;
            if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return false;
            string host = uri.Host.ToLowerInvariant();
            return host == "github.com" || host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);
        }

        public static UpdateCheckResult CheckForUpdate()
        {
            EnsureModernTls();

            // Primary: lightweight 302 redirect on github.com/releases/latest (immune to 60/hr api.github.com IP rate limits)
            UpdateCheckResult redirectRes = CheckViaReleasesRedirect();
            if (redirectRes.Success)
            {
                return redirectRes;
            }

            // Fallback: GitHub REST API /releases/latest
            UpdateCheckResult apiRes = CheckViaGitHubApi();
            if (apiRes.Success)
            {
                return apiRes;
            }

            if (string.IsNullOrEmpty(apiRes.ErrorMessage))
            {
                apiRes.ErrorMessage = redirectRes.ErrorMessage;
            }
            return apiRes;
        }

        private static UpdateCheckResult CheckViaReleasesRedirect()
        {
            var result = new UpdateCheckResult();
            Exception lastEx = null;

            for (int attempt = 1; attempt <= MaxNetworkAttempts; attempt++)
            {
                try
                {
                    Uri startUri = new Uri(ReleasesPageUrl);
                    var req = (HttpWebRequest)WebRequest.Create(startUri);
                    req.Method = "GET";
                    req.UserAgent = "GamepadlyLink/" + SecurityPolicy.AppVersion;
                    req.AllowAutoRedirect = false;
                    req.Timeout = 10000;
                    req.ReadWriteTimeout = 10000;

                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        int code = (int)resp.StatusCode;
                        if (code != 301 && code != 302 && code != 303 && code != 307 && code != 308)
                        {
                            result.ErrorMessage = "Unexpected status from releases/latest: HTTP " + code;
                            return result;
                        }

                        string loc = resp.Headers["Location"];
                        Uri targetUri;
                        if (string.IsNullOrWhiteSpace(loc) || !Uri.TryCreate(startUri, loc, out targetUri) || !IsAllowedDownloadUri(targetUri))
                        {
                            result.ErrorMessage = "Invalid release redirect target.";
                            return result;
                        }

                        string fullUrl = targetUri.AbsoluteUri;
                        if (!fullUrl.StartsWith(ExpectedTagPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            result.ErrorMessage = "No published release tag found.";
                            return result;
                        }

                        string tagSegment = fullUrl.Substring(ExpectedTagPrefix.Length);
                        int cut = tagSegment.IndexOfAny(new[] { '/', '?', '#' });
                        if (cut >= 0) tagSegment = tagSegment.Substring(0, cut);
                        string tagName = Uri.UnescapeDataString(tagSegment).Trim();

                        int maj, min, pat;
                        if (!InstallManager.TryParseSemVer(tagName, out maj, out min, out pat))
                        {
                            result.ErrorMessage = "Unexpected release version tag: " + tagName;
                            return result;
                        }

                        string normalizedVersion = maj + "." + min + "." + pat;
                        string escapedTag = Uri.EscapeDataString(tagName);
                        string downloadBase = ExpectedRepoPrefix + "releases/download/" + escapedTag + "/";

                        result.Success = true;
                        result.Release = new ReleaseInfo
                        {
                            Version = normalizedVersion,
                            TagName = tagName,
                            HtmlUrl = ExpectedTagPrefix + escapedTag,
                            ExeDownloadUrl = downloadBase + ExeAssetName,
                            ChecksumsDownloadUrl = downloadBase + ChecksumsAssetName
                        };
                        result.UpdateAvailable = InstallManager.CompareVersions(normalizedVersion, SecurityPolicy.AppVersion) > 0;
                        return result;
                    }
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    if (attempt < MaxNetworkAttempts && IsTransientNetworkError(ex))
                    {
                        System.Threading.Thread.Sleep(600 * attempt);
                        continue;
                    }
                    break;
                }
            }

            result.ErrorMessage = lastEx != null ? lastEx.Message : "Release redirect check failed.";
            return result;
        }

        private static UpdateCheckResult CheckViaGitHubApi()
        {
            var result = new UpdateCheckResult();
            try
            {
                byte[] payload = DownloadBytesStrict(LatestReleaseApiUrl, true, 10000, MaxApiBytes);
                string json = Encoding.UTF8.GetString(payload);
                object parsed = MiniJson.Parse(json);
                var root = parsed as Dictionary<string, object>;
                if (root == null)
                {
                    result.ErrorMessage = "Invalid GitHub release payload.";
                    return result;
                }

                if (GetBool(root, "draft") || GetBool(root, "prerelease"))
                {
                    result.Success = true;
                    result.UpdateAvailable = false;
                    return result;
                }

                string tagName = GetString(root, "tag_name");
                int maj, min, pat;
                if (!InstallManager.TryParseSemVer(tagName, out maj, out min, out pat))
                {
                    result.ErrorMessage = "Unexpected release version tag.";
                    return result;
                }
                string normalizedVersion = maj + "." + min + "." + pat;

                string htmlUrl = GetString(root, "html_url");
                if (string.IsNullOrEmpty(htmlUrl) || !htmlUrl.StartsWith(ExpectedRepoPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    htmlUrl = ReleasesPageUrl;
                }

                string exeUrl = "";
                string sumsUrl = "";
                var assets = root.ContainsKey("assets") ? root["assets"] as List<object> : null;
                if (assets != null)
                {
                    for (int i = 0; i < assets.Count; i++)
                    {
                        var asset = assets[i] as Dictionary<string, object>;
                        if (asset == null) continue;
                        string name = GetString(asset, "name");
                        string dlUrl = GetString(asset, "browser_download_url");
                        if (string.Equals(name, ExeAssetName, StringComparison.OrdinalIgnoreCase))
                        {
                            exeUrl = dlUrl;
                        }
                        else if (string.Equals(name, ChecksumsAssetName, StringComparison.OrdinalIgnoreCase))
                        {
                            sumsUrl = dlUrl;
                        }
                    }
                }

                var release = new ReleaseInfo
                {
                    Version = normalizedVersion,
                    TagName = tagName,
                    HtmlUrl = htmlUrl,
                    ExeDownloadUrl = exeUrl,
                    ChecksumsDownloadUrl = sumsUrl
                };

                result.Success = true;
                result.Release = release;
                result.UpdateAvailable = InstallManager.CompareVersions(normalizedVersion, SecurityPolicy.AppVersion) > 0;
                return result;
            }
            catch (WebException wex)
            {
                var resp = wex.Response as HttpWebResponse;
                if (resp != null && (int)resp.StatusCode == 403)
                {
                    result.ErrorMessage = "GitHub API rate limit reached (HTTP 403).";
                }
                else
                {
                    result.ErrorMessage = wex.Message;
                }
                return result;
            }
            catch (Exception ex)
            {
                result.ErrorMessage = ex.Message;
                return result;
            }
        }

        /// <summary>
        /// Downloads SHA256SUMS.txt and GamepadlyLink.exe from verified GitHub HTTPS hosts,
        /// verifies the SHA-256 digest and PE header, and leaves the verified binary at stagedNewPath.
        /// </summary>
        public static bool DownloadAndVerifyRelease(ReleaseInfo release, string stagedNewPath, AppSettings settings, out string errorMessage)
        {
            errorMessage = "";
            EnsureModernTls();

            if (release == null || string.IsNullOrWhiteSpace(release.ExeDownloadUrl) || string.IsNullOrWhiteSpace(release.ChecksumsDownloadUrl))
            {
                errorMessage = settings.T(
                    "该版本缺少 GamepadlyLink.exe 或 SHA256SUMS.txt 校验文件，无法自动更新。",
                    "Release is missing GamepadlyLink.exe or SHA256SUMS.txt; automatic update aborted."
                );
                return false;
            }

            try
            {
                byte[] sumsBytes = DownloadBytesStrict(release.ChecksumsDownloadUrl, false, 15000, MaxChecksumsBytes);
                string sumsText = Encoding.UTF8.GetString(sumsBytes);
                string expectedHash = ParseSha256ForAsset(sumsText, ExeAssetName);
                if (string.IsNullOrEmpty(expectedHash))
                {
                    errorMessage = settings.T(
                        "SHA256SUMS.txt 中未找到有效的 GamepadlyLink.exe 校验值。",
                        "No valid GamepadlyLink.exe SHA-256 entry found in SHA256SUMS.txt."
                    );
                    return false;
                }

                string dir = Path.GetDirectoryName(stagedNewPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                try { if (File.Exists(stagedNewPath)) File.Delete(stagedNewPath); } catch { }

                DownloadToFileStrict(release.ExeDownloadUrl, stagedNewPath, 60000, MaxBinaryBytes);

                var fi = new FileInfo(stagedNewPath);
                if (!fi.Exists || fi.Length < MinBinaryBytes)
                {
                    SafeDelete(stagedNewPath);
                    errorMessage = settings.T("下载的更新包不完整。", "Downloaded update binary is incomplete.");
                    return false;
                }

                // Basic PE ("MZ") header sanity check + SHA-256 integrity verification
                string actualHash;
                using (FileStream fs = File.OpenRead(stagedNewPath))
                {
                    int b0 = fs.ReadByte();
                    int b1 = fs.ReadByte();
                    if (b0 != 0x4D || b1 != 0x5A)
                    {
                        fs.Close();
                        SafeDelete(stagedNewPath);
                        errorMessage = settings.T("下载的文件不是有效的 Windows 可执行文件。", "Downloaded file is not a valid Windows executable.");
                        return false;
                    }
                    fs.Position = 0;
                    using (SHA256 sha = SHA256.Create())
                    {
                        byte[] digest = sha.ComputeHash(fs);
                        actualHash = BytesToHexLower(digest);
                    }
                }

                if (!FixedTimeEqualsIgnoreCase(actualHash, expectedHash))
                {
                    SafeDelete(stagedNewPath);
                    errorMessage = settings.T(
                        "SHA-256 完整性校验失败，已中止更新并清理临时文件。",
                        "SHA-256 integrity verification failed; update aborted and temporary file removed."
                    );
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                SafeDelete(stagedNewPath);
                errorMessage = ex.Message;
                return false;
            }
        }

        public static string ParseSha256ForAsset(string sumsText, string assetName)
        {
            if (string.IsNullOrWhiteSpace(sumsText) || string.IsNullOrWhiteSpace(assetName)) return "";
            if (sumsText.Length > 0 && sumsText[0] == '\uFEFF')
            {
                sumsText = sumsText.Substring(1);
            }

            string[] lines = sumsText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#') continue;

                int sep = -1;
                for (int j = 0; j < line.Length; j++)
                {
                    if (char.IsWhiteSpace(line[j]))
                    {
                        sep = j;
                        break;
                    }
                }
                if (sep != 64) continue;

                string hashCandidate = line.Substring(0, 64);
                if (!IsHex64(hashCandidate)) continue;

                string filePart = line.Substring(sep).Trim();
                if (filePart.StartsWith("*", StringComparison.Ordinal)) filePart = filePart.Substring(1).Trim();
                if (filePart.StartsWith("./", StringComparison.Ordinal) || filePart.StartsWith(".\\", StringComparison.Ordinal))
                {
                    filePart = filePart.Substring(2);
                }

                if (string.Equals(Path.GetFileName(filePart), assetName, StringComparison.OrdinalIgnoreCase))
                {
                    return hashCandidate.ToLowerInvariant();
                }
            }
            return "";
        }

        private static bool IsTransientNetworkError(Exception ex)
        {
            if (ex is IOException) return true;
            var wex = ex as WebException;
            if (wex == null) return false;
            var resp = wex.Response as HttpWebResponse;
            if (resp != null)
            {
                int code = (int)resp.StatusCode;
                return code == 429 || code >= 500;
            }
            return true;
        }

        private static byte[] DownloadBytesStrict(string startUrl, bool isApi, int timeoutMs, int maxBytes)
        {
            for (int attempt = 1; attempt <= MaxNetworkAttempts; attempt++)
            {
                try
                {
                    using (var ms = new MemoryStream())
                    {
                        ExecuteStrictGet(startUrl, isApi, timeoutMs, maxBytes, ms);
                        return ms.ToArray();
                    }
                }
                catch (Exception ex)
                {
                    if (attempt < MaxNetworkAttempts && IsTransientNetworkError(ex))
                    {
                        System.Threading.Thread.Sleep(600 * attempt);
                        continue;
                    }
                    throw;
                }
            }
            throw new InvalidOperationException("Download failed.");
        }

        private static void DownloadToFileStrict(string startUrl, string destPath, int timeoutMs, int maxBytes)
        {
            for (int attempt = 1; attempt <= MaxNetworkAttempts; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        ExecuteStrictGet(startUrl, false, timeoutMs, maxBytes, fs);
                        fs.Flush();
                    }
                    return;
                }
                catch (Exception ex)
                {
                    SafeDelete(destPath);
                    if (attempt < MaxNetworkAttempts && IsTransientNetworkError(ex))
                    {
                        System.Threading.Thread.Sleep(600 * attempt);
                        continue;
                    }
                    throw;
                }
            }
        }

        private static void ExecuteStrictGet(string startUrl, bool isApi, int timeoutMs, int maxBytes, Stream destination)
        {
            Uri currentUri;
            if (!Uri.TryCreate(startUrl, UriKind.Absolute, out currentUri))
            {
                throw new InvalidOperationException("Invalid update URL.");
            }

            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                bool allowed = isApi ? IsAllowedApiUri(currentUri) : IsAllowedDownloadUri(currentUri);
                if (!allowed)
                {
                    throw new InvalidOperationException("Blocked disallowed update host: " + currentUri.Host);
                }

                var req = (HttpWebRequest)WebRequest.Create(currentUri);
                req.Method = "GET";
                req.UserAgent = "GamepadlyLink/" + SecurityPolicy.AppVersion;
                req.Accept = isApi ? "application/vnd.github+json" : "*/*";
                req.AllowAutoRedirect = false;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)resp.StatusCode;
                    if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                    {
                        string loc = resp.Headers["Location"];
                        if (string.IsNullOrWhiteSpace(loc))
                        {
                            throw new InvalidOperationException("Redirect response missing Location header.");
                        }
                        Uri nextUri;
                        if (!Uri.TryCreate(currentUri, loc, out nextUri))
                        {
                            throw new InvalidOperationException("Invalid redirect Location URL.");
                        }
                        currentUri = nextUri;
                        continue;
                    }

                    if (code < 200 || code >= 300)
                    {
                        throw new InvalidOperationException("Unexpected HTTP status: " + code);
                    }

                    if (resp.ContentLength > maxBytes)
                    {
                        throw new InvalidOperationException("Update response exceeded maximum allowed size.");
                    }

                    using (Stream stream = resp.GetResponseStream())
                    {
                        if (stream == null) throw new InvalidOperationException("Empty HTTP response body.");
                        byte[] buf = new byte[16384];
                        int total = 0;
                        int read;
                        while ((read = stream.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += read;
                            if (total > maxBytes)
                            {
                                throw new InvalidOperationException("Update download exceeded maximum allowed size.");
                            }
                            destination.Write(buf, 0, read);
                        }
                    }
                    return;
                }
            }

            throw new InvalidOperationException("Too many HTTP redirects during update.");
        }

        private static bool IsHex64(string s)
        {
            if (s == null || s.Length != 64) return false;
            for (int i = 0; i < 64; i++)
            {
                char c = s[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        private static string BytesToHexLower(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }

        private static bool FixedTimeEqualsIgnoreCase(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            string la = a.ToLowerInvariant();
            string lb = b.ToLowerInvariant();
            int diff = 0;
            for (int i = 0; i < la.Length; i++) diff |= la[i] ^ lb[i];
            return diff == 0;
        }

        private static void SafeDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static string GetString(Dictionary<string, object> obj, string key)
        {
            object val;
            if (obj != null && obj.TryGetValue(key, out val))
            {
                return val as string ?? "";
            }
            return "";
        }

        private static bool GetBool(Dictionary<string, object> obj, string key)
        {
            object val;
            if (obj != null && obj.TryGetValue(key, out val) && val is bool)
            {
                return (bool)val;
            }
            return false;
        }

        /// <summary>
        /// Zero-dependency RFC 8259 JSON parser (C# 5 compatible) for parsing GitHub Releases metadata.
        /// </summary>
        private sealed class MiniJson
        {
            private const int MaxDepth = 32;
            private readonly string _text;
            private int _pos;

            private MiniJson(string text)
            {
                _text = text ?? "";
                _pos = 0;
            }

            public static object Parse(string json)
            {
                var p = new MiniJson(json);
                return p.ParseValue(0);
            }

            private void SkipWhitespace()
            {
                while (_pos < _text.Length)
                {
                    char c = _text[_pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') _pos++;
                    else break;
                }
            }

            private object ParseValue(int depth)
            {
                if (depth > MaxDepth) throw new FormatException("JSON nesting too deep.");
                SkipWhitespace();
                if (_pos >= _text.Length) return null;

                char c = _text[_pos];
                if (c == '{') return ParseObject(depth + 1);
                if (c == '[') return ParseArray(depth + 1);
                if (c == '"') return ParseString();
                if (c == 't') { ConsumeLiteral("true"); return true; }
                if (c == 'f') { ConsumeLiteral("false"); return false; }
                if (c == 'n') { ConsumeLiteral("null"); return null; }
                if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();

                throw new FormatException("Unexpected JSON token at position " + _pos);
            }

            private Dictionary<string, object> ParseObject(int depth)
            {
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                _pos++; // '{'
                SkipWhitespace();
                if (_pos < _text.Length && _text[_pos] == '}')
                {
                    _pos++;
                    return dict;
                }

                while (_pos < _text.Length)
                {
                    SkipWhitespace();
                    if (_pos >= _text.Length || _text[_pos] != '"') throw new FormatException("Expected string key in JSON object.");
                    string key = ParseString();
                    SkipWhitespace();
                    if (_pos >= _text.Length || _text[_pos] != ':') throw new FormatException("Expected ':' in JSON object.");
                    _pos++;
                    object val = ParseValue(depth);
                    dict[key] = val;

                    SkipWhitespace();
                    if (_pos < _text.Length && _text[_pos] == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (_pos < _text.Length && _text[_pos] == '}')
                    {
                        _pos++;
                        return dict;
                    }
                    throw new FormatException("Expected ',' or '}' in JSON object.");
                }
                throw new FormatException("Unterminated JSON object.");
            }

            private List<object> ParseArray(int depth)
            {
                var list = new List<object>();
                _pos++; // '['
                SkipWhitespace();
                if (_pos < _text.Length && _text[_pos] == ']')
                {
                    _pos++;
                    return list;
                }

                while (_pos < _text.Length)
                {
                    list.Add(ParseValue(depth));
                    SkipWhitespace();
                    if (_pos < _text.Length && _text[_pos] == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (_pos < _text.Length && _text[_pos] == ']')
                    {
                        _pos++;
                        return list;
                    }
                    throw new FormatException("Expected ',' or ']' in JSON array.");
                }
                throw new FormatException("Unterminated JSON array.");
            }

            private string ParseString()
            {
                _pos++; // '"'
                var sb = new StringBuilder();
                while (_pos < _text.Length)
                {
                    char c = _text[_pos++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (_pos >= _text.Length) throw new FormatException("Unterminated JSON escape.");
                        char esc = _text[_pos++];
                        if (esc == '"') sb.Append('"');
                        else if (esc == '\\') sb.Append('\\');
                        else if (esc == '/') sb.Append('/');
                        else if (esc == 'b') sb.Append('\b');
                        else if (esc == 'f') sb.Append('\f');
                        else if (esc == 'n') sb.Append('\n');
                        else if (esc == 'r') sb.Append('\r');
                        else if (esc == 't') sb.Append('\t');
                        else if (esc == 'u')
                        {
                            if (_pos + 4 > _text.Length) throw new FormatException("Incomplete unicode escape.");
                            string hex = _text.Substring(_pos, 4);
                            _pos += 4;
                            ushort codeUnit;
                            if (!ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out codeUnit))
                            {
                                throw new FormatException("Invalid unicode escape.");
                            }
                            sb.Append((char)codeUnit);
                        }
                        else
                        {
                            sb.Append(esc);
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw new FormatException("Unterminated JSON string.");
            }

            private double ParseNumber()
            {
                int start = _pos;
                if (_pos < _text.Length && _text[_pos] == '-') _pos++;
                while (_pos < _text.Length)
                {
                    char c = _text[_pos];
                    if ((c >= '0' && c <= '9') || c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-') _pos++;
                    else break;
                }
                string slice = _text.Substring(start, _pos - start);
                double d;
                if (!double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                {
                    throw new FormatException("Invalid JSON number: " + slice);
                }
                return d;
            }

            private void ConsumeLiteral(string literal)
            {
                if (_pos + literal.Length > _text.Length ||
                    string.Compare(_text, _pos, literal, 0, literal.Length, StringComparison.Ordinal) != 0)
                {
                    throw new FormatException("Invalid JSON literal at position " + _pos);
                }
                _pos += literal.Length;
            }
        }
    }
}
