using System.IO;
using System.Text;

namespace AceEngine.App
{
    /// <summary>The lists that come inside the app (src/AceEngine/Maps, made with tools/extract_maps.py): with them everything is there from the first moment, without visiting any server.</summary>
    internal static class BuiltInMaps
    {
        public static string Servers() { return Read("servidores.map"); }
        public static string Channels() { return Read("canales.map"); }

        /// <summary>null if this build does not have it.</summary>
        private static string Read(string name)
        {
            using (var s = typeof(BuiltInMaps).Assembly.GetManifestResourceStream(name))
            {
                if (s == null) return null;
                using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
            }
        }
    }
}
