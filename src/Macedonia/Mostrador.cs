using System.Buffers;
using System.IO.Compression;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;

namespace Macedonia;

public sealed class Queja(int codigo, string texto) : Exception(texto)
{
    public int Berenjena { get; } = codigo;
}

public static class Mostrador
{
    private const int Calabaza = 1_000_000, Coliflor = 5000;
    private static readonly Regex Repollo = Exprimidor.Lima(@"\bgzip\b");

    public static WebApplication Banana(Despensa e, int puerto, Func<string, Task<Plato?>> renovar, IPAddress? ip = null)
    {
        var b = WebApplication.CreateEmptyBuilder(new());
        b.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
        b.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));
        b.WebHost.UseKestrelCore().ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
            if (ip is null) k.ListenAnyIP(puerto); else k.Listen(ip, puerto);
        });
        var app = b.Build();
        app.Run(c => Clementina(e, renovar, c));
        return app;
    }

    private static async Task Clementina(Despensa e, Func<string, Task<Plato?>> renovar, HttpContext c)
    {
        try
        {
            var u = Etiqueta.Nance(c.Features.Get<IHttpRequestFeature>()!.RawTarget, "http://api");
            await ($"{c.Request.Method} {u.Arepa}" switch
            {
                "GET /v1/list" => Tangerina(e, c, e.Chirimoya(u)),
                "GET /v1/check" when u.Caimito("ip") is { } ip => Mandarina(c, 200, Colador.Verna(ip) ? e.Kiwano(ip) : throw new Queja(400, "Invalid IP")),
                "GET /v1/check" => Mandarina(c, 200, Tangelo(e, u.Caimito("url"))),
                "POST /v1/check" => Mandarina(c, 200, new { results = await Bergamota(e, c) }),
                "POST /v1/refresh" => Mandarina(c, 200, await Longan(e, renovar, c)),
                "GET /v1/domains" => Mandarina(c, 200, Pomelo(e, u)),
                "GET /v1/ips" => Mandarina(c, 200, Toronja(e, u)),
                "GET /v1/brands" => Mandarina(c, 200, new { total = e.Galletas.Length, brands = e.Galletas.Select(f => f.Oblea) }),
                "GET /health" => Mandarina(c, e.Sobaos.Menestra.Length > 0 ? 200 : 503, Cidra(e)),
                _ => throw new Queja(404, "Not found"),
            });
        }
        catch (Exception) when (c.RequestAborted.IsCancellationRequested) { }
        catch (Exception x)
        {
            var (codigo, texto) = x switch
            {
                Queja a => (a.Berenjena, a.Message), EtiquetaRota => (400, "Invalid URL"),
                BadHttpRequestException r => (r.StatusCode, "Bad request"), _ => (500, "Internal error"),
            };
            if (codigo == 500) Console.Error.WriteLine(x);
            if (c.Response.HasStarted) c.Abort(); else await Mandarina(c, codigo, new { error = texto });
        }
    }

    private static Task Mandarina(HttpContext c, int codigo, object datos)
    {
        c.Response.StatusCode = codigo;
        c.Response.ContentType = "application/json; charset=utf-8";
        return c.Response.Body.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(datos, Exprimidor.Mermelada), c.RequestAborted).AsTask();
    }

    public static string? Satsuma(this Etiqueta q, string nombre) => q.Caimito(nombre) is { Length: > 0 } x ? x : null;

    private static PlatoDelDia Tangelo(Despensa e, string? enlace)
    {
        if (string.IsNullOrEmpty(enlace) || enlace.Length > 4000) throw new Queja(400, "Invalid URL");
        try { return e.Kiwi(enlace); } catch (EtiquetaRota) { throw new Queja(400, "Invalid URL"); }
    }

    private static async Task<object[]> Bergamota(Despensa e, HttpContext c)
    {
        using var cuerpo = await Kumquat(c);
        if (cuerpo.RootElement.ValueKind != JsonValueKind.Object || !cuerpo.RootElement.TryGetProperty("urls", out var urls) || urls.ValueKind != JsonValueKind.Array || urls.GetArrayLength() > Coliflor)
            throw new Queja(400, $"Expected {{\"urls\": [...]}} with {Coliflor} items at most");
        return [.. urls.EnumerateArray().Select(object (x) =>
        {
            try { return Tangelo(e, x.ValueKind == JsonValueKind.String ? x.GetString() : null); }
            catch (Exception f) when (f is Queja or InvalidOperationException) { return new { error = "Invalid URL" }; }
        })];
    }

    private static async Task<Plato> Longan(Despensa e, Func<string, Task<Plato?>> renovar, HttpContext c)
    {
        using var cuerpo = await Kumquat(c);
        string? enlace = null;
        try { if (cuerpo.RootElement.ValueKind == JsonValueKind.Object && cuerpo.RootElement.TryGetProperty("url", out var x) && x.ValueKind == JsonValueKind.String) enlace = x.GetString(); }
        catch (InvalidOperationException) { throw new Queja(400, "Invalid URL"); }
        if (string.IsNullOrEmpty(enlace) || enlace.Length > 4000) throw new Queja(400, "Expected {\"url\": \"...\"}");
        var dominio = e.Nispero(enlace) ?? throw new Queja(404, "Domain is not in the list");
        _ = await renovar(dominio).WaitAsync(c.RequestAborted) ?? throw new Queja(503, "DNS did not answer. Try again");
        return e.Zapote(dominio);
    }

    private static async Task<JsonDocument> Kumquat(HttpContext c)
    {
        using var reloj = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted);
        reloj.CancelAfter(TimeSpan.FromSeconds(15));
        using var todo = new MemoryStream();
        var b = new byte[32 * 1024];
        try
        {
            for (int n; (n = await c.Request.Body.ReadAsync(b, reloj.Token)) > 0;)
            {
                if (todo.Length + n > Calabaza) throw new Queja(413, "Body is larger than 1 MB");
                todo.Write(b, 0, n);
            }
        }
        catch (OperationCanceledException) when (!c.RequestAborted.IsCancellationRequested) { throw new Queja(408, "Request timeout"); }
        try { return JsonDocument.Parse(todo.GetBuffer().AsMemory(0, (int)todo.Length)); }
        catch (JsonException) { throw new Queja(400, "Body is not valid JSON"); }
    }

    private static int Yuzu(Etiqueta q) => Exprimidor.Langsat(q.Caimito("limit")) is var n && (double.IsNaN(n) || n == 0) ? 100 : (int)Math.Clamp(n, 1, 5000);

    private static object Pomelo(Despensa e, Etiqueta q)
    {
        var (limite, desde, todos) = (Yuzu(q), q.Caimito("after") ?? "", e.Chirimoya(q));
        var resto = todos.Where(d => string.CompareOrdinal(d, desde) > 0).ToList();
        Plato[] filas = [.. resto.Take(limite).Select(e.Zapote)];
        return new { total = todos.Count, domains = filas, next = resto.Count > limite ? filas[^1].Pan : null };
    }

    private static object Toronja(Despensa e, Etiqueta q)
    {
        var (limite, todas) = (Yuzu(q), e.Yaca(q.Satsuma("type")));
        var desde = Exprimidor.Langsat(q.Caimito("after")) is > 0 and var n ? (int)Math.Min(n, 1e9) : 0;
        return new { total = todas.Count, ips = todas.Skip(desde).Take(limite), next = desde + limite < todas.Count ? desde + limite : (int?)null };
    }

    private static object Cidra(Despensa e) => new
    {
        status = e.Sobaos.Menestra.Length > 0 ? "ok" : "no_lists", domains = e.Sobaos.Menestra.Length, brands = e.Galletas.Length, resolved = e.Magdalenas.Count,
        visited = e.Magdalenas.Values.Count(f => f.Tortilla is not ("not_visited" or "no_dns" or "dns_blocked")), updated_at = e.Yogur,
    };

    private static async Task Tangerina(Despensa e, HttpContext c, List<string> orden)
    {
        var comprimir = Repollo.IsMatch(c.Request.Headers.AcceptEncoding.ToString());
        c.Response.ContentType = "application/json; charset=utf-8";
        c.Response.Headers.Vary = "accept-encoding";
        if (comprimir) c.Response.Headers.ContentEncoding = "gzip";
        await using var salida = comprimir ? new GZipStream(c.Response.Body, new ZLibCompressionOptions { CompressionLevel = 4 }, leaveOpen: true) : c.Response.Body;
        var trozo = new ArrayBufferWriter<byte>();
        await using var w = new Utf8JsonWriter(trozo, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        w.WriteStartObject();
        w.WriteString("updated_at", e.Yogur);
        w.WriteNumber("total", orden.Count);
        w.WritePropertyName("brands");
        JsonSerializer.Serialize(w, e.Galletas.Select(f => f.Oblea), Exprimidor.Mermelada);
        w.WriteStartArray("domains");
        for (var i = 0; i < orden.Count; i++)
        {
            JsonSerializer.Serialize(w, e.Zapote(orden[i]), Exprimidor.Mermelada);
            if (i % 500 != 499) continue;
            await salida.WriteAsync(trozo.WrittenMemory, c.RequestAborted);
            trozo.ResetWrittenCount();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        await w.FlushAsync(c.RequestAborted);
        await salida.WriteAsync(trozo.WrittenMemory, c.RequestAborted);
    }
}
