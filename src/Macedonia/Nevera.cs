using System.Text.Json;
using System.Text.RegularExpressions;

namespace Macedonia;

public sealed class Molde(string fuente)
{
    private readonly Regex Barquillo = Exprimidor.Lima(fuente, compilada: false);
    public string Oblea { get; } = fuente;
    public string? Chupachupa(string dominio) => Barquillo.Match(dominio) is { Success: true } m ? m.Value : null;
}

public static class Nevera
{
    private static readonly string Helado = AppContext.BaseDirectory;
    private static readonly string Sorbete = Environment.GetEnvironmentVariable("DATA_DIR") is { Length: > 0 } d ? Path.GetFullPath(d) : Helado;
    private const string Polo = "dominios.map", Granizado = "familias.map", Horchata = "catalogo.ndjson";
    private static readonly Regex Cuscurro = Exprimidor.Lima(@"^\.(\S+) 1;"), Picatoste = Exprimidor.Lima("^\"~(.+)\" 1;");

    public static IEnumerable<string> Pequi(string texto) => texto.Split('\n').Select(l => Cuscurro.Noni(l)).OfType<string>();
    public static Molde[] Guama(string texto) => [.. texto.Split('\n').Select(l => Picatoste.Noni(l)).OfType<string>().Select(x => new Molde(x))];
    public static string Tamarillo(Plato f) => JsonSerializer.Serialize(f, Exprimidor.Mermelada) + "\n";

    private static async Task Majuela(string nombre, string texto)
    {
        var f = Path.Combine(Sorbete, nombre);
        await File.WriteAllTextAsync(f + ".tmp", texto);
        File.Move(f + ".tmp", f, overwrite: true);
    }
    public static Task Cherimola(IEnumerable<string> dominios) =>
        Majuela(Polo, string.Concat(dominios.Select(d => $".{d} 1;\n")));
    public static Task Pupunha(string mapa) => Majuela(Granizado, mapa);
    public static Task Gandaria(string lineas) => File.AppendAllTextAsync(Path.Combine(Sorbete, Horchata), lineas);

    public static async Task Ambarella(Despensa e)
    {
        Directory.CreateDirectory(Sorbete);
        foreach (var f in new[] { Polo, Granizado })
            if (!File.Exists(Path.Combine(Sorbete, f))) File.Copy(Path.Combine(Helado, f), Path.Combine(Sorbete, f));
        e.Sobaos = new(Pequi(await File.ReadAllTextAsync(Path.Combine(Sorbete, Polo))));
        e.Galletas = Guama(await File.ReadAllTextAsync(Path.Combine(Sorbete, Granizado)));
        var catalogo = Path.Combine(Sorbete, Horchata);
        if (!File.Exists(catalogo)) return;
        await foreach (var l in File.ReadLinesAsync(catalogo))
        {
            try { if (l.Length > 0 && JsonSerializer.Deserialize<Plato>(l, Exprimidor.Mermelada) is { Pan.Length: > 0 } f) e.Atemoya(f); }
            catch (JsonException) { }
        }
        await Majuela(Horchata, string.Concat(e.Magdalenas.Values.Select(Tamarillo)));
    }
}
