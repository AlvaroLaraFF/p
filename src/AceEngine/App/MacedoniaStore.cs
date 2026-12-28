using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Crawl;
using AceEngine.App.Movies;
using AceEngine.App.Tv;
using AceEngine.Util;

namespace AceEngine.App
{
    /// <summary>A recipe: how to search a server.</summary>
    public sealed class Recipe
    {
        /// <summary>"search", "player", "api", "download", "stream", "login".</summary>
        public string Type = "";
        /// <summary>"GET" or "POST".</summary>
        public string Method = "GET";
        /// <summary>If the route is on another host (rare). null = same as the domain.</summary>
        public string Host;
        /// <summary>Path of the endpoint, e.g. "/search", "/api/buscar". May contain {query} or {title}.</summary>
        public string Path = "";
        /// <summary>All the query parameters the endpoint accepts.</summary>
        public string[] Params = new string[0];
        /// <summary>Which param is the search term (e.g. "q", "title"), or null.</summary>
        public string QueryParam;
        /// <summary>true if it was not declared by the page: it is how the platform it is made with is searched.</summary>
        public bool Inferred;
    }

    /// <summary>One site of the list, with its IP addresses, categories and recipes.</summary>
    public sealed class MacedoniaEntry
    {
        public string Domain = "";
        public string[] Ips = new string[0];
        public string Status = "";
        public string[] Categories = new string[0];
        public string Platform = "";
        public Recipe[] Recipes = new Recipe[0];
        /// <summary>Where the domain redirects to, if it does. null = no redirect.</summary>
        public string RedirectsTo;
    }

    /// <summary>Progress of the update of the list, reported from the engine to the UI, from any thread.</summary>
    public interface IMacedoniaProgress
    {
        /// <param name="phase">"visiting" (the servers) or "channels" (what the IPTV ones have).</param>
        /// <param name="fraction">0.0 to 1.0, or -1 if unknown.</param>
        /// <param name="detail">Human-readable detail, e.g. "1.234 de 5.434 webs".</param>
        void OnProgress(string phase, double fraction, string detail);
    }

    /// <summary>The servers the app searches by itself, as Settings sees them.</summary>
    public interface IServerList
    {
        int Count { get; }
        /// <summary>When the list was made (ISO 8601, UTC), or empty.</summary>
        string UpdatedAt { get; }
        /// <summary>Why the last update did not end well, or null.</summary>
        string Error { get; }
        /// <summary>Visits all the servers again: minutes, and almost all the network. false if it could not be done, and then the list that there was stays. If ct cuts it, the next one goes on where it was left.</summary>
        Task<bool> RefreshAsync(IMacedoniaProgress progress, CancellationToken ct);
    }

    /// <summary>What happened when a search was tried against a server.</summary>
    public sealed class SearchProbe
    {
        public string Domain = "";
        public Recipe Recipe;
        public int HttpStatus;
        /// <summary>"json", "m3u", "html" or "error".</summary>
        public string Format = "";
        /// <summary>How many results (items/lines) the response had, 0 if none or on error.</summary>
        public int ResultCount;
        /// <summary>null on success, the error message otherwise.</summary>
        public string Error;
        public TimeSpan Elapsed;
    }

    /// <summary>
    /// The servers that can be searched and how each one is. The app comes with the list made (BuiltInMaps) and never visits them on its own: only when it is asked to, from Settings (RefreshAsync), and then the new
    /// list is kept in a file and used instead. Thread-safe: the entries can be read while they are being renewed.
    /// </summary>
    public sealed class MacedoniaStore : IServerList, IDisposable
    {
        private const string Tag = "macedonia", CacheFile = "macedonia-cache.json", VisitsFile = "macedonia-visits.ndjson", StartedFile = "macedonia-started.txt";
        private const int Gentle = 40;
        private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(5), GoesOnFor = TimeSpan.FromDays(1);

        private readonly string _dir;
        private volatile List<MacedoniaEntry> _entries = new List<MacedoniaEntry>();
        private volatile string _updatedAt = "";
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1);          // one update at a time: the one before may still be closing its connections
        private readonly CancellationTokenSource _closed = new CancellationTokenSource();
        /// <summary>Sites visited at once; 0 = by the cores of the device.</summary>
        internal int AtOnce;
        /// <summary>What is done with the list when it has been made again, or null.</summary>
        internal Func<CancellationToken, Task> After;
        /// <summary>The list that comes with the app, or null.</summary>
        internal Func<string> BuiltIn;
        /// <summary>Of the list on disk: it goes up when it has something it did not have before, and then the one that comes with the app is used. 2 = with the IPTV servers that cannot be searched.</summary>
        internal const int Version = 2;
        /// <summary>For the tests: what to visit and how.</summary>
        internal Action<SiteCrawler> Configure;

        public string Error { get; private set; }
        public IReadOnlyList<MacedoniaEntry> Entries { get { return _entries; } }
        public int Count { get { return _entries.Count; } }
        public string UpdatedAt { get { return _updatedAt; } }
        public bool HasCache { get { return _entries.Count > 0; } }

        public MacedoniaStore(string dataDir) { _dir = dataDir; }

        /// <summary>null if the configuration turns it off ("macedonia": false).</summary>
        public static MacedoniaStore FromConfig(AppConfig cfg, string dataDir) { return cfg.Macedonia ? new MacedoniaStore(dataDir) { AtOnce = cfg.MacedoniaAtOnce, BuiltIn = BuiltInMaps.Servers } : null; }

        /// <summary>Reads the list: the one made on this device or the one that comes with the app, whichever is newer. It does not use the network. Call this during app startup.</summary>
        public void Load()
        {
            var mine = Parsed("the one made here", () => { string path = Path.Combine(_dir, CacheFile); return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null; });
            if (mine != null && (!mine.Complete || mine.Version < Version)) mine = null;             // half a list, from when the app made it little by little
            var own = BuiltIn == null ? null : Parsed("the one of the app", BuiltIn);
            var list = own == null || mine != null && string.CompareOrdinal(mine.UpdatedAt, own.UpdatedAt) >= 0 ? mine : own;
            if (list == null) { AceLog.Warn(Tag, "there is no list of servers"); return; }
            Use(list);
            AceLog.Info(Tag, "loaded the list " + (list == own ? "of the app" : "made here") + ": " + list.Entries.Count + " entries of " + list.UpdatedAt);
        }

        private static ServerList Parsed(string which, Func<string> read)
        {
            try { var text = read(); return text == null ? null : ServerList.Parse(text); }
            catch (Exception ex) { AceLog.Warn(Tag, "the list cannot be read (" + which + "): " + ex.Message); return null; }
        }

        private void Use(ServerList list)
        {
            _entries = list.Entries; _updatedAt = list.UpdatedAt;
            KnownHosts.Learn(list.Entries.GroupBy(e => e.Domain, StringComparer.OrdinalIgnoreCase).Select(g => new KeyValuePair<string, string[]>(g.Key, g.First().Ips)));
        }

        public async Task<bool> RefreshAsync(IMacedoniaProgress progress, CancellationToken ct)
        {
            using (var both = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token))
            {
                await _one.WaitAsync(both.Token).ConfigureAwait(false);
                try
                {
                    if (!await Task.Run(() => CrawlAsync(progress, both.Token)).ConfigureAwait(false)) return false;
                    if (After == null) return true;
                    if (progress != null) progress.OnProgress("channels", -1, "");
                    await After(both.Token).ConfigureAwait(false);
                    return true;
                }
                finally { _one.Release(); }
            }
        }

        /// <summary>How many servers at once when what they have is looked for.</summary>
        internal int Gently { get { return AtOnce > 0 ? Math.Min(AtOnce, Gentle) : Gentle; } }

        public void Dispose() { _closed.Cancel(); }

        // ---- queries ----

        /// <summary>All alive entries that have at least one GET search recipe with a query_param, optionally filtered by category.</summary>
        public IReadOnlyList<MacedoniaEntry> SearchEntries(string category = null)
        {
            return _entries.Where(e => e.Status == "alive"
                && (category == null || e.Categories.Contains(category))
                && e.Recipes.Any(IsUsable)).ToList();
        }

        /// <summary>All the alive ones of a category, also those that cannot be searched.</summary>
        internal IReadOnlyList<MacedoniaEntry> Servers(string category) { return _entries.Where(e => e.Status == "alive" && e.Categories.Contains(category)).ToList(); }

        private static bool IsUsable(Recipe r) { return r.Type == "search" && r.Method == "GET" && r.QueryParam != null; }

        /// <summary>The first search recipe of an entry (the one to use for searching).</summary>
        public static Recipe SearchRecipe(MacedoniaEntry entry)
        {
            return entry.Recipes.FirstOrDefault(IsUsable);
        }

        /// <summary>Composes the search URL for an entry and a query, using its first search recipe.</summary>
        public static Uri ComposeSearchUrl(MacedoniaEntry entry, Recipe recipe, string query)
        {
            string host = recipe.Host ?? entry.Domain;
            Uri baseUri;
            if (!ServerMovieSource.TryParseAddress(host, out baseUri)) return null;
            string path = recipe.Path.TrimStart('/');
            // If the path contains {query} or {title}, substitute; otherwise append query_param=query
            if (path.Contains("{query}") || path.Contains("{title}"))
            {
                path = path.Replace("{query}", Uri.EscapeDataString(query)).Replace("{title}", Uri.EscapeDataString(query));
                return new Uri(baseUri, path);
            }
            var sep = path.Contains("?") ? "&" : "?";
            return new Uri(baseUri, path + sep + recipe.QueryParam + "=" + Uri.EscapeDataString(query));
        }

        /// <summary>
        /// Probes a search endpoint: makes the request, checks the HTTP status and detects the response format and result count.
        /// Never throws (except on cancellation). Does NOT look at the content of the results (titles, URLs).
        /// </summary>
        public static async Task<SearchProbe> ProbeSearchAsync(MacedoniaEntry entry, string query, CancellationToken ct)
        {
            var recipe = SearchRecipe(entry);
            var probe = new SearchProbe { Domain = entry.Domain, Recipe = recipe };
            if (recipe == null) { probe.Error = "no search recipe"; return probe; }
            var url = ComposeSearchUrl(entry, recipe, query);
            if (url == null) { probe.Error = "invalid address"; return probe; }
            var sw = Stopwatch.StartNew();
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(12));
                    var text = await RemoteHttp.GetTextAsync(RemoteHttp.Shared, url, 2 * 1024 * 1024, TimeSpan.FromSeconds(10), 3, "*/*", cts.Token).ConfigureAwait(false);
                    probe.HttpStatus = 200;
                    probe.Elapsed = sw.Elapsed;
                    ClassifyResponse(text, probe);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                probe.Elapsed = sw.Elapsed;
                probe.Error = ex.Message;
                // Try to extract HTTP status from the message ("HTTP 403", "HTTP 503"...)
                if (ex.Message.StartsWith("HTTP ", StringComparison.Ordinal))
                {
                    int code;
                    if (int.TryParse(ex.Message.Substring(5).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out code))
                        probe.HttpStatus = code;
                }
            }
            return probe;
        }

        /// <summary>
        /// Probes up to <paramref name="max"/> search entries in parallel and returns the results sorted by quality (most results first, fastest first within ties).
        /// </summary>
        public async Task<List<SearchProbe>> ProbeTopAsync(string query, int max, CancellationToken ct)
        {
            var candidates = SearchEntries();
            if (candidates.Count > max) candidates = candidates.Take(max).ToList();
            var tasks = candidates.Select(e => ProbeSearchAsync(e, query, ct)).ToList();
            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            return results.OrderByDescending(p => p.ResultCount).ThenBy(p => p.Elapsed).ToList();
        }

        /// <summary>Returns the top N entries that responded with results, best first.</summary>
        public async Task<List<MacedoniaEntry>> Top20Async(string query, CancellationToken ct)
        {
            var probes = await ProbeTopAsync(query, 200, ct).ConfigureAwait(false);
            return probes.Where(p => p.Error == null && p.ResultCount > 0)
                .Take(20).Select(p => _entries.FirstOrDefault(e => e.Domain == p.Domain)).Where(e => e != null).ToList();
        }

        private int _warmed;
        private static readonly int WarmEveryMs = (int)TimeSpan.FromMinutes(4).TotalMilliseconds;

        /// <summary>
        /// Has the system look up the names of the servers, in the background and a few at a time, so that they are known when they are searched: asked for all at once, on some systems a good part
        /// of the lookups take 5 s or more, and that is longer than a search waits for a server. Cheap to call often.
        /// </summary>
        public void WarmUp()
        {
            int now = Environment.TickCount | 1, last = Volatile.Read(ref _warmed);
            if (!HasCache || last != 0 && unchecked(now - last) < WarmEveryMs || Interlocked.CompareExchange(ref _warmed, now, last) != last) return;
            var hosts = SearchEntries("torrent").Select(e => ComposeSearchUrl(e, SearchRecipe(e), "a")).Where(u => u != null).Select(u => u.DnsSafeHost).Distinct()
                .Where(h => KnownHosts.Handler == null || KnownHosts.Of(h).Count == 0).ToList();
            Task.Run(async () =>
            {
                var clock = Stopwatch.StartNew();
                int slow = 0, unknown = 0;
                var left = new Queue<string>(hosts);
                await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
                {
                    while (true)
                    {
                        string host;
                        lock (left) { if (left.Count == 0) return; host = left.Dequeue(); }
                        var one = Stopwatch.StartNew();
                        try { await Dns.GetHostAddressesAsync(host).ConfigureAwait(false); }
                        catch (Exception ex) when (ex is SocketException || ex is ArgumentException) { Interlocked.Increment(ref unknown); }
                        if (one.ElapsedMilliseconds > 2000) Interlocked.Increment(ref slow);
                    }
                })).ConfigureAwait(false);
                AceLog.Info("find", hosts.Count + " names looked up in " + clock.ElapsedMilliseconds + " ms, " + slow + " slow, " + unknown + " unknown");
            });
        }

        // ---- adapter factories ----

        /// <summary>Creates an IMovieSource for each searchable torrent entry. Call after InitAsync.</summary>
        public IReadOnlyList<IMovieSource> MovieSources()
        {
            return SearchEntries("torrent").Select((e, i) => (IMovieSource)new MacedoniaMovieSource(e) { Label = "S" + (i + 1).ToString("00") }).ToList();
        }

        /// <summary>Creates an IRemoteSearchProvider for each searchable iptv entry. Call after InitAsync.</summary>
        public IReadOnlyList<IRemoteSearchProvider> ChannelProviders()
        {
            return SearchEntries("iptv").Select(e => (IRemoteSearchProvider)new MacedoniaChannelProvider(e)).ToList();
        }

        // ---- response classification ----

        /// <summary>Detects the format of a search response and counts results. Never looks at the content values.</summary>
        internal static void ClassifyResponse(string text, SearchProbe probe)
        {
            if (string.IsNullOrEmpty(text) || text.Trim().Length == 0) { probe.Format = "empty"; probe.Error = "empty response"; return; }
            var t = text.TrimStart();

            // JSON?
            if (t[0] == '{' || t[0] == '[')
            {
                object root;
                if (!MiniJson.TryParse(t, out root)) { probe.Format = "error"; probe.Error = "malformed JSON"; return; }
                probe.Format = "json";
                probe.ResultCount = CountJsonResults(root);
                return;
            }

            // M3U?
            if (t.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase) || t.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
            {
                probe.Format = "m3u";
                probe.ResultCount = CountM3uLines(t);
                return;
            }

            // HTML with links to .torrent / .m3u8 / .mpd / magnet?
            if (t.IndexOf("<", StringComparison.Ordinal) >= 0 && t.IndexOf(">", StringComparison.Ordinal) >= 0)
            {
                probe.Format = "html";
                probe.ResultCount = CountHtmlLinks(t);
                return;
            }

            // Plain text lines (some servers return one URL per line)
            probe.Format = "text";
            probe.ResultCount = t.Split('\n').Count(l => l.Trim().Length > 0);
        }

        private static int CountJsonResults(object root)
        {
            // Object with a "results" or "items" or "data" or "list" or "domains" array
            var o = MiniJson.AsObject(root);
            if (o != null)
            {
                foreach (var key in new[] { "results", "items", "data", "list", "domains", "entries", "channels", "torrents", "releases", "movies", "series", "streams" })
                {
                    var arr = MiniJson.GetArray(o, key);
                    if (arr != null) return arr.Count;
                }
                // Single-level object with many keys might be a dict of results
                return o.Count > 3 ? o.Count : 1;
            }
            // Top-level array
            var a = MiniJson.AsArray(root);
            return a != null ? a.Count : 0;
        }

        private static int CountM3uLines(string text)
        {
            int count = 0;
            foreach (var line in text.Split('\n'))
            {
                var l = line.Trim();
                if (l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal)) count++;
            }
            return count;
        }

        private static int CountHtmlLinks(string text)
        {
            int count = 0;
            int i = 0;
            while (true)
            {
                i = text.IndexOf("href=", i, StringComparison.OrdinalIgnoreCase);
                if (i < 0) break;
                // Check if the href points to a media file
                int end = Math.Min(i + 300, text.Length);
                var slice = text.Substring(i, end - i).ToLowerInvariant();
                if (slice.Contains(".torrent") || slice.Contains(".m3u8") || slice.Contains(".m3u")
                    || slice.Contains(".mpd") || slice.Contains("magnet:") || slice.Contains("acestream:"))
                    count++;
                i += 5;
            }
            return count;
        }

        // ---- finding out ----

        private async Task<bool> CrawlAsync(IMacedoniaProgress progress, CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            string visitsPath = Path.Combine(_dir, VisitsFile), startedPath = Path.Combine(_dir, StartedFile);
            var news = new ConcurrentQueue<SiteVisit>();
            // what has been visited since the update began is good; everything else is visited again
            var crawler = new SiteCrawler { AtOnce = AtOnce > 0 ? AtOnce : Math.Min(300, 25 * Environment.ProcessorCount), Visited = news.Enqueue, Since = Started(startedPath) };
            if (Configure != null) Configure(crawler);
            Error = null;
            try
            {
                if (progress != null) progress.OnProgress("visiting", 0, "");
                crawler.Know(Known());                                                              // the ones in use are not lost because one day they do not answer
                crawler.Know(ReadVisits(visitsPath));
                var run = crawler.RunAsync(ct);
                var told = TimeSpan.Zero;
                try
                {
                    var saved = clock.Elapsed;
                    while (await Task.WhenAny(run, Task.Delay(500)).ConfigureAwait(false) != run)
                    {
                        if (progress != null && crawler.Wanted > 0) progress.OnProgress("visiting", crawler.Progress, Thousands(crawler.Done) + " de " + Thousands(crawler.Wanted) + " webs");
                        if (clock.Elapsed - saved < SaveEvery) continue;
                        saved = clock.Elapsed;
                        Append(visitsPath, news);
                        if (clock.Elapsed > told + TimeSpan.FromMinutes(1)) { told = clock.Elapsed; AceLog.Info(Tag, (crawler.Progress * 100).ToString("0", CultureInfo.InvariantCulture) + " % of the sites in " + told.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s"); }
                    }
                }
                finally { Append(visitsPath, news); }
                await run.ConfigureAwait(false);
                Publish(crawler);
                WriteFile(visitsPath, string.Concat(crawler.Visits.Select(v => MiniJson.Stringify(v.ToJson()) + "\n")));
                File.Delete(startedPath);
                AceLog.Info(Tag, "the list is ready: " + _entries.Count + " entries in " + clock.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s; "
                    + string.Join(", ", crawler.Visits.GroupBy(v => v.Status).OrderByDescending(g => g.Count()).Select(g => g.Key + " " + g.Count())));
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { AceLog.Info(Tag, "update stopped at " + (crawler.Progress * 100).ToString("0", CultureInfo.InvariantCulture) + " %"); throw; }
            catch (Exception ex)
            {
                Error = ex.Message;
                AceLog.Warn(Tag, "the list could not be made: " + ex.GetType().Name + ": " + Error);
                return false;
            }
        }

        private static string Thousands(int n) { return n < 10000 ? n.ToString(CultureInfo.InvariantCulture) : n.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '.'); }

        /// <summary>When the update that was left half done began, if it was not long ago; if there is none, one begins now.</summary>
        private static DateTime Started(string path)
        {
            var now = DateTime.UtcNow;
            now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));                         // the visits are written with their seconds
            DateTime at;
            try
            {
                if (File.Exists(path) && DateTime.TryParse(File.ReadAllText(path), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out at) && at <= now && now - at < GoesOnFor) return at;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { AceLog.Warn(Tag, "the update begins again: " + ex.Message); }
            WriteFile(path, now.ToString("o", CultureInfo.InvariantCulture));
            return now;
        }

        /// <summary>The list in use, as visits.</summary>
        private IEnumerable<SiteVisit> Known()
        {
            DateTime made;
            if (!DateTime.TryParse(_updatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out made)) return new SiteVisit[0];
            return _entries.Select(e => new SiteVisit
            {
                Domain = e.Domain, Status = e.Status, SeenAt = made, Ips = e.Ips, Categories = e.Categories, Platform = e.Platform.Length > 0 ? e.Platform : null, RedirectsTo = e.RedirectsTo, Recipes = e.Recipes.ToList()
            });
        }

        private void Publish(SiteCrawler crawler)
        {
            var useful = crawler.Visits.Where(v => v.Status == "alive" && v.Categories.Length > 0 && (v.Recipes.Any(IsUsable) || v.Categories.Contains("iptv"))).OrderBy(v => v.Domain, StringComparer.Ordinal).ToList();
            var json = MiniJson.Stringify(new Dictionary<string, object>
            {
                { "v", (long)Version }, { "updated_at", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) }, { "complete", true }, { "domains", useful.Select(v => (object)v.ToJson()).ToList() }
            });
            Use(ServerList.Parse(json));
            WriteFile(Path.Combine(_dir, CacheFile), json);
        }

        private static IEnumerable<SiteVisit> ReadVisits(string path)
        {
            if (!File.Exists(path)) yield break;
            foreach (var line in File.ReadLines(path, Encoding.UTF8))
            {
                object o;
                var v = MiniJson.TryParse(line, out o) ? SiteVisit.FromJson(MiniJson.AsObject(o)) : null;          // the last line may be cut if the app was closed while writing it
                if (v != null) yield return v;
            }
        }

        private static void Append(string path, ConcurrentQueue<SiteVisit> news)
        {
            var text = new StringBuilder();
            SiteVisit v;
            while (news.TryDequeue(out v)) text.Append(MiniJson.Stringify(v.ToJson())).Append('\n');
            try { if (text.Length > 0) File.AppendAllText(path, text.ToString(), new UTF8Encoding(false)); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { AceLog.Warn(Tag, "the visits could not be saved: " + ex.Message); }
        }

        private static void WriteFile(string path, string text)
        {
            try
            {
                File.WriteAllText(path + ".tmp", text, new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(path + ".tmp", path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { AceLog.Warn(Tag, "the list could not be saved: " + ex.Message); }
        }

        // ---- JSON parsing ----

        private sealed class ServerList
        {
            public List<MacedoniaEntry> Entries;
            public string UpdatedAt;
            public long Version;
            public bool Complete;

            public static ServerList Parse(string json)
            {
                object root;
                if (!MiniJson.TryParse(json, out root)) throw new RemoteFetchException("malformed JSON");
                var o = MiniJson.AsObject(root);
                if (o == null) throw new RemoteFetchException("it is not an object");
                var domains = MiniJson.GetArray(o, "domains");
                if (domains == null) throw new RemoteFetchException("it has no 'domains' list");
                return new ServerList
                {
                    Entries = domains.Select(d => ParseEntry(MiniJson.AsObject(d))).Where(e => e != null).ToList(),
                    UpdatedAt = MiniJson.GetString(o, "updated_at") ?? "", Version = MiniJson.GetLong(o, "v") ?? 0, Complete = MiniJson.GetBool(o, "complete") != false
                };
            }
        }

        internal static MacedoniaEntry ParseEntry(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var domain = (MiniJson.GetString(d, "domain") ?? "").Trim();
            if (domain.Length == 0 || domain.Length > 500) return null;
            var ips = (MiniJson.GetArray(d, "ip") ?? new List<object>()).OfType<string>().Where(x => x.Length > 0 && x.Length < 50).ToArray();
            var categories = (MiniJson.GetArray(d, "categories") ?? new List<object>()).OfType<string>().Where(x => x.Length > 0).ToArray();
            var entryPoints = MiniJson.GetArray(d, "entry_points") ?? new List<object>();
            var recipes = new List<Recipe>();
            foreach (var ep in entryPoints.Take(20))
            {
                var r = ParseRecipe(MiniJson.AsObject(ep));
                if (r != null) recipes.Add(r);
            }
            return new MacedoniaEntry
            {
                Domain = domain,
                Ips = ips,
                Status = (MiniJson.GetString(d, "status") ?? "alive").Trim(),
                Categories = categories,
                Platform = (MiniJson.GetString(d, "platform") ?? "").Trim(),
                Recipes = recipes.ToArray(),
                RedirectsTo = MiniJson.GetString(d, "redirects_to"),
            };
        }

        private static Recipe ParseRecipe(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var type = (MiniJson.GetString(d, "type") ?? "").Trim();
            if (type.Length == 0) return null;
            var path = (MiniJson.GetString(d, "path") ?? "").Trim();
            if (path.Length == 0 || path.Length > 500) return null;
            var prms = (MiniJson.GetArray(d, "params") ?? new List<object>()).OfType<string>().Where(x => x.Length > 0 && x.Length < 100).ToArray();
            return new Recipe
            {
                Type = type,
                Method = (MiniJson.GetString(d, "method") ?? "GET").Trim().ToUpperInvariant(),
                Host = MiniJson.GetString(d, "host"),
                Path = path,
                Params = prms,
                QueryParam = MiniJson.GetString(d, "query_param"),
                Inferred = MiniJson.GetBool(d, "inferred") == true,
            };
        }
    }
}
