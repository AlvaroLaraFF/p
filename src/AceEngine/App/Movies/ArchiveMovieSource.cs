using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>
    /// Films of the Internet Archive with a declared public domain or Creative Commons licence and a torrent. The licence is written by whoever uploads the item, so the search is
    /// also limited to the film collections. Each item has one torrent with all its versions: a release is a file of that torrent.
    /// </summary>
    public sealed class ArchiveMovieSource : IMovieSource
    {
        public const string DefaultBase = "https://archive.org/";
        internal const string Filter = "mediatype:movies AND collection:(feature_films OR silent_films OR animationandcartoons OR open-film-trust)"
            + " AND licenseurl:(*publicdomain* OR *creativecommons*) AND format:\"Archive BitTorrent\"";
        private const int MaxBytes = 4 * 1024 * 1024;
        private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15);

        private readonly HttpClient _http;
        private readonly Uri _base;

        public string Name { get { return "Internet Archive"; } }

        public ArchiveMovieSource(HttpClient http = null, string baseUrl = DefaultBase)
        {
            _http = http ?? RemoteHttp.Shared;
            _base = new Uri(baseUrl);
        }

        /// <summary>The words of the title and the filters, in the search syntax of the Archive. null if the title has no letters or digits.</summary>
        internal static string BuildQuery(MovieQuery query)
        {
            var sb = new StringBuilder();
            foreach (char c in query.Title ?? "") sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');     // lower case: AND, OR and NOT are operators
            var words = sb.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Take(12).ToArray();
            if (words.Length == 0) return null;
            return "title:(" + string.Join(" AND ", words) + ")" + (query.Year.HasValue ? " AND year:" + query.Year.Value.ToString(CultureInfo.InvariantCulture) : "") + " AND " + Filter;
        }

        public async Task<IReadOnlyList<MovieItem>> SearchAsync(MovieQuery query, int max, CancellationToken ct)
        {
            var q = BuildQuery(query);
            if (q == null || query.Season.HasValue || query.Episode.HasValue) return new MovieItem[0];           // only films
            return await AskAsync(q, max, 1, ct).ConfigureAwait(false);
        }

        /// <summary>The most downloaded ones, by pages (the first is 1).</summary>
        internal Task<IReadOnlyList<MovieItem>> PopularAsync(int max, int page, CancellationToken ct) { return AskAsync(Filter, max, page, ct); }

        /// <summary>The picture of an item: a frame of the film or, with luck, its poster.</summary>
        internal async Task<byte[]> GetImageAsync(string id, CancellationToken ct)
        {
            if (!ValidId(id)) return null;
            return await RemoteHttp.GetBytesAsync(_http, new Uri(_base, "services/img/" + id), TmdbClient.MaxImage, HttpTimeout, 3, "image/*", ct).ConfigureAwait(false);
        }

        private async Task<IReadOnlyList<MovieItem>> AskAsync(string q, int max, int page, CancellationToken ct)
        {
            var uri = new Uri(_base, "advancedsearch.php?q=" + Uri.EscapeDataString(q) + "&fl[]=identifier&fl[]=title&fl[]=year&fl[]=description&sort[]=" + Uri.EscapeDataString("downloads desc")
                + "&rows=" + max.ToString(CultureInfo.InvariantCulture) + (page > 1 ? "&page=" + page.ToString(CultureInfo.InvariantCulture) : "") + "&output=json");
            var o = await GetJsonAsync(uri, ct).ConfigureAwait(false);
            var resp = MiniJson.GetObject(o, "response");
            var docs = resp == null ? null : MiniJson.GetArray(resp, "docs");
            if (docs == null) throw new RemoteFetchException("unexpected search response");
            var res = new List<MovieItem>();
            foreach (var x in docs)
            {
                var d = MiniJson.AsObject(x);
                if (d == null || res.Count >= max) continue;
                var id = Text(d, "identifier");
                int y;
                var title = MovieText.SplitYear(RemoteResultParser.Clean(Text(d, "title").Replace('_', ' '), 200), out y);
                if (!ValidId(id) || title.Length == 0) continue;
                long year = Number(d, "year");
                res.Add(new MovieItem { Id = id, Title = title, Year = year > 0 ? (int)year : y > 0 ? y : (int?)null, Description = RemoteResultParser.Clean(StripTags(Text(d, "description")), 2000) });
            }
            return res;
        }

        public async Task<IReadOnlyList<MovieRelease>> GetReleasesAsync(MovieItem item, CancellationToken ct)
        {
            if (!ValidId(item.Id)) return new MovieRelease[0];
            var o = await GetJsonAsync(new Uri(_base, "metadata/" + item.Id), ct).ConfigureAwait(false);
            var files = (MiniJson.GetArray(o, "files") ?? new List<object>()).Select(MiniJson.AsObject).Where(f => f != null).ToList();
            var torrent = files.Where(f => Text(f, "format") == "Archive BitTorrent").Select(f => Text(f, "name")).FirstOrDefault(n => n.Length > 0);
            if (torrent == null) return new MovieRelease[0];
            var link = new Uri(_base, "download/" + item.Id + "/" + Uri.EscapeDataString(torrent)).AbsoluteUri;
            var res = new List<MovieRelease>();
            double longest = files.Select(Seconds).DefaultIfEmpty(0).Max();
            foreach (var f in files)
            {
                var name = Text(f, "name");
                double length = Seconds(f);
                if (length > 0 && length < longest * 0.2) continue;                  // menus and loose bits of a DVD
                long w = Number(f, "width"), h = Number(f, "height"), size = Number(f, "size");
                if (name.Length == 0 || h <= 0 || !MimeTypes.IsVideoExtension(name) || Text(f, "private") == "true") continue;      // sound files come with a size of 0 x 0
                res.Add(new MovieRelease
                {
                    Link = link, FilePath = name, Container = MimeTypes.GetExtension(name).ToLowerInvariant(), Quality = MovieText.Quality(w, h),
                    SizeBytes = size > 0 ? size : (long?)null, Source = Name, Traits = ReleaseTraits.In(name.Substring(name.LastIndexOf('/') + 1))
                });
            }
            return res;
        }

        private async Task<Dictionary<string, object>> GetJsonAsync(Uri uri, CancellationToken ct)
        {
            var text = await RemoteHttp.GetTextAsync(_http, uri, MaxBytes, HttpTimeout, 3, "application/json", ct).ConfigureAwait(false);
            object v;
            var o = MiniJson.TryParse(text, out v) ? MiniJson.AsObject(v) : null;
            if (o == null) throw new RemoteFetchException("malformed JSON");
            return o;
        }

        private static bool ValidId(string id)
        {
            return !string.IsNullOrEmpty(id) && id.Length <= 200 && id != "." && id != ".." && id.All(c => c < 128 && (char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-'));
        }

        /// <summary>The Archive gives the same field as a text, a number or a list, depending on the item.</summary>
        private static string Text(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return "";
            var l = MiniJson.AsArray(v);
            if (l != null) v = l.FirstOrDefault();
            return v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        private static long Number(Dictionary<string, object> d, string key)
        {
            long n;
            return long.TryParse(Text(d, key), NumberStyles.None, CultureInfo.InvariantCulture, out n) ? n : 0;
        }

        /// <summary>'length' comes as seconds ("5752.82") or as "95:51" / "1:35:51"; 0 if there is none.</summary>
        private static double Seconds(Dictionary<string, object> file)
        {
            double total = 0;
            foreach (var part in Text(file, "length").Split(':'))
            {
                double n;
                if (!double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n)) return 0;
                total = total * 60 + n;
            }
            return total;
        }

        private static string StripTags(string html)
        {
            var sb = new StringBuilder(html.Length);
            bool tag = false;
            foreach (char c in html)
            {
                if (c == '<') { tag = true; sb.Append(' '); }
                else if (c == '>' && tag) tag = false;
                else if (!tag) sb.Append(c);
            }
            return System.Net.WebUtility.HtmlDecode(sb.ToString());
        }
    }
}
