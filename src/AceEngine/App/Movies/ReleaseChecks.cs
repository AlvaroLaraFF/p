using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.Links;
using AceEngine.P2P;
using AceEngine.Resolve;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>What is known of whether somebody shares a version now.</summary>
    public enum ReleaseAnswer { Unknown, Answers, Silent }

    /// <summary>Asks whether somebody shares a version now.</summary>
    public interface IReleaseProbe
    {
        /// <summary>null = it cannot be told. Throws only if it is cancelled.</summary>
        Task<bool?> AnswersAsync(MovieRelease release, CancellationToken ct);
    }

    /// <summary>
    /// Asks the swarm for the 'info' of the torrent, a few KB that whoever shares it gives, and nothing of the film: the seeds that a site says may be years old, or not be said. What it gives is
    /// kept by the resolver, so a version that has answered opens at once.
    /// </summary>
    internal sealed class SwarmProbe : IReleaseProbe
    {
        private readonly Func<AceEngineHost> _host;
        public SwarmProbe(Func<AceEngineHost> host) { _host = host; }

        public async Task<bool?> AnswersAsync(MovieRelease r, CancellationToken ct)
        {
            if (r.OnTheWeb) return true;                                                            // a web server has it whole: nobody else is needed
            byte[] hash = r.Hash; IEnumerable<string> trackers = r.Trackers;
            if (hash == null)
            {
                MagnetLink m; string error;
                if (!MagnetLink.TryParse(r.Link, out m, out error)) return null;                    // a .torrent that could not be read
                if (m.WebSeeds.Count > 0) { r.OnTheWeb = true; return true; }
                hash = m.InfoHash; trackers = m.Trackers;
            }
            try
            {
                await _host().Resolver.ResolveInfoHashAsync(hash, trackers, null, ct, allowTsService: false, askAgain: true).ConfigureAwait(false);
                return true;
            }
            catch (ResolveException) { ct.ThrowIfCancellationRequested(); return false; }
            catch (Exception ex) when (!ct.IsCancellationRequested) { AceLog.Info("movies", "check of a version: " + ex.GetType().Name + " " + ex.Message); return null; }
        }
    }

    /// <summary>
    /// Asks for the versions of a title while its list is looked at, the first ones first and a few at once, and writes in each one whether it answers. It stops when there are enough to choose from.
    /// </summary>
    public sealed class ReleaseChecks : IDisposable
    {
        /// <summary>
        /// One that nobody shares takes the 20 s of the resolver, and each one can have 30 connections open. The ones of a web server are not counted in either: they answer without asking
        /// anybody, an old film can have thirty of them in the Internet Archive, and the best ones would be left without asking.
        /// </summary>
        internal const int AtOnce = 6, Enough = 12, Most = 48;
        /// <summary>The changes are told together: the list moves when one of them is known.</summary>
        private static readonly TimeSpan Together = TimeSpan.FromMilliseconds(700);

        private readonly IReleaseProbe _probe;
        private readonly Action _changed;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly object _gate = new object();
        private readonly HashSet<MovieRelease> _asked = new HashSet<MovieRelease>();
        private IReadOnlyList<MovieRelease> _list = new MovieRelease[0];
        private int _workers;
        private bool _telling;

        /// <param name="changed">Some version has a new answer, or there is nothing else to ask. From any thread.</param>
        public ReleaseChecks(IReleaseProbe probe, Action changed) { _probe = probe; _changed = changed; }

        public bool Busy { get { lock (_gate) return _workers > 0; } }

        /// <summary>The versions there are now, best first: the same ones as before and maybe more.</summary>
        public void Offer(IReadOnlyList<MovieRelease> bestFirst)
        {
            lock (_gate)
            {
                _list = bestFirst.ToList();
                int left = _cts.IsCancellationRequested ? 0 : Math.Min(AtOnce - _workers, _list.Count(r => r.Answer == ReleaseAnswer.Unknown && !_asked.Contains(r)));
                for (int i = 0; i < left; i++) { _workers++; Task.Run(() => WorkAsync()).Observed(); }
            }
        }

        public void Dispose() { _cts.Cancel(); }

        private MovieRelease Next()
        {
            lock (_gate)
            {
                var r = _cts.IsCancellationRequested || _asked.Count(x => !x.OnTheWeb) >= Most || _list.Count(x => x.Answer == ReleaseAnswer.Answers && !x.OnTheWeb) >= Enough ? null
                    : _list.FirstOrDefault(x => x.Answer == ReleaseAnswer.Unknown && !_asked.Contains(x));
                if (r == null) _workers--; else _asked.Add(r);                                      // together, so that nobody offers more in between and finds a worker that is leaving
                return r;
            }
        }

        private async Task WorkAsync()
        {
            MovieRelease r;
            while ((r = Next()) != null)
            {
                bool? answers = null;
                try { answers = await _probe.AnswersAsync(r, _cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { AceLog.Warn("movies", "check of a version: " + ex.Message); }
                if (_cts.IsCancellationRequested) continue;                                         // half asked: nothing is known
                if (answers.HasValue) { r.Answer = answers.Value ? ReleaseAnswer.Answers : ReleaseAnswer.Silent; Tell(); }
            }
            Tell();
        }

        private void Tell()
        {
            lock (_gate) { if (_telling || _cts.IsCancellationRequested) return; _telling = true; }
            Task.Run(async () =>
            {
                await Task.Delay(Together).ConfigureAwait(false);
                lock (_gate) _telling = false;
                if (!_cts.IsCancellationRequested) _changed();
            }).Observed();
        }
    }
}
