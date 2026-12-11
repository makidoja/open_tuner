using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace opentuner.MediaSources.Network
{
    /// <summary>
    /// YouTube, Twitch and other web pages that hold a live stream: the players cannot open
    /// the page itself, so yt-dlp turns it into the stream's own address (usually HLS) first.
    /// yt-dlp is downloaded once, when the user agrees, into OpenTuner's data folder; a
    /// yt-dlp already on the PATH is used too.
    /// </summary>
    public static class WebStream
    {
        private static readonly string[] Sites =
        {
            "youtube.com", "youtu.be", "twitch.tv", "facebook.com", "fb.watch", "vimeo.com",
            "dailymotion.com", "kick.com", "rumble.com", "x.com", "twitter.com", "instagram.com", "tiktok.com"
        };

        private static readonly string[] MediaEndings = { ".m3u8", ".mpd", ".ts", ".mp4", ".mkv", ".flv", ".webm", ".m4v", ".mov" };

        public static string ToolFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenTuner-M0CKE", "tools");

        private static bool Windows => Path.DirectorySeparatorChar == '\\';
        private static string ToolName => Windows ? "yt-dlp.exe" : "yt-dlp";
        private static string DownloadUrl => Windows
            ? "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe"
            : "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_linux";

        /// <summary>A web page (YouTube, Twitch, …), not a stream address the players can open.</summary>
        public static bool IsWebPage(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri u;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)) return false;
            if (u.Scheme != "http" && u.Scheme != "https") return false;
            string path = u.AbsolutePath.ToLowerInvariant();
            if (MediaEndings.Any(e => path.EndsWith(e))) return false;
            string host = u.Host.ToLowerInvariant();
            return Sites.Any(s => host == s || host.EndsWith("." + s));
        }

        /// <summary>yt-dlp's path, or null when it is not there.</summary>
        public static string ToolPath()
        {
            try
            {
                if (!string.IsNullOrEmpty(ToolFolder))
                {
                    string mine = Path.Combine(ToolFolder, ToolName);
                    if (File.Exists(mine)) return mine;
                }
                string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string dir in pathVar.Split(Path.PathSeparator))
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    string p = Path.Combine(dir.Trim(), ToolName);
                    if (File.Exists(p)) return p;
                }
            }
            catch { }
            return null;
        }

        public static bool Available => ToolPath() != null;

        /// <summary>The stream address behind a web page, or null (error says why).</summary>
        public static string Resolve(string pageUrl, out string error)
        {
            error = "";
            string tool = ToolPath();
            if (tool == null) { error = "needs yt-dlp (STREAMS → GET YT-DLP)"; return null; }
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = tool,
                    Arguments = "--no-playlist --no-warnings -g -f \"best[protocol^=m3u8][acodec!=none]/best[acodec!=none][vcodec!=none]/best\" \"" + pageUrl.Replace("\"", "") + "\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(45000)) { try { p.Kill(); } catch { } error = "yt-dlp took too long"; return null; }
                    string first = (outTask.Result ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("http"));
                    if (first != null)
                    {
                        Log.Information("Web stream: {Page} -> {Kind} stream", pageUrl, first.Contains(".m3u8") ? "HLS" : "direct");
                        return first;
                    }
                    string err = (errTask.Result ?? "").Trim();
                    int nl = err.LastIndexOf('\n');
                    error = nl >= 0 ? err.Substring(nl + 1) : err;
                    if (error.Length == 0) error = "no stream found (is it live?)";
                    Log.Warning("Web stream: yt-dlp found no stream for {Page}: {Err}", pageUrl, error);
                    return null;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Warning(ex, "Web stream: yt-dlp failed for {Page}", pageUrl);
                return null;
            }
        }

        /// <summary>Download yt-dlp (about 20 to 35 MB) into the tools folder.</summary>
        public static async Task<string> DownloadAsync(CancellationToken cancel = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(ToolFolder)) return "No folder for yt-dlp";
            try
            {
                Directory.CreateDirectory(ToolFolder);
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                string target = Path.Combine(ToolFolder, ToolName);
                string temp = target + ".download";
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenTuner-M0CKE");
                    using (var resp = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var dst = File.Create(temp))
                            await src.CopyToAsync(dst, 81920, cancel).ConfigureAwait(false);
                    }
                }
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
                if (!Windows)
                {
                    try { Process.Start(new ProcessStartInfo("chmod", "+x \"" + target + "\"") { UseShellExecute = false })?.WaitForExit(5000); } catch { }
                }
                Log.Information("Web stream: yt-dlp downloaded to {Path}", target);
                return null;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Web stream: downloading yt-dlp");
                return ex.Message;
            }
        }
    }
}
