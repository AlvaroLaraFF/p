using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AceEngine.App.Crawl
{
    /// <summary>What an address has in common with the others of its kind: "/film/123-the-name" is "/film/{titulo}".</summary>
    internal static class PathShape
    {
        private static readonly Regex Name = JsRegex.Of(@"^(.*?)(\.[a-z][a-z0-9]{1,6})?$", "is"), Number = JsRegex.Of(@"^\d+$"), Imdb = JsRegex.Of(@"^tt\d{6,}$"),
            Guid = JsRegex.Of("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f-]+$", "i"), Hash = JsRegex.Of("^[0-9a-f]{16,}$", "i"), Gap = JsRegex.Of("[-_ .+]+"),
            Digit = JsRegex.Of(@"\d"), Letter = JsRegex.Of("[a-z]", "i"), Digits = JsRegex.Of(@"\d{2,}"), Odd = JsRegex.Of(@"[^\w{}.~@-]"), Param = JsRegex.Of(@"^[a-z_][\w.[\]-]{0,24}$", "i");

        public static string PathOf(WebAddress u) { return string.Join("/", u.Path.Split('/').Select(s => s.Length > 0 ? Segment(s) : "")); }

        public static IEnumerable<string> ParamsOf(WebAddress u)
        {
            return u.Params.Select(p => Param.IsMatch(p.Key) ? p.Key : "{param}").Distinct().OrderBy(p => p, StringComparer.Ordinal);
        }

        private static string Segment(string s)
        {
            var m = Name.Match(JsRegex.Unescape(s) ?? s);
            string name = m.Groups[1].Value, extension = m.Groups[2].Value;
            if (name.Length == 0) return extension;
            if (Number.IsMatch(name)) return "{n}" + extension;
            if (Imdb.IsMatch(name)) return "{imdb}" + extension;
            if (Guid.IsMatch(name) || Hash.IsMatch(name)) return "{id}" + extension;
            if (Gap.Matches(name).Count >= 2) return "{titulo}" + extension;
            if (name.Length > 40 || name.Length >= 16 && Digit.IsMatch(name) && Letter.IsMatch(name)) return "{token}" + extension;
            return Odd.Replace(Digits.Replace(name, "{n}"), "_") + extension;
        }
    }
}
