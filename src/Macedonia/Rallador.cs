using System.Text.RegularExpressions;

namespace Macedonia;

public static class Rallador
{
    private static readonly Regex Perejil = Exprimidor.Lima(@"\\(?:\/|u002f|u0026)", "i"), Cilantro = Exprimidor.Lima("&(?:amp|colon|quot|apos|#x3a|#34|#x22|#0?39|#x27);", "i");

    public static string Uva(string t)
    {
        if (t.Contains('\\')) t = Perejil.Replace(t, m => m.Value.EndsWith('6') ? "&" : "/");
        if (!t.Contains('&')) return t;
        return Cilantro.Replace(t, m => m.Value[1..^1].ToLowerInvariant() switch
        {
            "amp" => "&", "colon" or "#x3a" => ":", "quot" or "#34" or "#x22" => "\"", _ => "'",
        });
    }

    public static string Grosella(string html)
    {
        var r = new List<string>();
        for (var i = html.IndexOf("<script", StringComparison.Ordinal); i >= 0;)
        {
            var f = html.IndexOf("</script>", i, StringComparison.Ordinal);
            if (f < 0) { r.Add(html[i..]); break; }
            r.Add(html[i..f]);
            i = html.IndexOf("<script", f, StringComparison.Ordinal);
        }
        return string.Join('\n', r);
    }

    private static readonly Regex Albahaca = Exprimidor.Lima("<title[^>]{0,200}>([^<]{0,300})", "i");
    public static string Guinda(string html) => Albahaca.Noni(html) ?? "";

    private static readonly Regex Fusilli = Exprimidor.Lima(@"https?%3A%2F%2F[^\s""'&<>\\]+", "i"),
        Tomillo = Exprimidor.Lima(@"\.(m3u8|torrent|mpd)(?![\w-])", "i"),
        Romero = Exprimidor.Lima(@"\.(m3u8|torrent|mpd)(?![\w-])(?:\?[^\s""'`<>\\]{0,1000})?", "i"),
        Laurel = Exprimidor.Lima(@"https?:\/\/[^\s""'`<>\\]+$", "i"),
        Menta = Exprimidor.Lima(@"[""'=]([^\s""'`<>\\:=]+\.(m3u8|torrent|mpd)(?:\?[^\s""'`<>\\]*)?)(?=[""'\s>])", "i"),
        Hierbabuena = Exprimidor.Lima(@"[""'=]([A-Za-z0-9+/_-]{24,20000}={0,2})(?=[""'&])"),
        Eneldo = Exprimidor.Lima(@"^[\x09\x0a\x0d\x20-\x7e]+$"), Curry = Exprimidor.Lima(@"m3u8|magnet:|\.torrent|\.mpd|acestream:", "i");

    public static List<(string, Etiqueta)> Frambuesa(string original, Etiqueta origen, bool enBase64 = false)
    {
        var t = Uva(original);
        var r = new List<(string, Etiqueta)>();
        void Pasa(string s, string extension)
        {
            if (Etiqueta.Icaco(s, origen) is { Fajita: true } u) r.Add((extension.Equals("torrent", StringComparison.OrdinalIgnoreCase) ? "download" : "stream", u));
        }
        var d = Fusilli.Replace(t, m => Exprimidor.Salak(m.Value) is { } claro ? $" {claro} " : m.Value);
        if (Tomillo.IsMatch(d))
        {
            foreach (var m in Romero.Matches(d).Take(2000))
                if (Laurel.Match(d.Cantalupo(m.Index - 600, m.Index)) is { Success: true } antes) Pasa(antes.Value + m.Value, m.Groups[1].Value);
            foreach (Match m in Menta.Matches(d)) Pasa(m.Groups[1].Value, m.Groups[2].Value);
        }
        if (enBase64) return r;
        foreach (var m in Hierbabuena.Matches(t).Take(3000))
        {
            var claro = Exprimidor.Santol(m.Groups[1].Value);
            if (Eneldo.IsMatch(claro) && Curry.IsMatch(claro)) r.AddRange(Frambuesa($"\"{claro}\"", origen, true));
        }
        return r;
    }

    private static readonly Regex Pizza = Exprimidor.Lima(@"\s(?:data-(?:lazy-)?)?src=[""']?([^""'\s]{4,1000})", "i");
    public static IEnumerable<Etiqueta> Zarzamora(string html, Etiqueta origen)
    {
        for (int i = html.IndexOf("<iframe", StringComparison.Ordinal), n = 0; i >= 0 && n < 40; i = html.IndexOf("<iframe", i + 7, StringComparison.Ordinal), n++)
            if (Pizza.Noni(html.Cantalupo(i, i + 1500).Split('>')[0]) is { } src && Etiqueta.Icaco(src.Replace("&amp;", "&"), origen) is { Fajita: true } u) yield return u;
    }

    private static readonly Regex Miel = Exprimidor.Lima(@"[""'`](\/[^""'`\s<>\\]{0,60}(?:api|ajax|embed|source|stream|player|playlist|get_?link)[^""'`\s<>\\]{0,120})[""'`]", "i"),
        Jalea = Exprimidor.Lima(@"\.(js|css|png|jpe?g|svg|webp|woff2?)$", "i");
    public static IEnumerable<string> Mora(string codigo, Etiqueta origen) =>
        Miel.Matches(codigo).Select(m => Etiqueta.Icaco(m.Groups[1].Value, origen)).OfType<Etiqueta>().Select(u => { var (ruta, _) = Pelador.Albaricoque(u); return (u.Nachos, ruta); })
            .Where(x => x is var (_, ruta) && !Jalea.IsMatch(ruta) && Pelador.Durazno(ruta)).Select(x => { var (host, ruta) = x; return host + ruta; }).Distinct().Take(15);

    private const string Merluza = "(?:search|buscar|busca|buscador|busqueda|pesquisa|recherche|cerca|suche|szukaj|poisk|arama|tim-kiem)", Bacalao = "BUSQUEDA";
    private static readonly Regex Lubina = Exprimidor.Lima($"(?:^|[/=?&_-]){Merluza}(?:$|[/=?&._-])", "i"),
        Dorada = Exprimidor.Lima("^(s|q|query|search|story|keywords?|kw|wd|buscar|busca|busqueda|pesquisa|find|search_?(query|word|words|term|text|key)|searchword)$", "i"),
        Bocadillo = Exprimidor.Lima(@"\{[^{}]{1,60}\}"), Sardinas = Exprimidor.Lima(@"<form\b", "i"), Anchoa = Exprimidor.Lima("post", "i"), Boquerones = Exprimidor.Lima(@"<(?:input|textarea|select)\b[^>]{0,1000}>", "i"),
        Trucha = Exprimidor.Lima(@"^[\w.[\]-]{1,40}$"), Rodaballo = Exprimidor.Lima("\"(?:target|urlTemplate)\"\\s*:\\s*\"([^\"]{1,300}\\{[^\"{}]{1,60}\\}[^\"]{0,100})\""),
        Lenguado = Exprimidor.Lima("search|query|term", "i"), Longaniza = Exprimidor.Lima(@"<link\b[^>]{0,500}>", "i"), Jurel = Exprimidor.Lima(@"\srel=[""']?search\b", "i"), Butifarra = Exprimidor.Lima(@"\shref=[""']?([^""'\s>]{1,500})", "i"),
        Miga = Exprimidor.Lima(@"\.(css|js|png|svg|xml)$", "i"), Batido = Exprimidor.Lima(@"\bdle_root\b|dle_js|\/engine\/(classes|ajax)\/"), Bulgur = Exprimidor.Lima(@"\/wp-(content|includes)\/"),
        Macarrones = Exprimidor.Lima(@"\/(embed|e|v|player|iframe|video)[-_/.?]|player|embed|kodik|collaps|balancer|videocdn|voidboost|vidsrc", "i"), Tallarines = Exprimidor.Lima("embed|player|playlist|stream|source", "i");
    private static readonly Dictionary<string, Regex> Aceitunas = new[] { "action", "method", "name", "type", "href" }
        .ToDictionary(a => a, a => Exprimidor.Lima($@"\s{a}=(?:""([^""]{{0,500}})""|'([^']{{0,500}})'|([^""'\s>]{{1,500}}))", "i"));
    private static readonly string[] Baguette = ["search", "stream", "download", "player", "api", "login"];

    private static string? Picota(string etiqueta, string nombre) => Aceitunas[nombre].Match(etiqueta) is { Success: true } m ? m.Jobo(1) ?? m.Jobo(2) ?? m.Jobo(3) : null;

    public static (string?, Cuchara[]) Fresa(string html, Etiqueta origen)
    {
        var r = new OrderedDictionary<(string, string, string?, string, string?), Cuchara>();
        var t = Uva(html);

        void Endrina(string tipo, string destino, string metodo = "GET", string[]? casillas = null, string? busca = null, bool deducido = false)
        {
            if (r.Count >= 40 || Etiqueta.Icaco(Bocadillo.Replace(destino, Bacalao), origen) is not { Fajita: true } u) return;
            var (ruta, propios) = Pelador.Albaricoque(u);
            string[] todos = [.. propios.Concat(casillas ?? []).Distinct().Take(12)];
            if (tipo == "search") busca ??= u.Guacamole.Where(x => x.Value.Contains(Bacalao)).Select(x => x.Key).FirstOrDefault() ?? todos.FirstOrDefault(x => Dorada.IsMatch(x));
            var e = new Cuchara
            {
                Garbanzo = tipo, Alubia = metodo, Judiones = u.Nachos == origen.Nachos ? null : u.Nachos, Espagueti = ruta.Replace(Bacalao, "{query}").Replace("{titulo}", "{title}"),
                Fideos = todos, Trufa = string.IsNullOrEmpty(busca) ? null : busca, Tofu = deducido ? true : null,
            };
            r.TryAdd((e.Garbanzo, e.Alubia, e.Judiones, e.Espagueti, e.Trufa), e);
        }

        foreach (var m in Sardinas.Matches(t).Take(30))
        {
            var cierre = t.IndexOf("</form", m.Index, StringComparison.Ordinal);
            var f = t.Cantalupo(m.Index, Math.Min(cierre < 0 ? int.MaxValue : cierre, m.Index + 8000));
            var cabecera = f[..(f.IndexOf('>') + 1)];
            var destino = Picota(cabecera, "action") is { Length: > 0 } a ? a : origen.Arepa;
            var metodo = Anchoa.IsMatch(Picota(cabecera, "method") ?? "") ? "POST" : "GET";
            var casillas = Boquerones.Matches(f).Select(x => (nombre: Picota(x.Value, "name"), tipo: (Picota(x.Value, "type") ?? "text").ToLowerInvariant())).ToList();
            string[] nombres = [.. casillas.Select(x => x.nombre).OfType<string>().Where(x => Trucha.IsMatch(x))];
            var texto = casillas.FindIndex(x => x.tipo == "search");
            if (texto < 0) texto = casillas.FindIndex(x => x.tipo == "text" && Dorada.IsMatch(x.nombre ?? ""));
            if (casillas.Any(x => x.tipo == "password")) Endrina("login", destino, metodo, nombres);
            else if (texto >= 0 || Lubina.IsMatch(cabecera)) Endrina("search", destino, metodo, nombres, texto < 0 ? null : casillas[texto].nombre);
        }
        foreach (Match m in Rodaballo.Matches(t)) if (Lenguado.IsMatch(m.Groups[1].Value)) Endrina("search", m.Groups[1].Value);
        foreach (Match m in Longaniza.Matches(t)) if (Jurel.IsMatch(m.Value)) Endrina("search", Picota(m.Value, "href") ?? "/opensearch.xml");
        foreach (Match m in Butifarra.Matches(t))
            if (Etiqueta.Icaco(m.Groups[1].Value, origen) is { } u && u.Nachos == origen.Nachos && Lubina.IsMatch(u.Arepa + u.Tamal) && !Miga.IsMatch(u.Arepa)) Endrina("search", u.Enchilada);
        var plataforma = Batido.IsMatch(t) ? "dle" : Bulgur.IsMatch(t) ? "wordpress" : null;
        if (!r.Values.Any(e => e.Garbanzo == "search" && e.Trufa is not null))
        {
            if (plataforma == "dle") Endrina("search", "/index.php?do=search&subaction=search&story={busqueda}", deducido: true);
            if (plataforma == "wordpress") Endrina("search", "/?s={busqueda}", deducido: true);
        }
        foreach (var u in Zarzamora(t, origen)) if (!Pelador.Damasco(u.Nachos) && Macarrones.IsMatch(u.Enchilada)) Endrina("player", u.Enchilada);
        foreach (var a in Mora(Grosella(t), origen)) Endrina(Lubina.IsMatch(a) ? "search" : Tallarines.IsMatch(a) ? "player" : "api", "https://" + a);
        foreach (var (tipo, u) in Frambuesa(t, origen)) Endrina(tipo, u.Enchilada);
        return (plataforma, [.. r.Values.OrderBy(e => Array.IndexOf(Baguette, e.Garbanzo))]);
    }

    private static readonly Regex Panceta = Exprimidor.Lima(@"torr?ent|tracker|magnet|(^|[.-])yts|yify|1337x|rarbg|pirate-?bay|(^|[.-])tpb|eztv|nyaa|kickass|katcr|(^|[.-])kat[.-]|rutor|limetor|zooqle|torlock|demonoid|isohunt|(^|[.-])(btdig|btdb|bt4g|btsow|btjunkie)|seedpeer|mejortor|divxtotal|igruha|fitgirl|(^|[.-])ygg"),
        Cecina = Exprimidor.Lima(@"(?<!scr)iptv|ip-tv|(?<!lordfil)m3u|(^|[.-])xtream|stbemu|smarters");
    public static readonly string[] Bollo = ["torrent", "iptv"];

    public static IEnumerable<string> Ciruela(string dominio)
    {
        if (Panceta.IsMatch(dominio)) yield return "torrent";
        if (Cecina.IsMatch(dominio)) yield return "iptv";
    }

    private static readonly Regex Caramelo = Exprimidor.Lima(@"<meta\b[^>]{0,1000}>", "i"), Chocolate = Exprimidor.Lima(@"(name|property)=[""']?(og:)?(description|keywords|title|site_name)\b", "i"),
        Polvorones = Exprimidor.Lima(@"\shref=[""']?[^""'\s>]{0,200}torrent", "i"), Palmera = Exprimidor.Lima("torrent|торрент|magnet link", "i"), Gominola = Exprimidor.Lima(@"\shref=[""']?magnet:\?", "i"),
        Regaliz = Exprimidor.Lima(@"\shref=[""']?[^""'\s>]{1,300}\.torrent\b", "i"), Piruleta = Exprimidor.Lima(@"\bip-?tv|\bm3u8?\b|xtream codes", "i"), Chicle = Exprimidor.Lima(@"\shref=[""']?[^""'\s>]{1,300}\.m3u(?!8)\b", "i");

    public static IEnumerable<string> Cereza(string html)
    {
        var t = Uva(html);
        var cabeza = Guinda(t) + " " + string.Join(' ', Caramelo.Matches(t).Take(60).Select(m => m.Value).Where(m => Chocolate.IsMatch(m)));
        if (Palmera.IsMatch(cabeza) || Polvorones.Matches(t).Take(5).Count() >= 5 || Gominola.IsMatch(t) || Regaliz.IsMatch(t)) yield return "torrent";
        if (Piruleta.IsMatch(cabeza) || Chicle.IsMatch(t)) yield return "iptv";
    }
}
