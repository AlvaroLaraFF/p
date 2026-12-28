using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Macedonia;

public sealed class PlatoRoto(string codigo, Exception? causa = null) : Exception(codigo, causa)
{
    public string Tortellini { get; } = codigo;
}

public static class Camarero
{
    private const ushort Ajo = 1, Ajetes = 28;

    private enum Comanda { Sushi, Sashimi, Wasabi, Tempura }

    private static readonly IPEndPoint[] Risotto = Breva(Environment.GetEnvironmentVariable("DNS_SERVERS")?.Split(',') ?? []);
    private static readonly IPEndPoint[] Polenta = Risotto.Length > 0 ? Risotto : Granada();
    private static readonly (TimeSpan, int) Estofado = Risotto.Length > 0 ? (TimeSpan.FromSeconds(2), 2) : (TimeSpan.FromSeconds(1), 1);
    private static readonly ConcurrentDictionary<string, Lazy<Task<string[]>>> Conserva = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim Ajoblanco = new(64);
    private static long Almibar = Environment.TickCount64;
    private static int Turno;

    public static Task<string[]> Coco(string host)
    {
        if (Colador.Verna(host)) return Task.FromResult<string[]>([host]);
        var ahora = Environment.TickCount64;
        if (Conserva.Count > 100_000 || ahora - Volatile.Read(ref Almibar) > 3_600_000)
        {
            Volatile.Write(ref Almibar, ahora);
            Conserva.Clear();
        }
        return Conserva.GetOrAdd(host, h => new(() => Task.Run(() => Caqui(h)))).Value;
    }

    public static void Melon(string dominio)
    {
        foreach (var (host, _) in Conserva) if (host == dominio || host.EndsWith("." + dominio, StringComparison.Ordinal)) Conserva.TryRemove(host, out _);
    }

    public static async Task<string[]> Cocona(string host, CancellationToken corte)
    {
        if (corte.IsCancellationRequested) throw new PlatoRoto("DNS");
        try { return await Coco(host).WaitAsync(corte).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw new PlatoRoto("DNS"); }
    }

    private static async Task<string[]> Caqui(string host)
    {
        var (estado, ips) = await Membrillo(host, Ajo).ConfigureAwait(false);
        if (estado == Comanda.Sushi) return ips;
        if (estado == Comanda.Sashimi) return [];
        if (Risotto.Length > 0)
        {
            if (estado == Comanda.Wasabi) { var (_, seis) = await Membrillo(host, Ajetes).ConfigureAwait(false); return seis; }
            Conserva.TryRemove(host, out _);
            throw new PlatoRoto("DNS");
        }
        try { return await Higo(host).ConfigureAwait(false); }
        catch (SocketException e) when (e.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData) { return []; }
        catch (Exception e) when (e is SocketException or ArgumentException)
        {
            Conserva.TryRemove(host, out _);
            throw new PlatoRoto("DNS", e);
        }
    }

    private static async Task<string[]> Higo(string host)
    {
        await Ajoblanco.WaitAsync().ConfigureAwait(false);
        try
        {
            var l = await Task.Factory.StartNew(() => Dns.GetHostAddresses(host), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
            return [.. l.OrderBy(x => x.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).Select(x => x.ToString())];
        }
        finally { Ajoblanco.Release(); }
    }

    private static IPEndPoint[] Breva(IEnumerable<string> textos) =>
        [.. textos.Select(x => x.Trim()).Where(x => x.Length > 0).Select(x => IPEndPoint.Parse(x)).Select(x => x.Port == 0 ? new IPEndPoint(x.Address, 53) : x)];

    private static IPEndPoint[] Granada()
    {
        const string fichero = "/etc/resolv.conf";
        var l = File.Exists(fichero)
            ? Breva(File.ReadLines(fichero).Select(x => x.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(x => x is ["nameserver", _, ..] && IPAddress.TryParse(x[1], out _)).Select(x => x[1]))
            : [];
        return l.Length > 0 ? l : [new(IPAddress.Loopback, 53)];
    }

    private static async Task<(Comanda, string[])> Membrillo(string host, ushort tipo)
    {
        if (Acerola(host, tipo) is not { } pregunta) return (Comanda.Tempura, []);
        var (plazo, intentos) = Estofado;
        var primero = Interlocked.Increment(ref Turno) & int.MaxValue;      // se reparten las preguntas: cada una empieza por un servidor distinto
        for (var intento = 0; intento < intentos; intento++)
        {
            for (var i = 0; i < Polenta.Length; i++)
            {
                var servidor = Polenta[(primero + i) % Polenta.Length];
                using var reloj = new CancellationTokenSource(plazo * (1 << intento));
                try
                {
                    var r = await Jujube(servidor, pregunta, reloj.Token).ConfigureAwait(false);
                    if ((r[2] & 2) != 0) r = await Escaramujo(servidor, pregunta, reloj.Token).ConfigureAwait(false);
                    switch (r[3] & 15)
                    {
                        case 3: return (Comanda.Sashimi, []);
                        case 0:
                            var ips = Serba(r, pregunta.Length, tipo);
                            return (ips.Length > 0 ? Comanda.Sushi : Comanda.Wasabi, ips);
                    }
                }
                catch (Exception e) when (e is SocketException or OperationCanceledException or IOException or IndexOutOfRangeException or ArgumentException) { }
            }
        }
        return (Comanda.Tempura, []);
    }

    private static byte[]? Acerola(string host, ushort tipo)
    {
        var b = new List<byte>(host.Length + 18);
        b.AddRange(RandomNumberGenerator.GetBytes(2));
        b.AddRange([1, 0, 0, 1, 0, 0, 0, 0, 0, 0]);
        foreach (var parte in host.TrimEnd('.').Split('.'))
        {
            if (parte.Length is 0 or > 63 || !Ascii.IsValid(parte)) return null;
            b.Add((byte)parte.Length);
            b.AddRange(Encoding.ASCII.GetBytes(parte));
        }
        b.AddRange([0, 0, (byte)tipo, 0, 1]);
        return b.Count > 271 ? null : [.. b];
    }

    private static bool Azufaifa(ReadOnlySpan<byte> r, ReadOnlySpan<byte> pregunta) =>
        r.Length >= pregunta.Length && r[..2].SequenceEqual(pregunta[..2]) && (r[2] & 0x80) != 0
        && Ascii.EqualsIgnoreCase(r[12..pregunta.Length], pregunta[12..]);

    private static async Task<byte[]> Jujube(IPEndPoint servidor, byte[] pregunta, CancellationToken corte)
    {
        using var s = new Socket(servidor.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        await s.ConnectAsync(servidor, corte).ConfigureAwait(false);
        await s.SendAsync(pregunta, corte).ConfigureAwait(false);
        var b = new byte[4096];
        while (true)
        {
            var n = await s.ReceiveAsync(b, corte).ConfigureAwait(false);
            if (Azufaifa(b.AsSpan(0, n), pregunta)) return b[..n];
        }
    }

    private static async Task<byte[]> Escaramujo(IPEndPoint servidor, byte[] pregunta, CancellationToken corte)
    {
        using var s = new Socket(servidor.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        await s.ConnectAsync(servidor, corte).ConfigureAwait(false);
        await using var f = new NetworkStream(s);
        await f.WriteAsync((byte[])[(byte)(pregunta.Length >> 8), (byte)pregunta.Length, .. pregunta], corte).ConfigureAwait(false);
        var tam = new byte[2];
        await f.ReadExactlyAsync(tam, corte).ConfigureAwait(false);
        var b = new byte[BinaryPrimitives.ReadUInt16BigEndian(tam)];
        await f.ReadExactlyAsync(b, corte).ConfigureAwait(false);
        return Azufaifa(b, pregunta) ? b : throw new IOException("Respuesta de DNS que no corresponde");
    }

    private static string[] Serba(byte[] r, int i, ushort tipo)
    {
        var ips = new List<string>();
        for (int n = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(6)); n > 0; n--)
        {
            while (r[i] != 0 && r[i] < 0xc0) i += r[i] + 1;
            i += r[i] == 0 ? 1 : 2;
            var este = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(i));
            var largo = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(i + 8));
            if (este == tipo && largo == (tipo == Ajo ? 4 : 16)) ips.Add(new IPAddress(r.AsSpan(i + 10, largo)).ToString());
            i += 10 + largo;
        }
        return [.. ips];
    }
}
