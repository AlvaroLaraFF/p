using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;

namespace AceEngine.App
{
    /// <summary>
    /// Addresses of servers that came with their list. Some networks lose a good part of the DNS questions when there are many in a row, and the system takes 5 s to repeat each one:
    /// whoever asks hundreds of servers saves them. The platform puts the handler that uses them, as netstandard2.0 has no way of choosing the address of a connection.
    /// </summary>
    public static class KnownHosts
    {
        private static readonly ConcurrentDictionary<string, IPAddress[]> Known = new ConcurrentDictionary<string, IPAddress[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>null = the handler of the system, that always asks the DNS. To be set before the first request. true = it is for thousands of servers in a row.</summary>
        public static Func<bool, HttpMessageHandler> Handler;

        /// <summary>The DNS servers of the network now, on a platform that does not have them in a file; null = they are read from it.</summary>
        public static Func<IEnumerable<IPAddress>> DnsServers;

        /// <summary>Added to the ones there were; those of a server that was already known are replaced.</summary>
        public static void Learn(IEnumerable<KeyValuePair<string, string[]>> hosts)
        {
            foreach (var h in hosts)
            {
                IPAddress ip = null;
                var ips = h.Value.Where(t => IPAddress.TryParse(t, out ip)).Select(t => ip).ToArray();
                if (ips.Length > 0) Known[h.Key] = ips;
            }
        }

        public static void Learn(string host, IPAddress[] ips) { if (ips.Length > 0) Known[host] = ips; }

        /// <summary>Empty if it is not known.</summary>
        public static IReadOnlyList<IPAddress> Of(string host)
        {
            IPAddress[] ips;
            return host != null && Known.TryGetValue(host, out ips) ? ips : new IPAddress[0];
        }
    }
}
