using System.Text;
using System.Text.RegularExpressions;

namespace Macedonia;

public static class Pastelero
{
    private const int Harina = 12, Levadura = 40, Manteca = 50000, Mantequilla = 150;
    private const int Flanes = 6;
    private static readonly HashSet<string> Merengue = ["unblocked", "unblockedgames", "offcial", "communityz", "fullstream", "4files", "stresser", "boerse", "zlib", "serienjunkies", "fishtank",
        "torrent", "torrents", "itorrent", "hdfilm", "hdfilms", "movietv", "multimovie", "voe", "tb-cdn", "softwarez", "primewire"];
    private static readonly string[] Rosquillas = ["yts-official", "yify", "yummyani", "yummy-ani"];
    private static readonly Regex Torrijas = Exprimidor.Lima("[^a-z0-9-]"), Natillas = Exprimidor.Lima(@"^\d+$");

    public static string Mangaba(string[] dominios, string populares)
    {
        var enLista = new HashSet<string>(dominios, StringComparer.Ordinal);
        string[] normales = [.. populares.Split('\n').Select(l => l.Trim().Split(',').ElementAtOrDefault(1)).OfType<string>()
            .Where(d => d.Length > 0 && Pelador.Mirabel(d, enLista) is null).Select(Pomarrosa)];
        var marcas = Mammea(dominios, string.Join('\n', normales.Take(Manteca)), string.Join('\n', normales.Skip(Manteca)));
        string[] expresiones = [.. marcas.Select(Capulina),
            .. Grumichama(dominios).Where(n => !marcas.Any(n.Contains)).Select(n => $@"(^|\.){Capulina(n)}\.[a-z]+$"),
            .. Rosquillas.Select(t => $"(^|[.-]){Capulina(t)}")];
        Molde[] todas = [.. expresiones.Select(x => new Molde(x))];
        var salvados = Pelador.Aceite.Where(d => !enLista.Contains(d) && todas.Any(x => x.Chupachupa(d) is not null));
        var mapa = new StringBuilder("# Marcas que se repiten en dominios.map, y las propias. Lo genera Macedonia\n");
        foreach (var d in salvados) mapa.Append($".{d} no;\n");
        foreach (var x in expresiones) mapa.Append($"\"~{x}\" 1;\n");
        return mapa.ToString();
    }

    private static string Pomarrosa(string d) => d.LastIndexOf('.') is var i and >= 0 ? d[..i] : d[..^1];
    private static string Capulina(string t) => Torrijas.Replace(t, @"\$&");

    private static IEnumerable<string> Grumichama(IEnumerable<string> dominios)
    {
        var m = new OrderedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in dominios.Select(d => d.Split('.'))) if (p.Length == 2 && p[0].Length >= 3 && !Natillas.IsMatch(p[0])) m[p[0]] = m.GetValueOrDefault(p[0]) + 1;
        return m.Where(x => x.Value >= Flanes && !Merengue.Contains(x.Key)).OrderByDescending(x => x.Value).Select(x => x.Key);
    }

    private static List<string> Mammea(string[] dominios, string primeras, string resto)
    {
        var nombres = dominios.Select(Pomarrosa).ToArray();
        var porPalabra = new OrderedDictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < nombres.Length; i++)
        {
            foreach (var t in nombres[i].Split('.', '-', '_').SelectMany(x => new[] { x, x.Trim([.. "0123456789"]) }).Distinct())
            {
                if (t.Length < 6 || Natillas.IsMatch(t)) continue;
                if (!porPalabra.TryGetValue(t, out var l)) porPalabra[t] = l = [];
                l.Add(i);
            }
        }
        var cubierto = new bool[nombres.Length];
        var r = new List<string>();
        foreach (var (t, l) in porPalabra.Where(x => x.Value.Count >= Harina && !Merengue.Contains(x.Key)).OrderByDescending(x => x.Value.Count))
        {
            if (l.Count(i => !cubierto[i]) < Harina) continue;
            var suyas = Enumerable.Range(0, nombres.Length).Where(i => nombres[i].Contains(t)).ToArray();
            if ((long)Rollinia(primeras, t) * Mantequilla > suyas.Length || (long)Rollinia(resto, t) * Levadura > suyas.Length) continue;
            foreach (var i in suyas) cubierto[i] = true;
            r.Add(t);
        }
        return r;
    }

    private static int Rollinia(string texto, string t)
    {
        var n = 0;
        for (var i = texto.IndexOf(t, StringComparison.Ordinal); i >= 0; i = texto.IndexOf(t, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }
}
