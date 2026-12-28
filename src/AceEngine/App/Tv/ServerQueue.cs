using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AceEngine.App.Tv
{
    /// <summary>
    /// Asks any number of servers without opening all the connections of the TV at once: some at a time, as each one finishes the next one starts, and the ones that have been working best
    /// go first. After Total no more are started, so with many of them down the user still gets an answer. What it learns of each server is only kept in memory.
    /// </summary>
    internal sealed class ServerQueue
    {
        public int AtOnce = 20;
        public TimeSpan Total = TimeSpan.FromSeconds(20);

        private struct Past { public int Failures; public long Ms; }
        private readonly Dictionary<string, Past> _past = new Dictionary<string, Past>(StringComparer.Ordinal);

        /// <param name="key">Name of the server, to remember it.</param>
        /// <param name="ask">It has its own deadline and does not throw, except if the user cancels.</param>
        /// <param name="ok">The server answered.</param>
        /// <param name="total">null = Total.</param>
        /// <returns>In the order of servers; the default value where there was no time to ask.</returns>
        public async Task<TResult[]> AskAsync<T, TResult>(IReadOnlyList<T> servers, Func<T, string> key, Func<T, Task<TResult>> ask, Func<T, TResult, bool> ok, CancellationToken ct, TimeSpan? total = null)
        {
            var res = new TResult[servers.Count];
            Queue<int> order;
            lock (_past) order = new Queue<int>(Enumerable.Range(0, servers.Count).Select(i => new { i, p = Get(key(servers[i])) }).OrderBy(x => x.p.Failures).ThenBy(x => x.p.Ms).Select(x => x.i).ToList());
            var clock = Stopwatch.StartNew();
            await Task.WhenAll(Enumerable.Range(0, Math.Min(AtOnce, servers.Count)).Select(async _ =>
            {
                while (true)
                {
                    int i;
                    lock (order)
                    {
                        if (order.Count == 0 || clock.Elapsed >= (total ?? Total)) return;
                        i = order.Dequeue();
                    }
                    ct.ThrowIfCancellationRequested();
                    var one = Stopwatch.StartNew();
                    res[i] = await ask(servers[i]).ConfigureAwait(false);
                    bool good = ok(servers[i], res[i]);
                    lock (_past) _past[key(servers[i])] = new Past { Failures = good ? 0 : Get(key(servers[i])).Failures + 1, Ms = one.ElapsedMilliseconds };
                }
            }).ToList()).ConfigureAwait(false);
            return res;
        }

        private Past Get(string key) { Past p; _past.TryGetValue(key, out p); return p; }
    }
}
