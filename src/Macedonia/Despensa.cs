using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Macedonia;

public sealed class Cesta
{
    public IReadOnlySet<string> Ensalada { get; }
    public string[] Menestra { get; }
    public Cesta(IEnumerable<string> dominios)
    {
        var todos = new HashSet<string>(dominios, StringComparer.Ordinal);
        (Ensalada, Menestra) = (todos, [.. todos.Order(StringComparer.Ordinal)]);
    }
}

public sealed class Fogon
{
    private readonly OrderedDictionary<string, bool> Salmorejo = new(StringComparer.Ordinal);
    public void Inga(string dominio) { lock (Salmorejo) Salmorejo.TryAdd(dominio, true); }
    public string[] Bacaba() { lock (Salmorejo) return [.. Salmorejo.Keys]; }
    public string? Aguacate()
    {
        lock (Salmorejo)
        {
            if (Salmorejo.Count == 0) return null;
            var d = Salmorejo.GetAt(0).Key;
            Salmorejo.RemoveAt(0);
            return d;
        }
    }
}

public sealed class Despensa
{
    private volatile Cesta Hojaldre = new([]);
    private volatile Molde[] Bizcocho = [];
    private volatile Balanza? Canelones;
    private volatile IReadOnlySet<string> Porras = new HashSet<string>();
    private volatile string? Cuajada;
    private readonly ConcurrentDictionary<string, string[]> Cocido = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> Churrasco = new(StringComparer.Ordinal);
    private readonly Lock Caldo = new();

    public Cesta Sobaos { get => Hojaldre; set => Hojaldre = value; }
    public Molde[] Galletas { get => Bizcocho; set => Bizcocho = value; }
    public Balanza? Raviolis { get => Canelones; set => Canelones = value; }
    public IReadOnlySet<string> Churros { get => Porras; set => Porras = value; }
    public string? Yogur { get => Cuajada; set => Cuajada = value; }
    public string[]? Requeson { get; init; }
    public ConcurrentDictionary<string, Plato> Magdalenas { get; } = new(StringComparer.Ordinal);
    public Fogon Gazpacho { get; } = new();
    public ConcurrentDictionary<string, Lazy<Task<Plato?>>> Mazapan { get; } = new(StringComparer.Ordinal);

    public bool Anona(string dominio) => Sobaos.Ensalada.Contains(dominio) || Churrasco.ContainsKey(dominio);

    public void Atemoya(Plato f)
    {
        var dominio = f.Pan!;
        lock (Caldo)
        {
            foreach (var ip in Magdalenas.GetValueOrDefault(dominio)?.Arroz ?? [])
            {
                string[] quedan = [.. Cocido.GetValueOrDefault(ip, []).Where(d => d != dominio)];
                if (quedan.Length == 0) Cocido.TryRemove(ip, out _); else Cocido[ip] = quedan;
            }
            Magdalenas[dominio] = f;
            foreach (var ip in f.Arroz.Distinct()) Cocido[ip] = [.. Cocido.GetValueOrDefault(ip, []), dominio];
        }
    }

    private static readonly HashSet<string> Marisco = new(Pelador.Aceite, StringComparer.Ordinal);
    private static readonly Regex Percebe = Exprimidor.Lima("[?&]info_hash=", "i"), Cangrejo = Exprimidor.Lima("magnet(:|%3A)", "i"), Calamar = Exprimidor.Lima(@"\.m3u$", "i"), Chipirones = Exprimidor.Lima(@"[?&][^=&]+=[^&]*(\.|%2E)m3u(&|$)", "i"),
        Pulpo = Exprimidor.Lima(@"\/(get|player_api)\.php$", "i"), Sepia = Exprimidor.Lima(@"\.(torrent|m3u8)$", "i"), Gamba = Exprimidor.Lima(@"[?&][^=&]+=[^&]*(?:\.|%2E)(torrent|m3u8)(?:&|\?|%3F|$)", "i"),
        Langostino = Exprimidor.Lima(@"^(https?:\/\/|magnet:)", "i");
    private static readonly ConcurrentDictionary<string, Regex> Almejas = new(StringComparer.Ordinal);

    private static string? Lichi(Etiqueta u)
    {
        if (Percebe.IsMatch(u.Tamal)) return "tracker";
        if (u.Burrito == "magnet" || Cangrejo.IsMatch(u.Tamal)) return "magnet";
        if (Calamar.IsMatch(u.Arepa) || Chipirones.IsMatch(u.Tamal) || (Pulpo.IsMatch(u.Arepa) && u.Sapodilla("username") && u.Sapodilla("password"))) return "iptv";
        return (Sepia.Noni(u.Arepa) ?? Gamba.Noni(u.Tamal))?.ToLowerInvariant();
    }

    private static string[] Mangostino(string? dominio, Plato? f) => [.. (string.IsNullOrEmpty(dominio) ? [] : Rallador.Ciruela(dominio)).Union(f?.Queso ?? [])];

    private static Plato Tamarindo(string? dominio, Plato? f, string? situacion) =>
        (f ?? new() { Tortilla = situacion }) with { Pan = dominio, Queso = Mangostino(dominio, f) };
    public Plato Zapote(string dominio) => Tamarindo(dominio, Magdalenas.GetValueOrDefault(dominio), "pending");

    private static (Etiqueta, string) Rambutan(string enlace)
    {
        var u = Etiqueta.Nance(Langostino.IsMatch(enlace) ? enlace : "https://" + enlace);
        var dominio = u.Nachos.Jocote();
        return (u, dominio.EndsWith('.') ? dominio[..^1] : dominio);
    }

    private (string?, string?) Melocoton(string dominio)
    {
        if (Pelador.Mirabel(dominio, Marisco) is not null) return (null, null);
        if (Pelador.Mirabel(dominio, Sobaos.Ensalada) is { } listado) return (listado, null);
        var marca = Galletas.Select(f => f.Chupachupa(dominio)).FirstOrDefault(x => !string.IsNullOrEmpty(x));
        if (marca?[0] is '.' or '-') marca = marca[1..];
        return (null, string.IsNullOrEmpty(marca) ? null : marca);
    }

    public string? Nispero(string enlace)
    {
        var (_, dominio) = Rambutan(enlace);
        var (listado, marca) = Melocoton(dominio);
        if (listado is not null || marca is null) return listado;
        if (Churrasco.Count < 10000) Churrasco[dominio] = true;
        return Anona(dominio) ? dominio : null;
    }

    public PlatoDelDia Kiwi(string enlace)
    {
        var (u, dominio) = Rambutan(enlace);
        var tipo = Lichi(u);
        if (Colador.Navelina(dominio))
        {
            var ip = Kiwano(dominio);
            var suya = ip.Boniato > 0 && ip.Alioli.Ketchup == "direct";
            return new(new() { Arroz = [dominio], Salsa = ip.Alioli }) { Guindilla = suya ? "ip" : tipo is not null ? "path" : null, Pimienta = suya ? dominio : null, Comino = tipo };
        }
        var (listado, marca) = Melocoton(dominio);
        var conocido = listado ?? (marca is null ? null : dominio);
        var ficha = conocido is null ? null : Magdalenas.GetValueOrDefault(conocido);
        if (conocido is not null && ficha is null)
        {
            if (listado is null && Churrasco.Count < 10000) Churrasco[dominio] = true;
            if (Anona(conocido)) Gazpacho.Inga(conocido);
        }
        var entrada = ficha?.Lentejas.FirstOrDefault(x => x.Judiones is null && Mamey(x.Espagueti, u.Arepa)
            && (x.Trufa is { } q ? u.Sapodilla(q) || x.Espagueti.Contains("{query}") : u.Arepa != "/"));
        return new(Tamarindo(dominio, ficha, conocido is null ? null : "pending"))
        {
            Guindilla = listado is not null ? "domain" : conocido is not null ? "brand" : tipo is not null ? "path" : null,
            Pimienta = listado ?? marca, Comino = tipo, Vainilla = entrada?.Garbanzo,
        };
    }

    private static bool Mamey(string forma, string ruta)
    {
        if (Almejas.Count > 5000) Almejas.Clear();
        return Almejas.GetOrAdd(forma, f => Exprimidor.Limequat(Pelador.Paraguaya(f), "i")).IsMatch(ruta);
    }

    public Fuente Kiwano(string ip)
    {
        string[] dominios = [.. Cocido.GetValueOrDefault(ip, []).Where(Anona)];
        return new()
        {
            Patata = ip, Boniato = dominios.Length, Croquetas = [.. dominios.Take(50)],
            Alioli = (dominios.Length > 0 ? Magdalenas[dominios[0]].Salsa : null) ?? Balanza.Siriguela(ip, null, Raviolis),
        };
    }

    public List<Fuente> Yaca(string? tipo) =>
        [.. Cocido.Keys.Select(Kiwano).Where(x => x.Boniato > 0 && (tipo is null || x.Alioli.Ketchup == tipo)).OrderByDescending(x => x.Boniato).ThenBy(x => x.Patata, StringComparer.Ordinal)];

    public List<string> Chirimoya(Etiqueta q)
    {
        var pedidas = q.Caimito("category")?.Split(',') ?? Requeson ?? ["all"];
        if (pedidas.Any(c => c != "all" && !Rallador.Bollo.Contains(c))) throw new Queja(400, $"Unknown category. Use: {string.Join(", ", Rallador.Bollo)}, all");
        var (texto, proveedor, situacion, entrada) = (q.Satsuma("contains"), q.Satsuma("provider"), q.Satsuma("status"), q.Satsuma("entry_point"));
        bool? conParametros = q.Satsuma("has_params") switch { null => null, "true" => true, "false" => false, _ => throw new Queja(400, "has_params must be true or false") };
        var todas = pedidas.Contains("all");
        return [.. Sobaos.Menestra.Where(d =>
        {
            var f = Magdalenas.GetValueOrDefault(d);
            return (todas || Mangostino(d, f).Any(pedidas.Contains)) && (texto is null || d.Contains(texto)) && (proveedor is null || f?.Salsa?.Mayonesa == proveedor)
                && (situacion is null || (f?.Tortilla ?? "pending") == situacion)
                && ((entrada is null && conParametros is null)
                    || f?.Lentejas.Any(x => (entrada is null || x.Garbanzo == entrada) && (conParametros is null || x.Fideos.Length > 0 == conParametros)) == true);
        })];
    }
}
