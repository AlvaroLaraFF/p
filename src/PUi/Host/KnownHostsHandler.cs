using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;

namespace PUi.Host
{
    /// <summary>Connects to the address that is already known (KnownHosts) and, if it does not answer, to the one the DNS says. The certificate is still checked against the name.</summary>
    public static class KnownHostsHandler
    {
        private static readonly TimeSpan Each = TimeSpan.FromSeconds(4);

        /// <param name="many">For thousands of servers in a row: the certificates that a server forgets to send are not downloaded, because meanwhile a thread is blocked and all the others wait.</param>
        public static HttpMessageHandler Create(bool many)
        {
            var h = new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate, ConnectCallback = ConnectAsync
            };
            if (many) h.SslOptions.CertificateChainPolicy = new X509ChainPolicy { RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true };
            return h;
        }

        private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
        {
            foreach (var ip in KnownHosts.Of(context.DnsEndPoint.Host).Take(2))
            {
                using var one = CancellationTokenSource.CreateLinkedTokenSource(ct);
                one.CancelAfter(Each);
                try { return await OpenAsync(new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp), new IPEndPoint(ip, context.DnsEndPoint.Port), one.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is SocketException || ex is OperationCanceledException && !ct.IsCancellationRequested) { }      // the next one, or the DNS
            }
            return await OpenAsync(new Socket(SocketType.Stream, ProtocolType.Tcp), context.DnsEndPoint, ct).ConfigureAwait(false);
        }

        private static async Task<Stream> OpenAsync(Socket socket, EndPoint to, CancellationToken ct)
        {
            try
            {
                socket.NoDelay = true;
                await socket.ConnectAsync(to, ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }
    }
}
