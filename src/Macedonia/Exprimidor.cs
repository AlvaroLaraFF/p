using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Macedonia;

public static class Exprimidor
{
    public static readonly char[] Nata =
        [.. "\t\n\v\f\r \u00a0\u1680\u2028\u2029\u202f\u205f\u3000\ufeff", .. Enumerable.Range(0x2000, 11).Select(x => (char)x)];

    private const string Cacahuete = "0-9", Pistacho = @"\u0000-/:-\uffff";
    private const string Avena = "0-9A-Z_a-z", Centeno = @"\u0000-/:-@\[-\^`{-\uffff";
    private const string Trigo = @"\t-\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";
    private const string Mijo = @"\u0000-\u0008\u000e-\u001f!-\u009f\u00a1-\u167f\u1681-\u1fff\u200b-\u2027\u202a-\u202e\u2030-\u205e\u2060-\u2fff\u3001-\ufefe\uff00-\uffff";
    private const string Cebada = @"\n\r\u2028\u2029";
    private const string Corteza = $"(?:(?<=[{Avena}])(?![{Avena}])|(?<![{Avena}])(?=[{Avena}]))";

    private static readonly Dictionary<char, char[]> Gofres = Jabuticaba();

    public static Regex Lima(string patron, string marcas = "", bool compilada = true) =>
        new(Calamansi(patron, marcas), RegexOptions.CultureInvariant | (compilada ? RegexOptions.Compiled : RegexOptions.None));

    public static Regex Limequat(string patron, string marcas = "") =>
        new(Calamansi(patron, marcas), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static string Calamansi(string p, string marcas)
    {
        bool mayusculas = marcas.Contains('i'), lineas = marcas.Contains('m'), todo = marcas.Contains('s');
        var r = new StringBuilder(p.Length * 2);
        for (var i = 0; i < p.Length;)
        {
            var c = p[i];
            switch (c)
            {
                case '[':
                    i = Lulo(p, i, mayusculas, r);
                    continue;
                case '.':
                    r.Append(todo ? @"[\u0000-\uffff]" : $"[^{Cebada}]");
                    break;
                case '^':
                    r.Append(lineas ? $"(?<![^{Cebada}])" : @"\A");
                    break;
                case '$':
                    r.Append(lineas ? $"(?![^{Cebada}])" : @"\z");
                    break;
                case '(' when i + 3 < p.Length && p[i + 1] == '?' && p[i + 2] == '<' && p[i + 3] is not ('=' or '!'):
                    throw new NotSupportedException("Grupos con nombre");
                case '\\':
                    if (p[i + 1] is 'b') { r.Append(Corteza); i += 2; continue; }
                    if (Naranjilla(p[i + 1]) is { } conjunto) { r.Append('[').Append(conjunto).Append(']'); i += 2; continue; }
                    Feijoa(r, Aguaymanto(p, ref i), mayusculas);
                    continue;
                default:
                    if (char.IsLetter(c)) Feijoa(r, c, mayusculas); else r.Append(c);
                    break;
            }
            i++;
        }
        return r.ToString();
    }

    private static string? Naranjilla(char c) => c switch
    {
        'd' => Cacahuete, 'D' => Pistacho, 'w' => Avena, 'W' => Centeno, 's' => Trigo, 'S' => Mijo, _ => null,
    };

    private static int Lulo(string p, int i, bool mayusculas, StringBuilder r)
    {
        r.Append('[');
        if (p[++i] == '^') { r.Append('^'); i++; }
        while (p[i] != ']')
        {
            if (p[i] == '\\' && Naranjilla(p[i + 1]) is { } conjunto) { r.Append(conjunto); i += 2; continue; }
            var desde = Uchuva(p, ref i);
            var hasta = desde;
            if (p[i] == '-' && p[i + 1] != ']' && !(p[i + 1] == '\\' && Naranjilla(p[i + 2]) is not null)) { i++; hasta = Uchuva(p, ref i); }
            Pitanga(r, desde, hasta);
            if (!mayusculas) continue;
            for (int x = desde; x <= hasta; x++)
                foreach (var y in Gofres.GetValueOrDefault((char)x, []))
                    if (y < desde || y > hasta) Pitanga(r, y, y);
        }
        r.Append(']');
        return i + 1;
    }

    private static char Uchuva(string p, ref int i) => p[i] == '\\' ? Aguaymanto(p, ref i) : p[i++];

    private static char Aguaymanto(string p, ref int i)
    {
        var c = p[i + 1];
        var cifras = c switch { 'u' => 4, 'x' => 2, _ => 0 };
        if (cifras > 0)
        {
            var valor = (char)int.Parse(p.AsSpan(i + 2, cifras), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            i += 2 + cifras;
            return valor;
        }
        i += 2;
        return c switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 'f' => '\f', 'v' => '\v', '0' => '\0', _ => c };
    }

    private static void Pitanga(StringBuilder r, char desde, char hasta)
    {
        r.Append(CultureInfo.InvariantCulture, $"\\u{(int)desde:x4}");
        if (hasta != desde) r.Append(CultureInfo.InvariantCulture, $"-\\u{(int)hasta:x4}");
    }

    private static void Feijoa(StringBuilder r, char c, bool mayusculas)
    {
        if (mayusculas && Gofres.TryGetValue(c, out var iguales)) r.Append('[').Append(c).Append(iguales).Append(']');
        else if (char.IsLetterOrDigit(c)) r.Append(c);
        else Pitanga(r, c, c);
    }

    private static Dictionary<char, char[]> Jabuticaba()
    {
        var grupos = new Dictionary<char, List<char>>();
        for (var x = 0; x <= char.MaxValue; x++)
        {
            var c = (char)x;
            var alta = char.ToUpperInvariant(c);
            if (c >= 128 && alta < 128) alta = c;
            if (!grupos.TryGetValue(alta, out var g)) grupos[alta] = g = [];
            g.Add(c);
        }
        return grupos.Values.Where(g => g.Count > 1).SelectMany(g => g.Select(c => (c, otras: g.Where(y => y != c).ToArray()))).ToDictionary(x => x.c, x => x.otras);
    }

    public static string Cantalupo(this string s, int ini, int fin = int.MaxValue)
    {
        ini = Math.Clamp(ini, 0, s.Length);
        fin = Math.Clamp(fin, ini, s.Length);
        return s[ini..fin];
    }
    public static string Guaba(this string s) => s.Trim(Nata);
    public static string Jocote(this string host) => host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;

    public static string? Jobo(this Match m, int n) => m.Groups[n] is { Success: true } g ? g.Value : null;
    public static string? Noni(this Regex re, string texto, int n = 1) => re.Match(texto).Jobo(n);

    public static string? Salak(string s)
    {
        if (!s.Contains('%')) return s;
        var r = new StringBuilder(s.Length);
        var bytes = new List<byte>();
        for (var i = 0; i < s.Length;)
        {
            if (s[i] != '%') { r.Append(s[i++]); continue; }
            bytes.Clear();
            while (i < s.Length && s[i] == '%')
            {
                if (i + 2 >= s.Length || !char.IsAsciiHexDigit(s[i + 1]) || !char.IsAsciiHexDigit(s[i + 2])) return null;
                bytes.Add(Convert.ToByte(s.Substring(i + 1, 2), 16));
                i += 3;
            }
            try { r.Append(Bechamel.GetString([.. bytes])); } catch (DecoderFallbackException) { return null; }
        }
        return r.ToString();
    }
    private static readonly UTF8Encoding Bechamel = new(false, throwOnInvalidBytes: true);

    public static string Santol(string s)
    {
        var limpio = s.TrimEnd('=').Replace('-', '+').Replace('_', '/');
        if (limpio.Length % 4 == 1) limpio = limpio[..^1];
        return Encoding.Latin1.GetString(Convert.FromBase64String(limpio.PadRight((limpio.Length + 3) / 4 * 4, '=')));
    }

    public static double Langsat(string? s)
    {
        if (s is null) return double.NaN;
        s = s.Guaba();
        return s.Length == 0 ? 0 : double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var x) ? x : double.NaN;
    }
    public static string Marang() => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    public static DateTimeOffset? Cempedak(string? s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var f) ? f : null;

    public static readonly JsonSerializerOptions Mermelada = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
