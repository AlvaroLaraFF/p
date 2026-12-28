using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AceEngine.App.Crawl
{
    /// <summary>
    /// Regular expressions with the meaning they have in JavaScript, which is what the pages are written for: \d and \w are only ASCII, \s is its list of spaces, $ is the very end, and the case is ignored as there.
    /// Flags: i (any case), m (lines), s (the dot is anything).
    /// </summary>
    internal static class JsRegex
    {
        private const string Digit = "0-9", NotDigit = @"\u0000-/:-\uffff", Word = "0-9A-Z_a-z", NotWord = @"\u0000-/:-@\[-\^`{-\uffff";
        private const string Space = @"\t-\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";
        private const string NotSpace = @"\u0000-\u0008\u000e-\u001f!-\u009f\u00a1-\u167f\u1681-\u1fff\u200b-\u2027\u202a-\u202e\u2030-\u205e\u2060-\u2fff\u3001-\ufefe\uff00-\uffff";
        private const string Break = @"\n\r\u2028\u2029";
        private const string Edge = "(?:(?<=[" + Word + "])(?![" + Word + "])|(?<![" + Word + "])(?=[" + Word + "]))";
        private static readonly char[] None = new char[0];

        /// <summary>For each letter, the others that are the same one in another case.</summary>
        private static readonly Dictionary<char, char[]> Same = MakeSame();

        public static readonly char[] Spaces = "\t\n\v\f\r \u00a0\u1680\u2028\u2029\u202f\u205f\u3000\ufeff".Concat(Enumerable.Range(0x2000, 11).Select(x => (char)x)).ToArray();

        public static Regex Of(string pattern, string flags = "") { return new Regex(Translate(pattern, flags), RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(3)); }

        internal static string Translate(string p, string flags)
        {
            bool anyCase = flags.Contains("i"), lines = flags.Contains("m"), all = flags.Contains("s");
            var r = new StringBuilder(p.Length * 2);
            for (int i = 0; i < p.Length; )
            {
                char c = p[i];
                if (c == '[') { i = Set(p, i, anyCase, r); continue; }
                if (c == '\\')
                {
                    string kind = Kind(p[i + 1]);
                    if (p[i + 1] == 'b') { r.Append(Edge); i += 2; }
                    else if (kind != null) { r.Append('[').Append(kind).Append(']'); i += 2; }
                    else Letter(r, Escaped(p, ref i), anyCase);
                    continue;
                }
                if (c == '(' && i + 3 < p.Length && p[i + 1] == '?' && p[i + 2] == '<' && p[i + 3] != '=' && p[i + 3] != '!') throw new NotSupportedException("named groups");
                if (c == '.') r.Append(all ? @"[\u0000-\uffff]" : "[^" + Break + "]");
                else if (c == '^') r.Append(lines ? "(?<![^" + Break + "])" : @"\A");
                else if (c == '$') r.Append(lines ? "(?![^" + Break + "])" : @"\z");
                else if (char.IsLetter(c)) Letter(r, c, anyCase);
                else r.Append(c);
                i++;
            }
            return r.ToString();
        }

        private static string Kind(char c)
        {
            switch (c)
            {
                case 'd': return Digit; case 'D': return NotDigit; case 'w': return Word; case 'W': return NotWord; case 's': return Space; case 'S': return NotSpace;
                default: return null;
            }
        }

        private static int Set(string p, int i, bool anyCase, StringBuilder r)
        {
            r.Append('[');
            if (p[++i] == '^') { r.Append('^'); i++; }
            while (p[i] != ']')
            {
                string kind = p[i] == '\\' ? Kind(p[i + 1]) : null;
                if (kind != null) { r.Append(kind); i += 2; continue; }
                char from = One(p, ref i), to = from;
                if (p[i] == '-' && p[i + 1] != ']' && !(p[i + 1] == '\\' && Kind(p[i + 2]) != null)) { i++; to = One(p, ref i); }
                Range(r, from, to);
                if (!anyCase) continue;
                for (int x = from; x <= to; x++) foreach (char y in SameAs((char)x)) if (y < from || y > to) Range(r, y, y);
            }
            r.Append(']');
            return i + 1;
        }

        private static char One(string p, ref int i) { return p[i] == '\\' ? Escaped(p, ref i) : p[i++]; }

        private static char Escaped(string p, ref int i)
        {
            char c = p[i + 1];
            int digits = c == 'u' ? 4 : c == 'x' ? 2 : 0;
            if (digits > 0)
            {
                var value = (char)int.Parse(p.Substring(i + 2, digits), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                i += 2 + digits;
                return value;
            }
            i += 2;
            return c == 'n' ? '\n' : c == 'r' ? '\r' : c == 't' ? '\t' : c == 'f' ? '\f' : c == 'v' ? '\v' : c == '0' ? '\0' : c;
        }

        private static void Range(StringBuilder r, char from, char to)
        {
            r.Append("\\u").Append(((int)from).ToString("x4", CultureInfo.InvariantCulture));
            if (to != from) r.Append("-\\u").Append(((int)to).ToString("x4", CultureInfo.InvariantCulture));
        }

        private static void Letter(StringBuilder r, char c, bool anyCase)
        {
            var same = anyCase ? SameAs(c) : None;
            if (same.Length > 0) r.Append('[').Append(c).Append(same).Append(']');
            else if (char.IsLetterOrDigit(c)) r.Append(c);
            else Range(r, c, c);
        }

        private static char[] SameAs(char c) { char[] s; return Same.TryGetValue(c, out s) ? s : None; }

        private static Dictionary<char, char[]> MakeSame()
        {
            var groups = new Dictionary<char, List<char>>();
            for (int x = 0; x <= char.MaxValue; x++)
            {
                char c = (char)x, upper = char.ToUpperInvariant(c);
                if (c >= 128 && upper < 128) upper = c;
                List<char> g;
                if (!groups.TryGetValue(upper, out g)) groups[upper] = g = new List<char>(1);
                g.Add(c);
            }
            var res = new Dictionary<char, char[]>();
            foreach (var g in groups.Values.Where(g => g.Count > 1)) foreach (char c in g) res[c] = g.Where(y => y != c).ToArray();
            return res;
        }

        // ---------------------------------------------------------------- texts
        /// <summary>From one place to another, both inside whatever they are.</summary>
        public static string Slice(string s, int from, int to = int.MaxValue)
        {
            from = Math.Max(0, Math.Min(from, s.Length)); to = Math.Max(from, Math.Min(to, s.Length));
            return s.Substring(from, to - from);
        }

        public static string WithoutWww(string host) { return host.StartsWith("www.", StringComparison.Ordinal) ? host.Substring(4) : host; }

        /// <summary>A group of the first match, or null.</summary>
        public static string First(Regex re, string text, int group = 1) { return Group(re.Match(text), group); }
        public static string Group(Match m, int n) { var g = m.Groups[n]; return g.Success ? g.Value : null; }

        private static readonly UTF8Encoding Strict = new UTF8Encoding(false, true);

        /// <summary>Without %XX; null if they are not well written.</summary>
        public static string Unescape(string s)
        {
            if (s.IndexOf('%') < 0) return s;
            var r = new StringBuilder(s.Length); var bytes = new List<byte>();
            for (int i = 0; i < s.Length; )
            {
                if (s[i] != '%') { r.Append(s[i++]); continue; }
                bytes.Clear();
                while (i < s.Length && s[i] == '%')
                {
                    if (i + 2 >= s.Length || !Uri.IsHexDigit(s[i + 1]) || !Uri.IsHexDigit(s[i + 2])) return null;
                    bytes.Add(Convert.ToByte(s.Substring(i + 1, 2), 16)); i += 3;
                }
                try { r.Append(Strict.GetString(bytes.ToArray())); } catch (DecoderFallbackException) { return null; }
            }
            return r.ToString();
        }
    }
}
