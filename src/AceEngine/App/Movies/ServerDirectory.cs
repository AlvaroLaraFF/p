using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>
    /// The user's servers from ONE address ("serverDirectory"): to add, move or remove one only the directory changes, not the apps. README.md, "Server directory":
    /// GET {address}/v1/list?category=torrent,iptv&amp;entry_point=search -> {"domains":[{"domain","ip","status","categories","platform","entry_points":[{"type","method","path","query_param"}]}]}
    /// It only takes the rows that say they are servers of P! (platform "p"): the rest do not speak its protocol, and what the user looks for is not sent to them.
    /// It is searched in every server and, if the row has IPs, in each of them.
    /// A server with both kinds has a row for each one. "torrent" = films, asked as a ServerMovieSource; "iptv" = channels, asked as an HttpSearchProvider.
    /// </summary>
    public sealed class ServerDirectory
    {
        public const string Platform = "p", Films = "torrent", Channels = "iptv";
        public const int MaxIps = 8;
        private const string Tag = "directory";
        private const int MaxBytes = 4 * 1024 * 1024;
        private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(5);
        private static readonly Regex PathOk = new Regex(@"^/(?!/)[A-Za-z0-9._~%/-]{0,200}$", RegexOptions.CultureInvariant), ParamOk = new Regex(@"^[A-Za-z0-9._-]{1,40}$", RegexOptions.CultureInvariant);

        /// <summary>How long a list is good for, and how long to wait after a failure.</summary>
        internal TimeSpan Every = TimeSpan.FromMinutes(10), AfterFailure = TimeSpan.FromSeconds(30);

        private sealed class Servers
        {
            public readonly List<IMovieSource> Films = new List<IMovieSource>();
            public readonly List<SearchProviderConfig> Channels = new List<SearchProviderConfig>();
            public readonly HashSet<string> Hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private readonly Uri _list;
        private readonly HttpClient _http;
        private readonly HashSet<string> _known;
        private readonly object _gate = new object();
        private volatile Servers _servers;                 // null until the first answer
        private Task _refresh;
        private DateTime _next = DateTime.MinValue;

        public string Name { get; private set; }
        /// <summary>Why the last request failed, or null.</summary>
        public string Error { get; private set; }

        public ServerDirectory(AppConfig cfg, HttpClient http = null)
        {
            Uri u;
            if (!ServerMovieSource.TryParseAddress(cfg.ServerDirectory, out u)) throw new ArgumentException("direccion de directorio no valida");
            _list = new Uri(u, "v1/list?category=" + Films + "," + Channels + "&entry_point=search");
            _http = http ?? RemoteHttp.Shared;
            // one that is in both places is asked once
            _known = new HashSet<string>(cfg.MovieServers.Select(m => new ServerMovieSource(m.Url).Address.AbsoluteUri));
            Name = "directorio " + u.Authority;
        }

        /// <summary>null if the configuration has no directory.</summary>
        public static ServerDirectory FromConfig(AppConfig cfg) { return cfg.ServerDirectory.Length == 0 ? null : new ServerDirectory(cfg); }

        public IReadOnlyList<IMovieSource> FilmServers { get { var s = _servers; return s == null ? new List<IMovieSource>() : s.Films; } }
        public IReadOnlyList<SearchProviderConfig> ChannelServers { get { var s = _servers; return s == null ? new List<SearchProviderConfig>() : s.Channels; } }
        /// <summary>One of the servers of the directory: like the ones of the configuration, it may be at home and also serve the files.</summary>
        public bool IsServer(string host) { var s = _servers; return s != null && s.Hosts.Contains(host); }

        /// <summary>Waits for the list only if there is none yet; an old one is renewed in the background. If it cannot be read, Error says why and the last one stays.</summary>
        public Task EnsureAsync(CancellationToken ct)
        {
            Task t;
            lock (_gate)
            {
                if (DateTime.UtcNow >= _next && (_refresh == null || _refresh.IsCompleted)) _refresh = Task.Run(RefreshAsync);
                t = _refresh;
            }
            return _servers != null || t == null ? Task.CompletedTask : t.ContinueWith(x => { }, ct, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        private async Task RefreshAsync()
        {
            try
            {
                var text = await RemoteHttp.GetTextAsync(_http, _list, MaxBytes, HttpTimeout, 3, "application/json", CancellationToken.None).ConfigureAwait(false);
                var s = Parse(text);
                _servers = s;
                Error = null;
                AceLog.Info(Tag, s.Films.Count + " film servers, " + s.Channels.Count + " channel servers");
            }
            catch (Exception ex)
            {
                Error = ex is RemoteFetchException || ex is HttpRequestException || ex is IOException ? ex.Message : ex.GetType().Name + ": " + ex.Message;
                AceLog.Warn(Tag, "the list cannot be read: " + Error);
            }
            lock (_gate) _next = DateTime.UtcNow + (Error == null ? Every : AfterFailure);
        }

        private Servers Parse(string json)
        {
            object root;
            if (!MiniJson.TryParse(json, out root)) throw new RemoteFetchException("malformed JSON");
            var o = MiniJson.AsObject(root);
            var rows = o == null ? null : MiniJson.GetArray(o, "domains");
            if (rows == null) throw new RemoteFetchException("the JSON has no 'domains' list");
            var res = new Servers();
            var seen = new HashSet<string>(_known);
            foreach (var r in rows)
            {
                var d = MiniJson.AsObject(r);
                if (d == null || MiniJson.GetString(d, "platform") != Platform || (MiniJson.GetString(d, "status") ?? "alive") != "alive") continue;
                Uri server;
                if (!ServerMovieSource.TryParseAddress(MiniJson.GetString(d, "domain"), out server)) continue;
                var categories = (MiniJson.GetArray(d, "categories") ?? new List<object>()).OfType<string>().ToList();
                IPAddress ip;
                var ips = (MiniJson.GetArray(d, "ip") ?? new List<object>()).OfType<string>().Where(x => IPAddress.TryParse(x, out ip) && x == ip.ToString()).Distinct().Take(MaxIps).ToList();
                foreach (var e in (MiniJson.GetArray(d, "entry_points") ?? new List<object>()).Take(10).Select(MiniJson.AsObject))
                {
                    if (e == null || MiniJson.GetString(e, "type") != "search" || (MiniJson.GetString(e, "method") ?? "GET") != "GET") continue;
                    string path = MiniJson.GetString(e, "path") ?? "", param = MiniJson.GetString(e, "query_param") ?? "";
                    if (!PathOk.IsMatch(path) || !ParamOk.IsMatch(param)) continue;
                    var url = new Uri(server, path);
                    if (categories.Contains(Films) && seen.Add(url.AbsoluteUri))
                    {
                        res.Films.Add(new ServerMovieSource(server.AbsoluteUri, null, _http, path, param, ips));
                        res.Hosts.Add(server.Host);
                        res.Hosts.UnionWith(ips);
                    }
                    if (categories.Contains(Channels) && seen.Add(Channels + url.AbsoluteUri))
                        res.Channels.Add(new SearchProviderConfig { Name = server.Authority, Url = url.AbsoluteUri + "?" + param + "={query}", Ips = ips });
                }
            }
            return res;
        }
    }
}
