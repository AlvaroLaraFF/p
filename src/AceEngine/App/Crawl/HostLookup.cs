using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.Net;
using AceEngine.Util;

namespace AceEngine.App.Crawl
{
    /// <summary>
    /// Asks the DNS servers of the network directly. With thousands of names in a few minutes the system is no good: it asks them on blocked threads and takes 5 s to repeat a question that was lost.
    /// If the servers are not known, the system is asked, a few at a time.
    /// </summary>
    internal static class HostLookup
    {
        private const ushort A = 1, Aaaa = 28;
        private const int Tries = 2;
        private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(2);
        private static readonly SemaphoreSlim Few = new SemaphoreSlim(48);
        private static int _turn;

        /// <summary>
        /// Time between one question and the next. The DNS servers of an operator drop the questions of whoever asks too many in a row, and with them those of the rest of the house, which is left
        /// without internet meanwhile.
        /// </summary>
        internal static TimeSpan Gap = TimeSpan.FromMilliseconds(20);
        private static readonly object Gate = new object();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static TimeSpan _next;

        private static Task TurnAsync()
        {
            TimeSpan wait;
            lock (Gate)
            {
                var now = Clock.Elapsed;
                if (_next < now) _next = now;
                wait = _next - now; _next += Gap;
            }
            return wait > TimeSpan.Zero ? Task.Delay(wait) : Task.CompletedTask;
        }

        /// <summary>Those of the network now. Empty if they are not known.</summary>
        public static IPEndPoint[] Servers()
        {
            IEnumerable<IPAddress> found = null;
            try
            {
                if (KnownHosts.DnsServers != null) found = KnownHosts.DnsServers();
                else foreach (var file in new[] { "/run/systemd/resolve/resolv.conf", "/etc/resolv.conf" })          // the first one has the real ones when the other has only the system's own
                    if (File.Exists(file)) { found = InFile(File.ReadAllText(file)); if (found.Any()) break; }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            return (found ?? new IPAddress[0]).Where(ip => ip.AddressFamily == AddressFamily.InterNetwork || ip.AddressFamily == AddressFamily.InterNetworkV6).Distinct().Take(4).Select(ip => new IPEndPoint(ip, 53)).ToArray();
        }

        internal static IEnumerable<IPAddress> InFile(string text)
        {
            foreach (var line in text.Split('\n'))
            {
                var words = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                IPAddress ip;
                if (words.Length >= 2 && words[0] == "nameserver" && IPAddress.TryParse(words[1], out ip)) yield return ip;
            }
        }

        /// <summary>Empty = there is no such name; null = nobody answered, and it can be asked again.</summary>
        public static async Task<IPAddress[]> FindAsync(string host, IPEndPoint[] servers)
        {
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip)) return new[] { ip };
            if (servers.Length == 0) return await FromSystemAsync(host).ConfigureAwait(false);
            var found = await AskAsync(host, A, servers).ConfigureAwait(false);
            if (found == null || found.Length > 0) return found;
            return await AskAsync(host, Aaaa, servers).ConfigureAwait(false);
        }

        private static async Task<IPAddress[]> FromSystemAsync(string host)
        {
            await Few.WaitAsync().ConfigureAwait(false);
            try { return (await Dns.GetHostAddressesAsync(host).ConfigureAwait(false)).OrderBy(x => x.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToArray(); }
            catch (SocketException ex) { return ex.SocketErrorCode == SocketError.HostNotFound || ex.SocketErrorCode == SocketError.NoData ? new IPAddress[0] : null; }
            catch (ArgumentException) { return new IPAddress[0]; }                 // it cannot be a name
            finally { Few.Release(); }
        }

        private static async Task<IPAddress[]> AskAsync(string host, ushort type, IPEndPoint[] servers)
        {
            var question = Question(host, type);
            if (question == null) return new IPAddress[0];
            int first = Interlocked.Increment(ref _turn) & int.MaxValue;               // shared out: each name starts with a different server
            for (int t = 0; t < Tries; t++)
                for (int i = 0; i < servers.Length; i++)
                {
                    await TurnAsync().ConfigureAwait(false);
                    var answer = await ExchangeAsync(servers[(first + i) % servers.Length], question, TimeSpan.FromTicks(FirstWait.Ticks << t)).ConfigureAwait(false);
                    if (answer == null) continue;
                    int code = answer[3] & 15;
                    if (code == 3) return new IPAddress[0];
                    if (code != 0) continue;
                    var ips = Addresses(answer, question.Length, type);
                    return ips.Count == 0 && (answer[2] & 2) != 0 ? await FromSystemAsync(host).ConfigureAwait(false) : ips.ToArray();        // cut short with nothing inside: the system asks again over TCP
                }
            return null;
        }

        /// <summary>null if there is no answer in time.</summary>
        private static async Task<byte[]> ExchangeAsync(IPEndPoint server, byte[] question, TimeSpan wait)
        {
            using (var udp = new UdpClient(server.AddressFamily))
            using (var stop = new CancellationTokenSource())
            {
                try
                {
                    udp.Connect(server);                                                // only what comes from it is read
                    await udp.SendAsync(question, question.Length).ConfigureAwait(false);
                    var late = Task.Delay(wait, stop.Token);
                    while (true)
                    {
                        var receive = udp.ReceiveAsync();
                        if (await Task.WhenAny(receive, late).ConfigureAwait(false) == late) { receive.Observed(); return null; }
                        var answer = (await receive.ConfigureAwait(false)).Buffer;
                        if (Answers(answer, question)) return answer;
                    }
                }
                catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException) { return null; }
                finally { stop.Cancel(); }
            }
        }

        internal static byte[] Question(string host, ushort type)
        {
            var b = new List<byte>(host.Length + 18);
            var id = new byte[2];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(id);
            b.AddRange(id);
            b.AddRange(new byte[] { 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
            foreach (var part in host.TrimEnd('.').Split('.'))
            {
                if (part.Length == 0 || part.Length > 63 || part.Any(c => c >= 128)) return null;
                b.Add((byte)part.Length);
                b.AddRange(Encoding.ASCII.GetBytes(part));
            }
            b.AddRange(new byte[] { 0, 0, (byte)type, 0, 1 });
            return b.Count > 271 ? null : b.ToArray();
        }

        /// <summary>It has the number of the question and the question itself: an answer to something else, or invented, does not.</summary>
        internal static bool Answers(byte[] a, byte[] question)
        {
            if (a.Length < question.Length || a[0] != question[0] || a[1] != question[1] || (a[2] & 0x80) == 0) return false;
            for (int i = 12; i < question.Length; i++) if (Lower(a[i]) != Lower(question[i])) return false;
            return true;
        }

        private static int Lower(byte b) { return b >= 'A' && b <= 'Z' ? b | 0x20 : b; }

        internal static List<IPAddress> Addresses(byte[] a, int i, ushort type)
        {
            var res = new List<IPAddress>();
            try
            {
                for (int n = a[6] << 8 | a[7]; n > 0; n--)
                {
                    while (a[i] != 0 && a[i] < 0xc0) i += a[i] + 1;
                    i += a[i] == 0 ? 1 : 2;
                    int kind = a[i] << 8 | a[i + 1], length = a[i + 8] << 8 | a[i + 9];
                    if (kind == type && length == (type == A ? 4 : 16)) res.Add(new IPAddress(a.Skip(i + 10).Take(length).ToArray()));
                    i += 10 + length;
                }
            }
            catch (Exception ex) when (ex is IndexOutOfRangeException || ex is ArgumentException) { }          // cut in the middle: with the ones before it is enough
            return res;
        }

        /// <summary>Of this device or of its network: a public site has no reason to be there.</summary>
        public static bool IsInside(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            var b = ip.GetAddressBytes();
            if (b.Length == 4) return !IpClass.IsPublic(ip) || b[0] == 192 && b[1] == 0 && b[2] == 0 || b[0] == 198 && (b[1] & 0xfe) == 18;
            return (b[0] & 0xfe) == 0xfc || b[0] == 0xfe && (b[1] & 0xc0) == 0x80 || b[0] == 0xff || b.Take(15).All(x => x == 0) && b[15] <= 1;
        }
    }
}
