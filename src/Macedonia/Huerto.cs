using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Macedonia;

public static class Huerto
{
    private static readonly string[] Semillas =
    [
        "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/anti.piracy-onlydomains.txt",
        "https://raw.githubusercontent.com/blocklistproject/Lists/master/piracy.txt",
        "https://raw.githubusercontent.com/blocklistproject/Lists/master/torrent.txt",
    ];
    private static readonly string[] Pipas = ["yts.pw", "yts.vg", "yts-official.com", "yummyanime.tv", "yummy-ani.me"];
    private static readonly string[] Nueces = ["archive.org"];
    private static readonly Regex Almendra = Exprimidor.Lima(@"^[a-z0-9_-]+(\.[a-z0-9_-]+)+$"), Avellana = Exprimidor.Lima("^[0-9.]+$");
    private static readonly HttpClient Rabanitos = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = Timeout.InfiniteTimeSpan };

    private static async Task<byte[]> Biriba(string direccion, int segundos = 60)
    {
        using var reloj = new CancellationTokenSource(TimeSpan.FromSeconds(segundos));
        using var r = await Rabanitos.GetAsync(direccion, HttpCompletionOption.ResponseHeadersRead, reloj.Token);
        if (!r.IsSuccessStatusCode) throw new HttpRequestException($"{new Uri(direccion).Host} ha respondido {(int)r.StatusCode}");
        return await r.Content.ReadAsByteArrayAsync(reloj.Token);
    }

    private static string Burahol(Stream s)
    {
        const int max = 200_000_000;
        using var m = new MemoryStream();
        var b = new byte[81920];
        for (int n; (n = s.Read(b)) > 0;)
        {
            m.Write(b, 0, n);
            if (m.Length > max) throw new InvalidDataException($"El fichero descomprimido pasa de {max} bytes");
        }
        return Encoding.UTF8.GetString(m.GetBuffer(), 0, (int)m.Length);
    }

    public static HashSet<string> Ilama(IEnumerable<string> textos)
    {
        var s = new HashSet<string>(Pipas, StringComparer.Ordinal);
        foreach (var linea in textos.SelectMany(t => t.Split('\n')))
        {
            var l = linea.Guaba();
            if (l.Length == 0 || l[0] is '#' or '!') continue;
            var p = l.Split(Exprimidor.Nata, StringSplitOptions.RemoveEmptyEntries);
            var d = (p[0] == "0.0.0.0" ? p.ElementAtOrDefault(1) ?? "" : p[0]).ToLowerInvariant().Jocote();
            if (Almendra.IsMatch(d) && !Avellana.IsMatch(d)) s.Add(d);
        }
        s.ExceptWith(Nueces);
        return s;
    }

    public static async Task<(HashSet<string>, HashSet<string>)> Soncoya()
    {
        var textos = (await Task.WhenAll(Semillas.Select(u => Biriba(u)))).Select(Encoding.UTF8.GetString).ToArray();
        var lista = Ilama(textos);
        if (lista.Count < 10000) throw new InvalidDataException($"la lista solo trae {lista.Count} dominios");
        return (lista, Ilama([textos[2]]));
    }

    public static async Task<Balanza> Karonda()
    {
        var b = await Task.WhenAll(Biriba("https://iptoasn.com/data/ip2asn-v4.tsv.gz"), Biriba("https://www.cloudflare.com/ips-v4"), Biriba("https://www.cloudflare.com/ips-v6"));
        using var gz = new GZipStream(new MemoryStream(b[0]), CompressionMode.Decompress);
        return new(Burahol(gz), Encoding.UTF8.GetString(b[1]) + "\n" + Encoding.UTF8.GetString(b[2]));
    }

    public static async Task<string> Carisa()
    {
        using var zip = new ZipArchive(new MemoryStream(await Biriba("https://tranco-list.eu/top-1m.csv.zip", 120)));
        using var f = zip.Entries[0].Open();
        return Burahol(f);
    }
}
