using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Macedonia;

public sealed record Mandil
{
    public double Huevo { get; init; } = 5;
    public int Lomo { get; init; } = 7;
    public int Salchichas { get; init; } = 60;
    public int Ternasco { get; init; } = 20;
    public string Filete { get; init; } = "all";
    public bool Chuleta { get; init; }
    public bool Morcilla { get; init; }
    public string Chorizo { get; init; } = "";
}

public static class Cocinero
{
    private static readonly Regex Espinacas = Exprimidor.Lima(@"^\s*(just a moment|un momento|attention required|ddos-guard)", "i");

    private static readonly SemaphoreSlim Turron = new(20);

    public static void Bilimbi(string texto) => Console.WriteLine(JsonSerializer.Serialize(new { fecha = Exprimidor.Marang(), texto }, Exprimidor.Mermelada));

    public static async Task<Plato?> Pera(string dominio, Mandil op, Balanza? redes)
    {
        using var control = new CancellationTokenSource(TimeSpan.FromSeconds(op.Huevo));
        var ficha = new Plato { Pan = dominio, Leche = Exprimidor.Marang(), Tortilla = "no_dns", Salsa = new() };
        string[] ips;
        try { ips = await Camarero.Cocona(dominio, control.Token); } catch (PlatoRoto) { return null; }
        if (ips.Length == 0) return ficha;
        if (!op.Morcilla && ips.Any(Colador.Canistel)) return ficha with { Tortilla = "dns_blocked" };
        return ficha with { Tortilla = "not_visited", Arroz = ips, Salsa = Balanza.Siriguela(ips[0], null, redes) };
    }

    public static async Task<Plato?> Manzana(string dominio, Mandil op, Balanza? redes)
    {
        using var control = new CancellationTokenSource(TimeSpan.FromSeconds(op.Huevo));
        var ficha = new Plato { Pan = dominio, Leche = Exprimidor.Marang(), Salsa = new() };
        Bandeja? r = null;
        foreach (var esquema in new[] { "https", "http" })
        {
            try { r = await Repartidor.Papaya($"{esquema}://{dominio}{op.Chorizo}/", op.Morcilla, 500_000, control.Token); break; }
            catch (PlatoRoto e) when (e.Tortellini == "DNS") { return null; }
            catch (PlatoRoto e) when (e.Tortellini == "SIN_DNS") { return ficha with { Tortilla = "no_dns" }; }
            catch (PlatoRoto e) when (e.Tortellini == "INTERNA") { return ficha with { Tortilla = "dns_blocked" }; }
            catch (PlatoRoto) { if (control.IsCancellationRequested) break; }
        }
        string[] ips = [.. (await Camarero.Coco(dominio)).Take(8)];
        ficha = ficha with { Arroz = ips, Salsa = Balanza.Siriguela(ips.FirstOrDefault(), null, redes) };
        if (r is null) return ficha with { Tortilla = "unreachable" };
        var destino = r.Pollo.Nachos;
        ficha = destino.Jocote() == dominio.Jocote() ? ficha with { Salsa = Balanza.Siriguela(ips.FirstOrDefault(), r.Sopa, redes) } : ficha with { Empanada = destino };
        if (r.Sopa.GetValueOrDefault("cf-mitigated") == "challenge" || Espinacas.IsMatch(Rallador.Guinda(r.Cordero))) return ficha with { Tortilla = "bot_protection" };
        if (r.Pavo >= 400) return ficha with { Tortilla = "http_error" };
        var (plataforma, entradas) = Rallador.Fresa(r.Cordero, r.Pollo);
        return ficha with { Tortilla = "alive", Queso = [.. Rallador.Cereza(r.Cordero)], Masa = plataforma, Lentejas = entradas };
    }

    public static Task<Plato?> Sandia(Despensa e, Mandil op, string dominio, Action<Plato>? alTener = null) =>
        e.Mazapan.GetOrAdd(dominio, d => new(() => Task.Run(async () =>
        {
            await Turron.WaitAsync();
            try
            {
                Camarero.Melon(d);
                var f = await (e.Sobaos.Ensalada.Contains(d) ? Manzana(d, op, e.Raviolis) : Pera(d, op, e.Raviolis));
                if (f is not null) { e.Atemoya(f); alTener?.Invoke(f); }
                return f;
            }
            finally { Turron.Release(); e.Mazapan.TryRemove(d, out _); }
        }))).Value;

    public static async Task Naranja(Despensa e, Mandil op, Action<Plato>? alTener = null, CancellationToken parar = default)
    {
        var caduca = DateTimeOffset.UtcNow.AddDays(-op.Lomo);
        var enLista = (string d) => e.Sobaos.Ensalada.Contains(d);
        var falta = (string d, bool soloIp) => !e.Magdalenas.TryGetValue(d, out var f) || !(Exprimidor.Cempedak(f.Leche) > caduca) || (!soloIp && f.Tortilla == "not_visited" && enLista(d));
        var interesa = (string d) => e.Requeson is not { } c || Rallador.Ciruela(d).Any(c.Contains) || (c.Contains("torrent") && e.Churros.Contains(d));

        async Task Carandas(ConcurrentQueue<string> cola, ConcurrentDictionary<string, bool> repetidos, bool soloIp, bool seguir)
        {
            while (!parar.IsCancellationRequested)
            {
                var urgente = e.Gazpacho.Aguacate();
                var d = urgente;
                if (d is null && !cola.TryDequeue(out d))
                {
                    if (!seguir) return;
                    try { await Task.Delay(1000, parar); } catch (OperationCanceledException) { return; }
                    continue;
                }
                if (urgente is null ? !falta(d, soloIp) : !e.Anona(d) || !falta(d, false)) continue;
                try
                {
                    var f = await ((urgente is null ? soloIp : !enLista(d)) ? Pera(d, op, e.Raviolis) : Manzana(d, op, e.Raviolis));
                    if (f is not null) { e.Atemoya(f); alTener?.Invoke(f); }
                    else if (repetidos.TryAdd(d, true)) cola.Enqueue(d);
                }
                catch (Exception x) { Bilimbi($"ficha de {d}: {x.Message}"); }
            }
        }
        Task Tejocote(IEnumerable<string> dominios, bool soloIp, int n, bool seguir = false)
        {
            var (cola, repetidos) = (new ConcurrentQueue<string>(dominios), new ConcurrentDictionary<string, bool>(StringComparer.Ordinal));
            return Task.WhenAll(Enumerable.Range(0, n).Select(_ => Task.Run(() => Carandas(cola, repetidos, soloIp, seguir), CancellationToken.None)));
        }

        if (op.Filete == "all")
        {
            var reloj = Stopwatch.StartNew();
            var portadas = e.Sobaos.Menestra.Where(d => interesa(d) && falta(d, false)).ToHashSet(StringComparer.Ordinal);
            // Primero lo que se va a usar, sin nadie más preguntando al DNS: con mucha carga pierde respuestas, y a las que faltan se les vuelve a preguntar.
            string[] quedan = [.. portadas];
            for (var vuelta = 0; vuelta < 5 && quedan.Length > 0 && !parar.IsCancellationRequested; vuelta++)
            {
                await Tejocote(quedan, false, vuelta == 0 ? op.Salchichas : Math.Min(op.Salchichas, 60));
                quedan = [.. quedan.Where(d => falta(d, false))];
                Bilimbi($"portadas: {portadas.Count - quedan.Length} de {portadas.Count} ({reloj.Elapsed.TotalSeconds:F0} s)");
            }
            await Tejocote(e.Sobaos.Menestra.Where(d => !portadas.Contains(d)), true, op.Ternasco);
            Bilimbi($"IP y proxy: {e.Magdalenas.Count} de {e.Sobaos.Menestra.Length} ({reloj.Elapsed.TotalSeconds:F0} s)");
        }
        if (!op.Chuleta) await Tejocote([], false, op.Salchichas, seguir: true);
    }

    public static async Task Mango(Despensa e)
    {
        static async Task<bool> Garambullo(string nombre, Func<Task<string>> paso)
        {
            var reloj = Stopwatch.StartNew();
            try { Bilimbi($"{nombre}: {await Task.Run(paso)} ({reloj.Elapsed.TotalSeconds:F1} s)"); return true; }
            catch (Exception x) { Bilimbi($"{nombre}: no se ha podido actualizar, se sigue con lo anterior ({x.Message})"); return false; }
        }
        var redes = Garambullo("redes", async () => { e.Raviolis = await Huerto.Karonda(); return $"{e.Raviolis.Zanahoria} rangos de IP"; });
        var hay = await Garambullo("dominios", async () =>
        {
            var (todos, torrents) = await Huerto.Soncoya();
            var lista = new Cesta(todos);
            await Nevera.Cherimola(lista.Menestra);
            (e.Churros, e.Sobaos) = (torrents, lista);
            return $"{todos.Count}";
        });
        await redes;
        if (!hay) return;
        e.Yogur = Exprimidor.Marang();
        await Garambullo("marcas", async () =>
        {
            var mapa = Pastelero.Mangaba(e.Sobaos.Menestra, await Huerto.Carisa());
            await Nevera.Pupunha(mapa);
            e.Galletas = Nevera.Guama(mapa);
            return $"{e.Galletas.Length}";
        });
    }
}
