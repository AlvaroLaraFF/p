using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.P2P;
using Xunit;

namespace AceEngine.Tests.P2P
{
    /// <summary>
    /// The download window follows the last reader created or the one that has read most recently. With two player connections
    /// (data + probe of the end of the file) they must not fight over the window.
    /// </summary>
    public class ReaderOwnershipTests
    {
        private static Swarm NewSwarm(TestTorrent t)
        {
            var opt = new EngineOptions { EnableDht = false, EnableTrackers = false, EnableListener = false, KeepBehindBytes = 64 * 1024 };
            return new Swarm(opt, t.InfoHash, t.Transport.Torrent, null, -1, null, null, null);
        }

        /// <param name="files">name:length, in the order of the torrent.</param>
        private static string Picked(string files)
        {
            var list = files.Split(' ').Select(f => f.Split(':')).Select(f => new KeyValuePair<string, byte[]>(f[0], new byte[int.Parse(f[1])])).ToList();
            return Swarm.PickFile(TestTorrent.Create(0, 16384, files: list).Transport.Torrent).Path;
        }

        [Fact]
        public void TheFileOfAnEpisodeIsNeverAnotherOne()
        {
            var files = new[] { "S01E01.mkv", "S01E02.mkv", "S01E03.mkv" }.Select(f => new KeyValuePair<string, byte[]>(f, new byte[40000])).ToList();
            var season = TestTorrent.Create(0, 16384, files: files).Transport.Torrent;
            Assert.EndsWith("S01E02.mkv", Swarm.PickFile(season, 1, 2).Path);
            Assert.Contains("1x07", Assert.Throws<NotSupportedException>(() => Swarm.PickFile(season, 1, 7)).Message);
        }

        [Theory]
        [InlineData("Sample/sample.mkv:900 film.mkv:90000 film.srt:50", "film.mkv")]
        [InlineData("ad.mp4:500 film.avi:70000", "film.avi")]
        [InlineData("e01.mkv:40000 e02.mkv:45000 e03.mkv:90000", "e01.mkv")]
        [InlineData("readme.txt:50 film:70000", "film")]
        [InlineData("extras.rar:5000 film.mkv:70000", "film.mkv")]
        public void TheFileToPlayIsTheFilmAndNotItsSample(string files, string expected) { Assert.EndsWith(expected, Picked(files)); }

        [Theory]
        [InlineData("film.rar:90000")]
        [InlineData("film.rar:30000 film.r00:30000 film.r01:30000 sample.mkv:900")]
        [InlineData("setup.exe:90000 readme.txt:50")]
        public void ATorrentWithoutAVideoIsAnErrorAndNotSomethingToPlay(string files) { Assert.Throws<NotSupportedException>(() => Picked(files)); }

        [Fact]
        public void NewReaderTakesOverAndOldOneGetsItBackWhenTheNewOneLeaves()
        {
            var t = TestTorrent.Create(100 * 16384, 16384, seed: 30);
            using (var sw = NewSwarm(t))
            {
                var a = new object(); var b = new object();
                sw.RegisterReader(a, 0);
                Assert.Equal(0, sw.PlaybackPiece);
                sw.ReaderMoved(a, 16384L * 5, true);
                Assert.Equal(5, sw.PlaybackPiece);

                sw.RegisterReader(b, 16384L * 95);                 // probe of the end: takes control (it is a "jump")
                Assert.Equal(95, sw.PlaybackPiece);

                sw.ReaderMoved(a, 16384L * 6, true);               // A keeps reading but B is the owner and is active
                Assert.Equal(95, sw.PlaybackPiece);
                sw.ReaderMoved(a, 16384L * 6, false);              // A blocked waiting: does not move it either
                Assert.Equal(95, sw.PlaybackPiece);

                sw.UnregisterReader(b);                            // B finishes: the window goes back to A, where it was
                Assert.Equal(6, sw.PlaybackPiece);
            }
        }

        [Fact]
        public async Task AReaderThatWaitsTakesTheWindowFromOneThatWasLeftStillButNotFromAnotherThatWaits()
        {
            var t = TestTorrent.Create(100 * 16384, 16384, seed: 31);
            using (var sw = NewSwarm(t))
            {
                var a = new object(); var b = new object();
                sw.RegisterReader(a, 0);
                sw.RegisterReader(b, 16384L * 50);
                sw.ReaderMoved(b, 16384L * 51, true);              // the player reads through b and leaves it still
                Assert.Equal(51, sw.PlaybackPiece);
                sw.ReaderMoved(a, 0, false);
                Assert.Equal(51, sw.PlaybackPiece);                // not at once
                await Task.Delay(3300);
                sw.ReaderMoved(a, 0, false);
                Assert.Equal(0, sw.PlaybackPiece);                 // what a waits for is downloaded: otherwise it would wait for ever

                await Task.Delay(3300);
                sw.ReaderMoved(a, 0, false);
                sw.ReaderMoved(b, 16384L * 51, false);
                Assert.Equal(0, sw.PlaybackPiece);                 // both waiting: they do not fight over it
            }
        }

        [Fact]
        public async Task AQuietReaderDoesNotMoveTheWindow()
        {
            var t = TestTorrent.Create(100 * 16384, 16384, seed: 31);
            using (var sw = NewSwarm(t))
            using (var session = new VodSession(sw, null))
            {
                sw.RegisterReader(new object(), 16384L * 40);
                bool prebuffer = sw.PrebufferActive;
                using (var quiet = ((AceEngine.Streaming.IQuietReads)session).OpenQuietReader(0))                 // through the interface: it is how the others find it
                using (var cts = new CancellationTokenSource(200))
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => quiet.ReadAsync(new byte[100], 0, 100, cts.Token));      // there is nothing: it waits
                Assert.Equal(40, sw.PlaybackPiece);
                Assert.Equal(prebuffer, sw.PrebufferActive);
            }
        }

        [Theory]
        [InlineData(0, false)] [InlineData(3 * 16384, true)]
        public void TheEndsOfTheFileStayIfTheyAreAskedFor(int bytes, bool kept)
        {
            var t = TestTorrent.Create(100 * 16384, 16384, seed: 34);
            var opt = new EngineOptions { EnableDht = false, EnableTrackers = false, EnableListener = false, KeepBehindBytes = 64 * 1024, KeepEndsBytes = bytes };
            using (var sw = new Swarm(opt, t.InfoHash, t.Transport.Torrent, null, -1, null, null, null))
            {
                for (int p = 0; p < 20; p++) sw.InjectVerifiedPiece(p, t.Piece(p));
                var a = new object();
                sw.RegisterReader(a, 0);
                for (int p = 1; p <= 12; p++) sw.ReaderMoved(a, 16384L * p, true);
                Assert.Equal(kept, sw.IsPieceStored(0) && sw.IsPieceStored(2));
                Assert.False(sw.IsPieceStored(3));                 // and nothing else
                Assert.True(sw.IsPieceStored(19));
            }
        }

        [Fact]
        public void PrebufferIsAbandonedWhenThePlayerJumpsBeforeItEnds()
        {
            var t = TestTorrent.Create(100 * 16384, 16384, seed: 33);
            using (var sw = NewSwarm(t))
            {
                Assert.True(sw.PrebufferActive);
                var a = new object();
                sw.RegisterReader(a, 0);
                sw.ReaderMoved(a, 16384L * 2, true);
                Assert.True(sw.PrebufferActive);                  // normal advance: the prebuffer follows
                sw.RegisterReader(new object(), 16384L * 95);     // jump (more than 1 MiB) before finishing
                Assert.False(sw.PrebufferActive);
            }
            using (var sw = NewSwarm(t))
            {
                sw.RegisterReader(new object(), 16384L * 50);     // the first reader can start wherever it wants
                Assert.True(sw.PrebufferActive);
            }
        }

        [Fact]
        public void LastReaderOnlyLosesOwnershipToActiveOnes()
        {
            var t = TestTorrent.Create(100 * 16384, 16384, seed: 31);
            using (var sw = NewSwarm(t))
            {
                var a = new object();
                sw.RegisterReader(a, 16384L * 40);
                sw.UnregisterReader(a);
                Assert.Equal(40, sw.PlaybackPiece);                // with no readers it stays where it was
                var b = new object();
                sw.RegisterReader(b, 16384L * 10);
                Assert.Equal(10, sw.PlaybackPiece);
            }
        }

        [Fact]
        public void ForwardPlaybackTrimsPiecesBehindButSeeksKeepThem()
        {
            var t = TestTorrent.Create(100 * 16384, 16384, seed: 32);
            using (var sw = NewSwarm(t))
            {
                for (int p = 0; p < 20; p++) sw.InjectVerifiedPiece(p, t.Piece(p));
                var a = new object();
                sw.RegisterReader(a, 0);
                // continuous playback piece by piece: whatever is more than KeepBehind (4 pieces) behind is released
                for (int p = 1; p <= 12; p++) sw.ReaderMoved(a, 16384L * p, true);
                Assert.False(sw.IsPieceStored(0));
                Assert.False(sw.IsPieceStored(7));
                Assert.True(sw.IsPieceStored(8));
                Assert.True(sw.IsPieceStored(19));

                // a jump far away (another connection / the user seeks) does not discard what has already been downloaded
                var b = new object();
                sw.RegisterReader(b, 16384L * 90);
                Assert.True(sw.IsPieceStored(8));
                Assert.True(sw.IsPieceStored(19));
            }
        }
    }
}
