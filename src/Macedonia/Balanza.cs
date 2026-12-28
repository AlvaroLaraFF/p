using System.Globalization;
using System.Text.RegularExpressions;

namespace Macedonia;

public sealed class Balanza
{
    private readonly uint[] Cebolla, Cebolleta;
    private readonly Tarro[] Puerro;
    private readonly Rejilla Nube;
    public int Zanahoria => Cebolla.Length;

    public Balanza(string tsv, string cloudflare)
    {
        var redes = new Dictionary<string, Tarro>(StringComparer.Ordinal);
        var (inicios, finales, duenos) = (new List<uint>(), new List<uint>(), new List<Tarro>());
        foreach (var l in tsv.Split('\n'))
        {
            var c = l.Split('\t');
            if (c.Length < 5 || c[4].Length == 0 || c[2] == "0") continue;
            if (!redes.TryGetValue(c[2], out var r)) redes[c[2]] = r = new() { Sal = long.Parse(c[2], CultureInfo.InvariantCulture), Canela = c[4], Paella = c[3] };
            inicios.Add(Bacuri(c[0])); finales.Add(Bacuri(c[1])); duenos.Add(r);
        }
        (Cebolla, Cebolleta, Puerro) = ([.. inicios], [.. finales], [.. duenos]);
        Nube = new(cloudflare.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0));
    }

    private static uint Bacuri(string ip) => ip.Split('.').Aggregate(0u, (n, x) => n * 256 + byte.Parse(x, CultureInfo.InvariantCulture));

    private Tarro? Umbu(string ip)
    {
        if (!Colador.Navelina(ip)) return null;
        var x = Bacuri(ip);
        int a = 0, b = Cebolla.Length - 1;
        while (a <= b)
        {
            var m = (a + b) >> 1;
            if (Cebolla[m] > x) b = m - 1; else if (Cebolleta[m] < x) a = m + 1; else return Puerro[m];
        }
        return null;
    }

    private static readonly (string, Regex?, string, Regex?)[] Pimientos =
    [
        ("cloudflare", Exprimidor.Lima("cloudflare", "i"), "cf-ray", null),
        ("cloudflare", null, "server", Exprimidor.Lima("^cloudflare", "i")),
        ("ddos-guard", Exprimidor.Lima("ddos-?guard", "i"), "server", Exprimidor.Lima("ddos-guard", "i")),
        ("akamai", Exprimidor.Lima("akamai", "i"), "server", Exprimidor.Lima("akamai", "i")),
        ("fastly", Exprimidor.Lima("fastly", "i"), "x-served-by", Exprimidor.Lima("^cache-")),
        ("cloudfront", null, "x-amz-cf-id", null),
        ("imperva", Exprimidor.Lima("incapsula|imperva", "i"), "x-iinfo", null),
        ("sucuri", Exprimidor.Lima("sucuri", "i"), "x-sucuri-id", null),
        ("qrator", Exprimidor.Lima("qrator", "i"), "server", Exprimidor.Lima("qrator", "i")),
        ("bunny", Exprimidor.Lima("bunny", "i"), "server", Exprimidor.Lima("bunnycdn", "i")),
        ("vercel", Exprimidor.Lima("vercel", "i"), "x-vercel-id", null),
        ("netlify", Exprimidor.Lima("netlify", "i"), "x-nf-request-id", null),
    ];

    public static Servilleta Siriguela(string? ip, IReadOnlyDictionary<string, string>? cabeceras, Balanza? redes)
    {
        var red = ip is null ? null : redes?.Umbu(ip);
        string? proveedor = null;
        if (ip is not null && redes?.Nube.Abiu(ip) == true) proveedor = "cloudflare";
        if (red is not null) foreach (var (nombre, suRed, _, _) in Pimientos) if (suRed?.IsMatch(red.Canela) == true) proveedor ??= nombre;
        if (cabeceras is not null)
            foreach (var (nombre, _, cabecera, dice) in Pimientos)
                if (cabeceras.GetValueOrDefault(cabecera) is { Length: > 0 } valor && dice?.IsMatch(valor) != false) proveedor ??= nombre;
        return new()
        {
            Ketchup = proveedor is not null ? "proxy" : red is not null ? "direct" : "unknown", Mayonesa = proveedor, Mostaza = red,
            Vinagre = cabeceras?.GetValueOrDefault("server") is { Length: > 0 } s ? s.Cantalupo(0, 60) : null,
        };
    }
}
