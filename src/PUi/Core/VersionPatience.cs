using AceEngine.App;

namespace PUi.Core
{
    /// <summary>
    /// How long a version of a film is waited for when there are others to try, until it has been seen for a while. A film with only one is waited for much longer (PlaybackOptions, the Vod times):
    /// here what is lost is little. Measured with 24 versions, several at once: the 15 that start open their torrent within 9 s and are ready within 62; of the other 9, 6 never find anybody.
    /// </summary>
    public sealed class VersionPatience
    {
        /// <summary>Without anybody; with somebody but without anything new; and with data coming in, when a piece of 16 MB can be a minute without the percentage moving.</summary>
        public const double NobodySecs = 25, StuckSecs = 45, SlowSecs = 120;
        public const double GoodSpeed = 100 * 1024;
        /// <summary>From here on it is the one that is being watched: what happens to it is not solved with another one. Some decoders only fail after the first frames.</summary>
        public const double SeenSecs = 30;
        private double _since = -1, _last = -1;
        private double _best, _seen;

        public void Reset() { _since = _last = -1; _best = _seen = 0; }

        public bool IsOver(PlaybackStatus st, double now)
        {
            double passed = _last < 0 ? 0 : now - _last;
            _last = now;
            if (_seen >= SeenSecs) return false;
            if (st.Phase == PlayPhase.Playing) _seen += passed;
            if (st.Phase == PlayPhase.Error || st.Retry > 0) return true;
            if (st.Phase == PlayPhase.Resolving || st.Phase == PlayPhase.Connecting || st.Phase == PlayPhase.Buffering)
            {
                if (_since < 0 || st.BufferPercent > _best) { _since = now; _best = st.BufferPercent; return false; }
                return now - _since > (st.Peers <= 0 ? NobodySecs : st.DownBytesPerSec < GoodSpeed ? StuckSecs : SlowSecs);
            }
            // the player already has it: opening takes what it takes, and it says it if it cannot
            _since = now;
            return false;
        }
    }
}
