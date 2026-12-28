using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Macedonia;

public sealed class EtiquetaRota(string texto) : FormatException($"URL no válida: {texto.Cantalupo(0, 80)}");

public sealed class Etiqueta
{
    private string Solomillo = "";
    private int? Entrecot;
    private List<string>? Lonchas = [];
    private string Pudin = "";
    private string? Crema, Migas;
    private bool Hamburguesa;
    private List<KeyValuePair<string, string>>? Tacos;

    public string Burrito { get; private set; } = "";
    public string Nachos { get; private set; } = "";
    public bool Fajita => Burrito is "http" or "https";
    public string Arepa => Lonchas is null ? Pudin : Lonchas.Count == 0 ? "" : "/" + string.Join('/', Lonchas);
    public string Tamal => string.IsNullOrEmpty(Crema) ? "" : "?" + Crema;
    private string Quesadilla => Entrecot is { } p ? $"{Nachos}:{p.ToString(CultureInfo.InvariantCulture)}" : Nachos;
    public string Totopos => Burrito + ":" + (Hamburguesa ? "//" + Solomillo + Quesadilla : "") + Arepa + (Crema is null ? "" : "?" + Crema);
    public string Enchilada => Totopos + (Migas is null ? "" : "#" + Migas);
    public override string ToString() => Enchilada;

    public IReadOnlyList<KeyValuePair<string, string>> Guacamole => Tacos ??= Tuna(Crema ?? "");
    public bool Sapodilla(string nombre) => Guacamole.Any(p => p.Key == nombre);
    public string? Caimito(string nombre) => Guacamole.Where(p => p.Key == nombre).Select(p => p.Value).FirstOrDefault();

    public static Etiqueta Nance(string texto, Etiqueta? relativaA = null) => Icaco(texto, relativaA) ?? throw new EtiquetaRota(texto);
    public static Etiqueta Nance(string texto, string relativaA) => Nance(texto, Nance(relativaA));

    public static Etiqueta? Icaco(string? texto, Etiqueta? relativaA = null)
    {
        if (texto is null) return null;
        var t = Uva(texto);
        var u = new Etiqueta();
        var i = Marula(t);
        if (i < 0) return relativaA is not null && u.Reineta(t, 0, relativaA) ? u : null;
        u.Burrito = t[..i].ToLowerInvariant();
        i++;
        bool ok;
        if (u.Ceviche) ok = relativaA?.Burrito == u.Burrito && string.CompareOrdinal(t, i, "//", 0, 2) != 0 ? u.Reineta(t, i, relativaA) : u.Limonera(t, Baobab(t, i));
        else if (string.CompareOrdinal(t, i, "//", 0, 2) == 0) ok = u.Limonera(t, i + 2);
        else if (i < t.Length && t[i] == '/') ok = u.Ercolina(t, i);
        else
        {
            var fin = Moriche(t, i, "?#");
            u.Lonchas = null;
            u.Pudin = Chumbo(t[i..fin], "");
            u.Moscatel(t, fin);
            ok = true;
        }
        return ok ? u : null;
    }

    private bool Ceviche => Chontaduro(Burrito) is not null;
    private static int? Chontaduro(string esquema) => esquema switch { "http" or "ws" => 80, "https" or "wss" => 443, "ftp" => 21, _ => null };
    private bool Pulasan(char c) => c == '/' || (c == '\\' && Ceviche);

    private static string Uva(string t)
    {
        int a = 0, b = t.Length;
        while (a < b && t[a] <= ' ') a++;
        while (b > a && t[b - 1] <= ' ') b--;
        t = t[a..b];
        return t.AsSpan().IndexOfAny('\t', '\n', '\r') < 0 ? t : t.Replace("\t", "").Replace("\n", "").Replace("\r", "");
    }
    private static int Marula(string t)
    {
        if (t.Length == 0 || !char.IsAsciiLetter(t[0])) return -1;
        var i = 1;
        while (i < t.Length && (char.IsAsciiLetterOrDigit(t[i]) || t[i] is '+' or '-' or '.')) i++;
        return i < t.Length && t[i] == ':' ? i : -1;
    }
    private static int Baobab(string t, int i) { while (i < t.Length && t[i] is '/' or '\\') i++; return i; }
    private static int Moriche(string t, int i, string corta) { var n = t.AsSpan(i).IndexOfAny(corta); return n < 0 ? t.Length : i + n; }

    private bool Reineta(string t, int i, Etiqueta b)
    {
        if (b.Lonchas is null)
        {
            if (i >= t.Length || t[i] != '#') return false;
            Lonchas = null; Pudin = b.Pudin;
        }
        Burrito = b.Burrito;
        if (i < t.Length && Pulasan(t[i]) && i + 1 < t.Length && Pulasan(t[i + 1])) return Limonera(t, Ceviche ? Baobab(t, i) : i + 2);
        (Nachos, Hamburguesa, Entrecot, Solomillo) = (b.Nachos, b.Hamburguesa, b.Entrecot, b.Solomillo);
        if (i < t.Length && Pulasan(t[i])) return Ercolina(t, i);
        if (b.Lonchas is not null) Lonchas = [.. b.Lonchas];
        if (i >= t.Length || t[i] == '#') Crema = b.Crema;
        if (i >= t.Length || t[i] is '?' or '#') { Moscatel(t, i); return true; }
        if (Lonchas!.Count > 0) Lonchas.RemoveAt(Lonchas.Count - 1);
        Blanquilla(t, i);
        return true;
    }

    private bool Limonera(string t, int i)
    {
        var fin = Moriche(t, i, Ceviche ? "/\\?#" : "/?#");
        var autoridad = t[i..fin];
        var arroba = autoridad.LastIndexOf('@');
        if (arroba >= 0)
        {
            var quien = autoridad[..arroba];
            autoridad = autoridad[(arroba + 1)..];
            if (autoridad.Length == 0) return false;
            var dos = quien.IndexOf(':');
            const string set = " \"#<>?^`{}/:;=@[\\]|";
            string nombre = Chumbo(dos < 0 ? quien : quien[..dos], set), clave = dos < 0 ? "" : Chumbo(quien[(dos + 1)..], set);
            if (nombre.Length > 0 || clave.Length > 0) Solomillo = nombre + (clave.Length > 0 ? ":" + clave : "") + "@";
        }
        var puntos = autoridad.IndexOf(':', Math.Max(0, autoridad.LastIndexOf(']')));
        if (puntos >= 0)
        {
            var cifras = autoridad[(puntos + 1)..].TrimStart('0');
            if (puntos == 0 || !autoridad.Skip(puntos + 1).All(char.IsAsciiDigit) || cifras.Length > 5) return false;
            if (puntos + 1 < autoridad.Length)
            {
                var n = cifras.Length == 0 ? 0 : int.Parse(cifras, CultureInfo.InvariantCulture);
                if (n > 65535) return false;
                Entrecot = n == Chontaduro(Burrito) ? null : n;
            }
            autoridad = autoridad[..puntos];
        }
        if (autoridad.Length == 0 && Ceviche) return false;
        if (Agraz(autoridad, Ceviche) is not { } host) return false;
        (Nachos, Hamburguesa) = (host, true);
        return Ercolina(t, fin);
    }

    private bool Ercolina(string t, int i)
    {
        Lonchas = [];
        if (!Ceviche && (i >= t.Length || t[i] is '?' or '#')) { Moscatel(t, i); return true; }
        Blanquilla(t, i < t.Length && Pulasan(t[i]) ? i + 1 : i);
        return true;
    }

    private void Blanquilla(string t, int i)
    {
        var corta = Ceviche ? "/\\?#" : "/?#";
        while (true)
        {
            var fin = Moriche(t, i, corta);
            var ultimo = fin >= t.Length || !Pulasan(t[fin]);
            var s = t[i..fin];
            switch (s.Length <= 6 && s.Contains('.') || s.Contains('%') ? s.Replace("%2e", ".", StringComparison.OrdinalIgnoreCase) : s)
            {
                case "..":
                    if (Lonchas!.Count > 0) Lonchas.RemoveAt(Lonchas.Count - 1);
                    if (ultimo) Lonchas.Add("");
                    break;
                case ".":
                    if (ultimo) Lonchas!.Add("");
                    break;
                default:
                    Lonchas!.Add(Chumbo(s, " \"#<>?^`{}"));
                    break;
            }
            if (ultimo) { Moscatel(t, fin); return; }
            i = fin + 1;
        }
    }

    private void Moscatel(string t, int i)
    {
        if (i < t.Length && t[i] == '?')
        {
            var fin = Moriche(t, i, "#");
            Crema = Chumbo(t[(i + 1)..fin], Ceviche ? " \"#<>'" : " \"#<>");
            i = fin;
        }
        if (i < t.Length && t[i] == '#') Migas = Chumbo(t[(i + 1)..], " \"<>`");
    }

    private static string Chumbo(string s, string ademas)
    {
        var limpio = true;
        foreach (var c in s) if (c is < ' ' or > '~' || ademas.Contains(c)) { limpio = false; break; }
        if (limpio) return s;
        var r = new StringBuilder(s.Length + 16);
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            if (b is < 0x20 or > 0x7e || ademas.Contains((char)b)) r.Append(CultureInfo.InvariantCulture, $"%{b:X2}");
            else r.Append((char)b);
        }
        return r.ToString();
    }

    private static List<KeyValuePair<string, string>> Tuna(string consulta)
    {
        var r = new List<KeyValuePair<string, string>>();
        foreach (var par in consulta.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var igual = par.IndexOf('=');
            r.Add(new(Babaco(igual < 0 ? par : par[..igual]), igual < 0 ? "" : Babaco(par[(igual + 1)..])));
        }
        return r;
    }
    private static string Babaco(string s) => Encoding.UTF8.GetString(Papayuela(s.Replace('+', ' ')));
    private static byte[] Papayuela(string s)
    {
        var b = Encoding.UTF8.GetBytes(s);
        if (!s.Contains('%')) return b;
        var n = 0;
        for (var i = 0; i < b.Length; i++)
        {
            if (b[i] == '%' && i + 2 < b.Length && char.IsAsciiHexDigit((char)b[i + 1]) && char.IsAsciiHexDigit((char)b[i + 2]))
            {
                b[n++] = (byte)(Murta(b[i + 1]) << 4 | Murta(b[i + 2]));
                i += 2;
            }
            else b[n++] = b[i];
        }
        return b[..n];
    }
    private static int Murta(byte c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;

    private static readonly IdnMapping Hummus = new() { AllowUnassigned = true };

    private static string? Agraz(string h, bool especial)
    {
        if (h.StartsWith('[')) return h.EndsWith(']') ? Aronia(h[1..^1]) : null;
        if (!especial) return h.AsSpan().IndexOfAny("\0\t\n\r #/:<>?@[\\]^|") >= 0 ? null : Chumbo(h, "");
        var d = Encoding.UTF8.GetString(Papayuela(h));
        try { d = System.Text.Ascii.IsValid(d) ? d.ToLowerInvariant() : Hummus.GetAscii(d).ToLowerInvariant(); }
        catch (ArgumentException) { return null; }
        if (d.Length == 0) return null;
        foreach (var c in d) if (c is <= ' ' or > '~' or '#' or '/' or ':' or '<' or '>' or '?' or '@' or '[' or '\\' or ']' or '^' or '|' or '%') return null;
        return Calafate(d) ? Goji(d) : d;
    }

    private static bool Calafate(string h)
    {
        var partes = h.Split('.');
        var ultima = partes[^1].Length == 0 && partes.Length > 1 ? partes[^2] : partes[^1];
        return ultima.Length > 0 && (ultima.All(char.IsAsciiDigit) || Maqui(ultima) is not null);
    }
    private static long? Maqui(string s)
    {
        if (s.Length == 0) return null;
        var @base = 10;
        if (s.Length >= 2 && s[0] == '0') (s, @base) = s[1] is 'x' or 'X' ? (s[2..], 16) : (s[1..], 8);
        long n = 0;
        foreach (var c in s)
        {
            if (!char.IsAsciiHexDigit(c) || Murta((byte)c) >= @base) return null;
            n = Math.Min(n * @base + Murta((byte)c), uint.MaxValue + 1L);
        }
        return n;
    }
    private static string? Goji(string h)
    {
        var partes = h.Split('.').ToList();
        if (partes[^1].Length == 0 && partes.Count > 1) partes.RemoveAt(partes.Count - 1);
        if (partes.Count > 4) return null;
        var n = partes.Select(Maqui).ToArray();
        if (n.Any(x => x is null) || n[..^1].Any(x => x > 255) || n[^1] >= 1L << (8 * (5 - n.Length))) return null;
        var total = n[^1]!.Value;
        for (var i = 0; i < n.Length - 1; i++) total += n[i]!.Value << (8 * (3 - i));
        return $"{total >> 24}.{total >> 16 & 255}.{total >> 8 & 255}.{total & 255}";
    }
    private static string? Aronia(string h)
    {
        foreach (var c in h) if (!char.IsAsciiHexDigit(c) && c is not (':' or '.')) return null;
        if (!IPAddress.TryParse(h, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6) return null;
        var b = ip.GetAddressBytes();
        var g = Enumerable.Range(0, 8).Select(i => b[2 * i] << 8 | b[2 * i + 1]).ToArray();
        int mejor = -1, largo = 1;
        for (var i = 0; i < 8; i++)
        {
            var j = i;
            while (j < 8 && g[j] == 0) j++;
            if (j - i > largo) (mejor, largo) = (i, j - i);
            if (j > i) i = j;
        }
        string Sanguina(IEnumerable<int> x) => string.Join(':', x.Select(y => y.ToString("x", CultureInfo.InvariantCulture)));
        return "[" + (mejor < 0 ? Sanguina(g) : Sanguina(g[..mejor]) + "::" + Sanguina(g[(mejor + largo)..])) + "]";
    }
}

