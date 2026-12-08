using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Serilog;

namespace opentuner.MediaSources.Network
{
    /// <summary>One stream of the BATC live stream list.</summary>
    public class BatcStream
    {
        public string Title = "";
        public string Name = "";          // stream_output_url: rtmp://rtmp.batc.org.uk/live/<Name>
        public string Description = "";
        public string Group = "";         // Repeater, Member, Event
        public bool Live;                 // "active" present = streaming now

        public string Url => BatcDirectory.RtmpBase + Name;

        /// <summary>First line of the description, for the list.</summary>
        public string ShortDescription
        {
            get
            {
                // Many repeater descriptions are HTML: show the text only.
                string d = System.Text.RegularExpressions.Regex.Replace(Description ?? "", "<br\\s*/?>|</p>|</div>|</h[1-6]>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                d = System.Text.RegularExpressions.Regex.Replace(d, "<[^>]*>", " ");
                d = System.Net.WebUtility.HtmlDecode(d).Replace("\r", "");
                string first = "";
                foreach (string line in d.Split('\n'))
                {
                    first = System.Text.RegularExpressions.Regex.Replace(line, "\\s+", " ").Trim();
                    if (first.Length > 0) break;
                }
                return first.Length > 120 ? first.Substring(0, 117) + "..." : first;
            }
        }
    }

    /// <summary>
    /// The BATC live stream list (batc.org.uk/live-api/stream_list.php): JSON with "members",
    /// "repeaters" and "events" lists. A stream that is live now carries an "active" field.
    /// The list is cached on disk and fetched at most once per <see cref="MinFetchInterval"/>,
    /// so OpenTuner adds no noticeable load on BATC's server.
    /// </summary>
    public static class BatcDirectory
    {
        public const string ListUrl = "https://batc.org.uk/live-api/stream_list.php";
        public const string RtmpBase = "rtmp://rtmp.batc.org.uk/live/";
        public static readonly TimeSpan MinFetchInterval = TimeSpan.FromMinutes(1);

        private static readonly object Lock = new object();
        private static List<BatcStream> _streams = new List<BatcStream>();
        private static DateTime _fetchedUtc = DateTime.MinValue;
        private static HttpClient _http;

        private static string CacheFile => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings", "batc_stream_list.json");

        public static DateTime FetchedUtc { get { lock (Lock) return _fetchedUtc; } }
        public static string LastError { get; private set; } = "";

        public static List<BatcStream> Streams
        {
            get { lock (Lock) return new List<BatcStream>(_streams); }
        }

        /// <summary>Fetch the list if the cached copy is older than MinFetchInterval (or force).</summary>
        public static async Task<bool> RefreshAsync(bool force = false)
        {
            lock (Lock)
            {
                if (_streams.Count == 0) LoadCache();
                if (!force && DateTime.UtcNow - _fetchedUtc < MinFetchInterval) return true;
            }
            try
            {
                if (_http == null)
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                    _http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenTuner-M0CKE/" + GlobalDefines.Version);
                }
                string json = await _http.GetStringAsync(ListUrl).ConfigureAwait(false);
                List<BatcStream> parsed = Parse(json);
                lock (Lock)
                {
                    _streams = parsed;
                    _fetchedUtc = DateTime.UtcNow;
                }
                LastError = "";
                try { File.WriteAllText(CacheFile, json); } catch { }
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
            try
            {
                if (!File.Exists(CacheFile)) return;
                _streams = Parse(File.ReadAllText(CacheFile));
                // Cached: shown at once, but the live flags are old, so fetch again soon.
                _fetchedUtc = DateTime.MinValue;
            }
            catch (Exception ex) { Log.Warning("BATC stream list cache unreadable: {Err}", ex.Message); }
        }

        /// <summary>Parse the stream list JSON (public for tests).</summary>
        public static List<BatcStream> Parse(string json)
        {
            var list = new List<BatcStream>();
            JObject root = JObject.Parse(json);
            AddGroup(list, root["repeaters"] as JArray, "Repeater");
            AddGroup(list, root["members"] as JArray, "Member");
            AddGroup(list, root["events"] as JArray, "Event");
            list.Sort((a, b) =>
            {
                int live = b.Live.CompareTo(a.Live);
                return live != 0 ? live : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        private static void AddGroup(List<BatcStream> list, JArray items, string group)
        {
            if (items == null) return;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JToken t in items)
            {
                string name = (string)t["stream_output_url"] ?? "";
                if (name.Trim().Length == 0) continue;                  // no stream to play
                if ((string)t["stream_listed"] == "0") continue;
                if (!seen.Add(name)) continue;
                list.Add(new BatcStream
                {
                    Title = ((string)t["stream_title"] ?? name).Trim(),
                    Name = name.Trim(),
                    Description = (string)t["stream_description"] ?? "",
                    Group = group,
                    Live = t["active"] != null && (string)t["active"] != "0"
                });
            }
        }
    }
}
