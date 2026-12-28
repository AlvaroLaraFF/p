using System;
using System.Collections.Generic;
using AceEngine.App.Tv;
using AceEngine.Probe;
using AceEngine.Sources;
using PUi.Core;

namespace PUi.Screens
{
    /// <summary>Playback context: the list the channel was opened from (for Channel +/-) and the position.</summary>
    public sealed class PlayContext
    {
        public IReadOnlyList<Channel> List { get; private set; }
        public int Index;
        public PlayContext(IReadOnlyList<Channel> list, int index) { List = list; Index = Math.Max(0, Math.Min(index, Math.Max(0, list.Count - 1))); }
        /// <summary>It comes from other people, and there is something to say about how many; a channel of the web comes from its server.</summary>
        public bool Shared { get { return IsMovie || Current == null || Current.Entry == null || Current.Entry.Kind != LinkKind.HttpStream; } }
        public Channel Current { get { return List.Count == 0 ? null : List[Index]; } }
        /// <summary>What is played is a film (a file of a torrent), not a channel: it has a beginning and an end, and nothing of the live streams applies to it.</summary>
        public bool IsMovie { get { var c = Current; return c != null && c.Entry != null && c.Entry.Kind == LinkKind.Torrent; } }
        private FilmPlay _film;
        /// <summary>Films: what is known of the one being played (null for a channel).</summary>
        public FilmPlay Film
        {
            get { return _film ?? (IsMovie ? _film = new FilmPlay { Title = new AceEngine.App.Movies.MovieTitle { Title = Current.Name } } : null); }
            set { _film = value; }
        }
        /// <summary>Goes on as another one: the same film in another version.</summary>
        public void Become(PlayContext other) { List = other.List; Index = other.Index; _film = other._film; }
        public Channel Peek(int delta) { return List.Count == 0 ? null : List[((Index + delta) % List.Count + List.Count) % List.Count]; }
        public bool Move(int delta) { if (List.Count < 2) return false; Index = ((Index + delta) % List.Count + List.Count) % List.Count; return true; }
        /// <summary>Jumps to a position of the list (a tap on one of the "more channels" of the phone player). false if it is the current one or out of range.</summary>
        public bool MoveTo(int index) { if (index < 0 || index >= List.Count || index == Index) return false; Index = index; return true; }
    }

    public static class Views
    {
        public static Signal SignalOf(ChannelStatus st)
        {
            switch (st.State)
            {
                case LinkState.Good: return Signal.Live;
                case LinkState.Dead: case LinkState.Unknown: return Signal.NoSignal;
                case LinkState.Checking: return Signal.Checking;
                default: return Signal.Pending;
            }
        }

        public static ChannelView Of(Channel ch, ChannelStatus st)
        {
            var sig = SignalOf(st);
            // live: the number of observed peers; no signal (only seen without "solo vivos"): 0; checking: nothing
            return ChannelView.Make(ch.Name, ch.Quality, sig == Signal.Live ? st.PeersText : sig == Signal.NoSignal ? "0" : "", sig);
        }
    }
}
