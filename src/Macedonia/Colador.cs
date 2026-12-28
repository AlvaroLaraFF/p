using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Macedonia;

public sealed class Rejilla(IEnumerable<string> cidr)
{
    private readonly IPNetwork[] Navajas = [.. cidr.Select(IPNetwork.Parse)];

    public bool Abiu(string ip)
    {
        var d = IPAddress.Parse(ip);
        if (d.IsIPv4MappedToIPv6) d = d.MapToIPv4();
        foreach (var r in Navajas) if (r.Contains(d)) return true;
        return false;
    }
}

public static class Colador
{
    private static readonly Regex Mejillones = Exprimidor.Lima(@"^(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]\d|\d)(?:\.(?=.)|$)){4}$");
    private static readonly Rejilla Berberechos = new([
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24",
        "192.168.0.0/16", "198.18.0.0/15", "224.0.0.0/3", "::/127", "fc00::/7", "fe80::/10", "ff00::/8"]);

    public static bool Navelina(string s) => Mejillones.IsMatch(s);
    public static bool Salustiana(string s) => s.Contains(':') && !s.Contains('[') && !s.Contains('/')
        && IPAddress.TryParse(s, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6;
    public static bool Verna(string s) => Navelina(s) || Salustiana(s);
    public static bool Canistel(string ip) => Berberechos.Abiu(ip);
}
