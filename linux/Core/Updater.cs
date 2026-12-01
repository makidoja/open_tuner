using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// Updates from GitHub. Every Linux build is published to the rolling
    /// "linux-beta" pre-release with its commit in the notes; this compares
    /// that with the commit this copy was built from, downloads the installer
    /// and runs it (it waits for OpenTuner to close, installs, and reopens it).
    /// </summary>
    public static class Updater
    {
        public const string Repo = "makidoja/open_tuner";
        public const string Tag = "linux-beta";
        public const string ReleasePage = "https://github.com/" + Repo + "/releases/tag/" + Tag;

        public sealed class Available
        {
            public string Title = "", Commit = "", InstallerUrl = "", InstallerName = "";
            public DateTime Published;
        }

        /// <summary>"0.2.0-beta" (without the commit).</summary>
        public static string Version
        {
            get
            {
                string v = Informational;
                int plus = v.IndexOf('+');
                return plus >= 0 ? v.Substring(0, plus) : v;
            }
        }

        /// <summary>Commit this build was made from (set by CI); empty for local builds.</summary>
        public static string Commit
        {
            get
            {
                string v = Informational;
                int plus = v.IndexOf('+');
                return plus >= 0 ? v.Substring(plus + 1).Trim() : "";
            }
        }

        private static string Informational =>
            typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

        /// <summary>Installed with the .run installer (so an update can be applied in place).</summary>
        public static bool Installed
        {
            get
            {
                string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
                if (string.IsNullOrEmpty(data)) data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
                string app = Path.Combine(data, "opentuner-m0cke", "app");
                return AppContext.BaseDirectory.TrimEnd('/').StartsWith(app, StringComparison.Ordinal);
            }
        }

        private static HttpClient Http()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenTuner-M0CKE-Linux/" + Version);
            return http;
        }

        /// <summary>The newer build on GitHub, or null (up to date, or not reachable).</summary>
        public static async Task<Available> CheckAsync(CancellationToken token = default)
        {
            try
            {
                using (var http = Http())
                {
                    http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                    string json = await http.GetStringAsync("https://api.github.com/repos/" + Repo + "/releases/tags/" + Tag, token);
                    var found = Parse(json);
                    if (found == null) return null;
                    if (Commit.Length > 0 && found.Commit.StartsWith(Commit, StringComparison.OrdinalIgnoreCase))
                    {
                        Log.Information("Update check: up to date ({Version}, {Commit})", Version, Short(Commit));
                        return null;
                    }
                    if (Commit.Length == 0)
                    {
                        Log.Information("Update check: local build, not offering {Title}", found.Title);
                        return null;
                    }
                    Log.Information("Update check: {Title} ({Commit}) available; this is {Version} ({Mine})",
                        found.Title, Short(found.Commit), Version, Short(Commit));
                    return found;
                }
            }
            catch (Exception ex)
            {
                Log.Information("Update check: GitHub not reachable ({Reason})", ex.Message);
                return null;
            }
        }

        public static string Short(string commit) { return commit.Length > 7 ? commit.Substring(0, 7) : commit; }

        /// <summary>Read the rolling release: title, commit from the notes, installer asset.</summary>
        public static Available Parse(string json)
        {
            using (var doc = JsonDocument.Parse(json))
            {
                var root = doc.RootElement;
                var a = new Available();
                if (root.TryGetProperty("name", out var name)) a.Title = name.GetString() ?? "";
                if (root.TryGetProperty("published_at", out var pub) && pub.ValueKind == JsonValueKind.String) DateTime.TryParse(pub.GetString(), out a.Published);
                string body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
                var m = Regex.Match(body, @"Commit:\s*([0-9a-fA-F]{7,40})");
                if (!m.Success) return null;
                a.Commit = m.Groups[1].Value;
                if (root.TryGetProperty("assets", out var assets))
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string n = asset.GetProperty("name").GetString() ?? "";
                        if (!n.EndsWith("-Linux-Install.run", StringComparison.Ordinal)) continue;
                        a.InstallerName = n;
                        a.InstallerUrl = asset.GetProperty("browser_download_url").GetString() ?? "";
                    }
                return a.InstallerUrl.Length > 0 ? a : null;
            }
        }

        /// <summary>
        /// Download the installer and start it detached; it waits for this
        /// process to exit, installs, and reopens OpenTuner. The caller then closes.
        /// </summary>
        public static async Task<string> DownloadAndStartAsync(Available update, IProgress<int> progress)
        {
            string cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            if (string.IsNullOrEmpty(cache)) cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            string dir = Path.Combine(cache, "opentuner-m0cke");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, update.InstallerName);
            string log = Path.Combine(dir, "update.log");

            using (var http = Http())
            using (var response = await http.GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? 0;
                using (var src = await response.Content.ReadAsStreamAsync())
                using (var dst = File.Create(file + ".part"))
                {
                    var buffer = new byte[81920];
                    long done = 0; int n, last = -1;
                    while ((n = await src.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await dst.WriteAsync(buffer, 0, n);
                        done += n;
                        int pct = total > 0 ? (int)(done * 100 / total) : -1;
                        if (pct != last) { last = pct; progress?.Report(pct); }
                    }
                }
            }
            File.Move(file + ".part", file, true);
            Log.Information("Update: downloaded {File}", file);

            int pid = Environment.ProcessId;
            var psi = new ProcessStartInfo("setsid")
            {
                UseShellExecute = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            // setsid -f: own session, so the installer outlives OpenTuner.
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("/bin/sh");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("sh \"$0\" --wait-pid \"$1\" --relaunch > \"$2\" 2>&1");
            psi.ArgumentList.Add(file);
            psi.ArgumentList.Add(pid.ToString());
            psi.ArgumentList.Add(log);
            Process.Start(psi);
            Log.Information("Update: installer started (waits for PID {Pid}); log {Log}", pid, log);
            return file;
        }
    }
}
