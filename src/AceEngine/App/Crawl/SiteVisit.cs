using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AceEngine.Util;

namespace AceEngine.App.Crawl
{
    /// <summary>What was found the last time the front page of a site was visited.</summary>
    internal sealed class SiteVisit
    {
        public string Domain = "";
        /// <summary>"alive", or why it is of no use: "no_dns", "dns_blocked", "unreachable", "bot_protection", "http_error".</summary>
        public string Status = "";
        public DateTime SeenAt;
        public string[] Ips = new string[0];
        public string[] Categories = new string[0];
        public string Platform, RedirectsTo;
        public List<Recipe> Recipes = new List<Recipe>();

        /// <summary>One entry of the list, in the format of the /v1/list of the separate service (see MacedoniaStore.ServerList).</summary>
        public Dictionary<string, object> ToJson()
        {
            var d = new Dictionary<string, object> { { "domain", Domain }, { "status", Status }, { "seen_at", SeenAt.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) } };
            if (Ips.Length > 0) d["ip"] = Ips.Cast<object>().ToList();
            if (Categories.Length > 0) d["categories"] = Categories.Cast<object>().ToList();
            if (Platform != null) d["platform"] = Platform;
            if (RedirectsTo != null) d["redirects_to"] = RedirectsTo;
            if (Recipes.Count > 0) d["entry_points"] = Recipes.Select(r =>
            {
                var e = new Dictionary<string, object> { { "type", r.Type }, { "method", r.Method }, { "path", r.Path }, { "params", r.Params.Cast<object>().ToList() } };
                if (r.Host != null) e["host"] = r.Host;
                if (r.QueryParam != null) e["query_param"] = r.QueryParam;
                if (r.Inferred) e["inferred"] = true;
                return (object)e;
            }).ToList();
            return d;
        }

        /// <summary>null if it is not one.</summary>
        public static SiteVisit FromJson(Dictionary<string, object> d)
        {
            var e = MacedoniaStore.ParseEntry(d);
            DateTime seen;
            if (e == null || !DateTime.TryParse(MiniJson.GetString(d, "seen_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out seen)) return null;
            return new SiteVisit
            {
                Domain = e.Domain, Status = e.Status, SeenAt = seen, Ips = e.Ips, Categories = e.Categories, Platform = e.Platform.Length > 0 ? e.Platform : null, RedirectsTo = e.RedirectsTo, Recipes = e.Recipes.ToList()
            };
        }
    }
}
