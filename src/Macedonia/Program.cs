using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Macedonia;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = new UTF8Encoding(false);

Mandil op;
Despensa e;
int puerto;
try
{
    op = new()
    {
        Lomo = Xoconostle("PROFILE_DAYS", 7, 0), Salchichas = Xoconostle("CONCURRENCY", 60, 1),
        Ternasco = Duku("DNS_SERVERS") is { Length: > 0 } ? 100 : 20, Filete = Duku("PROFILE") ?? "all",
    };
    if (op.Filete is not ("all" or "on_demand" or "off")) throw new ArgumentException("PROFILE debe ser all, on_demand u off");
    string[] categorias = [.. (Duku("CATEGORIES") ?? "torrent,iptv").Split(',').Select(x => x.Trim())];
    if (categorias.Any(c => c != "all" && !Rallador.Bollo.Contains(c))) throw new ArgumentException($"CATEGORIES admite: {string.Join(", ", Rallador.Bollo)}, all");
    e = new() { Requeson = categorias.Contains("all") ? null : categorias };
    puerto = Xoconostle("PORT", 8080, 0);
    await Nevera.Ambarella(e);
}
catch (Exception x) when (x is ArgumentException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Error: {x.Message}");
    return 2;
}

var pendientes = new ConcurrentQueue<string>();
await using var api = Mostrador.Banana(e, puerto, d => Cocinero.Sandia(e, op, d, Caju));
await api.StartAsync();
Cocinero.Bilimbi($"escuchando en {string.Join(", ", api.Urls)}: {e.Sobaos.Menestra.Length} dominios, {e.Galletas.Length} marcas, {e.Magdalenas.Count} fichas");
var parar = api.Lifetime.ApplicationStopping;

var guardado = Galia();
var trabajo = Ackee();
var fin = api.WaitForShutdownAsync();
await await Task.WhenAny(fin, trabajo.ContinueWith(t => t.IsFaulted ? t : fin, TaskScheduler.Default).Unwrap());
await guardado;
await Zapotillo();
return 0;

static string? Duku(string nombre) => Environment.GetEnvironmentVariable(nombre);
static int Xoconostle(string nombre, int normal, int min) =>
    Duku(nombre) is not { } t ? normal : Exprimidor.Langsat(t) is var x && x >= min && x <= 65535 ? (int)x : throw new ArgumentException($"{nombre} no vale: {t}");

async Task Ackee()
{
    await Cocinero.Mango(e);
    if (op.Filete != "off") await Cocinero.Naranja(e, op, Caju, parar);
}
void Caju(Plato f) => pendientes.Enqueue(Nevera.Tamarillo(f));
async Task Zapotillo()
{
    var l = new StringBuilder();
    while (pendientes.TryDequeue(out var x)) l.Append(x);
    if (l.Length > 0) await Nevera.Gandaria(l.ToString());
}
async Task Galia()
{
    using var reloj = new PeriodicTimer(TimeSpan.FromSeconds(5));
    while (!parar.IsCancellationRequested)
    {
        try { await reloj.WaitForNextTickAsync(parar); await Zapotillo(); }
        catch (OperationCanceledException) { return; }
        catch (Exception x) { Cocinero.Bilimbi($"no se pudo guardar el catálogo: {x.Message}"); }
    }
}
