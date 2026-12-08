using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Serilog;

namespace OpenTuner.Linux.Core
{
    /// <summary>One stream of the BATC live stream list.</summary>
    public sealed class BatcStream
    {
        public string Title = "";
        public string Name = "";          // stream_output_url: rtmp://rtmp.batc.org.uk/live/<Name>
        public string Description = "";
        public string Group = "";         // Repeater, Member, Event (or URL for a typed one)
        public bool Live;                 // "active" present = streaming now

        public string Url => Group == "URL" ? Description : BatcDirectory.RtmpBase + Name;

        /// <summary>First line of the description as text (many are HTML).</summary>
        public string ShortDescription
        {
            get
            {
                if (Group == "URL") return Description;
                string d = Regex.Replace(Description ?? "", @"<br\s*/?>|</p>|</div>|</h[1-6]>", "\n", RegexOptions.IgnoreCase);
                d = Regex.Replace(d, "<[^>]*>", " ");
                d = WebUtility.HtmlDecode(d).Replace("\r", "");
                string first = "";
                foreach (string line in d.Split('\n'))
                {
                    first = Regex.Replace(line, @"\s+", " ").Trim();
                    if (first.Length > 0) break;
                }
                return first.Length > 120 ? first.Substring(0, 117) + "..." : first;
            }
        }
    }

    /// <summary>
    /// The BATC live stream list (JSON with "members", "repeaters", "events"; "active" on a stream
    /// that is live now), cached on disk and fetched at most once a minute.
    /// </summary>
    public static class BatcDirectory
    {
        public const string ListUrl = "https://batc.org.uk/live-api/stream_list.php";
        public const string RtmpBase = "rtmp://rtmp.batc.org.uk/live/";
        public static readonly TimeSpan MinFetchInterval = TimeSpan.FromMinutes(1);

        private static readonly object Lock = new object();
        private static List<BatcStream> _streams = new List<BatcStream>();
        private static DateTime _fetchedUtc = DateTime.MinValue;
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("OpenTuner-M0CKE-Linux");
            return c;
        }

        private static string CacheFile => Path.Combine(LinuxSettings.Folder, "batc_stream_list.json");
        public static DateTime FetchedUtc { get { lock (Lock) return _fetchedUtc; } }
        public static string LastError { get; private set; } = "";
        public static List<BatcStream> Streams { get { lock (Lock) { if (_streams.Count == 0) LoadCache(); return new List<BatcStream>(_streams); } } }

        /// <summary>Screenshots: show this list (no fetch for a while).</summary>
        public static void UseForDemo(List<BatcStream> streams)
        {
            lock (Lock) { _streams = streams; _fetchedUtc = DateTime.UtcNow; }
        }

        public static async Task<bool> RefreshAsync(bool force = false)
        {
            lock (Lock)
            {
                if (_streams.Count == 0) LoadCache();
                if (!force && DateTime.UtcNow - _fetchedUtc < MinFetchInterval) return true;
            }
            try
            {
                string json = await Http.GetStringAsync(ListUrl).ConfigureAwait(false);
                var parsed = Parse(json);
                lock (Lock) { _streams = parsed; _fetchedUtc = DateTime.UtcNow; }
                LastError = "";
                try { Directory.CreateDirectory(LinuxSettings.Folder); File.WriteAllText(CacheFile, json); } catch { }
                Log.Information("BATC stream list: {Count} streams, {Live} live", parsed.Count, parsed.FindAll(s => s.Live).Count);
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.GetBaseException().Message;
                Log.Warning("BATC stream list not fetched: {Err}", LastError);
                return false;
            }
        }

        private static void LoadCache()
        {
            try { if (File.Exists(CacheFile)) _streams = Parse(File.ReadAllText(CacheFile)); }
            catch (Exception ex) { Log.Warning("BATC stream list cache unreadable: {Err}", ex.Message); }
        }

        public static List<BatcStream> Parse(string json)
        {
            var list = new List<BatcStream>();
            using (var doc = JsonDocument.Parse(json))
            {
                AddGroup(list, doc.RootElement, "repeaters", "Repeater");
                AddGroup(list, doc.RootElement, "members", "Member");
                AddGroup(list, doc.RootElement, "events", "Event");
            }
            list.Sort((a, b) =>
            {
                int live = b.Live.CompareTo(a.Live);
                return live != 0 ? live : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        private static string Str(JsonElement e, string name)
        {
            JsonElement v;
            if (!e.TryGetProperty(name, out v)) return null;
            return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.ToString() : null;
        }

        private static void AddGroup(List<BatcStream> list, JsonElement root, string key, string group)
        {
            JsonElement items;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out items) || items.ValueKind != JsonValueKind.Array) return;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonElement t in items.EnumerateArray())
            {
                string name = (Str(t, "stream_output_url") ?? "").Trim();
                if (name.Length == 0 || Str(t, "stream_listed") == "0" || !seen.Add(name)) continue;
                string active = Str(t, "active");
                list.Add(new BatcStream
                {
                    Title = (Str(t, "stream_title") ?? name).Trim(),
                    Name = name,
                    Description = Str(t, "stream_description") ?? "",
                    Group = group,
                    Live = active != null && active != "0"
                });
            }
        }
    }
}
