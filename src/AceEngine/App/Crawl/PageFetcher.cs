using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;

namespace AceEngine.App.Crawl
{
    internal sealed class FetchedPage
    {
        public WebAddress Address;
        public int Status;
        /// <summary>Whoever protects the site from robots has answered in its place.</summary>
        public bool Challenged;
        public string Html = "", Type = "";
    }

    internal enum FetchProblem { NoAnswerFromDns, NoSuchName, Inside, Failed }

    internal sealed class PageFetchException : Exception
    {
        public readonly FetchProblem Problem;
        public PageFetchException(FetchProblem problem, string message, Exception inner = null) : base(message, inner) { Problem = problem; }
    }

    /// <summary>Downloads front pages: up to 500 KB, up to 4 redirects, and it gives up a server that stops sending. It never goes into the network of the house.</summary>
    internal sealed class PageFetcher : IDisposable
    {
        internal const int MaxBytes = 500000;
        private const int MaxRedirects = 4;
        private static readonly TimeSpan Answer = TimeSpan.FromSeconds(4), Quiet = TimeSpan.FromSeconds(2.5);
        private static readonly Regex NotText = JsRegex.Of(@"^(video|image|font)\/|bittorrent|octet-stream", "i"), ListType = JsRegex.Of("mpegurl", "i");

        private readonly HttpClient _http;
        private readonly IPEndPoint[] _dns;
        private readonly bool _allowInside, _again;
        private readonly ConcurrentDictionary<string, Lazy<Task<IPAddress[]>>> _hosts = new ConcurrentDictionary<string, Lazy<Task<IPAddress[]>>>(StringComparer.Ordinal);

        /// <param name="allowInside">For the tests, whose servers are in this device.</param>
        /// <param name="again">Several pages of each server are going to be asked for: opening a connection costs more than everything else that is done with the page.</param>
        public PageFetcher(IPEndPoint[] dns, bool allowInside = false, bool again = false)
        {
            _dns = dns; _allowInside = allowInside; _again = again;
            _http = new HttpClient(RemoteHttp.NewHandler(true)) { Timeout = Timeout.InfiniteTimeSpan };
        }

        public void Dispose() { _http.Dispose(); }

        /// <summary>The addresses of a server, asked for only once; null if the DNS does not answer (then the next one asks again).</summary>
        public async Task<IPAddress[]> LookUpAsync(string host, CancellationToken ct)
        {
            var asked = _hosts.GetOrAdd(host, h => new Lazy<Task<IPAddress[]>>(() => Task.Run(() => HostLookup.FindAsync(h, _dns)))).Value;
            if (!asked.IsCompleted)
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))              // so that nothing is left waiting for ct, which can last for thousands of names
                {
                    var first = await Task.WhenAny(asked, Task.Delay(Timeout.Infinite, stop.Token)).ConfigureAwait(false);
                    stop.Cancel();
                    if (first != asked) return null;
                }
            var ips = await asked.ConfigureAwait(false);
            Lazy<Task<IPAddress[]>> old;
            if (ips == null) _hosts.TryRemove(host, out old);
            return ips;
        }

        /// <param name="any">Read it whatever its server says it is: many send the lists as a file to save.</param>
        public async Task<FetchedPage> GetAsync(string address, CancellationToken ct, bool any = false)
        {
            var u = WebAddress.Parse(address);
            for (int hop = 0; ; hop++)
            {
                if (u == null || !u.IsWeb) throw new PageFetchException(FetchProblem.Failed, "address");
                string host = u.Host.Trim('[', ']');
                var ips = await LookUpAsync(host, ct).ConfigureAwait(false);
                if (ips == null) throw new PageFetchException(FetchProblem.NoAnswerFromDns, "dns");
                if (ips.Length == 0) throw new PageFetchException(FetchProblem.NoSuchName, "no such name");
                if (!_allowInside && ips.Any(HostLookup.IsInside)) throw new PageFetchException(FetchProblem.Inside, "inside");
                KnownHosts.Learn(host, ips);
                string to = null;
                FetchedPage page = null;
                try
                {
                    using (var clock = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    using (var ask = new HttpRequestMessage(HttpMethod.Get, u.Request))
                    {
                        clock.CancelAfter(Answer);
                        if (!_again) ask.Headers.ConnectionClose = true;                    // each one is visited once: thousands of idle connections are of no use
                        ask.Headers.TryAddWithoutValidation("User-Agent", RemoteHttp.UserAgent);
                        ask.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
                        ask.Headers.TryAddWithoutValidation("Accept-Language", "es-ES,es;q=0.9");
                        using (var r = await _http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, clock.Token).ConfigureAwait(false))
                        {
                            int code = (int)r.StatusCode;
                            if (code >= 300 && code < 400) to = Header(r, "Location");
                            if (string.IsNullOrEmpty(to))
                            {
                                string type = Header(r, "Content-Type") ?? "";
                                page = new FetchedPage { Address = u, Status = code, Type = type, Challenged = Header(r, "cf-mitigated") == "challenge" };
                                if (any || !NotText.IsMatch(type) || ListType.IsMatch(type)) page.Html = await ReadAsync(r.Content, clock).ConfigureAwait(false);
                            }
                        }
                    }
                }
                catch (Exception ex) when (!(ex is PageFetchException)) { throw new PageFetchException(FetchProblem.Failed, ex.GetType().Name, ex); }
                if (page != null) return page;
                if (hop == MaxRedirects) throw new PageFetchException(FetchProblem.Failed, "too many redirects");
                u = WebAddress.Parse(to, u);
            }
        }

        private static string Header(HttpResponseMessage r, string name)
        {
            System.Collections.Generic.IEnumerable<string> values;
            try { return r.Headers.TryGetValues(name, out values) || r.Content.Headers.TryGetValues(name, out values) ? values.FirstOrDefault() : null; }
            catch (InvalidOperationException) { return r.Content.Headers.TryGetValues(name, out values) ? values.FirstOrDefault() : null; }      // it is one of the headers of the content
        }

        /// <summary>What arrives until it ends, there is enough or the compression breaks: half a page also says how it is searched.</summary>
        private static async Task<string> ReadAsync(HttpContent content, CancellationTokenSource clock)
        {
            clock.CancelAfter(Quiet);
            using (var s = await content.ReadAsStreamAsync().ConfigureAwait(false))
            using (clock.Token.Register(s.Dispose))                                    // the streams of some handlers do not listen to the token
            using (var all = new MemoryStream())
            {
                var b = new byte[32 * 1024];
                while (all.Length < MaxBytes)
                {
                    int n;
                    try { n = await s.ReadAsync(b, 0, b.Length, clock.Token).ConfigureAwait(false); }
                    catch (InvalidDataException) when (all.Length > 0) { break; }
                    if (n == 0) break;
                    clock.CancelAfter(Quiet);
                    all.Write(b, 0, n);
                }
                return JsRegex.Slice(Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length), 0, MaxBytes);
            }
        }
    }
}
