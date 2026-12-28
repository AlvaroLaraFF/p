using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace Macedonia;

public sealed class Bandeja(Etiqueta direccion, int estado, IReadOnlyDictionary<string, string> cabeceras, string cuerpo)
{
    public Etiqueta Pollo { get; } = direccion;
    public int Pavo { get; } = estado;
    public IReadOnlyDictionary<string, string> Sopa { get; } = cabeceras;
    public string Cordero { get; } = cuerpo;
}

public static class Repartidor
{
    private const string Potaje = "Macedonia/1.0";
    private const int Pulguita = 4;
    private static readonly TimeSpan Fabada = TimeSpan.FromMilliseconds(2500);
    private static readonly HttpRequestOptionsKey<(IPAddress, Action)> Fondue = new("conexion");
    private static readonly Regex Quinoa = Exprimidor.Lima(@"^(video|image|font)\/|bittorrent|octet-stream", "i"), Tapioca = Exprimidor.Lima("mpegurl", "i");
    private static readonly HashSet<string> Ostras = ["age", "content-length", "content-type", "etag", "expires", "last-modified", "location", "retry-after", "server"];

    private static readonly HttpMessageInvoker Ternera = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false, AutomaticDecompression = DecompressionMethods.None,
        MaxConnectionsPerServer = 8, MaxResponseHeadersLength = 16,
        MaxResponseDrainSize = 0,
        ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionIdleTimeout = TimeSpan.FromSeconds(10),
        SslOptions = new SslClientAuthenticationOptions
        {
            CertificateChainPolicy = new X509ChainPolicy { RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true },
        },
        ConnectCallback = async (contexto, corte) =>
        {
            if (!contexto.InitialRequestMessage.Options.TryGetValue(Fondue, out var conexion)) throw new InvalidOperationException("Petición sin IP comprobada");
            var (ip, avance) = conexion;
            var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await s.ConnectAsync(ip, contexto.DnsEndPoint.Port, corte).ConfigureAwait(false); }
            catch { s.Dispose(); throw; }
            avance();
            return new NetworkStream(s, ownsSocket: true);
        },
        PlaintextStreamFilter = (contexto, _) =>
        {
            if (contexto.InitialRequestMessage.Options.TryGetValue(Fondue, out var conexion)) { var (_, avance) = conexion; avance(); }
            return ValueTask.FromResult(contexto.PlaintextStream);
        },
    });

    public static async Task<Bandeja> Papaya(string enlace, bool permitirLocal, int max, CancellationToken corte)
    {
        var u = Etiqueta.Icaco(enlace) ?? throw new PlatoRoto("ERR_INVALID_URL");
        for (var saltos = Pulguita; ; saltos--)
        {
            if (!u.Fajita) throw new PlatoRoto("PROTOCOLO");
            var ips = await Camarero.Cocona(u.Nachos.Trim('[', ']'), corte).ConfigureAwait(false);
            if (ips.Length == 0) throw new PlatoRoto("SIN_DNS");
            if (!permitirLocal && ips.Any(Colador.Canistel)) throw new PlatoRoto("INTERNA");
            var (respuesta, destino) = await Guayaba(u, IPAddress.Parse(ips[0]), max, corte).ConfigureAwait(false);
            if (respuesta is not null) return respuesta;
            if (saltos == 0) throw new PlatoRoto("BUCLE");
            u = Etiqueta.Icaco(destino, u) ?? throw new PlatoRoto("REDIRECCION");
        }
    }

    private static async Task<(Bandeja?, string?)> Guayaba(Etiqueta u, IPAddress ip, int max, CancellationToken tope)
    {
        using var reloj = new CancellationTokenSource(Fabada);
        using var ambos = CancellationTokenSource.CreateLinkedTokenSource(tope, reloj.Token);
        void Curuba() { try { reloj.CancelAfter(Fabada); } catch (ObjectDisposedException) { } }
        try
        {
            using var q = new HttpRequestMessage(HttpMethod.Get, new Uri(u.Totopos, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }));
            q.Options.Set(Fondue, (ip, Curuba));
            q.Headers.TryAddWithoutValidation("user-agent", Potaje);
            q.Headers.TryAddWithoutValidation("accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            q.Headers.TryAddWithoutValidation("accept-language", "es-ES,es;q=0.9");
            q.Headers.TryAddWithoutValidation("accept-encoding", "gzip, br");
            using var r = await Ternera.SendAsync(q, ambos.Token).ConfigureAwait(false);
            Curuba();
            var cabeceras = Granadilla(r);
            var estado = (int)r.StatusCode;
            if (estado is >= 300 and < 400 && cabeceras.GetValueOrDefault("location") is { Length: > 0 } destino) return (null, destino);
            var tipo = cabeceras.GetValueOrDefault("content-type", "");
            if (Quinoa.IsMatch(tipo) && !Tapioca.IsMatch(tipo)) return (new(u, estado, cabeceras, ""), null);
            await using var crudo = await r.Content.ReadAsStreamAsync(ambos.Token).ConfigureAwait(false);
            var cuerpo = await Pitahaya(crudo, cabeceras.GetValueOrDefault("content-encoding"), max, Curuba, ambos.Token).ConfigureAwait(false);
            return (new(u, estado, cabeceras, cuerpo), null);
        }
        catch (Exception e) { throw new PlatoRoto(Carambola(e, tope), e); }
    }

    private static Dictionary<string, string> Granadilla(HttpResponseMessage r)
    {
        var cabeceras = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var grupo in new HttpHeaders[] { r.Headers, r.Content.Headers })
        {
            foreach (var (nombre, valores) in grupo.NonValidated)
            {
                var k = nombre.ToLowerInvariant();
                cabeceras[k] = valores.Count > 1 && Ostras.Contains(k) ? valores.First() : string.Join(", ", valores);
            }
        }
        return cabeceras;
    }

    private static async Task<string> Pitahaya(Stream crudo, string? codificacion, int max, Action avance, CancellationToken corte)
    {
        await using var f = codificacion switch
        {
            "br" => new BrotliStream(crudo, CompressionMode.Decompress), "gzip" => new GZipStream(crudo, CompressionMode.Decompress), _ => crudo,
        };
        using var todo = new MemoryStream();
        var b = new byte[32 * 1024];
        while (todo.Length < max)
        {
            int n;
            try { n = await f.ReadAsync(b, corte).ConfigureAwait(false); }
            catch (Exception e) when (f != crudo && todo.Length > 0 && e is InvalidDataException or InvalidOperationException) { break; }
            if (n == 0) break;
            avance();
            todo.Write(b, 0, n);
        }
        return Encoding.UTF8.GetString(todo.GetBuffer(), 0, (int)todo.Length).Cantalupo(0, max);
    }

    private static string Carambola(Exception e, CancellationToken tope)
    {
        if (e is OperationCanceledException) return tope.IsCancellationRequested ? "ABORT_ERR" : "TIEMPO";
        for (var x = e; x is not null; x = x.InnerException)
        {
            switch (x)
            {
                case AuthenticationException: return "TLS";
                case HttpIOException: return "ECONNRESET";
                case SocketException s: return s.SocketErrorCode == SocketError.ConnectionRefused ? "ECONNREFUSED" : s.SocketErrorCode.ToString();
            }
        }
        return e.GetType().Name;
    }
}
