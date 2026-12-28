using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Sources;
using AceEngine.Streaming;
using AceEngine.Util;

namespace AceEngine.App.Crawl
{
    /// <summary>
    /// Reads the M3U lists that the IPTV servers link to and keeps the channels in Spanish that are sending. The servers have no search that returns channels: they are pages, and some of them link to lists.
    /// What has already been looked at is kept, so that after a pause it goes on where it was left.
    /// </summary>
    internal sealed class ListFinder
    {
        private const int PagesPerStep = 12, ListsPerSite = 40, MaxChannels = 2000, TriesPerChannel = 5, MaxLinks = 5000, Enough = 100000, PerServer = 4, ChannelsAtOnce = 6;                      // more at once take the same time and leave good ones out
        private static readonly TimeSpan PerChannel = TimeSpan.FromSeconds(15);
        private static readonly string[] Words = { "m3u", "lista m3u españa", "spain", "canales" };
        private static readonly Regex Href = JsRegex.Of(@"href\s*=\s*[""']?([^""'\s>]{4,1000})", "i"), Written = JsRegex.Of(@"https?://[^\s""'<>\\]{6,1000}", "i"),
            NotPage = JsRegex.Of(@"\.(css|js|png|jpe?g|gif|svg|webp|ico|woff2?|xml|json|pdf|zip|apk|m3u8?)$|/(feed|wp-json|wp-admin|wp-login|cart|checkout|my-account|privacy|terms|contact|tag|author)\b", "i"),
            Promising = JsRegex.Of("m3u|lista|playlist|free|gratis|canal|channel|espa|spain|spanish|stream|live|tv", "i"),
            OfSpain = JsRegex.Of(@"\(ES\)"), AmericanStation = JsRegex.Of(@"^[KW][A-Z]{2,3}\b"),                // KATC, WABC: they are called like that by law
            SaysSpanish = JsRegex.Of(@"\bespa[nñ]|\bspain|\bspanish|\bcastellano|\blatino", "i"),
            Lands = JsRegex.Of(@"^\W*(argentina|m[eé]xico|colombia|chile|per[uú]|venezuela|uruguay|ecuador|bolivia|paraguay|costa rica|panam[aá]|honduras|guatemala|nicaragua|el salvador|cuba|puerto rico|(rep[uú]blica )?dominican[a ].{0,10})\W*$", "i"),
            Account = JsRegex.Of(@"[?&](username|password)=|/get\.php|^https?://[^/]*@|^https?://[^/]+/(live/)?[^/]{4,}/[^/]{4,}/\d+(\.\w+)?$", "i");

        private readonly ConcurrentDictionary<string, List<LinkEntry>> _sites = new ConcurrentDictionary<string, List<LinkEntry>>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, bool> _answers = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        private int _reached;
        /// <summary>Downloads a page and takes from it what is wanted; null if it does not arrive.</summary>
        private delegate Task<PageLinks> Fetch(string address, bool list, Func<FetchedPage, PageLinks> read);

        /// <summary>Pages at once.</summary>
        public int AtOnce = 40;
        internal bool AllowInside;
        /// <summary>Whether a channel is really sending: many servers answer with a list of pieces that are not there.</summary>
        internal Func<string, CancellationToken, Task<bool>> Sends = SendsAsync;
        /// <summary>Servers whose front page has arrived: with none, it is the network.</summary>
        public int Reached { get { return Volatile.Read(ref _reached); } }

        /// <param name="known">The channels in Spanish that there already are. They say which others are in Spanish, and one of them is only replaced if it is not sending.</param>
        /// <param name="spare">Other addresses of some of them, which are tried before the ones of the servers.</param>
        public async Task<FoundChannels> FindAsync(IReadOnlyList<MacedoniaEntry> servers, IEnumerable<LinkEntry> known, IEnumerable<LinkEntry> spare, CancellationToken ct)
        {
            if (_sites.IsEmpty) Volatile.Write(ref _reached, 0);
            var names = known.GroupBy(e => ChannelNames.Key(e.Name), StringComparer.Ordinal).Where(g => !ChannelNames.IsCommon(g.Key)).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            using (var fetcher = new PageFetcher(HostLookup.Servers(), AllowInside, true))
            using (var gate = new SemaphoreSlim(Math.Max(1, AtOnce)))
            using (var few = new SemaphoreSlim(Math.Max(1, Math.Min(AtOnce, ChannelsAtOnce))))
            {
                // the page is read with its turn still taken: there are never more in memory than AtOnce
                Fetch get = async (address, list, read) =>
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try { return read(await fetcher.GetAsync(address, ct, list).ConfigureAwait(false)); }
                    catch (PageFetchException) { ct.ThrowIfCancellationRequested(); return null; }
                    finally { gate.Release(); }
                };
                await Task.WhenAll(servers.Where(s => !_sites.ContainsKey(s.Domain)).Select(async s =>
                {
                    // the turns of a server are taken before the ones of all, so that nobody has one of these while waiting
                    using (var its = new SemaphoreSlim(PerServer))
                        try
                        {
                            _sites[s.Domain] = await LookAsync(s, names, async (address, list, read) =>
                            {
                                await its.WaitAsync(ct).ConfigureAwait(false);
                                try { return await get(address, list, read).ConfigureAwait(false); }
                                finally { its.Release(); }
                            }).ConfigureAwait(false);
                        }
                        catch (RegexMatchTimeoutException) { _sites[s.Domain] = new List<LinkEntry>(); }                 // a page made to keep a program busy
                })).ConfigureAwait(false);

                Func<string, Task<bool>> sends = async address =>
                {
                    bool yes;
                    if (_answers.TryGetValue(address, out yes)) return yes;
                    await few.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        bool answers = false, video = false, list = false;
                        await get(address, false, page =>
                        {
                            answers = page.Status >= 200 && page.Status < 300; video = page.Type.StartsWith("video/", StringComparison.OrdinalIgnoreCase); list = IsList(page.Html);
                            return null;
                        }).ConfigureAwait(false);
                        yes = answers && (video || list
                                && (await Sends(address, ct).ConfigureAwait(false) || await Sends(address, ct).ConfigureAwait(false)));      // a slow one does not always make it the first time
                    }
                    finally { few.Release(); }
                    ct.ThrowIfCancellationRequested();
                    return _answers[address] = yes;
                };
                var res = new FoundChannels();
                var first = new HashSet<string>(spare.Select(e => e.Url), StringComparer.Ordinal);
                var wanted = LinkList.Dedupe(spare.Concat(servers.SelectMany(s => _sites[s.Domain]))).GroupBy(e => ChannelNames.Key(e.Name), StringComparer.Ordinal).Take(MaxChannels).ToList();
                var chosen = await Task.WhenAll(wanted.Select(async same =>
                {
                    List<LinkEntry> already;
                    if (names.TryGetValue(same.Key, out already))
                        foreach (var e in already) if (await sends(e.Url).ConfigureAwait(false)) return null;
                    foreach (var e in same.OrderBy(e => !first.Contains(e.Url)).ThenBy(e => e.Country != "es").Take(TriesPerChannel))
                        if (await sends(e.Url).ConfigureAwait(false))
                        {
                            if (already != null) { e.Group = already[0].Group; lock (res.Silent) res.Silent.UnionWith(already.Select(a => a.Url)); }
                            return e;
                        }
                    return null;
                })).ConfigureAwait(false);
                res.Entries = chosen.Where(e => e != null).ToList();
                _sites.Clear(); _answers.Clear();                                    // it is only kept for a pause: the next time everything is looked at again
                return res;
            }
        }

        private static async Task<bool> SendsAsync(string address, CancellationToken ct)
        {
            using (var late = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                late.CancelAfter(PerChannel);
                try
                {
                    using (var s = await HlsSession.OpenAsync(address, null, late.Token).ConfigureAwait(false))
                    {
                        if (s == null) return false;
                        using (var r = await s.OpenReaderAsync(0, late.Token).ConfigureAwait(false))
                        {
                            var b = new byte[32 * 1024];
                            int all = 0, n;
                            while (all < Enough && (n = await r.ReadAsync(b, 0, b.Length, late.Token).ConfigureAwait(false)) > 0) all += n;
                            return all >= Enough;
                        }
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { AceLog.Debug("macedonia", "a channel does not start: " + ex.GetType().Name); return false; }
            }
        }

        /// <summary>What is wanted of a page, so that the page itself does not have to be kept: there are thousands, of up to 500 KB.</summary>
        private sealed class PageLinks { public string Host; public List<string> Pages = new List<string>(), Lists = new List<string>(); }

        /// <summary>The front page, what it finds and the most promising pages that they link to, two steps deep.</summary>
        private async Task<List<LinkEntry>> LookAsync(MacedoniaEntry server, IDictionary<string, List<LinkEntry>> names, Fetch get)
        {
            Uri front;
            if (!Movies.ServerMovieSource.TryParseAddress(server.Domain, out front)) return new List<LinkEntry>();
            var asks = new List<Uri> { front };
            var recipe = MacedoniaStore.SearchRecipe(server);
            if (recipe != null) asks.AddRange(Words.Select(w => MacedoniaStore.ComposeSearchUrl(server, recipe, w)).Where(u => u != null));
            var pages = (await Task.WhenAll(asks.Select(u => get(u.AbsoluteUri, false, LinksOf))).ConfigureAwait(false)).Where(p => p != null).ToList();
            if (pages.Count == 0) return new List<LinkEntry>();
            Interlocked.Increment(ref _reached);
            string host = pages[0].Host;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal), linked = new HashSet<string>(StringComparer.Ordinal), lists = new HashSet<string>(StringComparer.Ordinal);
            var inner = new List<string>();                                          // in the order they were found, like lists
            var ordered = new List<string>();
            Action<IEnumerable<PageLinks>> take = some =>
            {
                foreach (var p in some)
                {
                    if (p.Host == host) inner.AddRange(p.Pages.Where(linked.Add));
                    ordered.AddRange(p.Lists.Where(lists.Add));
                }
            };
            take(pages);
            for (int step = 0; step < 2; step++)
            {
                var next = inner.Where(a => !seen.Contains(a)).OrderByDescending(a => Promising.Matches(new Uri(a).AbsolutePath).Count).Take(PagesPerStep).ToList();
                seen.UnionWith(next);
                take((await Task.WhenAll(next.Select(a => get(a, false, LinksOf))).ConfigureAwait(false)).Where(p => p != null));
            }
            var channels = new List<LinkEntry>[Math.Min(ListsPerSite, ordered.Count)];
            await Task.WhenAll(channels.Select((_, i) => get(ordered[i], true, page =>
            {
                if (IsList(page.Html)) channels[i] = ChannelsOf(page.Html, page.Address.Text).Where(e => IsSpanish(e, names)).ToList();
                return null;
            }))).ConfigureAwait(false);
            return channels.Where(c => c != null).SelectMany(c => c).ToList();
        }

        private static PageLinks LinksOf(FetchedPage page)
        {
            var res = new PageLinks { Host = page.Address.Host };
            Uri from, to;
            if (!Uri.TryCreate(page.Address.Text, UriKind.Absolute, out from)) return res;
            string text = page.Html.Replace("\\/", "/");
            var once = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in Href.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value).Concat(Written.Matches(text).Cast<Match>().Select(m => m.Value)).Take(MaxLinks))
            {
                if (!once.Add(a) || !Uri.TryCreate(from, WebUtility.HtmlDecode(a), out to) || !RemoteHttp.IsHttp(to)) continue;
                if (MayBeList(to)) res.Lists.Add(to.AbsoluteUri);
                if (to.Host == res.Host && to.Query.Length == 0 && to.AbsolutePath.Length > 2 && !NotPage.IsMatch(to.AbsolutePath)) res.Pages.Add(to.GetLeftPart(UriPartial.Path));
            }
            return res;
        }

        private static bool MayBeList(Uri u)
        {
            return !Account.IsMatch(u.AbsoluteUri) && (u.AbsolutePath.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase) || u.AbsolutePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                || u.Query.IndexOf("m3u", StringComparison.OrdinalIgnoreCase) >= 0 || u.Host.StartsWith("raw.", StringComparison.Ordinal) || u.Host.Contains("paste"));
        }

        private static bool IsList(string text) { return text.TrimStart('\uFEFF', ' ', '\r', '\n').StartsWith("#EXT", StringComparison.OrdinalIgnoreCase); }

        /// <summary>The channels of a list, without those whose address carries the user and password of somebody and those that want to be asked by a certain program.</summary>
        internal static IEnumerable<LinkEntry> ChannelsOf(string list, string address)
        {
            int end = list.LastIndexOf('\n');
            if (list.Length >= PageFetcher.MaxBytes && end > 0) list = list.Substring(0, end);                      // the last address may be cut, and it would be another one
            return M3uParser.Parse(list, address).Where(e => e.Kind == LinkKind.HttpStream && !e.Picky && !Account.IsMatch(e.Url));
        }

        /// <summary>By what the list says, by a mark in the name or by being called like one that is. These lists hardly ever say the language.</summary>
        internal static bool IsSpanish(LinkEntry e, IDictionary<string, List<LinkEntry>> names)
        {
            string said = e.Language.Length > 0 ? e.Language : ChannelLanguages.Detect(e.Name, e.Name, e.Group ?? "", null, e.Country.Length > 0 ? new[] { e.Country } : null);
            if (e.Country.Length == 0 && OfSpain.IsMatch(e.Name)) e.Country = "es";
            if (said.Length > 0 && said != "es") return false;
            return said == "es" && !AmericanStation.IsMatch(e.Name) || SaysSpanish.IsMatch(e.Name + " | " + e.Group) || Lands.IsMatch(e.Group ?? "") || names.ContainsKey(ChannelNames.Key(e.Name));
        }
    }

    /// <summary>What has been found: the channels, and the addresses of the ones that they replace because they are not sending.</summary>
    internal sealed class FoundChannels
    {
        public List<LinkEntry> Entries = new List<LinkEntry>();
        public readonly HashSet<string> Silent = new HashSet<string>(StringComparer.Ordinal);
    }
}
