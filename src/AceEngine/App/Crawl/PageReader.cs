using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AceEngine.App.Crawl
{
    /// <summary>What the front page of a site says about it: what it is for and how it is searched.</summary>
    internal static class PageReader
    {
        private const int MaxRecipes = 40;

        // ---------------------------------------------------------------- the text
        private static readonly Regex Slash = JsRegex.Of(@"\\(?:\/|u002f|u0026)", "i"), Entity = JsRegex.Of("&(?:amp|colon|quot|apos|#x3a|#34|#x22|#0?39|#x27);", "i"),
            TitleTag = JsRegex.Of("<title[^>]{0,200}>([^<]{0,300})", "i"), Wall = JsRegex.Of(@"^\s*(just a moment|un momento|attention required|ddos-guard)", "i");

        private static string Plain(string t)
        {
            if (t.IndexOf('\\') >= 0) t = Slash.Replace(t, m => m.Value[m.Value.Length - 1] == '6' ? "&" : "/");
            if (t.IndexOf('&') < 0) return t;
            return Entity.Replace(t, m =>
            {
                switch (m.Value.Substring(1, m.Value.Length - 2).ToLowerInvariant())
                {
                    case "amp": return "&";
                    case "colon": case "#x3a": return ":";
                    case "quot": case "#34": case "#x22": return "\"";
                    default: return "'";
                }
            });
        }

        private static string Title(string html) { return JsRegex.First(TitleTag, html) ?? ""; }

        /// <summary>It is the page of whoever protects the site from robots, not the site's.</summary>
        public static bool IsWall(string html) { return Wall.IsMatch(Title(html)); }

        // ---------------------------------------------------------------- how it is searched
        private const string SearchWords = "(?:search|buscar|busca|buscador|busqueda|pesquisa|recherche|cerca|suche|szukaj|poisk|arama|tim-kiem)", Mark = "BUSQUEDA";
        private static readonly Regex SearchPath = JsRegex.Of("(?:^|[/=?&_-])" + SearchWords + "(?:$|[/=?&._-])", "i"),
            SearchParam = JsRegex.Of("^(s|q|query|search|story|keywords?|kw|wd|buscar|busca|busqueda|pesquisa|find|search_?(query|word|words|term|text|key)|searchword)$", "i"),
            Placeholder = JsRegex.Of(@"\{[^{}]{1,60}\}"), Form = JsRegex.Of(@"<form\b", "i"), Post = JsRegex.Of("post", "i"), Field = JsRegex.Of(@"<(?:input|textarea|select)\b[^>]{0,1000}>", "i"),
            FieldName = JsRegex.Of(@"^[\w.[\]-]{1,40}$"), Template = JsRegex.Of("\"(?:target|urlTemplate)\"\\s*:\\s*\"([^\"]{1,300}\\{[^\"{}]{1,60}\\}[^\"]{0,100})\""),
            TemplateOfSearch = JsRegex.Of("search|query|term", "i"), LinkTag = JsRegex.Of(@"<link\b[^>]{0,500}>", "i"), RelSearch = JsRegex.Of(@"\srel=[""']?search\b", "i"),
            Href = JsRegex.Of(@"\shref=[""']?([^""'\s>]{1,500})", "i"), File = JsRegex.Of(@"\.(css|js|png|svg|xml)$", "i"),
            Dle = JsRegex.Of(@"\bdle_root\b|dle_js|\/engine\/(classes|ajax)\/"), WordPress = JsRegex.Of(@"\/wp-(content|includes)\/");
        private static readonly Dictionary<string, Regex> Attributes = new[] { "action", "method", "name", "type", "href" }
            .ToDictionary(a => a, a => JsRegex.Of(@"\s" + a + @"=(?:""([^""]{0,500})""|'([^']{0,500})'|([^""'\s>]{1,500}))", "i"));

        private static string Attribute(string tag, string name)
        {
            var m = Attributes[name].Match(tag);
            return m.Success ? JsRegex.Group(m, 1) ?? JsRegex.Group(m, 2) ?? JsRegex.Group(m, 3) : null;
        }

        private sealed class Recipes
        {
            public readonly List<Recipe> All = new List<Recipe>();
            private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);
            private readonly WebAddress _page;
            public Recipes(WebAddress page) { _page = page; }

            public void Add(string to, string method = "GET", IEnumerable<string> fields = null, string param = null, bool inferred = false)
            {
                var u = All.Count >= MaxRecipes ? null : WebAddress.Parse(Placeholder.Replace(to, Mark), _page);
                if (u == null || !u.IsWeb) return;
                var names = PathShape.ParamsOf(u).Concat(fields ?? new string[0]).Distinct().Take(12).ToArray();
                if (param == null) param = u.Params.Where(p => p.Value.Contains(Mark)).Select(p => p.Key).FirstOrDefault() ?? names.FirstOrDefault(n => SearchParam.IsMatch(n));
                var r = new Recipe
                {
                    Type = "search", Method = method, Host = u.Host == _page.Host ? null : u.Host, Path = PathShape.PathOf(u).Replace(Mark, "{query}").Replace("{titulo}", "{title}"), Params = names,
                    QueryParam = string.IsNullOrEmpty(param) ? null : param, Inferred = inferred
                };
                if (_seen.Add(string.Join("\n", r.Method, r.Host, r.Path, r.QueryParam))) All.Add(r);
            }
        }

        /// <summary>The ways of searching the site that its page declares, in the order in which they are to be tried.</summary>
        public static List<Recipe> SearchRecipes(string html, WebAddress page, out string platform)
        {
            var found = new Recipes(page);
            string t = Plain(html);
            foreach (Match m in Form.Matches(t).Cast<Match>().Take(30))
            {
                int close = t.IndexOf("</form", m.Index, StringComparison.Ordinal);
                string form = JsRegex.Slice(t, m.Index, Math.Min(close < 0 ? int.MaxValue : close, m.Index + 8000)), head = form.Substring(0, form.IndexOf('>') + 1);
                var fields = Field.Matches(form).Cast<Match>().Select(x => new { Name = Attribute(x.Value, "name"), Type = (Attribute(x.Value, "type") ?? "text").ToLowerInvariant() }).ToList();
                if (fields.Any(x => x.Type == "password")) continue;
                var text = fields.FirstOrDefault(x => x.Type == "search") ?? fields.FirstOrDefault(x => x.Type == "text" && SearchParam.IsMatch(x.Name ?? ""));
                if (text == null && !SearchPath.IsMatch(head)) continue;
                string to = Attribute(head, "action");
                found.Add(string.IsNullOrEmpty(to) ? page.Path : to, Post.IsMatch(Attribute(head, "method") ?? "") ? "POST" : "GET",
                    fields.Select(x => x.Name).Where(x => x != null && FieldName.IsMatch(x)), text == null ? null : text.Name);
            }
            foreach (Match m in Template.Matches(t)) if (TemplateOfSearch.IsMatch(m.Groups[1].Value)) found.Add(m.Groups[1].Value);
            foreach (Match m in LinkTag.Matches(t)) if (RelSearch.IsMatch(m.Value)) found.Add(Attribute(m.Value, "href") ?? "/opensearch.xml");
            foreach (Match m in Href.Matches(t))
            {
                var u = WebAddress.Parse(m.Groups[1].Value, page);
                if (u != null && u.Host == page.Host && SearchPath.IsMatch(u.Path + u.Query) && !File.IsMatch(u.Path)) found.Add(u.Text);
            }
            platform = Dle.IsMatch(t) ? "dle" : WordPress.IsMatch(t) ? "wordpress" : null;
            if (platform != null && !found.All.Any(r => r.QueryParam != null))                // these two are always searched in the same way
                found.Add(platform == "dle" ? "/index.php?do=search&subaction=search&story={busqueda}" : "/?s={busqueda}", inferred: true);
            return found.All;
        }

        // ---------------------------------------------------------------- what it is for
        private static readonly Regex Meta = JsRegex.Of(@"<meta\b[^>]{0,1000}>", "i"), MetaOfText = JsRegex.Of(@"(name|property)=[""']?(og:)?(description|keywords|title|site_name)\b", "i"),
            TorrentLink = JsRegex.Of(@"\shref=[""']?[^""'\s>]{0,200}torrent", "i"), TorrentText = JsRegex.Of("torrent|торрент|magnet link", "i"), Magnet = JsRegex.Of(@"\shref=[""']?magnet:\?", "i"),
            TorrentFile = JsRegex.Of(@"\shref=[""']?[^""'\s>]{1,300}\.torrent\b", "i"), IptvText = JsRegex.Of(@"\bip-?tv|\bm3u8?\b|xtream codes", "i"),
            ListFile = JsRegex.Of(@"\shref=[""']?[^""'\s>]{1,300}\.m3u(?!8)\b", "i"), TorrentName = JsRegex.Of(SiteSources.TorrentName), IptvName = JsRegex.Of(SiteSources.IptvName);

        /// <summary>"torrent" and "iptv", by the name of the site.</summary>
        public static IEnumerable<string> CategoriesOfName(string domain)
        {
            if (TorrentName.IsMatch(domain)) yield return "torrent";
            if (IptvName.IsMatch(domain)) yield return "iptv";
        }

        /// <summary>"torrent" and "iptv", by what its page says and links to.</summary>
        public static IEnumerable<string> CategoriesOfPage(string html)
        {
            string t = Plain(html), head = Title(t) + " " + string.Join(" ", Meta.Matches(t).Cast<Match>().Take(60).Select(m => m.Value).Where(m => MetaOfText.IsMatch(m)));
            if (TorrentText.IsMatch(head) || TorrentLink.Matches(t).Cast<Match>().Take(5).Count() >= 5 || Magnet.IsMatch(t) || TorrentFile.IsMatch(t)) yield return "torrent";
            if (IptvText.IsMatch(head) || ListFile.IsMatch(t)) yield return "iptv";
        }
    }
}
