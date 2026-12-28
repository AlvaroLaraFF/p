using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Util;

namespace AceEngine.App.Crawl
{
    /// <summary>
    /// Finds out by itself how each torrent and IPTV site is searched: it downloads the public lists of names, visits the front page of those that are of one of the two kinds and notes down
    /// its search form. What is already known and recent is not visited again, so it goes on where it was left.
    /// </summary>
    internal sealed class SiteCrawler
    {
        private const string Tag = "macedonia";
        private const int MaxListBytes = 32 * 1024 * 1024, Rounds = 5, FewestNames = 10000;
        /// <summary>How long a visit without an answer is good for: enough to go on where it was left, not to believe it a week later.</summary>
        private static readonly TimeSpan SilenceLasts = TimeSpan.FromHours(1);
        /// <summary>How long a site that worked is kept while it does not answer.</summary>
        private static readonly TimeSpan Patience = TimeSpan.FromDays(30);
        private static readonly TimeSpan PerSite = TimeSpan.FromSeconds(5), ListTimeout = TimeSpan.FromSeconds(60);
        private static readonly Regex Name = JsRegex.Of(@"^[a-z0-9_-]+(\.[a-z0-9_-]+)+$"), OnlyNumbers = JsRegex.Of("^[0-9.]+$");

        private readonly ConcurrentDictionary<string, SiteVisit> _visits = new ConcurrentDictionary<string, SiteVisit>(StringComparer.Ordinal);
        private int _wanted, _done;

        /// <summary>Sites at once.</summary>
        public int AtOnce = 100;
        /// <summary>The visits from this moment on are good; the ones before are made again.</summary>
        public DateTime Since = DateTime.UtcNow;
        /// <summary>The names to visit; null = those of the public lists. For the tests.</summary>
        internal Func<CancellationToken, Task<List<string>>> Names;
        internal bool AllowInside;
        internal string Scheme;
        /// <summary>Each visit that ends, from any thread.</summary>
        public Action<SiteVisit> Visited;

        public ICollection<SiteVisit> Visits { get { return _visits.Values; } }
        /// <summary>How many sites there are to visit (0 until the lists of names arrive) and how many are done.</summary>
        public int Wanted { get { return Volatile.Read(ref _wanted); } }
        public int Done { get { return Volatile.Read(ref _done); } }
        /// <summary>From 0 to 1.</summary>
        public double Progress { get { int w = Volatile.Read(ref _wanted); return w == 0 ? 0 : Math.Min(1.0, (double)Volatile.Read(ref _done) / w); } }

        public void Know(IEnumerable<SiteVisit> visits) { foreach (var v in visits) _visits[v.Domain] = v; }

        public async Task RunAsync(CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            var names = await (Names ?? NamesOfListsAsync)(ct).ConfigureAwait(false);
            var wanted = new HashSet<string>(names, StringComparer.Ordinal);
            SiteVisit gone;
            foreach (var old in _visits.Keys) if (!wanted.Contains(old)) _visits.TryRemove(old, out gone);
            var now = DateTime.UtcNow;
            var left = names.Where(n => { SiteVisit v; return !_visits.TryGetValue(n, out v) || v.SeenAt < Since || v.Status == "unreachable" && now - v.SeenAt > SilenceLasts; }).ToList();
            Volatile.Write(ref _done, names.Count - left.Count); Volatile.Write(ref _wanted, names.Count);
            var dns = HostLookup.Servers();
            AceLog.Info(Tag, names.Count + " sites, " + left.Count + " to visit, " + AtOnce + " at once, " + dns.Length + " dns servers");
            using (var fetcher = new PageFetcher(dns, AllowInside))
                for (int round = 0; round < Rounds && left.Count > 0; round++)                    // with so many at once the network loses questions and answers: those are asked for again, more slowly
                {
                    left = await RoundAsync(left, fetcher, Math.Min(AtOnce, round == 0 ? AtOnce : round == 1 ? 100 : 60), round == 0, ct).ConfigureAwait(false);
                    if (round == 0 && names.Count >= FewestNames / 10 && _visits.Values.Count(v => v.Status == "alive" && v.SeenAt >= Since) < names.Count / 20) throw new RemoteFetchException("almost no site answers: it is the network");
                    AceLog.Info(Tag, "round " + (round + 1) + ": " + (names.Count - left.Count) + " of " + names.Count + " in " + (int)clock.Elapsed.TotalSeconds + " s");
                }
        }

        /// <summary>Returns the ones to be asked again: those the DNS did not answer about and, the first time, those that did not answer.</summary>
        private async Task<List<string>> RoundAsync(List<string> names, PageFetcher fetcher, int atOnce, bool first, CancellationToken ct)
        {
            var queue = new ConcurrentQueue<string>(names);
            var again = new ConcurrentBag<string>();
            await Task.WhenAll(Enumerable.Range(0, Math.Min(atOnce, names.Count)).Select(_ => Task.Run(async () =>
            {
                string name;
                while (!ct.IsCancellationRequested && queue.TryDequeue(out name))
                {
                    var visit = await VisitAsync(name, fetcher, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();                                           // a visit cut by us says nothing about the site
                    if (visit == null) { again.Add(name); continue; }
                    if (first && visit.Status == "unreachable") again.Add(name); else Interlocked.Increment(ref _done);
                    SiteVisit old;
                    if (visit.Status == "unreachable" && _visits.TryGetValue(name, out old) && old.Status == "alive" && visit.SeenAt - old.SeenAt < Patience) continue;
                    _visits[name] = visit;
                    if (Visited != null) Visited(visit);
                }
            }, ct))).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return again.ToList();
        }

        /// <summary>null if the DNS did not answer.</summary>
        private async Task<SiteVisit> VisitAsync(string domain, PageFetcher fetcher, CancellationToken ct)
        {
            if (await fetcher.LookUpAsync(domain.Split(':')[0], ct).ConfigureAwait(false) == null) return null;             // its turn at the DNS is not time of the site
            using (var cut = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cut.CancelAfter(PerSite);
                var visit = new SiteVisit { Domain = domain, SeenAt = DateTime.UtcNow, Status = "unreachable", Categories = PageReader.CategoriesOfName(domain).ToArray() };
                FetchedPage page = null;
                foreach (var scheme in Scheme != null ? new[] { Scheme } : new[] { "https", "http" })
                {
                    try { page = await fetcher.GetAsync(scheme + "://" + domain + "/", cut.Token).ConfigureAwait(false); break; }
                    catch (PageFetchException ex)
                    {
                        if (ex.Problem == FetchProblem.NoAnswerFromDns) return null;
                        if (ex.Problem == FetchProblem.NoSuchName) { visit.Status = "no_dns"; return visit; }
                        if (ex.Problem == FetchProblem.Inside) { visit.Status = "dns_blocked"; return visit; }
                        if (cut.IsCancellationRequested) break;
                    }
                }
                if (page == null) return visit;
                visit.Ips = KnownHosts.Of(domain).Take(8).Select(ip => ip.ToString()).ToArray();
                if (JsRegex.WithoutWww(page.Address.Host) != JsRegex.WithoutWww(domain)) visit.RedirectsTo = page.Address.Host;
                try
                {
                    if (page.Challenged || PageReader.IsWall(page.Html)) { visit.Status = "bot_protection"; return visit; }
                    if (page.Status >= 400) { visit.Status = "http_error"; return visit; }
                    visit.Recipes = PageReader.SearchRecipes(page.Html, page.Address, out visit.Platform);
                    visit.Categories = visit.Categories.Union(PageReader.CategoriesOfPage(page.Html)).ToArray();
                    visit.Status = "alive";
                }
                catch (RegexMatchTimeoutException) { visit.Status = "unreadable"; }                 // a page made to keep a program busy
                return visit;
            }
        }

        // ---------------------------------------------------------------- the lists of names
        /// <summary>Those that are torrent or IPTV sites, by the list they are in or by their name.</summary>
        private static async Task<List<string>> NamesOfListsAsync(CancellationToken ct)
        {
            var texts = await Task.WhenAll(SiteSources.Lists.Select(u => RemoteHttp.GetTextAsync(RemoteHttp.Shared, new Uri(u), MaxListBytes, ListTimeout, 5, "text/plain, */*", ct))).ConfigureAwait(false);
            var torrents = NamesIn(new[] { texts[texts.Length - 1] });
            var all = NamesIn(texts);
            if (all.Count < FewestNames) throw new RemoteFetchException("the lists only have " + all.Count + " names");
            return all.Where(n => torrents.Contains(n) || PageReader.CategoriesOfName(n).Any()).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        internal static HashSet<string> NamesIn(IEnumerable<string> texts)
        {
            var res = new HashSet<string>(SiteSources.Extra, StringComparer.Ordinal);
            foreach (var text in texts)
                using (var lines = new StringReader(text))
                    for (string line; (line = lines.ReadLine()) != null; )
                    {
                        line = line.Trim(JsRegex.Spaces);
                        if (line.Length == 0 || line[0] == '#' || line[0] == '!') continue;
                        var words = line.Split(JsRegex.Spaces, 3, StringSplitOptions.RemoveEmptyEntries);
                        string name = JsRegex.WithoutWww((words[0] != "0.0.0.0" ? words[0] : words.Length > 1 ? words[1] : "").ToLowerInvariant());
                        if (Name.IsMatch(name) && !OnlyNumbers.IsMatch(name)) res.Add(name);
                    }
            res.ExceptWith(SiteSources.Wrong);
            return res;
        }
    }
}
