using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public class KnownHostsTests
    {
        [Fact]
        public void KeepsTheValidAddressesOfEachServerWhateverTheCaseOfItsName()
        {
            KnownHosts.Learn(new Dictionary<string, string[]> { { "known-a.test", new[] { "192.0.2.1", "nothing", "2001:db8::1" } }, { "known-b.test", new[] { "x" } } });
            Assert.Equal(new[] { "192.0.2.1", "2001:db8::1" }, KnownHosts.Of("KNOWN-A.test").Select(i => i.ToString()));
            Assert.Empty(KnownHosts.Of("known-b.test"));
            Assert.Empty(KnownHosts.Of("other.test"));
            Assert.Empty(KnownHosts.Of(null));
        }

        [Fact]
        public void TheListOfMacedoniaTeachesThem()
        {
            var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())).FullName;
            try
            {
                File.WriteAllText(Path.Combine(dir, "macedonia-cache.json"), "{\"v\":" + MacedoniaStore.Version + ",\"domains\":[{\"domain\":\"known-c.test\",\"ip\":[\"192.0.2.7\"],\"status\":\"alive\",\"entry_points\":[]}]}");
                new MacedoniaStore(dir).Load();
                Assert.Equal("192.0.2.7", KnownHosts.Of("known-c.test").Single().ToString());
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
