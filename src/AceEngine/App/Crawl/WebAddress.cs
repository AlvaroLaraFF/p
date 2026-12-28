using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AceEngine.App.Crawl
{
    /// <summary>An address as a browser understands it (the URL standard of the WHATWG), which is how the ones in the pages are written: Uri is stricter with some and changes others.</summary>
    internal sealed class WebAddress
    {
        private static readonly IdnMapping Idn = new IdnMapping { AllowUnassigned = true };
        private string _user = "", _opaque = "", _query, _fragment;
        private int? _port;
        private List<string> _parts = new List<string>();                    // null = opaque ("magnet:?xt=...")
        private bool _hasHost;
        private List<KeyValuePair<string, string>> _params;

        public string Scheme { get; private set; } = "";
        public string Host { get; private set; } = "";
        public bool IsWeb { get { return Scheme == "http" || Scheme == "https"; } }
        public string Path { get { return _parts == null ? _opaque : _parts.Count == 0 ? "" : "/" + string.Join("/", _parts); } }
        /// <summary>With its question mark, or empty.</summary>
        public string Query { get { return string.IsNullOrEmpty(_query) ? "" : "?" + _query; } }
        /// <summary>What is asked for: all of it but what goes after #.</summary>
        public string Request
        {
            get { return Scheme + ":" + (_hasHost ? "//" + _user + Host + (_port.HasValue ? ":" + _port.Value.ToString(CultureInfo.InvariantCulture) : "") : "") + Path + (_query == null ? "" : "?" + _query); }
        }
        public string Text { get { return Request + (_fragment == null ? "" : "#" + _fragment); } }
        public override string ToString() { return Text; }
        public IReadOnlyList<KeyValuePair<string, string>> Params { get { return _params ?? (_params = Split(_query ?? "")); } }

        /// <summary>null if it is not an address.</summary>
        public static WebAddress Parse(string text, WebAddress from = null)
        {
            if (text == null) return null;
            string t = Tidy(text);
            var u = new WebAddress();
            int i = SchemeEnd(t);
            if (i < 0) return from != null && u.Relative(t, 0, from) ? u : null;
            u.Scheme = t.Substring(0, i).ToLowerInvariant();
            i++;
            bool two = string.CompareOrdinal(t, i, "//", 0, 2) == 0, ok = true;
            if (u.IsSpecial) ok = from != null && from.Scheme == u.Scheme && !two ? u.Relative(t, i, from) : u.Authority(t, SkipSlashes(t, i));
            else if (two) ok = u.Authority(t, i + 2);
            else if (i < t.Length && t[i] == '/') u.Absolute(t, i);
            else
            {
                int end = Next(t, i, "?#");
                u._parts = null; u._opaque = Escape(t.Substring(i, end - i), "");
                u.Tail(t, end);
            }
            return ok ? u : null;
        }

        private bool IsSpecial { get { return PortOf(Scheme) != null; } }
        private static int? PortOf(string scheme) { return scheme == "http" || scheme == "ws" ? 80 : scheme == "https" || scheme == "wss" ? 443 : scheme == "ftp" ? 21 : (int?)null; }
        private bool IsSlash(char c) { return c == '/' || c == '\\' && IsSpecial; }

        private static string Tidy(string t)
        {
            int a = 0, b = t.Length;
            while (a < b && t[a] <= ' ') a++;
            while (b > a && t[b - 1] <= ' ') b--;
            t = t.Substring(a, b - a);
            return t.IndexOfAny(new[] { '\t', '\n', '\r' }) < 0 ? t : t.Replace("\t", "").Replace("\n", "").Replace("\r", "");
        }

        private static bool IsLetter(char c) { return c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z'; }
        private static bool IsDigit(char c) { return c >= '0' && c <= '9'; }

        private static int SchemeEnd(string t)
        {
            if (t.Length == 0 || !IsLetter(t[0])) return -1;
            int i = 1;
            while (i < t.Length && (IsLetter(t[i]) || IsDigit(t[i]) || t[i] == '+' || t[i] == '-' || t[i] == '.')) i++;
            return i < t.Length && t[i] == ':' ? i : -1;
        }

        private static int SkipSlashes(string t, int i) { while (i < t.Length && (t[i] == '/' || t[i] == '\\')) i++; return i; }
        private static int Next(string t, int i, string any) { int n = i >= t.Length ? -1 : t.IndexOfAny(any.ToCharArray(), i); return n < 0 ? t.Length : n; }

        private bool Relative(string t, int i, WebAddress b)
        {
            if (b._parts == null)
            {
                if (i >= t.Length || t[i] != '#') return false;
                _parts = null; _opaque = b._opaque;
            }
            Scheme = b.Scheme;
            if (i + 1 < t.Length && IsSlash(t[i]) && IsSlash(t[i + 1])) return Authority(t, IsSpecial ? SkipSlashes(t, i) : i + 2);
            Host = b.Host; _hasHost = b._hasHost; _port = b._port; _user = b._user;
            if (i < t.Length && IsSlash(t[i])) return Absolute(t, i);
            if (b._parts != null) _parts = new List<string>(b._parts);
            if (i >= t.Length || t[i] == '#') _query = b._query;
            if (i >= t.Length || t[i] == '?' || t[i] == '#') { Tail(t, i); return true; }
            if (_parts.Count > 0) _parts.RemoveAt(_parts.Count - 1);
            Segments(t, i);
            return true;
        }

        private bool Authority(string t, int i)
        {
            int end = Next(t, i, IsSpecial ? "/\\?#" : "/?#");
            string a = t.Substring(i, end - i);
            int at = a.LastIndexOf('@');
            if (at >= 0)
            {
                string who = a.Substring(0, at);
                a = a.Substring(at + 1);
                if (a.Length == 0) return false;
                int two = who.IndexOf(':');
                const string set = " \"#<>?^`{}/:;=@[\\]|";
                string name = Escape(two < 0 ? who : who.Substring(0, two), set), word = two < 0 ? "" : Escape(who.Substring(two + 1), set);
                if (name.Length > 0 || word.Length > 0) _user = name + (word.Length > 0 ? ":" + word : "") + "@";
            }
            int colon = a.IndexOf(':', Math.Max(0, a.LastIndexOf(']')));
            if (colon >= 0)
            {
                string digits = a.Substring(colon + 1);
                if (colon == 0 || !digits.All(IsDigit)) return false;
                bool given = digits.Length > 0;
                digits = digits.TrimStart('0');
                if (digits.Length > 5) return false;
                if (given)
                {
                    int n = digits.Length == 0 ? 0 : int.Parse(digits, CultureInfo.InvariantCulture);
                    if (n > 65535) return false;
                    _port = n == PortOf(Scheme) ? (int?)null : n;
                }
                a = a.Substring(0, colon);
            }
            if (a.Length == 0 && IsSpecial) return false;
            string host = HostOf(a, IsSpecial);
            if (host == null) return false;
            Host = host; _hasHost = true;
            return Absolute(t, end);
        }

        private bool Absolute(string t, int i)
        {
            _parts = new List<string>();
            if (!IsSpecial && (i >= t.Length || t[i] == '?' || t[i] == '#')) { Tail(t, i); return true; }
            Segments(t, i < t.Length && IsSlash(t[i]) ? i + 1 : i);
            return true;
        }

        private void Segments(string t, int i)
        {
            string any = IsSpecial ? "/\\?#" : "/?#";
            while (true)
            {
                int end = Next(t, i, any);
                bool last = end >= t.Length || !IsSlash(t[end]);
                string s = t.Substring(i, end - i), dots = s.IndexOf('%') < 0 ? s : s.Replace("%2e", ".").Replace("%2E", ".");
                if (dots == "..") { if (_parts.Count > 0) _parts.RemoveAt(_parts.Count - 1); if (last) _parts.Add(""); }
                else if (dots == ".") { if (last) _parts.Add(""); }
                else _parts.Add(Escape(s, " \"#<>?^`{}"));
                if (last) { Tail(t, end); return; }
                i = end + 1;
            }
        }

        private void Tail(string t, int i)
        {
            if (i < t.Length && t[i] == '?')
            {
                int end = Next(t, i, "#");
                _query = Escape(t.Substring(i + 1, end - i - 1), IsSpecial ? " \"#<>'" : " \"#<>");
                i = end;
            }
            if (i < t.Length && t[i] == '#') _fragment = Escape(t.Substring(i + 1), " \"<>`");
        }

        private static string Escape(string s, string also)
        {
            if (s.All(c => c >= ' ' && c <= '~' && also.IndexOf(c) < 0)) return s;
            var r = new StringBuilder(s.Length + 16);
            foreach (byte b in Encoding.UTF8.GetBytes(s))
            {
                if (b < 0x20 || b > 0x7e || also.IndexOf((char)b) >= 0) r.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
                else r.Append((char)b);
            }
            return r.ToString();
        }

        private static List<KeyValuePair<string, string>> Split(string query)
        {
            var r = new List<KeyValuePair<string, string>>();
            foreach (var pair in query.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                r.Add(new KeyValuePair<string, string>(Plain(eq < 0 ? pair : pair.Substring(0, eq)), eq < 0 ? "" : Plain(pair.Substring(eq + 1))));
            }
            return r;
        }

        private static string Plain(string s) { return Unescaped(s.Replace('+', ' ')); }

        /// <summary>What is not a well written %XX stays as it is.</summary>
        private static string Unescaped(string s)
        {
            if (s.IndexOf('%') < 0) return s;
            var b = Encoding.UTF8.GetBytes(s);
            int n = 0;
            for (int i = 0; i < b.Length; i++)
            {
                if (b[i] == '%' && i + 2 < b.Length && Uri.IsHexDigit((char)b[i + 1]) && Uri.IsHexDigit((char)b[i + 2])) { b[n++] = (byte)(Uri.FromHex((char)b[i + 1]) << 4 | Uri.FromHex((char)b[i + 2])); i += 2; }
                else b[n++] = b[i];
            }
            return Encoding.UTF8.GetString(b, 0, n);
        }

        // ---------------------------------------------------------------- the host
        private static string HostOf(string h, bool special)
        {
            if (h.StartsWith("[", StringComparison.Ordinal)) return h.EndsWith("]", StringComparison.Ordinal) ? SixOf(h.Substring(1, h.Length - 2)) : null;
            if (!special) return h.IndexOfAny("\0\t\n\r #/:<>?@[\\]^|".ToCharArray()) >= 0 ? null : Escape(h, "");
            string d = Unescaped(h);
            try { d = (d.All(c => c < 128) ? d : Idn.GetAscii(d)).ToLowerInvariant(); }
            catch (ArgumentException) { return null; }
            if (d.Length == 0 || d.Any(c => c <= ' ' || c > '~' || "#/:<>?@[\\]^|%".IndexOf(c) >= 0)) return null;
            var parts = d.Split('.');
            string last = parts[parts.Length - 1].Length == 0 && parts.Length > 1 ? parts[parts.Length - 2] : parts[parts.Length - 1];
            return last.Length > 0 && (last.All(IsDigit) || Number(last) != null) ? FourOf(d) : d;
        }

        private static long? Number(string s)
        {
            if (s.Length == 0) return null;
            int radix = 10;
            if (s.Length >= 2 && s[0] == '0') { bool hex = s[1] == 'x' || s[1] == 'X'; radix = hex ? 16 : 8; s = s.Substring(hex ? 2 : 1); }
            long n = 0;
            foreach (char c in s)
            {
                if (!Uri.IsHexDigit(c) || Uri.FromHex(c) >= radix) return null;
                n = Math.Min(n * radix + Uri.FromHex(c), uint.MaxValue + 1L);
            }
            return n;
        }

        private static string FourOf(string h)
        {
            var parts = h.Split('.').ToList();
            if (parts[parts.Count - 1].Length == 0 && parts.Count > 1) parts.RemoveAt(parts.Count - 1);
            if (parts.Count > 4) return null;
            var n = parts.Select(Number).ToArray();
            if (n.Any(x => x == null) || n.Take(n.Length - 1).Any(x => x > 255) || n[n.Length - 1] >= 1L << (8 * (5 - n.Length))) return null;
            long all = n[n.Length - 1].Value;
            for (int i = 0; i < n.Length - 1; i++) all += n[i].Value << (8 * (3 - i));
            return string.Join(".", new[] { all >> 24, all >> 16 & 255, all >> 8 & 255, all & 255 });
        }

        private static string SixOf(string h)
        {
            IPAddress ip;
            if (h.Any(c => !Uri.IsHexDigit(c) && c != ':' && c != '.') || !IPAddress.TryParse(h, out ip) || ip.AddressFamily != AddressFamily.InterNetworkV6) return null;
            var b = ip.GetAddressBytes();
            var g = Enumerable.Range(0, 8).Select(i => b[2 * i] << 8 | b[2 * i + 1]).ToArray();
            int best = -1, length = 1;
            for (int i = 0; i < 8; i++)
            {
                int j = i;
                while (j < 8 && g[j] == 0) j++;
                if (j - i > length) { best = i; length = j - i; }
                if (j > i) i = j;
            }
            Func<IEnumerable<int>, string> text = x => string.Join(":", x.Select(y => y.ToString("x", CultureInfo.InvariantCulture)));
            return "[" + (best < 0 ? text(g) : text(g.Take(best)) + "::" + text(g.Skip(best + length))) + "]";
        }
    }
}
