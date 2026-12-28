using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Movies;
using AceEngine.App.Tv;
using AceEngine.Sources;
using AceEngine.Util;
using PUi.Core;
using PUi.Gfx;
using PUi.Input;
using PUi.Platform;
using PUi.Theme;
using SkiaSharp;

namespace PUi.Screens
{
    /// <summary>What is known of the film being played, kept while it is reopened (a retry, coming back to the app).</summary>
    public sealed class FilmPlay
    {
        public MovieTitle Title = new MovieTitle();
        public MovieInfo Info;
        public string FileName = "";
        /// <summary>Where it is, to go on from there if it has to be opened again.</summary>
        public long PositionMs;

        /// <summary>MovieHash of the file.</summary>
        public Task<string> Fingerprint;
        public SubtitleList Found;
        public SubtitleChoice Chosen;
        public LoadedSubtitle Subtitle;
        /// <summary>The sound and the subtitle of the file itself that were chosen (MediaTrack.Index); -1 = none. A subtitle is either this one or the downloaded one.</summary>
        public int Sound = -1, InsideText = -1;
        /// <summary>The user's correction: positive = the texts come later.</summary>
        public long SubtitleDelayMs;

        /// <summary>Two letters, or empty if it is not known: the language the title was made in; the one this version must be in, for when its file does not say it; and the one that was heard the last time.</summary>
        public string Original = "", Spoken = "", LastSound = "";
        /// <summary>It has subtitles in the picture itself: no others go over them.</summary>
        public bool Burned;
        public long DurationMs;

        /// <summary>Versions in the same language to go on with if this one gives nothing, best first, and how many have been left behind.</summary>
        public readonly List<MovieRelease> Others = new List<MovieRelease>();
        public const int MostOthers = 5;
        public int LeftBehind;
        /// <summary>The one before was left because the player could not with it.</summary>
        public bool Unplayable;
        /// <summary>What its name says of the picture (ReleaseTraits.Codec), or empty.</summary>
        public string Codec = "";

        /// <summary>The next of the Others; null if there are no more.</summary>
        /// <param name="unplayable">The player could not with this one: better one that is not known to have the same codec.</param>
        public PlayContext Next(bool unplayable = false)
        {
            if (Others.Count == 0) return null;
            var next = (unplayable && Codec.Length > 0 ? Others.FirstOrDefault(r => r.Traits.Codec != Codec) : null) ?? Others[0];
            var c = Open(Title, Info, next, Original);
            c.Film.Others.AddRange(Others.Where(r => r != next)); c.Film.Unplayable = unplayable;
            c.Film.LeftBehind = LeftBehind + 1; c.Film.PositionMs = PositionMs; c.Film.DurationMs = DurationMs; c.Film.LastSound = LastSound;
            return c;
        }

        public static PlayContext Open(MovieTitle title, MovieInfo info, MovieRelease r, string original)
        {
            var c = Open(title, info, r.Link, r.FilePath, r.Season, r.Episode, r.Quality);
            c.Film.FileName = MovieCards.File(r); c.Film.Original = original; c.Film.Burned = r.Traits.Burned; c.Film.Codec = r.Traits.Codec;
            c.Film.Spoken = new OriginalVoice(original, info == null ? "" : info.OriginalTitle, info == null ? title.Title : info.Title).Heard(r);
            return c;
        }

        /// <summary>What was left half way, from where it was.</summary>
        public static PlayContext Open(WatchedTitle w)
        {
            var c = Open(w.Title, w.Info, w.Link, w.FilePath, w.Title.Season, w.Title.Episode, w.Quality);
            c.Film.FileName = w.FileName; c.Film.PositionMs = w.PositionMs; c.Film.DurationMs = w.DurationMs; c.Film.LastSound = w.Sound; c.Film.Spoken = w.Spoken;
            c.Film.Original = w.Info == null ? "" : w.Info.OriginalLanguage;
            return c;
        }

        private static PlayContext Open(MovieTitle title, MovieInfo info, string link, string path, int? season, int? episode, string quality)
        {
            string name = info != null ? info.Title : title.Title, ep = MovieCards.Episode(title.Season, title.Episode);
            if (ep.Length > 0) name += " · " + ep;
            var entry = LinkEntry.FromTorrent(name, link, path, season, episode);
            return new PlayContext(new List<Channel> { new Channel { Id = entry.Key, Name = name, SourceName = name, Quality = quality, Entry = entry } }, 0) { Film = new FilmPlay { Title = title, Info = info } };
        }
    }

    /// <summary>
    /// The sounds and the subtitles of the films: the text over the picture and the menu to choose them, the ones that come in the file and the downloaded ones, with the correction of their times:
    /// by itself, listening to the voices ahead of the picture, or by hand while it plays. The text is drawn only when it changes, so with the panel hidden a film with subtitles costs one frame per
    /// sentence.
    /// </summary>
    public sealed partial class PlayerScreen
    {
        private const int DelayStepMs = 250, MaxDelayMs = 120000, QuickSteps = 8;
        /// <summary>How far from the last time it listened it does it again: another cut or a slightly different speed is noticed with the hours.</summary>
        private const long ListenAgainMs = 10 * 60000;
        /// <summary>A step of the place of the subtitles, of the height of the picture.</summary>
        private const float PositionStep = 0.035f;
        private const float LineHeight = 1.28f;
        private enum SubRow { Delay, Voices, Off, Inside, Languages, Choice, More, Retry, Sound, Look, Color, Back, Size, Position, Usual }
        /// <summary>Style is not a tab: it is inside Texts, behind its row, and the title goes back.</summary>
        private enum MenuTab { Sounds, Texts, Style }

        private bool _subsOpen, _subsBusy, _subDirty;
        private bool _allLanguages;
        private MenuTab _tab = MenuTab.Texts;
        private CancellationTokenSource _voicesCts;
        private bool _listening;
        private SubtitleChoice _loading;
        private long _listenedAt = -1;
        private int _steps, _stepDir; private double _stepAt;
        private string _subsNote = "", _subText, _lastText;
        private int _subsFocus, _subsFirst;
        private CancellationTokenSource _subsCts;
        private long _posBase; private double _posAt;
        /// <summary>The sound and the subtitles that the user wants have been put, and since when it plays.</summary>
        private bool _tracksSet; private double _playsSince;
        /// <summary>The language of the subtitles that are to be put as soon as they are found; null = none.</summary>
        private string _wanted;

        private void ResetSubtitles()
        {
            if (_subsCts != null) _subsCts.Cancel();
            StopListening(); _listenedAt = -1; _allLanguages = false; _tab = MenuTab.Texts;
            _subsCts = null; _subsOpen = _subsBusy = false; _subText = _lastText = null; _subsNote = ""; _posBase = 0; _posAt = 0; _tracksSet = false; _playsSince = -1; _wanted = null;
        }

        /// <summary>For the log and the tests.</summary>
        private string SubtitleState
        {
            get
            {
                var f = _pc.Film;
                var t = Tracks;
                return f == null ? "" : (t != null ? " sounds=" + t.Sounds.Count + " sound=" + t.Sound + " texts=" + t.Texts.Count : "") + (_listening ? " listening" : "")
                    + (f.InsideText >= 0 ? " inside=" + f.InsideText + " delay=" + f.SubtitleDelayMs + " text='" + (_subText ?? "").Replace("\n", " / ") + "'" : "") + (f.Found != null ? " subs=" + f.Found.Choices.Count : "") + (f.Subtitle != null ? " subtitle=" + f.Chosen.FileId + " delay=" + f.SubtitleDelayMs + " text='" + (_subText ?? "").Replace("\n", " / ") + "'" : "") + (_subsOpen ? " menu" + (_tab == MenuTab.Sounds ? "=sounds" : InLook ? "=style" : "") + (_subsFocus >= 0 && _subsFocus < SubRows().Count ? " row=" + SubRows()[_subsFocus].Key.ToString().ToLowerInvariant() : "") + (_subsBusy ? " busy" : "") + (_subsNote.Length > 0 ? " note='" + _subsNote + "'" : "") : "");
            }
        }

        // ---------------------------------------------------------------- the text
        /// <summary>The player says where it is twice a second: in between, the clock.</summary>
        private long FilmNow(double now) { return _posBase + (_ctl.Mode == PlayerMode.Playing ? (long)(Math.Max(0, Math.Min(1.5, now - _posAt)) * 1000) : 0); }

        private void NotePosition(PlaybackStatus st, double now) { if (st.PositionMs != _posBase || st.Phase != PlayPhase.Playing) { _posBase = Math.Max(0, st.PositionMs); _posAt = now; } }

        private void UpdateSubtitle(double now)
        {
            var film = _pc.Film;
            if (film != null && !_tracksSet && (_ctl.Mode == PlayerMode.Playing || _ctl.Mode == PlayerMode.Paused)) SetTracks(now);
            var tracks = film == null ? null : Tracks;
            if (tracks != null)
            {
                // the player is another one after a cut: what was chosen is chosen again
                if (tracks.Text != film.InsideText && (film.InsideText < 0 || tracks.Texts.Any(t => t.Index == film.InsideText))) tracks.SelectText(film.InsideText);
                if (film.Sound >= 0 && tracks.Sound != film.Sound && tracks.Sounds.Any(t => t.Index == film.Sound)) tracks.SelectSound(film.Sound);
            }
            bool shown = film != null && _ctl.Mode != PlayerMode.Loading && _ctl.Mode != PlayerMode.Error;
            long at = shown ? FilmNow(now) - film.SubtitleDelayMs : 0;
            string text = !shown ? null : film.InsideText >= 0 ? tracks == null ? null : tracks.TextAt(at) : film.Subtitle == null ? null : film.Subtitle.Track.At(at);
            if (shown && film.Subtitle != null && !_listening && film.SubtitleDelayMs == 0 && (film.Subtitle.Sync == SubtitleSync.Unknown || film.Subtitle.Sync == SubtitleSync.Voices)
                && (_listenedAt < 0 || Math.Abs(FilmNow(now) - _listenedAt) > ListenAgainMs)) Listen();
            if (text != null) _lastText = text; else if (_lastText == null && shown && film.Subtitle != null) _lastText = film.Subtitle.Track.LastAt(at);
            if (text != _subText) { _subText = text; _subDirty = true; }
        }

        /// <summary>The text centered on cx, as the user wants it. Its place moves in steps of the height of the picture, never out of it, and with the panel up (panel = 1) it stays above it.</summary>
        /// <param name="margin">From the last line to the bottom, in the usual place.</param>
        private void DrawSubtitle(SKCanvas c, SKRect picture, float cx, float margin, float panel, float panelTop, float size, float width)
        {
            _subDirty = false;
            // while their look is chosen there is always something to see: between two sentences the last one stays (another text in its place would look like two subtitles at the same time)
            string text = _subText ?? (_subsOpen && InLook ? _lastText ?? "Así se ven los subtítulos" : null);
            if (text == null) return;
            var gx = _ctx.Gx;
            var style = _ctx.Services.Settings.SubtitleStyle;
            size *= style.Size / 100f;
            float padX = style.Back == SubtitleBack.None ? 0 : size * 0.4f;
            var lines = text.Split('\n').SelectMany(l => gx.WrapText(l, size, 700, width - 2 * padX, 3)).ToList();
            float lh = size * LineHeight, o = Math.Max(1.2f, size * 0.06f), padY = size * 0.12f, edge = 4 + padY, tall = lines.Count * lh;
            float bottom = Math.Min(picture.Bottom - edge, picture.Bottom - margin - style.Position * PositionStep * picture.Height);
            bottom += panel * (Math.Min(bottom, panelTop) - bottom);
            bottom = Math.Max(bottom, picture.Top + edge + tall);
            float y = bottom - tall;
            if (style.Back != SubtitleBack.None)
            {
                float half = lines.Max(l => gx.MeasureText(l, size, 700)) / 2 + padX;
                gx.FillRR(c, new SKRect(cx - half, y - padY, cx + half, bottom + padY), size * 0.2f, SubtitleLook.Back(style.Back));
            }
            var ink = SubtitleLook.Text(style.Color); var line = SubtitleLook.Edge(style.Color);
            bool edged = SubtitleLook.NeedsEdge(style.Color, style.Back);
            foreach (var l in lines)
            {
                float b = gx.Baseline(y, lh, size, 700);
                if (edged) for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) if (dx != 0 || dy != 0) gx.DrawTextAligned(c, l, cx + dx * o, b + dy * o, size, 700, line, 0.5f);
                gx.DrawTextAligned(c, l, cx, b, size, 700, ink, 0.5f);
                y += lh;
            }
        }

        // ---------------------------------------------------------------- what the user wants
        /// <summary>As it starts: the original voices, or else the Spanish ones, and the subtitles that go with them.</summary>
        private void SetTracks(double now)
        {
            var film = _pc.Film; var tracks = Tracks;
            if (_playsSince < 0) _playsSince = now;
            bool known = tracks != null && tracks.Sounds.Count > 0;
            if (!known && now - _playsSince < 4) return;                       // the player says what there is a moment after it starts
            _tracksSet = true;
            if (known && film.Sound < 0)
            {
                int best = BestSound(tracks, film.LastSound, film.Original.Length > 0 ? film.Original : "en", "es");       // not known: most of them are in English
                if (best >= 0 && best != tracks.Sound) { film.Sound = best; tracks.SelectSound(best); }
            }
            if (film.Subtitle == null && film.InsideText < 0) SubtitlesForTheSound();
            AceLog.Info("ui", "sound '" + Heard() + "' of " + (known ? tracks.Sounds.Count : 0) + ", subtitles '" + (_wanted ?? (film.InsideText >= 0 ? "inside" : "")) + "'");
        }

        private static bool IsAside(MediaTrack t, params string[] words) { return words.Any(w => t.Title.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0); }

        /// <summary>The first of the languages that it has; -1 if none.</summary>
        private static int BestSound(IFilmTracks tracks, params string[] languages)
        {
            foreach (var l in languages.Where(l => l.Length > 0))
            {
                var some = tracks.Sounds.Where(t => t.Language == l).OrderBy(t => IsAside(t, "coment", "comment", "descri")).ThenBy(t => t.Index != tracks.Sound).ToList();
                if (some.Count > 0) return some[0].Index;
            }
            return -1;
        }

        /// <summary>The language that is heard, or empty if nobody says it.</summary>
        private string Heard()
        {
            var film = _pc.Film; var tracks = Tracks;
            if (tracks == null || tracks.Sounds.Count == 0) return film.Spoken;
            var t = tracks.Sounds.FirstOrDefault(x => x.Index == (film.Sound >= 0 ? film.Sound : tracks.Sound));
            return t != null && t.Language.Length > 0 ? t.Language : tracks.Sounds.Count == 1 ? film.Spoken : "";
        }

        /// <summary>The ones that were left the last time with this language, or none. Those of the file itself if it has them.</summary>
        private void SubtitlesForTheSound()
        {
            var film = _pc.Film; var tracks = Tracks;
            string heard = Heard(), want = heard.Length == 0 || film.Burned ? "" : _ctx.Services.Settings.SubtitlesWith(heard);
            _wanted = null;
            if (want.Length == 0) { NoSubtitle(); return; }
            var inside = tracks == null ? null : tracks.Texts.Where(t => t.Language == want && !IsAside(t, "forz", "forced")).OrderBy(t => IsAside(t, "sdh", "sordos")).FirstOrDefault();
            if (inside != null) { ShowInside(inside.Index); return; }
            NoSubtitle();
            if (_ctx.Services.Subtitles == null) return;
            _wanted = want;
            if (film.Found == null) FindSubtitles(); else LoadWanted();
        }

        private void LoadWanted()
        {
            var choice = _pc.Film.Found == null || _wanted == null ? null : _pc.Film.Found.Choices.FirstOrDefault(c => c.Language == _wanted);
            _wanted = null;
            if (choice != null) LoadSubtitle(choice);
        }

        private void NoSubtitle() { var film = _pc.Film; _loading = null; _lastText = null; film.Subtitle = null; film.Chosen = null; film.InsideText = -1; film.SubtitleDelayMs = 0; StopListening(); }
        private void ShowInside(int index) { NoSubtitle(); _pc.Film.InsideText = index; }

        /// <summary>The user has chosen: from now on, with this sound, these subtitles (empty = none).</summary>
        private void Remember(string language)
        {
            _wanted = null;
            string heard = Heard();
            var settings = _ctx.Services.Settings;
            if (heard.Length == 0 || settings.SubtitlesWith(heard) == language) return;
            settings.SubtitleFor[heard] = language;
            if (_ctx.Services.SaveSettings != null) _ctx.Services.SaveSettings();
        }

        // ---------------------------------------------------------------- the times
        private void StopListening() { if (_voicesCts != null) _voicesCts.Cancel(); _voicesCts = null; _listening = false; }

        private bool CanListen { get { var p = _pb as IFilmPlayback; return p != null && p.CanListen; } }

        /// <summary>Puts the downloaded subtitle in its place by the voices of the film, which are heard ahead of the picture. Until it is clear nothing moves.</summary>
        private void Listen()
        {
            var film = _pc.Film;
            var play = _pb as IFilmPlayback;
            _listenedAt = FilmNow(_ctx.Now);
            if (play == null || !play.CanListen) return;
            StopListening();
            var cts = _voicesCts = new CancellationTokenSource();
            var before = film.Subtitle;
            long from = Math.Max(0, _listenedAt - 3000);
            _listening = true;
            Task.Run(async () =>
            {
                SpeechMatch match = null;
                try { match = await SpeechSync.FindAsync(before.Track, heard => play.ListenAsync(from, heard, cts.Token)).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
                catch (Exception ex) { AceLog.Warn("ui", "listening to the voices: " + ex.Message); }
                _ctx.Nav.Post(() =>
                {
                    if (cts.IsCancellationRequested || film.Subtitle != before) return;
                    _listening = false;
                    if (match != null)
                    {
                        film.Subtitle = new LoadedSubtitle { Track = before.Track.Retimed(match.Scale, match.ShiftMs), Sync = SubtitleSync.Voices };
                        film.SubtitleDelayMs = 0;
                    }
                    _ctx.Nav.Invalidate();
                });
            });
        }

        // ---------------------------------------------------------------- the menu
        private IFilmTracks Tracks { get { var p = _pb as IFilmPlayback; return p == null ? null : p.Tracks; } }
        private bool HasSounds { get { var t = Tracks; return t != null && t.Sounds.Count > 0; } }

        private void OpenSubtitles()
        {
            _subsOpen = true; _subsNote = ""; _subsFirst = 0; _allLanguages = false;
            if (!HasSounds || InLook) _tab = MenuTab.Texts;
            FocusOnChosen();
            var film = _pc.Film; var tracks = Tracks;
            if (film.Found == null && (_ctx.Services.Subtitles != null || tracks == null || tracks.Texts.Count == 0)) FindSubtitles();
            _ctx.Nav.Invalidate();
        }

        private void FocusOnChosen()
        {
            var film = _pc.Film; var tracks = Tracks; var rows = SubRows();
            int at = rows.FindIndex(r => r.Key == SubRow.Sound ? tracks.Sound == r.Value : r.Key == SubRow.Inside ? film.InsideText == r.Value : r.Key == SubRow.Choice && film.Chosen != null && film.Found.Choices[r.Value] == film.Chosen);
            _subsFocus = at >= 0 ? at : FirstToChoose(rows);
        }

        /// <summary>The first subtitle or sound; if there is none, what can be done about it.</summary>
        private static int FirstToChoose(List<KeyValuePair<SubRow, int>> rows)
        {
            int at = rows.FindIndex(r => r.Key == SubRow.Choice || r.Key == SubRow.Inside || r.Key == SubRow.Sound);
            return Math.Max(0, at >= 0 ? at : rows.FindIndex(r => r.Key == SubRow.Retry));
        }

        private List<MenuTab> Tabs { get { return InLook ? new List<MenuTab> { MenuTab.Style } : HasSounds ? new List<MenuTab> { MenuTab.Sounds, MenuTab.Texts } : new List<MenuTab>(); } }
        private bool InLook { get { return _tab == MenuTab.Style; } }

        private void OpenLook()
        {
            _tab = MenuTab.Style; _subsFocus = 0; _subDirty = true;
            _ctx.Nav.Invalidate();
        }

        private void CloseLook()
        {
            _tab = MenuTab.Texts; _subDirty = true;
            _subsFocus = Math.Max(0, SubRows().FindIndex(r => r.Key == SubRow.Look));
            _ctx.Nav.Invalidate();
        }

        private void ShowTab(MenuTab tab)
        {
            if (_tab == tab || !Tabs.Contains(tab)) return;
            _tab = tab; _allLanguages = false; _subsFirst = 0;
            _subsFocus = Math.Min(_subsFocus, SubRows().Count - 1);
            _ctx.Nav.Invalidate();
        }

        /// <summary>The ones in the languages of the user (Spanish and English), in that order, and the ones that do not say it. All of them if asked, or if there would be none.</summary>
        private List<MediaTrack> InMyLanguages(IReadOnlyList<MediaTrack> all, int chosen)
        {
            var cfg = _ctx.Services.Config;
            var mine = cfg == null ? new List<string> { "es", "en" } : cfg.SubtitleLanguages;
            Func<MediaTrack, int> place = t => { int i = mine.FindIndex(l => Languages.Short(l) == t.Language); return i >= 0 ? i : t.Language.Length == 0 ? mine.Count : mine.Count + 1; };
            var some = all.Where(t => _allLanguages || place(t) <= mine.Count || t.Index == chosen).ToList();
            return (some.Any(t => place(t) <= mine.Count) ? some : all.ToList()).OrderBy(place).ThenBy(t => t.Title.IndexOf("forz", StringComparison.OrdinalIgnoreCase) >= 0 || t.Title.IndexOf("forced", StringComparison.OrdinalIgnoreCase) >= 0).ToList();       // only the signs: after the whole one
        }

        /// <summary>One of the rows of how they look.</summary>
        private void StepStyle(SubRow row, int dir)
        {
            var s = _ctx.Services.Settings.SubtitleStyle;
            switch (row)
            {
                case SubRow.Color: s.StepColor(dir); break;
                case SubRow.Back: s.StepBack(dir); break;
                case SubRow.Size: s.StepSize(dir); break;
                case SubRow.Position: s.StepPosition(dir); break;
                default: s.Reset(); break;
            }
            _subDirty = true;
            if (_ctx.Services.SaveSettings != null) _ctx.Services.SaveSettings();
            _ctx.Nav.Invalidate();
        }

        private static bool IsStyle(SubRow row) { return row == SubRow.Color || row == SubRow.Back || row == SubRow.Size || row == SubRow.Position; }

        private void CloseSubtitles() { _subsOpen = false; _subDirty = true; _drewEmpty = false; _ctl.ShowPanel(_ctx.Now); _ctx.Nav.Invalidate(); }

        /// <summary>Runs something of the subtitles in the background and gives back its result on the interface thread, unless the film was left meanwhile.</summary>
        private void SubtitleWork<T>(Func<ISubtitleService, CancellationToken, Task<T>> work, Action<T> done)
        {
            var service = _ctx.Services.Subtitles;
            if (service == null)
            {
                _subsNote = "No hay subtítulos";
                return;
            }
            if (_subsCts != null) _subsCts.Cancel();
            var cts = _subsCts = new CancellationTokenSource();
            _subsBusy = true;
            Task.Run(async () =>
            {
                T res = default(T); string error = null;
                try { res = await work(service, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
                catch (SubtitleException ex) { error = ex.Message; }
                catch (Exception ex) { AceLog.Warn("ui", "subtitles: " + ex); error = "No se han podido pedir los subtítulos"; }
                _ctx.Nav.Post(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    _subsBusy = false; _subsNote = error ?? "";
                    if (error == null) done(res);
                    _subsFocus = Math.Min(_subsFocus, SubRows().Count - 1);
                    _ctx.Nav.Invalidate();
                });
            });
        }

        private void FindSubtitles()
        {
            var film = _pc.Film;
            var session = _pb as PlaybackSession;
            if (session != null && (film.Fingerprint == null || film.Fingerprint.Status != TaskStatus.RanToCompletion)) film.Fingerprint = session.Fingerprint;
            var request = new SubtitleRequest { Title = film.Title, Info = film.Info, FileName = film.FileName, Fingerprint = film.Fingerprint };
            _subsNote = "";
            SubtitleWork((s, ct) => s.FindAsync(request, ct), list =>
            {
                film.Found = list; _subsFirst = 0;
                if (list.Choices.Count == 0) { film.Found = null; _subsNote = "No hay subtítulos"; }
                if (_wanted != null) LoadWanted();
                var tracks = Tracks;                                         // with some already on the list, whoever is moving through it stays where they are
                if (_tab == MenuTab.Texts && _subsFocus >= 0 && (tracks == null || tracks.Texts.Count == 0)) _subsFocus = FirstToChoose(SubRows());
            });
        }

        private void LoadSubtitle(SubtitleChoice choice)
        {
            var film = _pc.Film;
            _subsNote = ""; _loading = choice;
            SubtitleWork((s, ct) => s.LoadAsync(film.Found, choice, ct), loaded =>
            {
                if (_loading != choice) return;                              // meanwhile another one was chosen, or none
                _lastText = null; film.Chosen = choice; film.Subtitle = loaded; film.SubtitleDelayMs = 0; film.InsideText = -1;
                StopListening(); _listenedAt = -1;
                if (_tab == MenuTab.Texts) _subsFocus = 0;                            // on the correction, in case it is needed
            });
        }

        /// <summary>By hand while it plays. Many times in a row it goes faster.</summary>
        private void MoveDelay(int dir)
        {
            var f = _pc.Film;
            StopListening();                                                 // whoever corrects it by hand has the last word
            _steps = _ctx.Now - _stepAt < 0.35 && dir == _stepDir ? _steps + 1 : 0; _stepAt = _ctx.Now; _stepDir = dir;
            f.SubtitleDelayMs = Math.Max(-MaxDelayMs, Math.Min(MaxDelayMs, f.SubtitleDelayMs + dir * DelayStepMs * (_steps < QuickSteps ? 1 : 4)));
            _ctx.Nav.Invalidate();
        }

        private List<KeyValuePair<SubRow, int>> SubRows()
        {
            var film = _pc.Film;
            var rows = new List<KeyValuePair<SubRow, int>>();
            Action<SubRow, int> add = (k, i) => rows.Add(new KeyValuePair<SubRow, int>(k, i));
            var tracks = Tracks;
            var items = new List<KeyValuePair<SubRow, int>>();
            Action<SubRow, IReadOnlyList<MediaTrack>, int> list = (kind, all, chosen) =>
            {
                var some = InMyLanguages(all, chosen);
                items.AddRange(some.Select(t => new KeyValuePair<SubRow, int>(kind, t.Index)));
                if (some.Count < all.Count) items.Add(new KeyValuePair<SubRow, int>(SubRow.Languages, all.Count - some.Count));
            };
            if (InLook) { foreach (var k in new[] { SubRow.Color, SubRow.Back, SubRow.Size, SubRow.Position, SubRow.Usual }) add(k, 0); return rows; }
            if (_tab == MenuTab.Sounds) { if (tracks != null) list(SubRow.Sound, tracks.Sounds, tracks.Sound); }
            else
            {
                if (film.Subtitle != null || film.InsideText >= 0)
                {
                    add(SubRow.Delay, 0);
                    if (film.Subtitle != null && CanListen) add(SubRow.Voices, 0);
                    add(SubRow.Off, 0);
                }
                add(SubRow.Look, 0);
                if (tracks != null) list(SubRow.Inside, tracks.Texts, film.InsideText);
                if (film.Found != null) items.AddRange(film.Found.Choices.Select((c, i) => new KeyValuePair<SubRow, int>(SubRow.Choice, i)));
                else if (!_subsBusy) items.Add(new KeyValuePair<SubRow, int>(SubRow.Retry, 0));
            }
            // the ones that do not fit are in other pages
            int n = items.Count, fit = Math.Max(2, SubGeom(0).Fit - rows.Count), page = n <= fit ? n : fit - 1, first = _subsFirst < n && page > 0 ? _subsFirst / page * page : 0;
            rows.AddRange(items.Skip(first).Take(page));
            if (page < n) add(SubRow.More, first + page < n ? first + page : 0);
            return rows;
        }

        private void DoSubRow(KeyValuePair<SubRow, int> row)
        {
            var film = _pc.Film;
            switch (row.Key)
            {
                case SubRow.Delay: CloseSubtitles(); break;
                case SubRow.Voices: if (!_listening) { _subsNote = ""; Listen(); } break;
                case SubRow.Off: NoSubtitle(); Remember(""); CloseSubtitles(); break;
                case SubRow.Inside:
                    {
                        ShowInside(row.Value);
                        var chosen = Tracks == null ? null : Tracks.Texts.FirstOrDefault(t => t.Index == row.Value);
                        if (chosen != null && chosen.Language.Length > 0) Remember(chosen.Language);
                        CloseSubtitles(); break;
                    }
                case SubRow.Sound:
                    {
                        string before = Heard();
                        film.Sound = row.Value;
                        if (Tracks != null) Tracks.SelectSound(row.Value);
                        if (Heard() != before) SubtitlesForTheSound();
                        CloseSubtitles(); break;
                    }
                case SubRow.Color: case SubRow.Back: case SubRow.Size: case SubRow.Position: StepStyle(row.Key, 1); break;
                case SubRow.Usual: StepStyle(row.Key, 0); break;
                case SubRow.Look: OpenLook(); break;
                case SubRow.Languages: _allLanguages = true; break;
                case SubRow.Retry: FindSubtitles(); break;
                case SubRow.More: _subsFirst = row.Value; _subsFocus = FirstToChoose(SubRows()); break;
                case SubRow.Choice: if (!_subsBusy) { Remember(film.Found.Choices[row.Value].Language); LoadSubtitle(film.Found.Choices[row.Value]); } break;
            }
            _ctx.Nav.Invalidate();
        }

        private void OnSubtitleKey(UiKey key)
        {
            var rows = SubRows();
            var row = _subsFocus >= 0 && _subsFocus < rows.Count ? (KeyValuePair<SubRow, int>?)rows[_subsFocus] : null;
            switch (key)
            {
                case UiKey.Back: if (InLook) CloseLook(); else CloseSubtitles(); return;
                case UiKey.Up: _subsFocus = Math.Max(Tabs.Count > 0 ? -1 : 0, _subsFocus - 1); break;                    // -1 = the tabs, or the title that goes back
                case UiKey.Down: _subsFocus = Math.Max(0, Math.Min(rows.Count - 1, _subsFocus + 1)); break;
                case UiKey.Left: case UiKey.Right:
                    {
                        int dir = key == UiKey.Left ? -1 : 1;
                        var tabs = Tabs;
                        if (_subsFocus < 0 && InLook) { if (dir < 0) CloseLook(); }
                        else if (_subsFocus < 0) ShowTab(tabs[Math.Max(0, Math.Min(tabs.Count - 1, tabs.IndexOf(_tab) + dir))]);
                        else if (row.HasValue && row.Value.Key == SubRow.Delay) MoveDelay(dir);
                        else if (row.HasValue && IsStyle(row.Value.Key)) StepStyle(row.Value.Key, dir);
                        break;
                    }
                case UiKey.Ok: if (row.HasValue) DoSubRow(row.Value); else if (InLook) CloseLook(); break;
                case UiKey.PlayPause: case UiKey.Play: case UiKey.Pause: Perform(_ctl.OnKey(key, _ctx.Now)); break;
            }
            _ctx.Nav.Invalidate();
        }

        // ---------------------------------------------------------------- the menu's layout
        private struct SGeo { public SKRect Box; public float RowsY, RowH, Pad, Title, Size, Small, Radius; public int Fit, Columns; }

        /// <summary>Only what went wrong is told: how the subtitles were put in their place is not the business of whoever watches.</summary>
        private bool HasNote { get { return _subsNote.Length > 0 && _tab == MenuTab.Texts; } }

        /// <summary>Over the picture: the size of the text and what it leaves below, as the drawing has them.</summary>
        private float OverSize { get { return Compact ? 24 : 46; } }
        private float OverMargin { get { return Compact ? 24 : 64; } }

        /// <summary>
        /// With so many rows (0 = as many as fit). Over the picture it is at the top, and it ends above two lines of subtitles: they stay where they are, with their whole width, while something is
        /// chosen. Where that leaves few rows (a phone on its side) they go in two columns.
        /// </summary>
        private SGeo SubGeom(int rows)
        {
            var g = new SGeo { Columns = 1 };
            float head, bottom, w;
            if (!Compact) { g.RowH = 76; g.Pad = 28; g.Title = 30; g.Size = 22; g.Small = 17; g.Radius = 36; head = HasNote ? 116 : 90; w = 760; }
            else { g.RowH = 48; g.Pad = 16; g.Title = 18; g.Size = 15; g.Small = 12; g.Radius = 24; head = HasNote ? 68 : 54; w = Math.Min(_ctx.CW - 24, PageLayout ? 600 : 460); }
            if (PageLayout)
            {
                g.Box = new SKRect((_ctx.CW - w) / 2, _ctx.Style.VideoHeight + 8, (_ctx.CW + w) / 2, 0);        // under the picture
                bottom = _ctx.CH - 12;
            }
            else
            {
                float height = Compact ? _ctx.CH : Tokens.H, top = Compact ? 12 : 48, edge = Compact ? _ctx.CW - 12 : Tokens.W - Hud;
                var style = _ctx.Services.Settings.SubtitleStyle;
                bottom = height - OverMargin - Math.Max(0, style.Position) * PositionStep * height - 2 * LineHeight * OverSize * style.Size / 100f - (Compact ? 8 : 16);
                if (bottom - top - head - g.Pad < 6 * g.RowH && Compact) { g.Columns = 2; w = Math.Min(_ctx.CW - 24, 740); edge = (_ctx.CW + w) / 2; }
                g.Box = new SKRect(edge - w, top, edge, 0);
            }
            int lines = Math.Max(PageLayout ? 1 : 3, (int)Math.Floor((bottom - g.Box.Top - head - g.Pad / 2) / g.RowH));
            g.Fit = Math.Min(10, lines * g.Columns);
            g.Box.Bottom = g.Box.Top + head + ((rows > 0 ? rows : g.Fit) + g.Columns - 1) / g.Columns * g.RowH + g.Pad / 2;
            if (rows > 0 && PageLayout) { var under = Cg(); g.Box.Bottom = Math.Min(bottom, Math.Max(g.Box.Bottom, Math.Max(under.ActCast.Bottom, under.ActFull.Bottom) + 8)); }       // it covers the buttons under it, not half of them
            g.RowsY = g.Box.Top + head;
            return g;
        }

        private static SKRect SubRowRect(SGeo g, int i)
        {
            float gap = g.Pad, w = (g.Box.Width - g.Pad - (g.Columns - 1) * gap) / g.Columns, x = g.Box.Left + g.Pad / 2 + i % g.Columns * (w + gap), y = g.RowsY + i / g.Columns * g.RowH;
            return new SKRect(x, y + 2, x + w, y + g.RowH - 2);
        }

        /// <summary>The two buttons of a row, at its end, with room for a value between them.</summary>
        private void StepButtons(SGeo g, int row, float value, out SKRect less, out SKRect more)
        {
            var r = SubRowRect(g, row);
            float side = g.RowH - 8, y = r.Top + 2;
            value = Math.Min(value, r.Width - 2 * side - g.Size * 5.4f);
            more = new SKRect(r.Right - side, y, r.Right, y + side);
            less = new SKRect(more.Left - value - side, y, more.Left - value, y + side);
        }

        private float DelayWidth { get { return Compact ? 84 : 130; } }
        private float StyleWidth { get { return Compact ? 128 : 250; } }

        private void CollectSubtitleTargets(List<TouchTarget> into)
        {
            var rows = SubRows();
            var g = SubGeom(Math.Max(1, rows.Count));
            into.Add(new TouchTarget { Id = "subs:close", Rect = Canvas, Press = false, Tap = CloseSubtitles });
            into.Add(new TouchTarget { Id = "subs:box", Rect = g.Box, Layer = 1, Press = false, Tap = () => { } });
            var tabs = Tabs;
            for (int i = 0; i < tabs.Count; i++) { var tab = tabs[i]; var at = TabRect(g, i); into.Add(new TouchTarget { Id = "subs:" + tab.ToString().ToLowerInvariant(), Rect = at, Radius = at.Height / 2, Layer = 2, Tap = () => { if (tab == MenuTab.Style) CloseLook(); else ShowTab(tab); } }); }
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i]; int idx = i;
                if (row.Key == SubRow.Delay)
                {
                    SKRect less, more; StepButtons(g, i, DelayWidth, out less, out more);
                    into.Add(new TouchTarget { Id = "subs:minus", Rect = less, Radius = less.Height / 2, Layer = 2, Tap = () => MoveDelay(-1) });
                    into.Add(new TouchTarget { Id = "subs:plus", Rect = more, Radius = more.Height / 2, Layer = 2, Tap = () => MoveDelay(1) });
                }
                else if (IsStyle(row.Key))
                {
                    SKRect less, more; StepButtons(g, i, StyleWidth, out less, out more);
                    into.Add(new TouchTarget { Id = "subs:" + RowId(row) + ":minus", Rect = less, Radius = less.Height / 2, Layer = 2, Tap = () => { _subsFocus = idx; StepStyle(row.Key, -1); } });
                    into.Add(new TouchTarget { Id = "subs:" + RowId(row) + ":plus", Rect = more, Radius = more.Height / 2, Layer = 2, Tap = () => { _subsFocus = idx; StepStyle(row.Key, 1); } });
                }
                else into.Add(new TouchTarget { Id = "subs:" + RowId(row), Rect = SubRowRect(g, i), Radius = 16, Layer = 2, Tap = () => { _subsFocus = idx; DoSubRow(row); } });
            }
        }

        private static string RowId(KeyValuePair<SubRow, int> row)
        {
            string n = row.Value.ToString(CultureInfo.InvariantCulture);
            switch (row.Key) { case SubRow.Choice: return n; case SubRow.Inside: return "inside" + n; case SubRow.Sound: return "sound" + n; default: return row.Key.ToString().ToLowerInvariant(); }
        }

        private static string LanguageName(string code)
        {
            switch (code.Split('-')[0])
            {
                case "": return "";
                case "ru": return "Ruso"; case "ja": return "Japonés"; case "zh": return "Chino"; case "ko": return "Coreano"; case "ar": return "Árabe"; case "nl": return "Neerlandés"; case "pl": return "Polaco";
                case "sv": return "Sueco"; case "da": return "Danés"; case "no": case "nb": return "Noruego"; case "fi": return "Finés"; case "tr": return "Turco"; case "el": return "Griego"; case "he": return "Hebreo";
                case "hi": return "Hindi"; case "cs": return "Checo"; case "hu": return "Húngaro"; case "ro": return "Rumano"; case "uk": return "Ucraniano"; case "vi": return "Vietnamita"; case "th": return "Tailandés";
                case "es": case "ea": case "sp": return "Español";
                case "en": return "Inglés"; case "fr": return "Francés"; case "de": return "Alemán"; case "it": return "Italiano"; case "pt": return "Portugués";
                case "ca": return "Catalán"; case "gl": return "Gallego"; case "eu": return "Euskera";
                default: return code.ToUpperInvariant();
            }
        }

        private static string FormatDelay(long ms) { return (ms > 0 ? "+" : ms < 0 ? "−" : "") + (Math.Abs(ms) / 1000.0).ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',') + " s"; }

        private void DrawSubtitleMenu(SKCanvas c, double now)
        {
            var gx = _ctx.Gx;
            var rows = SubRows();
            var g = SubGeom(Math.Max(1, rows.Count));
            var film = _pc.Film;
            float x = g.Box.Left + g.Pad, right = g.Box.Right - g.Pad;
            gx.FillRR(c, g.Box, g.Radius, Tokens.C(12, 13, 24, PageLayout ? 1f : 0.94f));
            gx.StrokeRR(c, g.Box, g.Radius, 1, Tokens.White(0.14f));
            float th = g.Title * 1.4f, ty = g.Box.Top + g.Pad * 0.8f, nh = g.Small * 1.5f;
            var tabs = Tabs;
            if (tabs.Count == 0) gx.DrawText(c, "Subtítulos", x, gx.Baseline(ty, th, g.Title, 800), g.Title, 800, Tokens.Text);
            for (int i = 0; i < tabs.Count; i++)
            {
                var t = TabRect(g, i); bool on = _tab == tabs[i];
                if (InLook)
                {
                    if (!_quiet && _subsFocus < 0) { gx.FillRR(c, t, t.Height / 2, Tokens.White(0.14f)); _ctx.Fx.FluidRing(c, t, t.Height / 2, 1, now); }
                    gx.DrawIcon(c, Icons.Back, t.Left + g.Title * 0.6f, t.MidY, g.Title * 1.1f, Tokens.Text, 2.4f);
                    gx.DrawText(c, "Aspecto", t.Left + g.Title * 1.3f, gx.Baseline(t.Top, t.Height, g.Title, 800), g.Title, 800, Tokens.Text);
                    break;
                }
                if (on) gx.FillRR(c, t, t.Height / 2, Tokens.White(0.14f));
                if (on && !_quiet && _subsFocus < 0) _ctx.Fx.FluidRing(c, t, t.Height / 2, 1, now);
                gx.DrawTextAligned(c, TabName(tabs[i]), (t.Left + t.Right) / 2, gx.Baseline(t.Top, t.Height, g.Size, 800), g.Size, 800, on ? Tokens.Text : Tokens.TextA(0.6f), 0.5f);
            }
            if (HasNote) gx.DrawText(c, gx.Ellipsize(_subsNote, g.Small, 600, right - x), x, gx.Baseline(ty + th, nh, g.Small, 600), g.Small, 600, Tokens.TextA(0.62f));
            if (_subsBusy && _tab == MenuTab.Texts) _ctx.Fx.Spinner(c, right - g.Title / 2, ty + th / 2, g.Title * 0.8f, now, Tokens.Accent2);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = SubRowRect(g, i);
                var row = rows[i];
                bool focus = !_quiet && i == _subsFocus;
                if (focus) { gx.FillRR(c, r, 16, Tokens.White(0.10f)); _ctx.Fx.FluidRing(c, r, 16, 1, now); }
                float tx = r.Left + g.Pad / 2;
                switch (row.Key)
                {
                    case SubRow.Delay:
                        SKRect less, more; StepButtons(g, i, DelayWidth, out less, out more);
                        gx.DrawText(c, "Retraso", tx, gx.Baseline(r.Top, r.Height, g.Size, 700), g.Size, 700, Tokens.Text);
                        DrawDelayButton(c, less, "−", g.Size); DrawDelayButton(c, more, "+", g.Size);
                        gx.DrawTextAligned(c, FormatDelay(film.SubtitleDelayMs), (less.Right + more.Left) / 2, gx.Baseline(r.Top, r.Height, g.Size, 700), g.Size, 700, Tokens.Text, 0.5f);
                        break;
                    case SubRow.Color: case SubRow.Back: case SubRow.Size: case SubRow.Position: DrawStyleRow(c, g, r, tx, row.Key, i); break;
                    case SubRow.Look:
                        gx.DrawText(c, "Aspecto", tx, gx.Baseline(r.Top, r.Height, g.Size, 700), g.Size, 700, Tokens.Text);
                        gx.DrawIcon(c, Icons.Chevron, r.Right - (g.RowH - 8) / 2, r.MidY, g.Size * 1.1f, Tokens.TextA(0.7f), 2.4f);
                        break;
                    case SubRow.Usual: gx.DrawText(c, "Por defecto", tx, gx.Baseline(r.Top, r.Height, g.Size, 700), g.Size, 700, _ctx.Services.Settings.SubtitleStyle.IsUsual ? Tokens.TextA(0.45f) : Tokens.Text); break;
                    case SubRow.Voices: gx.DrawText(c, "Sincronizar", tx, gx.Baseline(r.Top, r.Height, g.Size, 700), g.Size, 700, _listening ? Tokens.TextA(0.45f) : Tokens.Text); break;
                    case SubRow.Languages: gx.DrawText(c, "Otros idiomas (" + row.Value.ToString(CultureInfo.InvariantCulture) + ")", tx, gx.Baseline(r.Top, r.Height, g.Size, 700), g.Size, 700, Tokens.Accent2); break;
                    case SubRow.Sound: DrawTrack(c, g, r, tx, Tracks == null ? null : Tracks.Sounds.FirstOrDefault(t => t.Index == row.Value), Tracks != null && Tracks.Sound == row.Value, false); break;
                    case SubRow.Inside: DrawTrack(c, g, r, tx, Tracks == null ? null : Tracks.Texts.FirstOrDefault(t => t.Index == row.Value), film.InsideText == row.Value, true); break;
                    case SubRow.Off: gx.DrawText(c, "Quitar los subtítulos", tx, gx.Baseline(r.Top, r.Height, g.Size, 700), g.Size, 700, Tokens.Text); break;
                    case SubRow.More: gx.DrawText(c, "Ver más", tx, gx.Baseline(r.Top, r.Height, g.Size, 700), g.Size, 700, Tokens.Accent2); break;
                    case SubRow.Retry: gx.DrawText(c, Tracks != null && Tracks.Texts.Count > 0 ? "Buscar más en OpenSubtitles" : "Buscar otra vez", tx, gx.Baseline(r.Top, r.Height, g.Size, 700), g.Size, 700, Tokens.Text); break;
                    case SubRow.Choice: DrawChoice(c, g, r, tx, film.Found.Choices[row.Value], film.Found.Choices[row.Value] == film.Chosen); break;
                }
            }
        }

        private static string TabName(MenuTab t) { return t == MenuTab.Sounds ? "Audio" : "Subtítulos"; }

        /// <summary>The tabs, side by side where the title goes; or the title itself, that goes back.</summary>
        private SKRect TabRect(SGeo g, int i)
        {
            float h = g.Title * 1.5f, y = g.Box.Top + g.Pad * 0.7f, pad = g.Size * 0.9f, x = g.Box.Left + g.Pad - pad * 0.4f;
            var tabs = Tabs;
            if (InLook) return new SKRect(x, y, x + g.Title * 1.3f + _ctx.Gx.MeasureText("Aspecto", g.Title, 800) + pad, y + h);
            Func<int, float> width = n => _ctx.Gx.MeasureText(TabName(tabs[n]), g.Size, 800) + 2 * pad;
            for (int n = 0; n < i; n++) x += width(n) + 6;
            return new SKRect(x, y, x + width(i), y + h);
        }

        /// <summary>What it is, and between its two buttons how it is now.</summary>
        private void DrawStyleRow(SKCanvas c, SGeo g, SKRect r, float x, SubRow row, int i)
        {
            var gx = _ctx.Gx;
            var s = _ctx.Services.Settings.SubtitleStyle;
            SKRect less, more; StepButtons(g, i, StyleWidth, out less, out more);
            string name = row == SubRow.Color ? "Color" : row == SubRow.Back ? "Fondo" : row == SubRow.Size ? "Tamaño" : "Posición";
            string value = row == SubRow.Color ? SubtitleLook.Name(s.Color) : row == SubRow.Back ? SubtitleLook.Name(s.Back) : row == SubRow.Size ? SubtitleLook.SizeName(s.Size) : SubtitleLook.PositionName(s.Position);
            gx.DrawText(c, name, x, gx.Baseline(r.Top, r.Height, g.Size, 700), g.Size, 700, Tokens.Text);
            if (row == SubRow.Size) { DrawDelayButton(c, less, "−", g.Size); DrawDelayButton(c, more, "+", g.Size); }
            else { DrawArrowButton(c, less, row == SubRow.Position ? 90 : 180, g.Size); DrawArrowButton(c, more, row == SubRow.Position ? -90 : 0, g.Size); }
            float mid = (less.Right + more.Left) / 2, midY = (r.Top + r.Bottom) / 2, dot = g.Size * 0.42f, gap = g.Size * 0.5f, w = gx.MeasureText(value, g.Size, 700);
            if (row == SubRow.Color || row == SubRow.Back)
            {
                float dx = mid - (2 * dot + gap + w) / 2 + dot;
                if (row == SubRow.Color) gx.FillCircle(c, dx, midY, dot, SubtitleLook.Text(s.Color));
                else if (s.Back != SubtitleBack.None) gx.FillCircle(c, dx, midY, dot, SubtitleLook.Back(s.Back));
                gx.StrokeCircle(c, dx, midY, dot, 1.4f, Tokens.White(0.55f));                       // black, and no background, are seen by their edge
                mid = dx + dot + gap + w / 2;
            }
            gx.DrawTextAligned(c, value, mid, gx.Baseline(r.Top, r.Height, g.Size, 700), g.Size, 700, Tokens.Text, 0.5f);
        }

        /// <param name="turn">0 = to the right; clockwise.</param>
        private void DrawArrowButton(SKCanvas c, SKRect r, float turn, float size)
        {
            _ctx.Gx.FillRR(c, r, r.Height / 2, Tokens.White(0.10f));
            c.Save();
            c.RotateDegrees(turn, r.MidX, r.MidY);
            _ctx.Gx.DrawIcon(c, Icons.Chevron, r.MidX, r.MidY, size * 1.1f, Tokens.Text, 2.4f);
            c.Restore();
        }

        /// <summary>A sound or a subtitle of the file: its language, and below what whoever made it says of it.</summary>
        private void DrawTrack(SKCanvas c, SGeo g, SKRect r, float x, MediaTrack t, bool chosen, bool text)
        {
            if (t == null) return;
            var gx = _ctx.Gx;
            string name = LanguageName(t.Language), extra = text || t.Channels == 0 ? "" : " · " + (t.Channels == 1 ? "mono" : t.Channels == 2 ? "estéreo" : t.Channels == 6 ? "5.1" : t.Channels == 8 ? "7.1" : t.Channels + " canales");
            string below = t.Title;
            if (name.Length == 0) { name = below.Length > 0 ? below : "Pista " + (t.Index + 1); below = ""; }
            float right = r.Right - g.Pad / 2, lh = g.Size * 1.3f, sh = below.Length > 0 ? g.Small * 1.35f : 0, top = r.Top + (r.Height - lh - sh) / 2;
            name = gx.Ellipsize(name, g.Size, 700, right - x);
            gx.DrawText(c, name, x, gx.Baseline(top, lh, g.Size, 700), g.Size, 700, chosen ? Tokens.Accent : Tokens.Text);
            float nw = gx.MeasureText(name, g.Size, 700);
            gx.DrawText(c, gx.Ellipsize(extra, g.Small, 600, right - x - nw), x + nw, gx.Baseline(top, lh, g.Small, 600), g.Small, 600, Tokens.TextA(0.60f));
            if (below.Length > 0) gx.DrawText(c, gx.Ellipsize(below, g.Small, 500, right - x), x, gx.Baseline(top + lh, sh, g.Small, 500), g.Small, 500, Tokens.TextA(0.55f));
        }

        private void DrawDelayButton(SKCanvas c, SKRect r, string sign, float size)
        {
            _ctx.Gx.FillRR(c, r, r.Height / 2, Tokens.White(0.10f));
            _ctx.Gx.DrawTextAligned(c, sign, (r.Left + r.Right) / 2, _ctx.Gx.Baseline(r.Top, r.Height, size * 1.2f, 700), size * 1.2f, 700, Tokens.Text, 0.5f);
        }

        private void DrawChoice(SKCanvas c, SGeo g, SKRect r, float x, SubtitleChoice s, bool chosen)
        {
            var gx = _ctx.Gx;
            string name = LanguageName(s.Language), extra = (s.HearingImpaired ? " · para sordos" : "") + (s.Machine ? " · traducción automática" : "");
            float lh = g.Size * 1.3f, sh = g.Small * 1.35f, top = r.Top + (r.Height - lh - sh) / 2, right = r.Right - g.Pad / 2;
            gx.DrawText(c, name, x, gx.Baseline(top, lh, g.Size, 700), g.Size, 700, chosen ? Tokens.Accent : Tokens.Text);
            float nw = gx.MeasureText(name, g.Size, 700);
            gx.DrawText(c, gx.Ellipsize(extra, g.Small, 600, right - x - nw), x + nw, gx.Baseline(top, lh, g.Small, 600), g.Small, 600, Tokens.TextA(0.60f));
            gx.DrawText(c, gx.Ellipsize(s.Release, g.Small, 500, right - x), x, gx.Baseline(top + lh, sh, g.Small, 500), g.Small, 500, Tokens.TextA(0.55f));
        }
    }
}
