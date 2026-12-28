using System;
using System.Linq;
using AceEngine.App;
using PUi.Core;
using PUi.Demo;
using PUi.Input;
using PUi.Screens;
using PUi.Testing;
using Xunit;

namespace PUi.Tests
{
    public class ServersScreenTests
    {
        private static Scenes.Rig Rig(FakeServerList servers, Device device = null)
        {
            var r = Scenes.NewRig(TouchRig.Fonts, device);
            r.Services.Servers = servers;
            r.Platform.ImmediatePost = false;
            r.App.Start();
            r.App.GoSection(Section.Settings);
            r.Advance(0.5);
            return r;
        }

        private static void Press(Scenes.Rig r, UiKey k) { r.Platform.PressKey(k); r.Advance(r.Now + 0.4); }

        /// <summary>Settings with the update already started from its button.</summary>
        private static Scenes.Rig Updating(FakeServerList servers)
        {
            var r = Rig(servers);
            for (int i = 0; i < 3; i++) Press(r, UiKey.Down);
            Assert.Contains("[focus servers]", r.App.Describe());
            Press(r, UiKey.Ok);
            Assert.IsType<ServersScreen>(r.App.Current);
            r.WaitFor(() => servers.Updates == 1, "the update");
            return r;
        }

        [Fact]
        public void SettingsHasItsButtonOnlyIfThereAreServers()
        {
            var with = Rig(new FakeServerList());
            Assert.Equal(0, ((SettingsScreen)with.App.Current).ColumnOf("servers"));
            Assert.Contains("Servidores", ((SettingsScreen)with.App.Current).RowTitles);
            Assert.Equal(-1, ((SettingsScreen)Rig(null).App.Current).ColumnOf("servers"));
        }

        [Fact]
        public void ItKeepsTheScreenOnAndShowsHowItGoesUntilItEnds()
        {
            var servers = new FakeServerList();
            var r = Updating(servers);
            Assert.True(r.Platform.KeepScreenOn);
            servers.Progress.OnProgress("visiting", 0.37, "2010 de 5434 webs");
            Assert.Contains("37 %", r.App.Describe());
            servers.End.SetResult(true);
            r.WaitFor(() => r.App.Describe().Contains("Done"), "the end");
            Assert.False(r.Platform.KeepScreenOn);
            Press(r, UiKey.Ok);
            Assert.IsType<SettingsScreen>(r.App.Current);
        }

        [Fact]
        public void OnlyTheSecondBackLeavesAndItStopsTheUpdate()
        {
            var servers = new FakeServerList();
            var r = Updating(servers);
            foreach (var k in new[] { UiKey.Left, UiKey.Up, UiKey.Ok, UiKey.Back }) Press(r, k);
            Assert.IsType<ServersScreen>(r.App.Current); Assert.False(servers.Token.IsCancellationRequested);
            r.Render(r.Now + 5).Dispose();                                              // it was by mistake: a while later it asks again
            Press(r, UiKey.Back);
            Assert.IsType<ServersScreen>(r.App.Current);
            Press(r, UiKey.Back);
            Assert.IsType<SettingsScreen>(r.App.Current);
            r.WaitFor(() => servers.Token.IsCancellationRequested, "the update to stop");
            Assert.False(r.Platform.KeepScreenOn);
        }

        [Fact]
        public void LeavingTheAppStopsItAndItCanGoOn()
        {
            var servers = new FakeServerList();
            var r = Updating(servers);
            r.App.OnPause();
            r.WaitFor(() => servers.Token.IsCancellationRequested, "the update to stop");
            Assert.False(r.Platform.KeepScreenOn);
            r.App.OnResume(); r.Advance(r.Now + 0.3);
            Assert.Contains("Stopped", r.App.Describe()); Assert.Equal(1, servers.Updates);
            Press(r, UiKey.Ok);
            r.WaitFor(() => servers.Updates == 2, "the update again");
            Assert.Contains("Running", r.App.Describe()); Assert.False(servers.Token.IsCancellationRequested);
        }

        [Fact]
        public void IfItFailsItCanBeTriedAgain()
        {
            var servers = new FakeServerList { Error = "almost no site answers: it is the network" };
            var r = Updating(servers);
            servers.End.SetResult(false);
            r.WaitFor(() => r.App.Describe().Contains("Failed"), "the end");
            Press(r, UiKey.Ok);
            r.WaitFor(() => servers.Updates == 2, "the update again");
            servers.End.SetException(new InvalidOperationException("broken"));
            r.WaitFor(() => r.App.Describe().Contains("Failed"), "the end");
            Press(r, UiKey.Back);
            Assert.IsType<SettingsScreen>(r.App.Current);
        }

        [Fact]
        public void OnAPhoneItIsStartedAndClosedWithAFinger()
        {
            var servers = new FakeServerList();
            var r = Rig(servers, Device.Phone);
            TouchRig.TapOn(r, "servers");
            Assert.IsType<ServersScreen>(r.App.Current);
            r.WaitFor(() => servers.Updates == 1, "the update");
            Assert.Empty(r.App.Current.TouchTargets());
            servers.End.SetResult(true);
            r.WaitFor(() => r.App.Describe().Contains("Done"), "the end");
            r.Render(r.Now + 0.1).Dispose();
            TouchRig.TapOn(r, "servers:button");
            Assert.IsType<SettingsScreen>(r.App.Current);
        }
    }
}
