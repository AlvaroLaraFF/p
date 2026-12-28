namespace AceEngine.App.Tv
{
    /// <summary>The channel lists that every build carries, whatever its configuration says: they go after the ones of "lists" and before the PublicLists.</summary>
    internal static class BuiltInLists
    {
        public static readonly ListSource[] All =
        {
            new ListSource("681fc74c1833d17ffd9a9c59", "Lista 1"),
            new ListSource("682cb7103451b27a40bc9aa2", "Lista 2")
        };

        public static ListSource[] With(bool publicChannels)
        {
            if (!publicChannels) return All;
            var res = new ListSource[All.Length + PublicLists.Spanish.Length];
            All.CopyTo(res, 0);
            PublicLists.Spanish.CopyTo(res, All.Length);
            return res;
        }
    }
}
