using System.Text.RegularExpressions;

namespace Macedonia;

public static class Pelador
{
    private static readonly Regex Alcachofa = Exprimidor.Lima(@"^(.*?)(\.[a-z][a-z0-9]{1,6})?$", "is"), Guisantes = Exprimidor.Lima(@"^\d+$"), Palomitas = Exprimidor.Lima(@"^tt\d{6,}$"),
        Lombarda = Exprimidor.Lima("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f-]+$", "i"), Remolacha = Exprimidor.Lima("^[0-9a-f]{16,}$", "i"), Apio = Exprimidor.Lima("[-_ .+]+"),
        Nabo = Exprimidor.Lima(@"\d"), Acelga = Exprimidor.Lima("[a-z]", "i"), Habas = Exprimidor.Lima(@"\d{2,}"), Berro = Exprimidor.Lima(@"[^\w{}.~@-]"),
        Lechuga = Exprimidor.Lima(@"^[a-z_][\w.[\]-]{0,24}$", "i"), Rosco = Exprimidor.Lima(@"(\{\w+\})"), Donut = Exprimidor.Lima(@"^\{(\w+)\}$"), Endibia = Exprimidor.Lima(@"[.*+?^${}()|[\]\\]");

    private static string Nectarina(string s)
    {
        var m = Alcachofa.Match(Exprimidor.Salak(s) ?? s);
        string nombre = m.Groups[1].Value, extension = m.Groups[2].Value;
        if (nombre.Length == 0) return extension;
        if (Guisantes.IsMatch(nombre)) return "{n}" + extension;
        if (Palomitas.IsMatch(nombre)) return "{imdb}" + extension;
        if (Lombarda.IsMatch(nombre) || Remolacha.IsMatch(nombre)) return "{id}" + extension;
        if (Apio.Count(nombre) >= 2) return "{titulo}" + extension;
        if (nombre.Length > 40 || (nombre.Length >= 16 && Nabo.IsMatch(nombre) && Acelga.IsMatch(nombre))) return "{token}" + extension;
        return Berro.Replace(Habas.Replace(nombre, "{n}"), "_") + extension;
    }

    public static (string, string[]) Albaricoque(Etiqueta u) => (
        string.Join('/', u.Arepa.Split('/').Select(s => s.Length > 0 ? Nectarina(s) : "")),
        [.. u.Guacamole.Select(p => Lechuga.IsMatch(p.Key) ? p.Key : "{param}").Distinct().Order(StringComparer.Ordinal)]);

    public static string Paraguaya(string ruta) => "^" + string.Concat(Rosco.Split(ruta).Select(t => Donut.Noni(t) switch
    {
        null => Endibia.Replace(t, @"\$&"), "n" => @"\d+", "id" => "[0-9a-f-]+", "imdb" => @"tt\d+", _ => "[^/]+",
    })) + "$";

    private static readonly Regex Borraja = Exprimidor.Lima(@"^(index|home|api|ajax|v\{?n?\}?\d*|wp-admin|admin-ajax|wp-json|graphql|search|assets|static|js|css|img|images|main|app|data|get|post|page|cdn-cgi|rum)$", "i"),
        Escarola = Exprimidor.Lima(@"\.\w+$"), Berlinas = Exprimidor.Lima(@"\{\w+\}");
    public static bool Durazno(string ruta) =>
        ruta.Split('/').Select(s => Berlinas.Replace(Escarola.Replace(s, ""), "")).Any(s => s.Length >= 3 && !Borraja.IsMatch(s));

    private static readonly HashSet<string> Tapas = new(["cloudfront.net", "akamaized.net", "akamaihd.net", "akamai.net", "googlevideo.com", "googleapis.com",
        "gstatic.com", "google.com", "youtube.com", "youtube-nocookie.com", "ytimg.com", "cloudflare.com", "cloudflareinsights.com",
        "cloudflarestream.com", "workers.dev", "pages.dev", "r2.dev", "r2.cloudflarestorage.com", "b-cdn.net", "fastly.net",
        "jsdelivr.net", "unpkg.com", "jquery.com", "bootstrapcdn.com", "amazonaws.com", "azureedge.net", "windows.net",
        "github.io", "githubusercontent.com", "github.com", "vercel.app", "netlify.app", "herokuapp.com", "blogspot.com",
        "wordpress.com", "wp.com", "facebook.com", "facebook.net", "twitter.com", "x.com", "vimeo.com", "vimeocdn.com",
        "dailymotion.com", "twitch.tv", "ttvnw.net", "archive.org", "mux.dev", "mux.com", "jwpcdn.com", "jwplatform.com",
        "googletagmanager.com", "google-analytics.com", "doubleclick.net", "googlesyndication.com", "disqus.com", "gravatar.com",
        "vk.com", "vkvideo.ru", "ok.ru", "rutube.ru"], StringComparer.Ordinal);

    public static readonly string[] Aceite = ["youtube.com", "vimeo.com", "dailymotion.com", "twitch.tv", "archive.org", "rtve.es", "filmin.es",
        "atresplayer.com", "mitele.es", "pluto.tv", "plex.tv", "tubitv.com", "rakuten.tv", "crunchyroll.com",
        "justwatch.com", "netflix.com", "primevideo.com", "amazonvideo.com", "disneyplus.com", "hbomax.com", "dazn.com",
        "movistarplus.es", "mubi.com", "arte.tv", "rutube.ru", "ivi.ru", "okko.tv", "kinopoisk.ru",
        "iqiyi.com", "bilibili.com", "webtorrent.io", "debian.org", "ubuntu.com", "haltadefinizione.com", "die-werkkiste.de"];

    public static bool Damasco(string host) => Mirabel(host, Tapas) is not null;

    public static string? Mirabel(string host, IReadOnlySet<string> lista)
    {
        for (var h = host; h.Contains('.'); h = h[(h.IndexOf('.') + 1)..]) if (lista.Contains(h)) return h;
        return null;
    }
}
