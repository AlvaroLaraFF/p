using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Movies;
using AceEngine.App.Tv;
using AceEngine.Links;
using AceEngine.Util;

namespace AceEngine.App
{
    /// <summary>
    /// Adapts a Macedonia entry (any server with a search recipe) as an IMovieSource for torrent search.
    /// Understands: the P! JSON format (results[].releases[]), generic JSON with links, M3U,
    /// and HTML pages with .torrent / magnet: links.
    /// </summary>
    public sealed class MacedoniaMovieSource : IMovieSource
    {
        private const string Tag = "find";
        private const int MaxBytes = 2 * 1024 * 1024, MaxResults = 100, MaxRedirects = 6;
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(18);
        private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(12);
        /// <summary>What the other questions are waited for since the first one is answered: MovieSearch drops a source that goes past its deadline, with all it had.</summary>
        internal TimeSpan Patience = TimeSpan.FromSeconds(3);
        private static readonly Regex TorrentHref = new Regex(@"href\s*=\s*[""']?([^""'\s>]*\.torrent[^""'\s>]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MagnetHref = new Regex(@"(?:href|data-href|data-url|data-magnet|value)\s*=\s*[""']?(magnet:\?[^""'\s>]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MagnetInText = new Regex(@"magnet:\?xt=urn:btih:[a-fA-F0-9]{32,40}[^""'\s<]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DetailLink = new Regex(
            @"<a\b[^>]*href\s*=\s*[""']?(/[^""'\s>]*(?:torrent|download|details?|release|magnet)[^""'\s>]*)[""'\s>][^>]*>([^<]{2,120})</a>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        internal static readonly Regex ResultLink = new Regex(
            @"<a\b[^>]*href\s*=\s*[""']?((?:/|https?://)[^""'\s>]+)[""'\s>][^>]*>(.+?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        private static readonly Regex SizePattern = new Regex(@"(\d+(?:\.\d+)?\s*(?:GB|MB|GiB|MiB|KB|TB))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex QualityInName = new Regex(@"(?:720p?|1080p?|2160p?|4k|bluray|dvdrip|webrip|web-?dl|bdrip|hdtv|hdrip|x264|x265|hevc|av1|aac|dts|atmos|remux|uhd)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MediaExtInName = new Regex(@"\.(?:mkv|mp4|avi|wmv|flv|mov|m4v|ts)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly MacedoniaEntry _entry;
        private readonly Recipe _recipe;
        /// <summary>A title can have dozens of releases, each with its page: they are not all asked for at once.</summary>
        private readonly SemaphoreSlim _pages = new SemaphoreSlim(6);

        public string Name { get; private set; }
        /// <summary>How the log calls it: a number, not its address.</summary>
        internal string Label = "S??";

        public MacedoniaMovieSource(MacedoniaEntry entry)
        {
            _entry = entry;
            _recipe = MacedoniaStore.SearchRecipe(entry);
            Name = entry.Domain;
        }

        public async Task<IReadOnlyList<MovieItem>> SearchAsync(MovieQuery query, int max, CancellationToken ct)
        {
            if (_recipe == null) return new MovieItem[0];
            var asks = Words(query).Select(w => AskAsync(w, query, ct)).ToList();
            var all = Task.WhenAll(asks);
            var waiting = asks.ToList();
            while (waiting.Count > 0 && !asks.Any(a => a.Status == TaskStatus.RanToCompletion)) waiting.Remove(await Task.WhenAny(waiting).ConfigureAwait(false));
            await Task.WhenAny(all, Task.Delay(Patience, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var ignored = all.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            var answered = asks.Where(a => a.Status == TaskStatus.RanToCompletion).ToList();
            if (answered.Count < asks.Count) AceLog.Info(Tag, Label + ": " + answered.Count + " of " + asks.Count + " questions answered (" + string.Join(", ", asks.Where(a => a.Status != TaskStatus.RanToCompletion).Select(a => a.IsFaulted ? a.Exception.InnerException.Message : "waiting")) + ")");
            if (answered.Count == 0) return await asks[0].ConfigureAwait(false);                              // none did: this throws why
            var seen = new HashSet<string>(StringComparer.Ordinal);
            // the episode before its season, and that before a page of the series that may have it
            return answered.SelectMany(a => a.Result).Where(i => seen.Add(i.Id.Length > 0 ? i.Releases[0].Link : i.Title + "|" + i.Releases[0].Link)).OrderBy(i => i.Certainty).Take(max).ToList();
        }

        /// <summary>An episode is kept with its number, inside its season, or under the name the site gives to the seasons in its language: that one is asked for with the title only.</summary>
        private static IEnumerable<string> Words(MovieQuery q)
        {
            if (q.Season.HasValue)
            {
                var s = q.Title + " S" + q.Season.Value.ToString("00", CultureInfo.InvariantCulture);
                if (q.Episode.HasValue) yield return s + "E" + q.Episode.Value.ToString("00", CultureInfo.InvariantCulture);
                yield return s;
            }
            yield return q.Title;
        }

        private async Task<IReadOnlyList<MovieItem>> AskAsync(string words, MovieQuery query, CancellationToken ct)
        {
            var url = MacedoniaStore.ComposeSearchUrl(_entry, _recipe, words);
            if (url == null) return new MovieItem[0];
            string text;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(Timeout);
                text = await RemoteHttp.GetTextAsync(RemoteHttp.Shared, url, MaxBytes, Timeout, MaxRedirects, "*/*", cts.Token).ConfigureAwait(false);
            }
            var named = ParseMovies(text, MaxResults, query.Title);
            int numbered = named.Count(i => i.Mark != null);
            var items = named.Where(i => Fits(i, query)).ToList();
            if (named.Count > 0) AceLog.Info(Tag, Label + ": asked for the " + (words == query.Title ? "title" : query.Episode.HasValue && words.EndsWith("E" + query.Episode.Value.ToString("00", CultureInfo.InvariantCulture), StringComparison.Ordinal) ? "episode" : "season") + ", " + named.Count + " results with the name, " + numbered + " with a season, " + items.Count + " can have it (" + items.Count(i => i.Certainty == 0) + " sure, " + items.Count(i => i.Certainty == 1) + " inside, " + items.Count(i => i.Certainty == 2) + " perhaps)");
            foreach (var r in items.SelectMany(i => i.Releases)) { r.Link = Absolute(url, r.Link); r.Source = Name; }
            return items;
        }

        /// <summary>Whether it has what is asked for; if it does, it becomes that: the season with the episode inside is one more way of watching the episode.</summary>
        private static bool Fits(MovieItem i, MovieQuery q)
        {
            if (!q.Season.HasValue) return true;
            if (i.Mark == null && i.Id.Length == 0 || i.Mark != null && !i.Mark.Has(q.Season.Value, q.Episode)) return false;
            i.Certainty = i.Mark == null ? 2 : i.Mark.OneEpisode.HasValue ? 0 : 1;
            i.Season = q.Season; i.Episode = q.Episode;
            foreach (var r in i.Releases) { r.Season = q.Season; r.Episode = q.Episode; }
            return true;
        }

        public async Task<IReadOnlyList<MovieRelease>> GetReleasesAsync(MovieItem item, CancellationToken ct)
        {
            // without an Id the search already gave the links; with it, they are in the page of the release
            if (item.Id.Length == 0) return item.Releases;
            Uri page;
            if (!Uri.TryCreate(item.Releases[0].Link, UriKind.Absolute, out page)) return new MovieRelease[0];
            await _pages.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var html = await RemoteHttp.GetTextAsync(RemoteHttp.Shared, page, MaxBytes, PageTimeout, MaxRedirects, "*/*", ct).ConfigureAwait(false);
                int? year = item.Season.HasValue ? null : PageYear(html);                                    // that of a series is the one of any of its seasons
                if (year.HasValue && item.Year.HasValue && Math.Abs(year.Value - item.Year.Value) > 1) return new MovieRelease[0];      // another film with the same name
                var releases = ParseDetailPage(html, item, Name);
                if (AceLog.IsEnabled(LogLevel.Info)) AceLog.Info(Tag, Label + ": page with " + ParseDetailPage(html, new MovieItem()).Count + " links, " + releases.Count + " of what was asked for" + (item.Season.HasValue ? item.Certainty == 2 ? " (page of the series)" : item.Certainty == 1 ? " (page of the season)" : " (page of the episode)" : ""));
                var said = releases.Any(r => r.Traits.Audio.Count == 0 || r.Traits.Subtitles.Count == 0) ? ReleaseTraits.InPage(html) : ReleaseTraits.None;
                foreach (var r in releases) { r.Link = Absolute(page, r.Link); r.Season = item.Season; r.Episode = item.Episode; r.Traits = r.Traits.Or(said); }
                return releases;
            }
            finally { _pages.Release(); }
        }

        /// <summary>The pages link to what is theirs with a path.</summary>
        private static string Absolute(Uri page, string link)
        {
            Uri u;
            return link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) || !Uri.TryCreate(page, link, out u) ? link : u.AbsoluteUri;
        }

        private static readonly Regex PageTitle = new Regex(@"<title[^>]*>[^<]*?\(((?:19|20)[0-9]{2})\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The year in brackets in the title of a page: a list of results often gives only the name.</summary>
        private static int? PageYear(string html)
        {
            var m = PageTitle.Match(html);
            return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : (int?)null;
        }

        /// <summary>A page can have the film in several qualities: each magnet says its own in its name.</summary>
        private static MovieRelease FromMagnet(string link, string quality, string tag, long? size, int? seeds, string source)
        {
            MagnetLink m; string err;
            var name = MagnetLink.TryParse(link, out m, out err) ? m.DisplayName ?? "" : "";
            var q = MovieText.QualityFromName(name); var t = MovieText.SourceTagFromName(name);
            return new MovieRelease { Link = link, Quality = q.Length > 0 ? q : quality, Tag = t.Length > 0 ? t : tag, SizeBytes = q.Length > 0 && q != quality ? null : size, Seeds = seeds, Source = source, Traits = ReleaseTraits.In(name) };
        }

        internal static IReadOnlyList<MovieRelease> ParseDetailPage(string html, MovieItem item, string source = "")
        {
            var releases = new List<MovieRelease>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var quality = item.Releases != null && item.Releases.Count > 0 ? item.Releases[0].Quality : MovieText.QualityFromName(item.Title) ?? "";
            var tag = item.Releases != null && item.Releases.Count > 0 ? item.Releases[0].Tag : MovieText.SourceTagFromName(item.Title);
            var size = item.Releases != null && item.Releases.Count > 0 ? item.Releases[0].SizeBytes : null;
            var traits = item.Releases != null && item.Releases.Count > 0 ? item.Releases[0].Traits : ReleaseTraits.None;

            foreach (Match m in MagnetHref.Matches(html))
            {
                var link = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (seen.Add(link)) releases.Add(FromMagnet(link, quality, tag, size, FindSeeds(html, m.Index), source));
            }
            foreach (Match m in MagnetInText.Matches(html))
            {
                var link = WebUtility.HtmlDecode(m.Value);
                if (seen.Add(link)) releases.Add(FromMagnet(link, quality, tag, size, FindSeeds(html, m.Index), source));
            }
            foreach (Match m in TorrentHref.Matches(html))
            {
                var link = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (seen.Add(link)) releases.Add(new MovieRelease { Link = link, Quality = quality, Tag = tag, SizeBytes = size, Seeds = FindSeeds(html, m.Index), Source = source, Traits = ReleaseTraits.In(NameOf(link)) });
            }
            foreach (var r in releases) r.Traits = r.Traits.Or(traits);

            // the page of a season, or of a series, has the links of all its episodes
            return !item.Season.HasValue ? releases : releases.Where(r =>
            {
                var mark = EpisodeMark.In(NameOf(r.Link));
                return mark == null ? item.Mark != null : mark.Has(item.Season.Value, item.Episode);
            }).ToList();
        }

        internal static string NameOf(string link)
        {
            MagnetLink m; string err;
            return MagnetLink.TryParse(link, out m, out err) ? m.DisplayName ?? "" : Uri.UnescapeDataString(link.Substring(link.LastIndexOf('/') + 1));
        }

        private static readonly Regex SeedPattern = new Regex(
            @"(?<![\p{L}\p{N}])(?:seed(?:er)?s?|SE)\s*[:=]?\s*(\d{1,7})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static int? FindSeeds(string html, int nearIndex)
        {
            int start = Math.Max(0, nearIndex - 500);
            int len = Math.Min(html.Length - start, 1000);
            var ctx = html.Substring(start, len);
            var m = SeedPattern.Match(ctx);
            return m.Success ? (int?)int.Parse(m.Groups[1].Value) : null;
        }

        /// <param name="wanted">What was searched: the links that name it are results, even if they say nothing else, and those that do not are something else of the page. Null = not known.</param>
        internal static IReadOnlyList<MovieItem> ParseMovies(string text, int max, string wanted = null)
        {
            if (string.IsNullOrEmpty(text)) return new MovieItem[0];
            var t = text.TrimStart();
            if (t.Length == 0) return new MovieItem[0];

            // JSON: try the native P! format first (results[].releases[])
            if (t[0] == '{' || t[0] == '[')
            {
                object root;
                if (!MiniJson.TryParse(t, out root)) return new MovieItem[0];
                var items = TryParseNativeJson(root, max);
                if (items.Count > 0) return items;
                return ParseGenericJsonAsMovies(root, max, wanted);
            }

            // HTML: extract torrent/magnet links
            if (t.IndexOf("<", StringComparison.Ordinal) >= 0)
                return ParseHtmlAsMovies(t, max, wanted);

            return new MovieItem[0];
        }

        private static List<MovieItem> TryParseNativeJson(object root, int max)
        {
            var o = MiniJson.AsObject(root);
            if (o == null) return new List<MovieItem>();
            var results = MiniJson.GetArray(o, "results");
            if (results == null) return new List<MovieItem>();
            var res = new List<MovieItem>();
            foreach (var r in results)
            {
                if (res.Count >= max) break;
                var d = MiniJson.AsObject(r);
                if (d == null) continue;
                var title = RemoteResultParser.Clean(MiniJson.GetString(d, "title"), 200);
                if (title.Length == 0) continue;
                var relArr = MiniJson.GetArray(d, "releases");
                if (relArr == null || relArr.Count == 0) continue;
                var releases = new List<MovieRelease>();
                foreach (var x in relArr.Take(50))
                {
                    var rel = ParseNativeRelease(MiniJson.AsObject(x));
                    if (rel != null) releases.Add(rel);
                }
                if (releases.Count == 0) continue;
                long? yearLong = MiniJson.GetLong(d, "year");
                res.Add(new MovieItem
                {
                    Title = title, Year = yearLong.HasValue && yearLong >= 1870 && yearLong <= 2100 ? (int?)yearLong : null,
                    Description = RemoteResultParser.Clean(MiniJson.GetString(d, "description"), 2000), Releases = releases
                });
            }
            return res;
        }

        private static MovieRelease ParseNativeRelease(Dictionary<string, object> d)
        {
            if (d == null) return null;
            string link = null;
            var magnet = (MiniJson.GetString(d, "magnet") ?? "").Trim();
            MagnetLink m; string err;
            if (magnet.Length > 0 && magnet.Length <= 8192 && MagnetLink.TryParse(magnet, out m, out err)) link = magnet;
            if (link == null)
            {
                var torrent = (MiniJson.GetString(d, "torrent") ?? "").Trim();
                Uri u;
                if (torrent.Length > 0 && torrent.Length <= 2048 && Uri.TryCreate(torrent, UriKind.Absolute, out u) && RemoteHttp.IsHttp(u)) link = torrent;
            }
            if (link == null) return null;
            var file = MiniJson.GetString(d, "file");
            if (string.IsNullOrWhiteSpace(file) || file.Length > 1024) file = null;
            var quality = RemoteResultParser.Clean(MiniJson.GetString(d, "quality"), 16);
            if (quality.Length == 0) quality = MovieText.QualityFromName(file ?? link);
            long? size = MiniJson.GetLong(d, "size");
            long? seeds = MiniJson.GetLong(d, "seeds");
            var tag = RemoteResultParser.Clean(MiniJson.GetString(d, "tag"), 16);
            if (tag.Length == 0) tag = MovieText.SourceTagFromName(file ?? link);
            return new MovieRelease
            {
                Link = link, FilePath = file, Quality = quality, Tag = tag,
                Container = file == null ? "" : MimeTypes.GetExtension(file).ToLowerInvariant(),
                Language = RemoteResultParser.Clean(MiniJson.GetString(d, "language"), 40), Traits = ReleaseTraits.In(file, NameOf(link)),
                SizeBytes = size > 0 ? size : null, Seeds = seeds.HasValue && seeds >= 0 && seeds <= int.MaxValue ? (int?)seeds : null
            };
        }

        private static List<MovieItem> ParseGenericJsonAsMovies(object root, int max, string wanted)
        {
            var items = FindJsonArray(root);
            if (items == null) return new List<MovieItem>();
            var res = new List<MovieItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                if (res.Count >= max) break;
                var d = MiniJson.AsObject(item);
                if (d == null) continue;
                string link = FindLink(d);
                if (link == null || !seen.Add(link)) continue;
                string name = FindName(d);
                if (name.Length == 0) name = link.Length > 80 ? link.Substring(0, 80) : link;
                if (wanted != null && !Names(name, wanted)) continue;
                var quality = MovieText.QualityFromName(name) ?? "";
                res.Add(Item(name, new MovieRelease { Link = link, Quality = quality, Tag = MovieText.SourceTagFromName(name), Traits = ReleaseTraits.In(name) }));
            }
            return res;
        }

        /// <summary>It has all the words of what was searched.</summary>
        private static bool Names(string text, string wanted)
        {
            var words = new HashSet<string>(MovieText.Key(text).Split(' '));
            return MovieText.Key(wanted).Split(' ').All(words.Contains);
        }

        private static List<MovieItem> ParseHtmlAsMovies(string html, int max, string wanted)
        {
            var res = new List<MovieItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Magnet links in href, data-attributes, or inline in text/JS
            foreach (Match m in MagnetHref.Matches(html))
                AddMagnet(res, seen, WebUtility.HtmlDecode(m.Groups[1].Value), max, wanted);
            foreach (Match m in MagnetInText.Matches(html))
                AddMagnet(res, seen, WebUtility.HtmlDecode(m.Value), max, wanted);

            // 2. Direct .torrent file links
            foreach (Match m in TorrentHref.Matches(html))
            {
                if (res.Count >= max) break;
                var link = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (!seen.Add(link)) continue;
                var name = RemoteResultParser.Clean(Uri.UnescapeDataString(link.Split('/').LastOrDefault() ?? "torrent").Replace(".torrent", ""), 200);
                if (name.Length == 0) name = "torrent";
                if (wanted != null && !Names(name, wanted)) continue;
                res.Add(Item(name, new MovieRelease { Link = link, Quality = MovieText.QualityFromName(name) ?? "", Tag = MovieText.SourceTagFromName(name), Traits = ReleaseTraits.In(name) }));
            }

            // 3. Detail page links with explicit torrent/download/details paths — require a numeric ID to skip category links
            if (res.Count < max)
            {
                foreach (Match m in DetailLink.Matches(html))
                {
                    if (res.Count >= max) break;
                    var path = m.Groups[1].Value;
                    if (!HasDigit.IsMatch(path)) continue;
                    var title = RemoteResultParser.Clean(StripTags(m.Groups[2].Value), 200);
                    if (title.Length < 6 || title.Split(' ').Length < 2 || wanted != null && !Names(title, wanted)) continue;
                    if (!seen.Add(path)) continue;
                    AddDetailItem(res, seen, path, title, html, m.Index, m.Length);
                }
            }

            // 4. Heuristic: links whose titles look like media files (have quality/resolution/codec patterns)
            if (res.Count < max)
            {
                foreach (Match m in ResultLink.Matches(html))
                {
                    if (res.Count >= max) break;
                    var path = m.Groups[1].Value;
                    if (path.Length < 2 || path == "/") continue;
                    if (path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var title = RemoteResultParser.Clean(StripTags(m.Groups[2].Value), 200);
                    if (wanted != null)
                    {
                        // the filters and the pages of the search carry it in their address
                        int query = path.IndexOf('?');
                        if (!Names(title, wanted) || query >= 0 && Names(Uri.UnescapeDataString(path.Substring(query).Replace('+', ' ')), wanted)) continue;
                        if (seen.Add(path)) AddDetailItem(res, seen, path, title, html, m.Index, m.Length);
                        continue;
                    }
                    if (title.Length < 8) continue;
                    bool hasQuality = QualityInName.IsMatch(title);
                    bool hasMediaExt = MediaExtInName.IsMatch(title);
                    if (!hasQuality && !hasMediaExt) continue;
                    bool hasReleaseFmt = title.IndexOf('.') >= 0 || title.IndexOf('_') >= 0 || title.IndexOf('[') >= 0;
                    if (!hasReleaseFmt && title.Length < 16) continue;                          // "Full HD (1080p)" is a category
                    // only now: the poster of a result is often a link of its own, without text, to the same page
                    if (seen.Add(path)) AddDetailItem(res, seen, path, title, html, m.Index, m.Length);
                }
            }

            return res;
        }

        private static readonly Regex HasDigit = new Regex(@"\d", RegexOptions.CultureInvariant);
        private static readonly string[] NavPaths = { "/category", "/tag", "/lista", "/list", "/genre", "/page", "/contact", "/about",
            "/faq", "/login", "/register", "/user", "/profile", "/settings", "/feed", "/rss", "/help",
            "/forum", "/news", "/blog", "/legal", "/privacy", "/terms", "/dmca", "/api", "/search" };

        private static bool IsResultPath(string path)
        {
            if (path.Length < 5 || path == "/") return false;
            if (path.StartsWith("/css", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/js", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/img", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/static", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/favicon", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                return false;
            foreach (var nav in NavPaths)
                if (path.StartsWith(nav, StringComparison.OrdinalIgnoreCase)) return false;
            // Must have a numeric ID or at least 3 segments or end with .html/.php
            if (HasDigit.IsMatch(path)) return true;
            if (path.Count(c => c == '/') >= 3) return true;
            if (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".php", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void AddDetailItem(List<MovieItem> res, HashSet<string> seen, string path, string title, string html, int matchIndex, int matchLength)
        {
            // the text is sometimes cut or only the name, and the address has the rest: "/film-2008-web-dl-1080p/"
            var slug = path.Split('?')[0].TrimEnd('/');
            slug = slug.Substring(slug.LastIndexOf('/') + 1).Replace('-', ' ');
            var quality = MovieText.QualityFromName(title);
            if (quality.Length == 0) quality = MovieText.QualityFromName(slug);
            var tag = MovieText.SourceTagFromName(title);
            if (tag.Length == 0) tag = MovieText.SourceTagFromName(slug);
            int ctxStart = Math.Max(0, matchIndex - 20);
            int ctxLen = Math.Min(html.Length - ctxStart, matchLength + 200);
            var sizeCtx = html.Substring(ctxStart, ctxLen);
            var sizeMatch = SizePattern.Match(sizeCtx);
            var seedMatch = SeedPattern.Match(sizeCtx);
            var item = Item(title, new MovieRelease
            {
                Link = WebUtility.HtmlDecode(path), Quality = quality, Tag = tag, Traits = ReleaseTraits.In(title, slug),
                SizeBytes = sizeMatch.Success ? ParseSize(sizeMatch.Value) : null,
                Seeds = seedMatch.Success ? (int?)int.Parse(seedMatch.Groups[1].Value) : null
            });
            item.Id = path;
            int? year; EpisodeMark mark;
            MovieText.FromReleaseName(slug, out year, out mark);
            if (!item.Year.HasValue) item.Year = year;
            if (item.Mark == null) Set(item, mark);
            res.Add(item);
        }

        /// <summary>These servers name files, not films.</summary>
        private static MovieItem Item(string name, MovieRelease release)
        {
            int? year; EpisodeMark mark;
            var item = new MovieItem { Title = MovieText.FromReleaseName(name, out year, out mark), Year = year, Releases = new[] { release } };
            Set(item, mark);
            return item;
        }

        private static void Set(MovieItem item, EpisodeMark mark)
        {
            item.Mark = mark;
            if (mark != null) { item.Season = mark.FirstSeason; item.Episode = mark.OneEpisode; }
        }

        private static void AddMagnet(List<MovieItem> res, HashSet<string> seen, string link, int max, string wanted)
        {
            if (res.Count >= max) return;
            if (!seen.Add(link)) return;
            MagnetLink parsed; string err;
            string name = MagnetLink.TryParse(link, out parsed, out err) && parsed.DisplayName != null
                ? RemoteResultParser.Clean(parsed.DisplayName, 200) : "magnet";
            if (wanted != null && !Names(name, wanted)) return;
            res.Add(Item(name, new MovieRelease { Link = link, Quality = MovieText.QualityFromName(name) ?? "", Tag = MovieText.SourceTagFromName(name), Traits = ReleaseTraits.In(name) }));
        }

        internal static string StripTags(string html)
        {
            return WebUtility.HtmlDecode(Regex.Replace(html, @"<[^>]+>", "")).Trim();
        }

        private static long? ParseSize(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Trim();
            double factor = 1;
            if (s.EndsWith("TB", StringComparison.OrdinalIgnoreCase) || s.EndsWith("TiB", StringComparison.OrdinalIgnoreCase))
                factor = 1024L * 1024 * 1024 * 1024;
            else if (s.EndsWith("GB", StringComparison.OrdinalIgnoreCase) || s.EndsWith("GiB", StringComparison.OrdinalIgnoreCase))
                factor = 1024L * 1024 * 1024;
            else if (s.EndsWith("MB", StringComparison.OrdinalIgnoreCase) || s.EndsWith("MiB", StringComparison.OrdinalIgnoreCase))
                factor = 1024L * 1024;
            else if (s.EndsWith("KB", StringComparison.OrdinalIgnoreCase) || s.EndsWith("KiB", StringComparison.OrdinalIgnoreCase))
                factor = 1024;
            var num = Regex.Match(s, @"[\d.]+");
            double val;
            if (num.Success && double.TryParse(num.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out val) && val > 0)
                return (long)(val * factor);
            return null;
        }

        internal static List<object> FindJsonArray(object root)
        {
            var arr = MiniJson.AsArray(root);
            if (arr != null) return arr;
            var o = MiniJson.AsObject(root);
            if (o == null) return null;
            foreach (var key in new[] { "results", "items", "data", "list", "torrents", "releases", "movies", "entries" })
            {
                arr = MiniJson.GetArray(o, key);
                if (arr != null) return arr;
            }
            // Try any array value
            foreach (var kv in o)
            {
                arr = MiniJson.AsArray(kv.Value);
                if (arr != null && arr.Count > 0) return arr;
            }
            return null;
        }

        private static string FindLink(Dictionary<string, object> d)
        {
            foreach (var key in new[] { "magnet", "link", "url", "torrent", "download", "href", "uri", "src" })
            {
                var v = MiniJson.GetString(d, key);
                if (v != null && v.Length > 5 && v.Length < 4096)
                {
                    v = v.Trim();
                    if (v.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)
                        || v.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)
                        || v.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        return v;
                }
            }
            return null;
        }

        internal static string FindName(Dictionary<string, object> d)
        {
            foreach (var key in new[] { "title", "name", "filename", "label", "text" })
            {
                var v = MiniJson.GetString(d, key);
                if (v != null) { v = RemoteResultParser.Clean(v, 200); if (v.Length > 0) return v; }
            }
            return "";
        }
    }

    /// <summary>
    /// Adapts a Macedonia entry as an IRemoteSearchProvider for IPTV/channel search.
    /// Understands: the P! JSON format, generic JSON with stream URLs, M3U playlists,
    /// and HTML with .m3u8 / acestream: links.
    /// </summary>
    public sealed class MacedoniaChannelProvider : IRemoteSearchProvider
    {
        private const int MaxBytes = 2 * 1024 * 1024, MaxResults = 200;
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);
        private static readonly Regex StreamHref = new Regex(@"href\s*=\s*[""']?([^""'\s>]*\.m3u8?[^""'\s>]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex StreamInText = new Regex(@"https?://[^\s""'<>]+\.m3u8?(?:\?[^\s""'<>]*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex AcestreamHref = new Regex(@"(?:href|data-url|data-src)\s*=\s*[""']?(acestream://[a-fA-F0-9]{40})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ChannelDetailLink = new Regex(
            @"<a\b[^>]*href\s*=\s*[""']?(/[^""'\s>]*(?:channel|stream|live|iptv|player|watch)[^""'\s>]*)[""'\s>][^>]*>([^<]{2,120})</a>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly MacedoniaEntry _entry;
        private readonly Recipe _recipe;

        public string Name { get; private set; }

        public MacedoniaChannelProvider(MacedoniaEntry entry)
        {
            _entry = entry;
            _recipe = MacedoniaStore.SearchRecipe(entry);
            Name = entry.Domain;
        }

        public async Task<IReadOnlyList<RemoteResult>> SearchAsync(string query, CancellationToken ct)
        {
            if (_recipe == null) return new RemoteResult[0];
            var url = MacedoniaStore.ComposeSearchUrl(_entry, _recipe, query);
            if (url == null) return new RemoteResult[0];
            string text;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(Timeout);
                text = await RemoteHttp.GetTextAsync(RemoteHttp.Shared, url, MaxBytes, Timeout, 3, "*/*", cts.Token).ConfigureAwait(false);
            }
            return ParseChannels(text, MaxResults);
        }

        public Task<IReadOnlyList<RemoteResult>> ExploreAsync(string kindId, CancellationToken ct)
        {
            return Task.FromResult((IReadOnlyList<RemoteResult>)new RemoteResult[0]);
        }

        internal static IReadOnlyList<RemoteResult> ParseChannels(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return new RemoteResult[0];
            var t = text.TrimStart();
            if (t.Length == 0) return new RemoteResult[0];

            // JSON
            if (t[0] == '{' || t[0] == '[')
            {
                object root;
                if (!MiniJson.TryParse(t, out root)) return new RemoteResult[0];
                try { return RemoteResultParser.ParseJson(root, max); } catch { }
                return ParseGenericJsonAsChannels(root, max);
            }

            // M3U
            if (t.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase) || t.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
            {
                try { return RemoteResultParser.ParseM3u(t, max); } catch { return new RemoteResult[0]; }
            }

            // HTML
            if (t.IndexOf("<", StringComparison.Ordinal) >= 0)
                return ParseHtmlAsChannels(t, max);

            return new RemoteResult[0];
        }

        private static List<RemoteResult> ParseGenericJsonAsChannels(object root, int max)
        {
            var items = MacedoniaMovieSource.FindJsonArray(root);
            if (items == null) return new List<RemoteResult>();
            var res = new List<RemoteResult>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                if (res.Count >= max) break;
                var d = MiniJson.AsObject(item);
                if (d == null) continue;
                string url = FindStreamUrl(d);
                if (url == null || !seen.Add(url)) continue;
                string name = MacedoniaMovieSource.FindName(d);
                if (name.Length == 0) name = url.Length > 60 ? url.Substring(0, 60) : url;
                res.Add(new RemoteResult { Name = name, Url = url });
            }
            return res;
        }

        private static List<RemoteResult> ParseHtmlAsChannels(string html, int max)
        {
            var res = new List<RemoteResult>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Direct .m3u8/.m3u links in href
            foreach (Match m in StreamHref.Matches(html))
            {
                if (res.Count >= max) break;
                var url = m.Groups[1].Value;
                if (!seen.Add(url)) continue;
                res.Add(new RemoteResult { Name = "stream", Url = url });
            }

            // 2. Stream URLs in text/JS
            foreach (Match m in StreamInText.Matches(html))
            {
                if (res.Count >= max) break;
                var url = m.Value;
                if (!seen.Add(url)) continue;
                res.Add(new RemoteResult { Name = "stream", Url = url });
            }

            // 3. Acestream links
            foreach (Match m in AcestreamHref.Matches(html))
            {
                if (res.Count >= max) break;
                var url = m.Groups[1].Value;
                if (!seen.Add(url)) continue;
                res.Add(new RemoteResult { Name = "acestream", Url = url });
            }

            // 4. Detail links to channel/stream pages (explicit paths)
            foreach (Match m in ChannelDetailLink.Matches(html))
            {
                if (res.Count >= max) break;
                var path = m.Groups[1].Value;
                if (!seen.Add(path)) continue;
                var name = MacedoniaMovieSource.StripTags(m.Groups[2].Value).Trim();
                if (name.Length == 0) name = "channel";
                res.Add(new RemoteResult { Name = RemoteResultParser.Clean(name, 120), Url = path });
            }

            // 5. Heuristic: any link near stream/iptv keywords
            if (res.Count == 0 && (html.IndexOf("stream", StringComparison.OrdinalIgnoreCase) >= 0
                || html.IndexOf("iptv", StringComparison.OrdinalIgnoreCase) >= 0
                || html.IndexOf("m3u", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                foreach (Match m in MacedoniaMovieSource.ResultLink.Matches(html))
                {
                    if (res.Count >= max) break;
                    var path = m.Groups[1].Value;
                    if (path.Length < 3 || path == "/"
                        || path.StartsWith("/css", StringComparison.OrdinalIgnoreCase)
                        || path.StartsWith("/js", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!seen.Add(path)) continue;
                    var name = MacedoniaMovieSource.StripTags(m.Groups[2].Value).Trim();
                    if (name.Length < 3) continue;
                    int ctxStart = Math.Max(0, m.Index - 200);
                    int ctxLen = Math.Min(html.Length - ctxStart, m.Length + 400);
                    var context = html.Substring(ctxStart, ctxLen);
                    if (context.IndexOf("stream", StringComparison.OrdinalIgnoreCase) < 0
                        && context.IndexOf("iptv", StringComparison.OrdinalIgnoreCase) < 0
                        && context.IndexOf("m3u", StringComparison.OrdinalIgnoreCase) < 0
                        && context.IndexOf("channel", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    res.Add(new RemoteResult { Name = RemoteResultParser.Clean(name, 120), Url = path });
                }
            }

            return res;
        }

        private static string FindStreamUrl(Dictionary<string, object> d)
        {
            foreach (var key in new[] { "url", "stream", "link", "src", "source", "href", "uri" })
            {
                var v = MiniJson.GetString(d, key);
                if (v == null) continue;
                v = v.Trim();
                var normalized = RemoteResultParser.NormalizeUrl(v);
                if (normalized != null) return normalized;
                if (v.Length > 5 && v.Length < 4096 &&
                    (v.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || v.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase)
                     || v.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)
                     || v.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
                    return v;
            }
            return null;
        }
    }
}
