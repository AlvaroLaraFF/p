namespace AceEngine.App.Crawl
{
    /// <summary>Where the list of sites comes from and how the ones that matter are told by their name. The only place with addresses.</summary>
    internal static class SiteSources
    {
        /// <summary>Lists of names, one per line (or in the format of a hosts file). The last one has only torrent sites.</summary>
        public static readonly string[] Lists =
        {
            "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/anti.piracy-onlydomains.txt",
            "https://raw.githubusercontent.com/blocklistproject/Lists/master/piracy.txt",
            "https://raw.githubusercontent.com/blocklistproject/Lists/master/torrent.txt"
        };

        /// <summary>That the lists do not have.</summary>
        public static readonly string[] Extra = { "yts.pw", "yts.vg", "yts-official.com", "yummyanime.tv", "yummy-ani.me" };
        /// <summary>That the lists have by mistake.</summary>
        public static readonly string[] Wrong = { "archive.org" };

        public const string TorrentName = @"torr?ent|tracker|magnet|(^|[.-])yts|yify|1337x|rarbg|pirate-?bay|(^|[.-])tpb|eztv|nyaa|kickass|katcr|(^|[.-])kat[.-]|rutor|limetor|zooqle|torlock|demonoid|isohunt|(^|[.-])(btdig|btdb|bt4g|btsow|btjunkie)|seedpeer|mejortor|divxtotal|igruha|fitgirl|(^|[.-])ygg";
        public const string IptvName = @"(?<!scr)iptv|ip-tv|(?<!lordfil)m3u|(^|[.-])xtream|stbemu|smarters";
    }
}
