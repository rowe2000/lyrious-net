using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// A song's lyrics in large type, scrollable, with its key, tempo and beat. The pencil button
	/// switches to editing the song in place (name, key, tempo, beat and lyrics); Save (✓) and
	/// Cancel (✕) then take its place beside the title: Save stores the song, Cancel drops the
	/// changes. This editor is the only one for a song: Edit in the songbook and a new song open
	/// this view with it showing (<see cref="EditorOnly"/>).
	/// Tapping the lyrics once asks for focus mode on or off (<see cref="FocusModeToggled"/>: off when
	/// it's on, on only while the lyrics scroll by themselves); in
	/// focus mode only the song's name, key, tempo, beat and lyrics are shown. The lyrics can also
	/// scroll by themselves (<see cref="SetAutoScroll"/>), at <see cref="ScrollSpeed"/>.
	/// </summary>
	public sealed partial class LyricScrollView : UserControl
	{
		// A pencil: the body, its tip, and the line where the tip meets the body.
		private static string EditIcon => AppIcons.Load("edit");
		private static string CancelIcon => AppIcons.Load("close");
		// A grid of three columns: the chord grid.
		private static string ChordGridIcon => AppIcons.Load("chord-grid");
		// The transpose button's icon: a sharp (x 5–11) and a flat (x 15–19) a couple of pixels apart, as tall
		// as the grid icon and as wide as it's tall (with the round line ends, 4–20 both ways).
		private static string TransposeIcon => AppIcons.Load("transpose");

		/// <summary>The most the server stores for a song's name and lyrics.</summary>
		private const int MaxNameLength = 100;
		private const int MaxLyricsLength = 5000;
		// As the API keeps it.
		private const int MaxMediaLinkLength = 500;

		private static readonly string[] Keys =
		[
			"C", "C#", "Db", "D", "D#", "Eb", "E", "F", "F#", "Gb", "G", "G#", "Ab", "A", "A#", "Bb", "B",
			"Cm", "C#m", "Dm", "D#m", "Ebm", "Em", "Fm", "F#m", "Gm", "G#m", "Am", "A#m", "Bbm", "Bm",
		];

		private static readonly string[] Beats = ["4/4", "3/4", "2/4", "6/8", "12/8", "5/4", "7/8"];

		private const string NoKey = "(no key)";
		private const string NoOriginalKey = "(not set)";

		/// <summary>The title of a song that has no name yet.</summary>
		private static string NewSongTitle => L.T("New song");

		private readonly ContentControl body = new();
		private readonly Button editButton;
		private readonly Button chordGridButton;
		// Beside the pencil: the song's media links (see MediaButtons); a change to them is saved at once.
		private readonly StackPanel mediaButtons;
		private readonly Action showMediaLink;
		private readonly Func<IStorageFile, Task> addSoundBesidePencil;
		private readonly Func<string, Task> addLinkBesidePencil;
		// The media button and the pencil, shown at the right of the title while not editing.
		private readonly StackPanel lyricsActions;
		// At the right of the title: the media buttons, the chord grid and the pencil, or while editing
		// the media buttons, Save and Cancel. All are icon buttons of the same size, as many either way,
		// so the title doesn't move or rewrap when editing starts or stops. At least room for three
		// (40 = a 24-pixel icon plus 8 padding on each side, 4 apart); more media links take more.
		// The time now (hours and minutes, as the device writes them), at the right of the toolbar.
		private readonly TextBlock clock = new()
		{
			FontSize = 20,
			FontWeight = FontWeight.SemiBold,
			Opacity = 0.85,
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(0, 0, 4, 0),
		};
		private readonly DispatcherTimer clockTimer = new() { Interval = TimeSpan.FromSeconds(5) };

		private void ShowTime() => clock.Text = DateTime.Now.ToString("t", System.Globalization.CultureInfo.CurrentCulture);

		/// <summary>
		/// The clock shows but on an iPhone held upright, where the toolbar has no room to spare (and
		/// the phone shows the time itself); turned sideways, it shows again. Never without the toolbar
		/// (see <see cref="WithoutToolbar"/>).
		/// </summary>
		private void ShowClockIfRoom() => clock.IsVisible = !WithoutToolbar && !(App.IsIPhone && Bounds.Height > Bounds.Width);

		private readonly ContentControl titleActions = new()
		{
			MinWidth = 128,
			Height = 40,
			VerticalAlignment = VerticalAlignment.Center,
			HorizontalContentAlignment = HorizontalAlignment.Right,
		};
		// While editing: the name and details as text that turns into inputs when clicked, shown in
		// the place of the page's title.
		private Control? editHeader;
		private readonly Func<SongDetails, Task<SongDetails>> saveSong;
		private readonly DispatcherTimer scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
		private readonly System.Diagnostics.Stopwatch scrollClock = new();
		private ScrollViewer? scroller;

		// Scrolling by itself (without time tags): the exact position, null until it starts (or after the
		// lyrics were put at the top), and the offset last shown (on a whole pixel), to notice a scroll by hand.
		private double? scrollPosition;
		private double shownScrollOffset;

		// Timed scrolling: the lyrics' time tags, and from them a timeline of (seconds, content y)
		// that should be at the middle of the view at that time. Rebuilt when the layout changes.
		private IReadOnlyList<TimeMarker> markers = [];
		private Control? lyricsContent;
		private List<(double Seconds, double Y)>? timeline;
		private Size timelineFor;
		private double playbackStart;
		// Where the last step of timed playing put the lyrics, and on which timeline: an offset that's
		// somewhere else at the next step was scrolled by hand.
		private List<(double Seconds, double Y)>? timedPoints;
		private double timedOffset;

		// While timed lyrics play, the lines outside the current part (from the last time tag passed to
		// the next) are a little dimmer. The lyrics' lines (a chorus's lines one by one), and where each
		// part starts: (seconds, first line), in time order.
		private const double DimmedOpacity = 0.7;

		/// <summary>The toolbar's height (its 40-high buttons) and a little more: where the lyrics' top is at the start.</summary>
		private const double ToolbarRoom = 44;

		// The room above the lyrics: while they play, half the view's height, so their first line can be
		// scrolled to the middle of the view; else the toolbar's (see UpdateOverscroll). Scroll offsets
		// count it; the lyrics' own positions (content y, as the timeline and line tops are measured) don't.
		private double overscroll;

		// The room below the lyrics: while they play, half the view's height, so their last line can be
		// scrolled to the middle of the view; else none.
		private double overscrollBottom;

		// Whether the lyrics have been put at their start once they were first laid out (and show).
		private bool positioned;

		// Where the song was when the editor opened (its time, for timed lyrics; how far down the lyrics), to be
		// there again once the edited lyrics show (see PlaceAfterEdit); null when not coming from the editor.
		private (double? Seconds, double? Share)? editPlace;

		/// <summary>Where the lyrics start: their top just below the toolbar (scrolled up from there, the room above them shows).</summary>
		private double StartOffset => Math.Max(0, overscroll - RoomForToolbar);

		/// <summary>The room the toolbar takes above the lyrics: none without it (see <see cref="WithoutToolbar"/>).</summary>
		private double RoomForToolbar => WithoutToolbar ? 0 : ToolbarRoom;

		/// <summary>The scroll offset that puts the lyrics' content y in the middle of the view.</summary>
		private double OffsetCentering(double contentY) => contentY + overscroll - (scroller?.Viewport.Height ?? 0) / 2;

		/// <summary>The lyrics' content y in the middle of the view at a scroll offset.</summary>
		private double CenterAt(double offset) => offset - overscroll + (scroller?.Viewport.Height ?? 0) / 2;

		/// <summary>
		/// The room above and below the lyrics: while they play (<paramref name="playing"/>, else whether
		/// they scroll by themselves now), half the view's height each, so they can over-scroll until their
		/// first and last lines are in the middle of the view; else only the toolbar's room above them, so
		/// they don't scroll past their ends by hand. What's shown stays where it is (as far as it can).
		/// The first time, the lyrics go to their start (just below the toolbar).
		/// </summary>
		private void UpdateOverscroll(bool? playing = null)
		{
			if (scroller == null || zoomHost == null || scroller.Viewport.Height <= 0)
			{
				return;
			}

			var half = Math.Round(scroller.Viewport.Height / 2);
			var over = playing ?? scrollTimer.IsEnabled;
			var top = over ? half : Math.Min(RoomForToolbar, half);
			var bottom = over ? half : 0;
			if (positioned && Math.Abs(top - overscroll) < 1 && Math.Abs(bottom - overscrollBottom) < 1)
			{
				return;
			}

			var first = !positioned;
			positioned = true;
			var shift = top - overscroll;
			overscroll = top;
			overscrollBottom = bottom;
			zoomHost.Margin = new Thickness(0, top, 0, bottom);
			scroller.UpdateLayout();
			scroller.Offset = new Vector(scroller.Offset.X, Math.Clamp(first ? StartOffset : scroller.Offset.Y + shift, 0, MaxOffset(scroller)));
			timeline = null; // Its start depends on the view's height.
			if (first)
			{
				PlaceAfterEdit();
			}
			// Now at their start: they show (hidden until here, so they don't show at the top first and then jump).
			zoomHost.Opacity = 1;
		}
		/// <summary>
		/// The edited lyrics shown (saved or not): at the song's place, not their top. Timed lyrics at the song's
		/// time (where its sound file is, if one plays), the others as far down as they were.
		/// </summary>
		private void PlaceAfterEdit()
		{
			if (editPlace is not { } place)
			{
				return;
			}

			editPlace = null;
			var seconds = SongSoundSeconds ?? place.Seconds;
			if (IsTimed && seconds is { } at)
			{
				GoToPlayPosition(at);
			}
			else if (!IsTimed && place.Share is { } share)
			{
				GoToPlayPosition(share);
			}
		}

		/// <summary>How far down the lyrics the line under the toolbar is (0 at the start, 1 at the end); null before they're laid out.</summary>
		private double? ShareDown()
		{
			if (scroller is not { } viewer || viewer.Extent.Height <= 0)
			{
				return null;
			}

			var height = viewer.Extent.Height - overscroll - overscrollBottom;
			return height > 0 ? Math.Clamp((viewer.Offset.Y - StartOffset) / height, 0, 1) : 0;
		}

		private List<Control> lines = [];
		private List<double> lineOpacities = [];
		private List<(double Seconds, int Line)> parts = [];
		private int currentPart = -1;

		// Timed lyrics with a tempo: each row's bar, in a narrow column just left of the lyrics.
		private const double BarColumnWidth = 32;
		private const double LyricLineHeight = 36;
		private Canvas? barColumn;
		private bool barsPending;
		private List<(double Top, int Bar)> shownBars = [];

		// Pinch zoom (or Ctrl/⌘ + mouse wheel): the lyrics are laid out at 1/zoom of the width and
		// drawn zoomed, so bigger text rewraps to fit. Positions found in the lyrics (time tags, line
		// tops) are unzoomed; they're multiplied by the zoom where they meet the scroll offset.
		private const double MinZoom = 0.5;
		private const double MaxZoom = 3;
		private double zoom = LyricsZoom;
		private double timelineZoom;
		private LayoutTransformControl? zoomHost;
		private bool pinching;
		private double pinchStartZoom = 1;
		private double? pendingZoom;
		private double pendingZoomAnchor;

		/// <summary>
		/// Whether lyrics with chords show as a chord grid (chords only, in equal columns by bar) instead
		/// of chords over the words; remembered on this device for every song.
		/// </summary>
		public static bool ChordGrid
		{
			get => App.Settings.Get(SettingKeys.ChordGrid) == "true";
			private set => App.Settings.Set(SettingKeys.ChordGrid, value ? "true" : null);
		}

		/// <summary>The lyrics' zoom, remembered between songs and app starts; 1 is normal size.</summary>
		public static double LyricsZoom
		{
			get => double.TryParse(App.Settings.Get(SettingKeys.LyricsZoom), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)
				? Math.Clamp(value, MinZoom, MaxZoom)
				: 1;
			private set => App.Settings.Set(SettingKeys.LyricsZoom, Math.Abs(value - 1) < 0.001 ? null : value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
		}

		/// <summary>
		/// Whether the song's time tags set the scrolling (instead of <see cref="ScrollSpeed"/>): each
		/// tagged place reaches the middle of the view at its time.
		/// </summary>
		public bool IsTimed => markers.Count > 0;

		/// <summary>How fast the lyrics scroll by themselves, in pixels per second (when not <see cref="IsTimed"/>).</summary>
		public double ScrollSpeed { get; set; } = 12;

		/// <summary>The song shown.</summary>
		public Guid SongId => song.Id;

		/// <summary>Whether the editor is open (so the page shouldn't be replaced under the user).</summary>
		public bool IsEditing => titleActions.Content != lyricsActions || waveformShown;

		// Whether the waveform view shows in the view's place (see OpenWaveform).
		private bool waveformShown;

		// Whether focus mode is on (see SetFocusMode): a tap then leaves it, rather than going to a line.
		private bool inFocusMode;

		/// <summary>
		/// Shows the sound file's waveform in the view's place (see <see cref="WaveformView"/>), to set where
		/// the song starts and stops in it and its tempo; saved to the song (the sound's link, its tempo),
		/// then the lyrics again. Also while it plays: it plays on, its playhead shown there. Playing or
		/// stopping it there isn't told until it closes (the lyrics and the band then follow).
		/// </summary>
		private void OpenWaveform(SoundFile sound, string link)
		{
			if (App.SoundStore is not { } sounds || waveformShown)
			{
				return;
			}

			var shown = Content;
			var view = new WaveformView(sound, sounds, song.Tempo, ChordPro.BeatsPerBar(song.Beat), TitleOf(song))
			{
				// Between the drawers' columns, as the other pages (the lyrics use the whole width).
				Margin = HomeView.PageMargin,
			};
			view.SaveRequested = async (changed, tempo) =>
			{
				var links = MediaLinks.Join(MediaLinks.Split(song.MediaLink).Select(other => other == link ? MediaLinks.SoundLink(changed, MaxMediaLinkLength) : other));
				song = await saveSong(song with { MediaLink = links, Tempo = (float)Math.Round(tempo, 2) });
				SongSaved?.Invoke(song);
			};
			view.Closed += () =>
			{
				waveformShown = false;
				Content = shown;
				ShowSongHeader();
				ShowLyrics();
				showMediaLink();
				// Started or stopped there: the scrolling (and the band) catch up now.
				TellSoundPlaying();
			};
			waveformShown = true;
			Content = view;
		}

		/// <summary>
		/// Whether the song is playing: the lyrics scrolling by themselves, or the play going on while they
		/// can't scroll (see <see cref="KeepPlaying"/>).
		/// </summary>
		public bool IsAutoScrolling => scrollTimer.IsEnabled || heldPlay != null;

		/// <summary>
		/// While playing, the play goes on also through the editor (e.g. opened to find the song's lyrics online
		/// and save them), and the song's sound file when only it plays: when the lyrics show again, they go on
		/// from where the song is by then (by its time). Ends then, or when the play is stopped. (Leaving the
		/// lyrics for another page while they scroll always lets the play go on.)
		/// </summary>
		public bool KeepPlaying { get; set; }

		// The play going on while the lyrics can't scroll (see KeepPlaying): where the song was then (seconds), and the clock since.
		private (double Seconds, System.Diagnostics.Stopwatch Clock)? heldPlay;

		// Where the song is (seconds) when the lyrics go on after a held play: put in place at the first step, once they're laid out.
		private double? resumeAt;

		// Where in the song (seconds) the clock of lyrics without time tags started: 0 when played from the start.
		private double untimedStart;

		/// <summary>
		/// Shows the song as another member changed it (e.g. lyrics added while the band plays): playing, the
		/// lyrics go on from where the song is (by its time), so they stay in step with the band. Not while
		/// the editor is open (what's typed there stays), nor when nothing shown changed.
		/// </summary>
		public void ShowChangedSong(SongDetails changed)
		{
			if (changed.Id != song.Id || changed == song || IsEditing || heldPlay != null)
			{
				return;
			}

			var playing = scrollTimer.IsEnabled;
			var seconds = SongSeconds;
			song = changed;
			ShowSongHeader();
			ShowLyrics();
			if (playing && seconds is { } at)
			{
				// The song's clock goes on as it was, whether the lyrics are timed now or not.
				playbackStart = at - ScrollSeconds;
				untimedStart = playbackStart;
				scrollPosition = null;
				timedPoints = null;
				resumeAt = at;
				UpdateOverscroll(true);
			}
		}

		/// <summary>Whether one of the song's sound files plays in the app (e.g. from the editor's media button).</summary>
		public bool IsSoundPlaying => SongSoundPlays;

		/// <summary>
		/// Ends what went on while the lyrics were left (see <see cref="KeepPlaying"/>): the play, and the
		/// song's sound file started here; when somewhere else than these lyrics was gone to.
		/// </summary>
		public void StopPlayingAway()
		{
			if (heldPlay != null)
			{
				SetAutoScroll(false);
			}

			KeepPlaying = false;
			if (VisualRoot == null && startedSound)
			{
				startedSound = false;
				RememberSoundPosition();
				App.SoundStore?.Stop();
			}
		}

		/// <summary>The lyrics stop scrolling, but the play goes on (see <see cref="KeepPlaying"/>).</summary>
		private void HoldPlay()
		{
			heldPlay = (SongSeconds ?? 0, System.Diagnostics.Stopwatch.StartNew());
			resumeAt = null;
			StopNudge();
			scrollTimer.Stop();
			scrollClock.Reset();
			ScrollClockRestarted();
		}

		/// <summary>The lyrics shown again after a held play: they scroll on from where the song is now (not a new play).</summary>
		private void ResumeHeldPlay()
		{
			if (heldPlay is not { } held || IsEditing || scroller == null || VisualRoot == null)
			{
				return;
			}

			heldPlay = null;
			KeepPlaying = false;
			var seconds = held.Seconds + held.Clock.Elapsed.TotalSeconds;
			UpdateOverscroll(true);
			scrollPosition = null;
			timedPoints = null;
			playbackStart = seconds;
			untimedStart = seconds;
			resumeAt = seconds;
			scrollClock.Restart();
			ScrollClockRestarted();
			scrollTimer.Start();
			RequestScrollFrame();
		}

		/// <summary>Raised when scrolling by itself starts or stops. Reaching the end doesn't stop it.</summary>
		public event Action? AutoScrollChanged;
		private SongDetails song;

		/// <summary>
		/// The member's own settings for the song (their transpose and lyrics), seen only by them;
		/// setting it shows the lyrics with it (not while editing: the editor keeps what's typed).
		/// </summary>
		public MySongSetting MySetting
		{
			get => mySetting;
			set
			{
				mySetting = value ?? MySongSetting.None;
				SendKeyboardTranspose();
				if (!IsEditing)
				{
					ShowSongHeader();
					ShowLyrics();
				}
				else
				{
					// The editor's key follows the transpose (changed on another device).
					showEditorDetails?.Invoke();
				}
			}
		}

		private MySongSetting mySetting = MySongSetting.None;

		/// <summary>
		/// For a preview of the song (the next one sliding in on a swipe): shown with the member's own
		/// transpose and lyrics, and the transpose button, as it will be once open, so nothing changes
		/// when it is. The keyboards aren't told and nothing is stored.
		/// </summary>
		public void ShowAsPreview(MySongSetting setting)
		{
			// The transpose button shows only where the member's settings can be kept; a preview's are, once it's open.
			SaveMySetting = _ => Task.CompletedTask;
			mySetting = setting ?? MySongSetting.None;
			ShowSongHeader();
			ShowLyrics();
		}

		/// <summary>
		/// Lets the member have their own transpose and lyrics for the song: reads them (the lyrics are
		/// then shown with them) and stores them with <paramref name="save"/> when changed.
		/// </summary>
		public async void UseMySetting(Func<Task<MySongSetting>> load, Func<MySongSetting, Task> save)
		{
			SaveMySetting = save;
			MySongSetting loaded;
			try
			{
				loaded = await load();
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't read the member's own song settings: {ex.Message}");
				loaded = MySongSetting.None;
			}

			mySetting = loaded;
			// The song shown: the keyboards take its transpose (0 when the member has none for it).
			SendKeyboardTranspose();
			if (IsEditing)
			{
				// The editor opened with the view: again, now offering the member's own lyrics too.
				ShowEditor();
			}
			else
			{
				ShowSongHeader();
				ShowLyrics();
			}
		}

		/// <summary>
		/// For the band's admins: the other members and their own lyrics for the song, to see, change
		/// or add in the editor; null for anyone else.
		/// </summary>
		public Func<Task<IReadOnlyList<MemberLyrics>>>? LoadMembersLyrics { get; set; }

		/// <summary>Stores another member's own lyrics for the song (empty removes them); set with <see cref="LoadMembersLyrics"/>.</summary>
		public Func<Guid, string, Task>? SaveMemberLyrics { get; set; }

		/// <summary>Stores the member's own settings for the song; null where they can't be kept (no transpose or lyrics of their own then).</summary>
		public Func<MySongSetting, Task>? SaveMySetting { get; set; }

		// Whether the band's lyrics are shown rather than the member's own (kept on this device).
		private const string GroupLyricsSettingKey = "showGroupLyrics";

		private static bool ShowGroupLyrics
		{
			get => App.Settings.Get(GroupLyricsSettingKey) == "1";
			set => App.Settings.Set(GroupLyricsSettingKey, value ? "1" : null);
		}

		/// <summary>The lyrics shown: the member's own if they have some (and haven't chosen the band's), else the band's.</summary>
		private string ShownLyrics => mySetting.HasLyrics && !ShowGroupLyrics ? mySetting.Lyrics : song.Lyrics;

		/// <summary>The key the chords are shown in: the playing key moved by the member's transpose.</summary>
		private string ShownKey => KeyMovedBy(mySetting.ActiveTranspose);

		/// <summary>The playing key moved by the semitones (the key itself if it isn't set).</summary>
		private string KeyMovedBy(int semitones) => semitones == 0 || string.IsNullOrWhiteSpace(song.PlayingKey)
			? song.PlayingKey
			: Transpose.Chord(song.PlayingKey.Trim(), semitones, song.PlayingKey) ?? song.PlayingKey;

		private static string Signed(int semitones) => semitones == 0 ? "±0" : semitones.ToString("+0;−0");

		/// <summary>The song's details for the header, the playing key moved by the member's transpose, with the amount: "120 bpm · 4/4 · A (+2)".</summary>
		private string InfoText() => PageLayout.SongInfo(song, mySetting.ActiveTranspose);

		private readonly LongClickButton transposeButton;
		private readonly Button lyricsSourceButton;

		/// <summary>A toolbar button with a short text instead of an icon, as tall as the icon buttons.</summary>
		private static T TextButton<T>(string description) where T : Button, new()
		{
			var button = new T
			{
				MinHeight = 40,
				MinWidth = 40,
				Padding = new Thickness(8, 4),
				FontSize = 15,
				Background = Brushes.Transparent,
				BorderThickness = new Thickness(0),
				VerticalContentAlignment = VerticalAlignment.Center,
				HorizontalContentAlignment = HorizontalAlignment.Center,
			};
			ToolTip.SetTip(button, description);
			Avalonia.Automation.AutomationProperties.SetName(button, description);
			return button;
		}

		/// <summary>Whether the member counts their own transpose as a capo (chosen in Settings, see <see cref="DisplaySettings.CapoMode"/>).</summary>
		private static bool CapoMode => DisplaySettings.CapoMode;

		/// <summary>Raised when the member wants the Settings page (from the transpose dialog, where capo or transpose is chosen).</summary>
		public event Action? SettingsRequested;

		/// <summary>Capo or transpose was changed (in Settings, or on another device): the button and the header say it the new way.</summary>
		private void OnCapoModeChanged() => Dispatcher.UIThread.Post(() =>
		{
			ShowMySettingButtons(shownWithChords);
			ShowSongHeader();
		});

		// Whether the chord grid button was wanted when the lyrics were last shown.
		private bool shownGridButton = DisplaySettings.ChordGridButton;

		/// <summary>
		/// The chord grid button turned on or off (in Settings, or on another device): the lyrics again,
		/// with or without it (not while editing: the editor keeps what's typed).
		/// </summary>
		private void OnChordGridButtonChanged() => Dispatcher.UIThread.Post(() =>
		{
			if (DisplaySettings.ChordGridButton != shownGridButton && !IsEditing)
			{
				ShowLyrics();
			}
		});

		/// <summary>
		/// Sets the Yamaha keyboards chosen in Settings (see <see cref="Midi.YamahaTransposeModels"/>) to
		/// the member's transpose for this song (0 when it's off or none), when MIDI can be sent here. Not
		/// for the editor on its own.
		/// </summary>
		private void SendKeyboardTranspose()
		{
			if (!EditorOnly)
			{
				Midi.SendYamahaTranspose(mySetting.ActiveTranspose);
			}
		}

		/// <summary>A transpose as the member counts it, in semitones: as a capo the other way round (the transpose −1 is capo "+1"), else as it is ("+2", "−3").</summary>
		private static string TransposeText(int transpose) => Signed(CapoMode ? -transpose : transpose);

		// Whether the song's lyrics have chords, as the toolbar was last shown (for showing it again).
		private bool shownWithChords;

		// The transpose button's value ("+2"), centred by its letters; bold.
		// A quarter larger than the other text buttons (15), so the transpose reads at a glance.
		private readonly InkCenteredText transposeText = new() { [TextElement.FontSizeProperty] = 19.0, [TextElement.FontWeightProperty] = FontWeight.Bold };

		// The transpose button's icon when there's no transpose: ♯♭ drawn (see TransposeIcon), 24 pixels as the
		// other icons, in the button's text colour (so it follows hovering, as the value's text does).
		private readonly Avalonia.Controls.Shapes.Path transposeIcon = TransposeIconShape();

		private static Avalonia.Controls.Shapes.Path TransposeIconShape()
		{
			var icon = new Avalonia.Controls.Shapes.Path
			{
				Data = Geometry.Parse(TransposeIcon),
				StrokeThickness = 2,
				StrokeLineCap = PenLineCap.Round,
				StrokeJoin = PenLineJoin.Round,
				Width = 24,
				Height = 24,
			};
			icon[!Avalonia.Controls.Shapes.Shape.StrokeProperty] = icon[!TextElement.ForegroundProperty];
			return icon;
		}

		/// <summary>
		/// The member's transpose: − and + by a semitone (−11 to +11), and back to none; saved at once.
		/// Counted as a capo instead when they choose so at the bottom (+ a fret higher, the chords a semitone lower).
		/// </summary>
		private void ShowTransposeMenu()
		{
			var value = new TextBlock { FontSize = 20, FontWeight = FontWeight.Bold, MinWidth = 48, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
			var key = new TextBlock { Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center };
			// − and + drawn (not typed), so they're right in the middle of their buttons, both ways.
			Button StepButton(string pathData)
			{
				var icon = new Avalonia.Controls.Shapes.Path
				{
					Data = Geometry.Parse(pathData),
					StrokeThickness = 2,
					StrokeLineCap = PenLineCap.Round,
					Width = 24,
					Height = 24,
				};
				// The button's text colour, so it dims with the button when disabled.
				icon.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, icon.GetObservable(Avalonia.Controls.Documents.TextElement.ForegroundProperty));
				return new Button
				{
					Content = icon,
					MinWidth = 44,
					Padding = new Thickness(8, 6),
					HorizontalContentAlignment = HorizontalAlignment.Center,
					VerticalContentAlignment = VerticalAlignment.Center,
				};
			}

			var down = StepButton(AppIcons.Load("step-down"));
			var up = StepButton(AppIcons.Load("step-up"));
			var reset = new Button { Content = L.T("Reset"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
			var title = new TextBlock { FontWeight = FontWeight.SemiBold };
			// On or off, the value kept (as holding the toolbar button does).
			var enabled = new CheckBox();
			// At the very bottom: to Settings, where capo or transpose is chosen.
			var toSettings = new HyperlinkButton { Content = L.T("Capo or transpose: Settings…"), Padding = new Thickness(0), FontSize = 12 };

			void Show()
			{
				var capo = CapoMode;
				var t = mySetting.Transpose;
				title.Text = capo ? L.T("Capo") : L.T("Transpose");
				enabled.Content = capo ? L.T("Capo on") : L.T("Transpose on");
				ToolTip.SetTip(enabled, capo ? L.T("Off, the group's chords show; your capo is kept for later") : L.T("Off, the group's chords show; your transpose is kept for later"));
				ToolTip.SetTip(down, capo ? L.T("Capo a fret lower") : L.T("A semitone lower"));
				ToolTip.SetTip(up, capo ? L.T("Capo a fret higher") : L.T("A semitone higher"));
				value.Text = TransposeText(t);
				// "C becomes C#" only with a transpose and a key, but its room always kept, so nothing below
				// it moves (an empty line is a no-break space, to keep its height).
				var shown = t != 0 && !string.IsNullOrWhiteSpace(song.PlayingKey);
				key.Text = shown ? L.T("{0} becomes {1}", song.PlayingKey, KeyMovedBy(t)) : " ";
				key.Opacity = shown ? 0.7 : 0;
				// As a capo + lowers the transpose, − raises it.
				down.IsEnabled = capo ? t < MySongSetting.MaxTranspose : t > MySongSetting.MinTranspose;
				up.IsEnabled = capo ? t > MySongSetting.MinTranspose : t < MySongSetting.MaxTranspose;
				reset.IsEnabled = t != 0;
				enabled.IsEnabled = t != 0;
				enabled.IsChecked = t != 0 && !mySetting.TransposeOff;
				value.Opacity = t != 0 && mySetting.TransposeOff ? 0.5 : 1;
			}

			void Change(int t)
			{
				// Changing it turns it on.
				ApplyMySetting(mySetting with { Transpose = Math.Clamp(t, MySongSetting.MinTranspose, MySongSetting.MaxTranspose), TransposeOff = false });
				Show();
			}

			// A capo a fret higher moves the chords a semitone lower (capo n is the transpose −n).
			down.Click += (_, _) => Change(CapoMode ? mySetting.Transpose + 1 : mySetting.Transpose - 1);
			up.Click += (_, _) => Change(CapoMode ? mySetting.Transpose - 1 : mySetting.Transpose + 1);
			reset.Click += (_, _) => Change(0);
			enabled.IsCheckedChanged += (_, _) =>
			{
				var off = enabled.IsChecked != true;
				if (mySetting.Transpose != 0 && off != mySetting.TransposeOff)
				{
					ApplyMySetting(mySetting with { TransposeOff = off });
					Show();
				}
			};
			Show();

			// On or off and Reset on one line: the check box at the left, Reset at the right.
			reset.HorizontalAlignment = HorizontalAlignment.Right;
			reset.VerticalAlignment = VerticalAlignment.Center;
			enabled.VerticalAlignment = VerticalAlignment.Center;
			enabled.Margin = new Thickness(0, 0, 12, 0);
			DockPanel.SetDock(reset, Dock.Right);
			var onAndReset = new DockPanel { Children = { reset, enabled } };

			// The title, with ✕ at the right to close.
			var close = HomeView.IconButton(CancelIcon, L.T("Close"));
			close.Padding = new Thickness(4);
			close.VerticalAlignment = VerticalAlignment.Center;
			title.VerticalAlignment = VerticalAlignment.Center;
			DockPanel.SetDock(close, Dock.Right);
			var titleRow = new DockPanel { Children = { close, title } };

			var flyout = new Flyout
			{
				Placement = PlacementMode.BottomEdgeAlignedRight,
				Content = new StackPanel
				{
					Spacing = 8,
					MinWidth = 200,
					Children =
					{
						titleRow,
						new TextBlock { Text = L.T("Only you see the chords moved."), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, MaxWidth = 220 },
						new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Children = { down, value, up } },
						key,
						onAndReset,
						toSettings,
					},
				},
			};
			toSettings.Click += (_, _) =>
			{
				flyout.Hide();
				SettingsRequested?.Invoke();
			};
			close.Click += (_, _) => flyout.Hide();

			// Escape closes it, wherever the keyboard is (the popup or the window under it), and does
			// nothing else (e.g. not also close the page).
			void OnEscape(object? sender, KeyEventArgs e)
			{
				if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && flyout.IsOpen)
				{
					e.Handled = true;
					flyout.Hide();
				}
			}

			var window = TopLevel.GetTopLevel(this);
			window?.AddHandler(KeyDownEvent, OnEscape, RoutingStrategies.Tunnel);
			if (flyout.Content is Control popupContent)
			{
				popupContent.AddHandler(KeyDownEvent, OnEscape, RoutingStrategies.Tunnel);
			}

			flyout.Closed += (_, _) => window?.RemoveHandler(KeyDownEvent, OnEscape);
			flyout.ShowAt(transposeButton);
		}

		/// <summary>The song's name.</summary>
		public string SongName => song.Name;

		/// <summary>The song's artist (empty if not set).</summary>
		public string SongArtist => song.Artist;

		/// <summary>Raised when the globe beside "no lyrics yet" is pressed: to find the song's lyrics online (see <see cref="EditWithLyrics"/>).</summary>
		public event Action? FindOnlineRequested;

		/// <summary>
		/// Puts <paramref name="lyrics"/> (e.g. found online) in the editor's lyrics box, opening the editor
		/// unless it's open (then what else was typed there stays). The song's original and playing key
		/// become the key of their first chord (when they have chords), and they're saved as they are, in
		/// that key; all only with Save.
		/// </summary>
		public void EditWithLyrics(string lyrics)
		{
			if (!IsEditing || bringIntoEditor == null)
			{
				ShowEditor();
			}

			bringIntoEditor?.Invoke(lyrics);
		}

		// Brings lyrics into the open editor (see EditWithLyrics, made by ShowEditor); null when it isn't open.
		private Action<string>? bringIntoEditor;

		/// <summary>Keeps the sound the member's keyboard plays the song with (see <see cref="MidiSound"/>; empty for none) in their own settings for it.</summary>
		public void SetMidiSound(string sound)
		{
			if (SaveMySetting != null && sound != mySetting.MidiSound)
			{
				ApplyMySetting(mySetting with { MidiSound = sound });
			}
		}

		/// <summary>Shows the lyrics with the member's changed settings, and stores them.</summary>
		// Shows the editor's song details again (the key with the member's transpose); set by the editor.
		private Action? showEditorDetails;

		private async void ApplyMySetting(MySongSetting changed)
		{
			mySetting = changed;
			ShowSongHeader();
			// While editing (the capo is there too): its button and the key in the song's details; the
			// lyrics are shown again after.
			if (IsEditing)
			{
				ShowMySettingButtons(shownWithChords);
				showEditorDetails?.Invoke();
			}
			else
			{
				ShowLyrics();
			}

			SendKeyboardTranspose();
			if (SaveMySetting is { } save)
			{
				try
				{
					await save(changed);
				}
				catch (Exception ex)
				{
					ShowProblemAt(transposeButton, L.T("Couldn't save. {0}", ex.Message));
				}
			}
		}

		/// <summary>The toolbar's buttons for the member's own settings, as the song and its settings are now.</summary>
		private void ShowMySettingButtons(bool hasChords)
		{
			shownWithChords = hasChords;
			var t = mySetting.Transpose;
			var on = t != 0 && !mySetting.TransposeOff;
			var capo = CapoMode;
			// Only when turned on in Settings; then in the editor always (the chords may be being added),
			// else for lyrics with chords, or a transpose set.
			transposeButton.IsVisible = DisplaySettings.TransposeButton && SaveMySetting != null && (IsEditing || hasChords || t != 0);
			// Its letters right in the middle, both ways (a plain text sits higher or lower, by its letters).
			// The ♯♭ icon, or the value ("+2", bold); each with its own size and weight.
			if (t == 0)
			{
				transposeButton.Content = transposeIcon;
			}
			else
			{
				transposeText.Text = TransposeText(t);
				transposeButton.Content = transposeText;
			}
			// Turned off, the value still shows, dimmed.
			transposeButton.Opacity = t != 0 && mySetting.TransposeOff ? 0.5 : 1;
			// On: in the chord colour (the colour of the chords it moves), its text black or white, whichever
			// reads on it. Off: plain, as the other tools.
			if (chordHoverStyle != null)
			{
				transposeButton.Styles.Remove(chordHoverStyle);
			}

			if (chordPressedStyle != null)
			{
				transposeButton.Styles.Remove(chordPressedStyle);
			}
			if (on && this.TryFindResource(LyriousTheme.ChordBrush, ActualThemeVariant, out var chord) && chord is ISolidColorBrush chordBrush)
			{
				var c = chordBrush.Color;
				var light = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255 > 0.55;
				var text = light ? Brushes.Black : Brushes.White;
				transposeButton.Background = chordBrush;
				transposeButton.Foreground = text;
				// Hovered and pressed, the chord colour changes as the highlight colour does on its buttons.
				chordHoverStyle = ChordStateStyle(":pointerover", AsAccentChanges(c, "AccentButtonBackgroundPointerOver"), text);
				chordPressedStyle = ChordStateStyle(":pressed", AsAccentChanges(c, "AccentButtonBackgroundPressed"), text);
				transposeButton.Styles.Add(chordHoverStyle);
				transposeButton.Styles.Add(chordPressedStyle);
				transposeButton.Classes.Add(ChordOnClass);
			}
			else
			{
				transposeButton.Background = Brushes.Transparent;
				transposeButton.ClearValue(ForegroundProperty);
				transposeButton.Classes.Remove(ChordOnClass);
			}

			ToolTip.SetTip(transposeButton, t == 0
				? capo ? L.T("Capo: move the chords for me only") : L.T("Transpose: move the chords for me only")
				: mySetting.TransposeOff
					? capo ? L.T("Capo {0} is off. Hold to turn it on", TransposeText(t)) : L.T("Transpose {0} is off. Hold to turn it on", TransposeText(t))
					: capo ? L.T("Capo: {0}. Hold to turn it off", TransposeText(t)) : L.T("Transpose: {0}. Hold to turn it off", TransposeText(t)));

			lyricsSourceButton.IsVisible = mySetting.HasLyrics;
			lyricsSourceButton.Content = ShowGroupLyrics ? L.T("The group's") : L.T("Mine");
			ToolTip.SetTip(lyricsSourceButton, ShowGroupLyrics
				? L.T("Showing the group's lyrics. Click to show yours")
				: L.T("Showing your own lyrics. Click to show the group's"));
		}

		/// <summary>
		/// The band's MIDI expressions (see <see cref="Midi"/>), for the editor to point out what in the
		/// lyrics' MIDI tags can't be sent; set once they're read.
		/// </summary>
		public IReadOnlyList<MidiExpression>? MidiExpressions
		{
			get => midiExpressions;
			set
			{
				midiExpressions = value;
				MidiExpressionsChanged?.Invoke();
			}
		}

		private IReadOnlyList<MidiExpression>? midiExpressions;
		private event Action? MidiExpressionsChanged;

		/// <summary>Raised when the user taps the lyrics, to turn focus mode on or off.</summary>
		public event Action? FocusModeToggled;

		/// <summary>Raised when the member clicked (or tapped) a line to go there in the song (see GoToLine), e.g. so the band goes there too.</summary>
		public event Action? PlayPositionChosen;

		// The transpose button's chord colour while hovered and pressed (see ShowMySettingButtons).
		private Avalonia.Styling.Style? chordHoverStyle;
		private Avalonia.Styling.Style? chordPressedStyle;

		// Marks the transpose button while it's in the chord colour (its hover and pressed styles are for it only).
		private const string ChordOnClass = "chord-on";

		/// <summary>
		/// <paramref name="color"/> changed as the theme changes its highlight colour on a highlighted
		/// button in a state (the resource <paramref name="accentStateKey"/>, e.g. hovered): relatively as
		/// much lighter (the same share of the way to white) or darker (of the way to black), and as
		/// see-through, as that is next to the button's normal highlight colour.
		/// </summary>
		private Color AsAccentChanges(Color color, string accentStateKey)
		{
			if (!TryAccentColor("AccentButtonBackground", out var normal) || !TryAccentColor(accentStateKey, out var state))
			{
				return color;
			}

			var from = normal.ToHsl();
			var to = state.ToHsl();
			var hsl = color.ToHsl();
			// Lighter: the same share of the way from the colour to white; darker: of the way to black.
			var lightness = to.L >= from.L
				? hsl.L + (from.L >= 1 ? 0 : (to.L - from.L) / (1 - from.L)) * (1 - hsl.L)
				: hsl.L * (from.L <= 0 ? 1 : to.L / from.L);
			lightness = Math.Clamp(lightness, 0, 1);
			var alpha = normal.A == 0 ? 1 : (double)state.A / normal.A;
			var changed = new HslColor(hsl.A, hsl.H, hsl.S, lightness).ToRgb();
			return Color.FromArgb((byte)Math.Clamp(Math.Round(color.A * alpha), 0, 255), changed.R, changed.G, changed.B);

			bool TryAccentColor(string key, out Color accent)
			{
				accent = default;
				if (!this.TryFindResource(key, ActualThemeVariant, out var found))
				{
					return false;
				}

				switch (found)
				{
					case ISolidColorBrush brush:
						// The brush's own opacity as the colour's.
						accent = Color.FromArgb((byte)Math.Round(brush.Color.A * brush.Opacity), brush.Color.R, brush.Color.G, brush.Color.B);
						return true;
					case Color c:
						accent = c;
						return true;
					default:
						return false;
				}
			}
		}

		/// <summary>The transpose button's look in a state (":pointerover", ":pressed"), on the part that draws its background (as the theme's own).</summary>
		private static Avalonia.Styling.Style ChordStateStyle(string state, Color background, IBrush foreground) => new(x =>
			Avalonia.Styling.Selectors.Name(
				Avalonia.Styling.Selectors.OfType<Avalonia.Controls.Presenters.ContentPresenter>(
					// A Button (as the long-click button is styled), marked as in the chord colour: the transpose
					// button only, not the buttons in its dialog.
					Avalonia.Styling.Selectors.Template(Avalonia.Styling.Selectors.Class(
						Avalonia.Styling.Selectors.Class(Avalonia.Styling.Selectors.OfType<Button>(x), ChordOnClass), state))),
				"PART_ContentPresenter"))
		{
			Setters =
			{
				new Avalonia.Styling.Setter(Avalonia.Controls.Presenters.ContentPresenter.BackgroundProperty, new SolidColorBrush(background)),
				new Avalonia.Styling.Setter(Avalonia.Controls.Presenters.ContentPresenter.ForegroundProperty, foreground),
			},
		};

		/// <summary>
		/// Whether the view is there only for its editor (Edit in the songbook, a new song): whoever
		/// opened it shows another page when the editing is saved or cancelled.
		/// </summary>
		public bool EditorOnly { get; init; }

		/// <summary>
		/// Only the lyrics, without the toolbar (editing, transpose, media…) or its room above them, so
		/// they start at the top, and without the clock: e.g. a song found online, shown before it's the band's.
		/// </summary>
		public bool WithoutToolbar
		{
			get => withoutToolbar;
			init
			{
				withoutToolbar = value;
				titleActions.IsVisible = !value;
				ShowClockIfRoom();
			}
		}

		private readonly bool withoutToolbar;

		/// <summary>Raised with the stored song after the editor saved it (the lyrics are showing again).</summary>
		public event Action<SongDetails>? SongSaved;

		/// <summary>Raised when the user cancels the editor (the lyrics are showing again).</summary>
		public event Action? EditCancelled;

		/// <summary>Gets the tags used in the songbook, offered in a popup while the song's tags are typed; null offers none.</summary>
		public Func<Task<IReadOnlyList<string>>>? LoadUsedTags { get; set; }

		/// <param name="saveSong">Stores the edited song and returns it as stored; throws if that fails.</param>
		/// <param name="startEditing">Opens with the editor showing, e.g. for a new song or Edit in the songbook.</param>
		public LyricScrollView(SongDetails song, Func<SongDetails, Task<SongDetails>> saveSong, bool startEditing = false)
		{
			this.song = song;
			pickedSoundId = MediaState.Picked(song.Id);
			clockTimer.Tick += (_, _) => ShowTime();
			this.saveSong = saveSong;
			// Where a song's sound file was is remembered until another song is shown.
			if (soundResume?.SongId != song.Id)
			{
				soundResume = null;
			}


			editButton = HomeView.IconButton(EditIcon, L.T("Edit song"));
			editButton.Click += (_, _) => ShowEditor();
			// Chords only, in bar columns, or chords over the words (remembered for every song).
			chordGridButton = HomeView.IconButton(ChordGridIcon, L.T("Chord grid"));
			chordGridButton.Click += (_, _) =>
			{
				ChordGrid = !ChordGrid;
				ShowLyrics();
			};
			(mediaButtons, showMediaLink, addSoundBesidePencil, addLinkBesidePencil) = MediaButtons(
				() => this.song.MediaLink,
				async link =>
				{
					var before = this.song.MediaLink;
					this.song = await this.saveSong(this.song with { MediaLink = link });
					UploadNewSound(before, this.song);
					SongSaved?.Invoke(this.song);
				},
				() => this.song.Name,
				() => this.song.Lyrics,
				() => this.song.Artist,
				ShowProblemAt,
				OpenWaveform);
			// The member's own transpose and lyrics (only they see them).
			transposeButton = TextButton<LongClickButton>(L.T("Capo: move the chords for me only"));
			// Square whatever it shows (the ♯♭ icon, "+2", "−11"), as tall as the toolbar's buttons, its content in the middle.
			transposeButton.Width = 40;
			transposeButton.Height = 40;
			transposeButton.MinWidth = 0;
			transposeButton.Padding = new Thickness(0);
			transposeButton.HorizontalContentAlignment = HorizontalAlignment.Center;
			transposeButton.VerticalContentAlignment = VerticalAlignment.Center;
			transposeButton.Click += (_, _) => ShowTransposeMenu();
			// Light or dark: the transpose button's chord colour is that theme's.
			ActualThemeVariantChanged += (_, _) => ShowMySettingButtons(shownWithChords);
			// Held: the transpose off or on again, its value kept.
			transposeButton.LongClick += () =>
			{
				if (mySetting.Transpose != 0)
				{
					ApplyMySetting(mySetting with { TransposeOff = !mySetting.TransposeOff });
				}
			};
			lyricsSourceButton = TextButton<Button>(L.T("Mine"));
			lyricsSourceButton.Click += (_, _) =>
			{
				ShowGroupLyrics = !ShowGroupLyrics;
				ShowLyrics();
			};
			lyricsActions = new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Spacing = 4,
				HorizontalAlignment = HorizontalAlignment.Right,
				Children = { mediaButtons, lyricsSourceButton, transposeButton, chordGridButton, editButton },
			};
			// Sound files and links dropped anywhere on the view are added to the song's media links.
			// Tunnelling: seen before the editor's text box, which would type a dropped link into the lyrics.
			DragDrop.SetAllowDrop(this, true);
			AddHandler(DragDrop.DragOverEvent, OnMediaDraggedOver, RoutingStrategies.Tunnel, handledEventsToo: true);
			AddHandler(DragDrop.DropEvent, OnMediaDropped, RoutingStrategies.Tunnel, handledEventsToo: true);
			scrollTimer.Tick += (_, _) => ScrollStepUnlessFrames();
			nudgeTimer.Tick += (_, _) => NudgeStep();

			if (startEditing)
			{
				ShowEditor();
			}
			else
			{
				ShowLyrics();
			}

			// (The media player is the app's, over every page: see MediaPlayerLayer.)
			// The time at the right of the toolbar (also in focus mode, so it shows while playing).
			// The song's tools fold into a "more" button when they'd leave its name too little room; the clock stays.
			var fold = new ToolFold(titleActions);
			var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { fold, clock } };
			Content = PageLayout.SongPage(TitleOf(song), body, InfoText(), toolbar, ShownKey, fold);
			ShowTitle();
		}

		private static string TitleOf(SongDetails song) => string.IsNullOrWhiteSpace(song.Name) ? NewSongTitle : song.Name;

		/// <summary>The song's name and details in the page's header, after they were edited.</summary>
		private void ShowSongHeader()
		{
			if (Content is Control page)
			{
				PageLayout.SetSongTitle(page, TitleOf(song), InfoText(), ShownKey);
			}
		}

		/// <summary>
		/// Shows the song's name and details if the setting says so; always while editing (Save and
		/// Cancel are there) and for a song without lyrics (nothing else would say which song it is).
		/// </summary>
		/// <summary>The band's header for the song, as it's shown in front of the lyrics; empty when the band has none.</summary>
		private string SongHeader()
			=> LyricsHeader.Expand(LyricsHeader.Definition(LyricsHeader.Current), song, string.IsNullOrWhiteSpace(song.OriginalKey) ? song.PlayingKey : song.OriginalKey, mySetting.ActiveTranspose).Trim();

		private void ShowTitle()
		{
			if (Content is Control page)
			{
				PageLayout.SetSongTitleContent(page, editHeader);
				// Without lyrics too, the band's header names the song; without a header, the title does.
				PageLayout.SetSongTitleShown(page, IsEditing || string.IsNullOrWhiteSpace(song.Lyrics) && SongHeader().Length == 0);
			}
		}

		protected override void OnSizeChanged(SizeChangedEventArgs e)
		{
			base.OnSizeChanged(e);
			ShowClockIfRoom();
		}

		protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
		{
			base.OnAttachedToVisualTree(e);
			LyricsHeader.Changed += OnLyricsHeaderChanged;
			DisplaySettings.CapoModeChanged += OnCapoModeChanged;
			DisplaySettings.TransposeButtonChanged += OnCapoModeChanged;
			UserSettings.Changed += OnCapoModeChanged;
			DisplaySettings.ChordGridButtonChanged += OnChordGridButtonChanged;
			UserSettings.Changed += OnChordGridButtonChanged;
			// On screen now, the theme's colours can be found (the transpose button's chord colour).
			ShowMySettingButtons(shownWithChords);
			ShowTime();
			ShowClockIfRoom();
			// The media player on (from an earlier song): this song's sound file is fetched ahead too.
			_ = FetchActiveSoundAsync();
			clockTimer.Start();
			ShowTitle();
			if (App.SoundStore is { } sounds)
			{
				sounds.PlayingChanged += OnSoundPlayingChanged;
				songSoundPlayed = SongSoundPlays;
			}

			// Back to the lyrics while the play went on (see KeepPlaying): they go on from where the song is.
			if (heldPlay != null)
			{
				Dispatcher.UIThread.Post(ResumeHeldPlay);
			}
			else
			{
				// Only the sound file played on (e.g. left from the editor): it's this page's again, as before.
				KeepPlaying = false;
			}
		}

		/// <summary>
		/// Shows or hides everything but the song's name, details and lyrics (that is, the media
		/// button and the pencil). They're made invisible rather than removed, so the title and lyrics
		/// don't move.
		/// </summary>
		public void SetFocusMode(bool focused)
		{
			inFocusMode = focused;
			lyricsActions.Opacity = focused ? 0 : 1;
			lyricsActions.IsHitTestVisible = !focused;
		}

		/// <summary>
		/// The bar and the beat in it (both from 1) the song is at, by its tempo and beats per bar: while it
		/// plays, from the song's clock (timed lyrics: where it is in the song; others: since play was
		/// pressed); stopped, for timed lyrics where the middle of the view is. Null when it isn't known
		/// (stopped without time marks, or no tempo).
		/// </summary>
		/// <summary>
		/// Where the song is, in seconds from its start: its sound file's place while one plays, else the
		/// lyrics' clock while they play (timed: where it is in the song; others: since play), else, for
		/// timed lyrics, where the middle of the view is. Null when it isn't known.
		/// </summary>
		private double? SongSeconds => SongSoundSeconds
			?? (scrollTimer.IsEnabled
				? (IsTimed ? playbackStart : untimedStart) + ScrollSeconds
				: heldPlay is { } held ? held.Seconds + held.Clock.Elapsed.TotalSeconds
				: IsTimed ? PlayPosition : null);

		public (int Bar, int Beat)? BarAndBeat
		{
			get
			{
				if (song.Tempo <= 0)
				{
					return null;
				}

				if (SongSeconds is not { } at || at < 0)
				{
					return null;
				}

				var beatsPerBar = Math.Max(1, ChordPro.BeatsPerBar(song.Beat));
				var beats = (long)Math.Floor(at * song.Tempo / 60 + 1e-6);
				return ((int)(beats / beatsPerBar) + 1, (int)(beats % beatsPerBar) + 1);
			}
		}

		/// <summary>
		/// Where in the song the lyrics are, for the band (see <see cref="GoToPlayPosition"/>): for timed
		/// lyrics the time in the song at the middle of the view, in seconds; else how far down the
		/// lyrics the line under the toolbar is (0 at the start, 1 at the end). Null before they're laid out.
		/// </summary>
		public double? PlayPosition
		{
			get
			{
				if (scroller is not { } viewer || viewer.Extent.Height <= 0)
				{
					return null;
				}

				if (IsTimed && Timeline() is { } points)
				{
					return TimeAt(points, CenterAt(viewer.Offset.Y));
				}

				var height = viewer.Extent.Height - overscroll - overscrollBottom;
				return height > 0 ? Math.Clamp((viewer.Offset.Y - StartOffset) / height, 0, 1) : 0;
			}
		}

		/// <summary>
		/// Goes to where another member's lyrics are in the song (their <see cref="PlayPosition"/>): the
		/// same time for timed lyrics (playing, the song's clock goes on from there), else the same share
		/// of the way down, so it's the same place on a screen of another size.
		/// </summary>
		public void GoToPlayPosition(double position)
		{
			if (scroller is not { } viewer || viewer.Extent.Height <= 0 || double.IsNaN(position))
			{
				return;
			}

			StopNudge();
			if (IsTimed && Timeline() is { } points)
			{
				var seconds = Math.Max(0, position);
				viewer.Offset = new Vector(viewer.Offset.X, Math.Clamp(OffsetCentering(CenterAt(points, seconds)), 0, MaxOffset(viewer)));
				if (scrollTimer.IsEnabled)
				{
					playbackStart = seconds - ScrollSeconds;
					// Not taken for a scroll by hand at the next step.
					timedPoints = null;
				}

				return;
			}

			var height = viewer.Extent.Height - overscroll - overscrollBottom;
			viewer.Offset = new Vector(viewer.Offset.X, Math.Clamp(StartOffset + Math.Clamp(position, 0, 1) * height, 0, MaxOffset(viewer)));
			scrollPosition = null;
		}

		/// <summary>Scrolls the lyrics back to the start; if they're scrolling by themselves, they go on from there.</summary>
		public void ScrollToStart()
		{
			// The song's sound file goes back to its start too (playing: the lyrics follow it from there).
			if (!RestartMedia())
			{
				ScrolledByHand();
			}

			if (scroller != null)
			{
				StopNudge();
				scroller.Offset = new Vector(scroller.Offset.X, StartOffset);
				scrollPosition = null;
				if (IsTimed && scrollTimer.IsEnabled)
				{
					// Back to the start of the song's timeline.
					playbackStart = 0;
					scrollClock.Restart();
					ScrollClockRestarted();
				}
			}
		}

		/// <summary>Starts or stops scrolling the lyrics by themselves (not while editing).</summary>
		public void SetAutoScroll(bool on)
		{
			// The play held (see KeepPlaying): it's playing already; stopping ends it.
			if (heldPlay != null)
			{
				if (!on)
				{
					heldPlay = null;
					KeepPlaying = false;
					// Away from the lyrics, the sound file started here stops with the play (as when leaving them).
					if (VisualRoot == null && startedSound)
					{
						startedSound = false;
						RememberSoundPosition();
						App.SoundStore?.Stop();
					}

					AutoScrollChanged?.Invoke();
				}

				return;
			}

			if (on && scroller == null)
			{
				on = false;
			}

			if (on == scrollTimer.IsEnabled)
			{
				return;
			}

			StopNudge();

			// Starting at the end begins again from the start.
			var atEnd = on && scroller!.Offset.Y >= MaxOffset(scroller) - 1;
			// Over-scrolling only while playing: the room above and below the lyrics for it, or no more.
			UpdateOverscroll(on);
			if (on)
			{
				if (atEnd)
				{
					scroller!.Offset = new Vector(scroller.Offset.X, StartOffset);
				}

				scrollPosition = null;
				timedPoints = null;
				untimedStart = 0;
				resumeAt = null;
				// Timed: pick up the song's timeline where the lyrics are now (0:00 at the top).
				playbackStart = IsTimed && scroller!.Offset.Y > StartOffset + 1 && Timeline() is { } points
					? TimeAt(points, CenterAt(scroller.Offset.Y))
					: 0;
				scrollClock.Restart();
				ScrollClockRestarted();
				scrollTimer.Start();
				// A step at each frame the screen draws (smooth); the timer only steps when frames don't come.
				RequestScrollFrame();
			}
			else
			{
				scrollTimer.Stop();
				scrollClock.Reset();
				ScrollClockRestarted();
				ShowCurrentPart(null);
			}

			AutoScrollChanged?.Invoke();
		}

		// When the last frame's step was made (Stopwatch ticks), so the timer knows frames are coming.
		private long lastScrollFrame;

		/// <summary>Asks for the next frame the screen draws, to move the lyrics on in it (while they scroll).</summary>
		private void RequestScrollFrame()
		{
			TopLevel.GetTopLevel(this)?.RequestAnimationFrame(frameTime =>
			{
				if (!scrollTimer.IsEnabled)
				{
					return;
				}

				lastScrollFrame = System.Diagnostics.Stopwatch.GetTimestamp();
				// The time for this frame from the frames' own times (evenly spaced, as the screen shows
				// them), tied to the scroll clock; tied again if they drift apart (e.g. after a pause).
				var clock = scrollClock.Elapsed.TotalSeconds;
				var seconds = frameOrigin is { } origin ? frameOriginClock + (frameTime - origin).TotalSeconds : double.NaN;
				if (double.IsNaN(seconds) || Math.Abs(seconds - clock) > 0.1)
				{
					frameOrigin = frameTime;
					frameOriginClock = clock;
					seconds = clock;
				}

				frameSeconds = seconds;
				try
				{
					ScrollStep();
				}
				finally
				{
					frameSeconds = null;
				}

				RequestScrollFrame();
			});
		}

		// The frames' clock: the frame time the scroll clock was tied to, and the clock then; the time of
		// the frame being stepped (null outside a frame).
		private TimeSpan? frameOrigin;
		private double frameOriginClock;
		private double? frameSeconds;

		// The scroll clock at the last step of scrolling by itself (without time tags), for the time between steps.
		private double lastStepSeconds;

		/// <summary>The seconds on the scroll clock now: in a frame, that frame's (see RequestScrollFrame).</summary>
		private double ScrollSeconds => frameSeconds ?? scrollClock.Elapsed.TotalSeconds;

		/// <summary>The scroll clock started again: the frames are tied to it afresh, and the steps count from 0.</summary>
		private void ScrollClockRestarted()
		{
			frameOrigin = null;
			lastStepSeconds = 0;
		}

		/// <summary>
		/// The timer's step: only when no frame has come for a while (e.g. the window isn't drawn), as the
		/// frames move the lyrics on in step with the screen (a timer of its own would make them judder).
		/// </summary>
		private void ScrollStepUnlessFrames()
		{
			if (System.Diagnostics.Stopwatch.GetElapsedTime(lastScrollFrame) > TimeSpan.FromMilliseconds(100))
			{
				ScrollStep();
				RequestScrollFrame();
			}
		}

		/// <summary>
		/// <paramref name="y"/> (in the scroll view's units) on a whole pixel of the screen: so each step
		/// moves the lyrics as many pixels, not 1 then 2. A unit of the scroll view is more than a pixel:
		/// the display's scaling (1.25, 1.5) times the app's own zoom (its size, dynamic zoom).
		/// </summary>
		private double OnScreenPixel(double y)
		{
			var top = TopLevel.GetTopLevel(this);
			var scaling = top?.RenderScaling ?? 1;
			if (top != null && scroller?.TransformToVisual(top) is { } toWindow && toWindow.M22 > 0)
			{
				scaling *= toWindow.M22;
			}

			return Math.Round(y * scaling) / scaling;
		}

		/// <summary>Moves the lyrics on by the time since the last step, so the speed doesn't depend on the frame rate.</summary>
		private void ScrollStep()
		{
			if (scroller == null)
			{
				SetAutoScroll(false);
				return;
			}

			if (scroller.Extent.Height <= 0)
			{
				return; // Not laid out yet (just opened); the end isn't known.
			}

			// Going on after a held play (see KeepPlaying): the lyrics where the song is by now.
			if (resumeAt is { } resume)
			{
				resumeAt = null;
				if (!IsTimed || Timeline() == null)
				{
					// As far down as they'd have scrolled since the start, at their speed.
					var place = Math.Clamp(StartOffset + ScrollSpeed * resume, 0, MaxOffset(scroller));
					scroller.Offset = new Vector(scroller.Offset.X, OnScreenPixel(place));
					scrollPosition = place;
					shownScrollOffset = scroller.Offset.Y;
					lastStepSeconds = ScrollSeconds;
				}
			}

			// The song's sound file plays: the lyrics go where it is.
			if (FollowMedia(scroller))
			{
				return;
			}

			if (IsTimed && Timeline() is { } points)
			{
				// Where the song's timeline says the lyrics should be now (not a step from where they are).
				var now = playbackStart + ScrollSeconds;
				// Scrolled by hand since the last step (wheel, drag, scroll bar): the song's clock goes
				// along, so playing carries on from there instead of pulling the lyrics back. Not when the
				// layout changed (zoom, resize): then the same time is simply somewhere else.
				if (ReferenceEquals(points, timedPoints) && Math.Abs(scroller.Offset.Y - timedOffset) >= 1)
				{
					now = TimeAt(points, CenterAt(scroller.Offset.Y));
					playbackStart = now - ScrollSeconds;
					StopNudge(); // A gliding nudge was measured from where the lyrics were.
				}

				ShowCurrentPart(now);
				var target = OnScreenPixel(Math.Clamp(OffsetCentering(CenterAt(points, now)), 0, MaxOffset(scroller)));
				scroller.Offset = new Vector(scroller.Offset.X, target);
				timedPoints = points;
				timedOffset = target;
				return;
			}

			// The time since the last step (the clock runs on; it isn't started again at each step).
			var stepNow = ScrollSeconds;
			var seconds = Math.Max(0, stepNow - lastStepSeconds);
			lastStepSeconds = stepNow;

			// The exact position goes on smoothly; what's shown is it on a whole pixel of the screen. Picked
			// up from where the lyrics are when it starts, or when they were scrolled by hand meanwhile.
			if (scrollPosition is not { } position || Math.Abs(scroller.Offset.Y - shownScrollOffset) >= 1)
			{
				position = scroller.Offset.Y;
			}

			// At the end it simply stays there, still playing, until the user stops it.
			position = Math.Min(position + ScrollSpeed * seconds, MaxOffset(scroller));
			scrollPosition = position;
			var y = OnScreenPixel(position);
			if (y != scroller.Offset.Y)
			{
				scroller.Offset = new Vector(scroller.Offset.X, y);
			}

			shownScrollOffset = y;
		}

		/// <summary>
		/// The timeline from the time tags: (seconds, the content's y at the tag), in time order, with y
		/// never going back up. It starts at 0:00 with the top of the lyrics in view. Built after layout,
		/// and again when the view's size changes (lines wrap differently). Null before layout.
		/// </summary>
		private List<(double Seconds, double Y)>? Timeline()
		{
			if (scroller == null || lyricsContent == null || scroller.Extent.Height <= 0)
			{
				return null;
			}

			if (timeline != null && timelineFor == scroller.Viewport && timelineZoom == zoom)
			{
				return timeline;
			}

			var points = new List<(double Seconds, double Y)>();
			foreach (var marker in markers.OrderBy(m => m.Time))
			{
				if (marker.Anchor.TranslatePoint(new Point(0, marker.Anchor.Bounds.Height / 2), lyricsContent) is { } place
				    && (points.Count == 0 || (marker.Time.TotalSeconds > points[^1].Seconds && place.Y >= points[^1].Y)))
				{
					points.Add((marker.Time.TotalSeconds, place.Y * zoom));
				}
			}

			if (points.Count == 0)
			{
				return null;
			}

			// At 0:00 the lyrics are at their start (their top just below the toolbar): the middle of the
			// view shows the content's y there.
			var start = CenterAt(StartOffset);
			if (points[0].Seconds > 0)
			{
				points.Insert(0, (0, Math.Min(start, points[0].Y)));
			}

			// Tags above that would have the lyrics move back down first to put them in the middle. Instead
			// the lyrics move on from the start, to reach the first tag that's further down at its time.
			if (points[0].Y < start)
			{
				points[0] = (points[0].Seconds, start);
				while (points.Count > 1 && points[1].Y <= start)
				{
					points.RemoveAt(1);
				}
			}

			timeline = points;
			timelineFor = scroller.Viewport;
			timelineZoom = zoom;
			return points;
		}

		/// <summary>The content y that should be in the middle of the view at a time; after the last tag, at the last section's pace.</summary>
		private static double CenterAt(List<(double Seconds, double Y)> points, double seconds)
		{
			if (points.Count == 1 || seconds <= points[0].Seconds)
			{
				return points[0].Y;
			}

			for (var i = 1; i < points.Count; i++)
			{
				if (seconds <= points[i].Seconds)
				{
					var (t0, y0) = points[i - 1];
					var (t1, y1) = points[i];
					return y0 + (y1 - y0) * (seconds - t0) / (t1 - t0);
				}
			}

			var (ta, ya) = points[^2];
			var (tb, yb) = points[^1];
			return yb + (yb - ya) / (tb - ta) * (seconds - tb);
		}

		/// <summary>The time at which a content y is in the middle of the view (the reverse of <see cref="CenterAt"/>).</summary>
		private static double TimeAt(List<(double Seconds, double Y)> points, double y)
		{
			if (points.Count == 1 || y <= points[0].Y)
			{
				return points[0].Seconds;
			}

			for (var i = 1; i < points.Count; i++)
			{
				if (y <= points[i].Y)
				{
					var (t0, y0) = points[i - 1];
					var (t1, y1) = points[i];
					return y1 > y0 ? t0 + (t1 - t0) * (y - y0) / (y1 - y0) : t1;
				}
			}

			var (ta, ya) = points[^2];
			var (tb, yb) = points[^1];
			return yb > ya ? tb + (tb - ta) / (yb - ya) * (y - yb) : tb;
		}

		/// <summary>
		/// Dims the lines outside the part being played at the time (from the last time tag passed up to
		/// the next one); null (stopped) shows every line as usual.
		/// </summary>
		private void ShowCurrentPart(double? seconds)
		{
			var part = seconds is { } now && parts.Count > 0
				? Math.Max(0, parts.FindLastIndex(p => p.Seconds <= now))
				: -1;
			if (part == currentPart)
			{
				return;
			}

			currentPart = part;
			var first = part >= 0 ? parts[part].Line : 0;
			var end = part < 0 ? lines.Count : part + 1 < parts.Count ? Math.Max(parts[part + 1].Line, first + 1) : lines.Count;
			for (var i = 0; i < lines.Count; i++)
			{
				lines[i].Opacity = lineOpacities[i] * (part < 0 || (i >= first && i < end) ? 1 : DimmedOpacity);
			}
		}

		/// <summary>
		/// The rendered lyrics' lines and where the timed parts start. A chorus's lines count one by one;
		/// a time tag inside a line starts the part at that line, and so do the headings and empty lines
		/// just above it (a part's heading belongs to it). Tags out of order are left out, as for the scrolling.
		/// </summary>
		private void FindParts(Control content)
		{
			lines = [];
			parts = [];
			currentPart = -1;
			if (content is not StackPanel root)
			{
				return;
			}

			foreach (var child in root.Children)
			{
				if (child is Border { Child: StackPanel chorus })
				{
					lines.AddRange(chorus.Children);
				}
				else
				{
					lines.Add(child);
				}
			}

			lineOpacities = lines.Select(line => line.Opacity).ToList();
			foreach (var marker in markers.OrderBy(m => m.Time))
			{
				var line = LineOf(marker.Anchor);
				while (line > 0 && (lines[line - 1].Classes.Contains(LyricsClasses.Heading) || lines[line - 1].Classes.Contains(LyricsClasses.Gap)))
				{
					line--;
				}

				if (line >= 0 && (parts.Count == 0 || (marker.Time.TotalSeconds > parts[^1].Seconds && line >= parts[^1].Line)))
				{
					parts.Add((marker.Time.TotalSeconds, line));
				}
			}

			// Before the first tag, the lyrics from the top are what's being played.
			if (parts.Count > 0 && parts[0].Line > 0)
			{
				if (parts[0].Seconds > 0)
				{
					parts.Insert(0, (0, 0));
				}
				else
				{
					parts[0] = (0, 0);
				}
			}
		}

		private int LineOf(Control anchor)
		{
			for (StyledElement? element = anchor; element != null; element = element.Parent)
			{
				if (element is Control control && lines.IndexOf(control) is var index and >= 0)
				{
					return index;
				}
			}

			return -1;
		}

		/// <summary>How many bars a nudge moves timed lyrics.</summary>
		public const int NudgeBars = 4;

		/// <summary>
		/// Moves the lyrics on (+1) or back (-1) a little, also while they scroll by themselves. Timed
		/// lyrics (with a tempo) move <see cref="NudgeBars"/> bars along the song's timeline; others one
		/// line, where a chord line with its words counts as one line and blank lines are skipped.
		/// </summary>
		public void Nudge(int direction)
		{
			if (scroller == null || IsEditing || scroller.Extent.Height <= 0 || direction == 0)
			{
				return;
			}

			ScrolledByHand();

			direction = Math.Sign(direction);
			// Measured from where a nudge still gliding will end, so quick presses add up.
			var y = scroller.Offset.Y + NudgeRemaining(time: false);
			if (IsTimed && song.Tempo > 0 && Timeline() is { } points)
			{
				var step = direction * NudgeBars * ChordPro.BeatsPerBar(song.Beat) * 60 / song.Tempo;
				if (scrollTimer.IsEnabled)
				{
					// Playing: the song's clock moves on or back, and the lyrics with it (not before 0:00).
					var now = playbackStart + ScrollSeconds + NudgeRemaining(time: true);
					StartNudge(Math.Max(step, -now), time: true);
				}
				else
				{
					var now = TimeAt(points, CenterAt(y));
					var target = Math.Clamp(OffsetCentering(CenterAt(points, Math.Max(0, now + step))), 0, MaxOffset(scroller));
					StartNudge(target - y, time: false);
				}

				return;
			}

			// The line just below (or above) the top of the view goes to the top. A line only a few
			// pixels away (a margin) is already there.
			const double near = 6;
			// (As offsets: a line at the top is just below the toolbar, as the first line is at the start.)
			var tops = LineTops().Select(top => top * zoom + StartOffset).ToList();
			var lineTarget = direction > 0
				? tops.Where(top => top > y + near).Cast<double?>().FirstOrDefault() ?? MaxOffset(scroller)
				: tops.Where(top => top < y - near).Cast<double?>().LastOrDefault() ?? 0;
			StartNudge(Math.Clamp(lineTarget, 0, MaxOffset(scroller)) - y, time: false);
		}

		/// <summary>To the start of the lyrics (the Home key), also while they scroll by themselves.</summary>
		public void ScrollHome()
		{
			if (IsTimed && scrollTimer.IsEnabled)
			{
				ScrollToStart(); // The song's clock starts again too.
			}
			else
			{
				GlideTo(StartOffset);
			}
		}

		/// <summary>To the end of the lyrics (the End key), also while they scroll by themselves.</summary>
		public void ScrollEnd()
		{
			GlideTo(double.MaxValue);
			ScrolledByHand();
		}

		/// <summary>
		/// A page on (+1) or back (-1): nearly the height of the view, so the last lines stay in sight
		/// (the Page Down and Page Up keys). Also while the lyrics scroll by themselves.
		/// </summary>
		public void ScrollPage(int direction)
		{
			if (scroller != null)
			{
				ScrolledByHand();
				GlideTo(scroller.Offset.Y + NudgeRemaining(time: false) + Math.Sign(direction) * scroller.Viewport.Height * 0.9);
			}
		}

		/// <summary>
		/// Glides the lyrics to the offset (kept within the lyrics). While timed lyrics play they jump
		/// there instead, and the song's clock goes along as for scrolling by hand (see ScrollStep): a
		/// glide would be taken for that at its first step, and dropped.
		/// </summary>
		private void GlideTo(double target)
		{
			if (scroller == null || IsEditing || scroller.Extent.Height <= 0)
			{
				return;
			}

			target = OnScreenPixel(Math.Clamp(target, 0, MaxOffset(scroller)));
			if (IsTimed && scrollTimer.IsEnabled)
			{
				StopNudge();
				scroller.Offset = new Vector(scroller.Offset.X, target);
				return;
			}

			// From where a glide still going will end, so quick presses add up.
			StartNudge(target - (scroller.Offset.Y + NudgeRemaining(time: false)), time: false);
		}

		/// <summary>How long a nudge glides.</summary>
		public static readonly TimeSpan NudgeDuration = TimeSpan.FromMilliseconds(500);

		// A nudge glides (eased in and out) instead of jumping: it moves either the scroll offset by
		// pixels or, while timed lyrics play, the song's clock by seconds. Part of it is applied each frame.
		private readonly DispatcherTimer nudgeTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
		private readonly System.Diagnostics.Stopwatch nudgeClock = new();
		private bool nudgeIsTime;
		private double nudgeTotal;
		private double nudgeApplied;

		/// <summary>What the gliding nudge (of that kind) still has to move.</summary>
		private double NudgeRemaining(bool time) => nudgeTimer.IsEnabled && nudgeIsTime == time ? nudgeTotal - nudgeApplied : 0;

		private void StartNudge(double amount, bool time)
		{
			var rest = NudgeRemaining(time);
			nudgeIsTime = time;
			nudgeTotal = rest + amount;
			nudgeApplied = 0;
			if (Math.Abs(nudgeTotal) < 0.001)
			{
				nudgeTimer.Stop();
				return;
			}

			nudgeClock.Restart();
			nudgeTimer.Start();
			NudgeStep();
		}

		private void NudgeStep()
		{
			var t = Math.Min(1, nudgeClock.Elapsed / NudgeDuration);
			// Ease in and out (cubic): starts and ends softly.
			var eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
			var reached = nudgeIsTime ? nudgeTotal * eased : Math.Round(nudgeTotal * eased); // Whole pixels.
			var step = reached - nudgeApplied;
			nudgeApplied = reached;
			if (t >= 1)
			{
				nudgeTimer.Stop();
			}

			if (nudgeIsTime)
			{
				playbackStart += step;
				if (scrollTimer.IsEnabled)
				{
					ScrollStep();
				}
			}
			else if (scroller != null && step != 0)
			{
				scroller.Offset = new Vector(scroller.Offset.X, Math.Clamp(scroller.Offset.Y + step, 0, MaxOffset(scroller)));
			}
		}

		/// <summary>Drops a gliding nudge (when playing starts or stops, or the lyrics change).</summary>
		private void StopNudge() => nudgeTimer.Stop();

		/// <summary>
		/// Where each line of the lyrics starts (content y, top to bottom): a chord line with its words
		/// is one line, a wrapped line counts once per row, and blank lines and invisible places aren't lines.
		/// </summary>
		private List<double> LineTops()
		{
			var tops = new List<double>();
			if (lyricsContent == null)
			{
				return tops;
			}

			void AddRows(TextBlock block, double top)
			{
				var text = block.Text ?? "";
				var y = top;
				foreach (var row in block.TextLayout.TextLines)
				{
					var start = Math.Min(row.FirstTextSourceIndex, text.Length);
					// Plain lyrics are one text: its empty rows are blank lines.
					if (text.Length == 0 || text.Substring(start, Math.Min(row.Length, text.Length - start)).Trim().Length > 0)
					{
						tops.Add(y);
					}

					y += row.Height;
				}
			}

			if (lines.Count == 0)
			{
				if (lyricsContent is TextBlock plain)
				{
					AddRows(plain, 0);
				}

				return tops;
			}

			foreach (var line in lines)
			{
				if (line.Classes.Contains(LyricsClasses.Gap) || line.Bounds.Height <= 0
				    || line.TranslatePoint(default, lyricsContent) is not { } place)
				{
					continue;
				}

				if (line is TextBlock block && block.Inlines is not { Count: > 0 })
				{
					AddRows(block, place.Y + block.Padding.Top);
				}
				else if (line is TextBlock styled)
				{
					// Styled text (runs): its rows, without looking at the characters.
					var y = place.Y + styled.Padding.Top;
					foreach (var row in styled.TextLayout.TextLines)
					{
						tops.Add(y);
						y += row.Height;
					}
				}
				else
				{
					tops.Add(place.Y);
				}
			}

			return tops;
		}

		/// <summary>Shows the rows' bars once layout has settled (rows wrap with the width).</summary>
		private void ScheduleBars()
		{
			if (barColumn == null || barsPending)
			{
				return;
			}

			barsPending = true;
			Dispatcher.UIThread.Post(() =>
			{
				barsPending = false;
				ShowBars();
			}, DispatcherPriority.Background);
		}

		/// <summary>
		/// The bar of each row with a time tag (bar or time stamp), counted from 1: the tag's time in
		/// whole bars, plus one, so a row tagged [5] shows 5. A row with several tags shows the first;
		/// a tag on a line of its own (no words) goes with the row below it.
		/// </summary>
		private void ShowBars()
		{
			if (barColumn == null || lyricsContent == null || scroller == null || scroller.Extent.Height <= 0)
			{
				return;
			}

			var barSeconds = 60.0 / song.Tempo * ChordPro.BeatsPerBar(song.Beat);
			var rows = BarRows();
			var bars = new List<(double Top, int Bar)>();
			var taken = new HashSet<int>();
			foreach (var marker in markers.OrderBy(m => m.Time))
			{
				if (marker.Anchor.TranslatePoint(new Point(0, marker.Anchor.Bounds.Height / 2), lyricsContent) is not { } place)
				{
					continue;
				}

				// A tag with words: its row. One on a line of its own (an empty mark where the rows
				// meet): the row below.
				var row = marker.Anchor.Bounds.Height > 0
					? rows.FindIndex(r => place.Y >= r.Top - 0.5 && place.Y <= r.Bottom + 0.5)
					: -1;
				if (row < 0)
				{
					row = rows.FindIndex(r => r.Top >= place.Y - 0.5 && r.Bottom > place.Y + 0.5);
				}

				if (row >= 0 && taken.Add(row))
				{
					bars.Add((Math.Round(rows[row].TextY - LyricLineHeight / 2), (int)Math.Round(marker.Time.TotalSeconds / barSeconds) + 1));
				}
			}

			bars.Sort((a, b) => a.Top.CompareTo(b.Top));
			if (bars.SequenceEqual(shownBars))
			{
				return;
			}

			shownBars = bars;
			barColumn.Children.Clear();
			foreach (var (top, bar) in bars)
			{
				var label = new TextBlock
				{
					Text = bar.ToString(System.Globalization.CultureInfo.InvariantCulture),
					FontSize = 14,
					Width = BarColumnWidth,
					Height = LyricLineHeight,
					LineHeight = LyricLineHeight,
					TextAlignment = TextAlignment.Right,
					Opacity = 0.5,
					IsHitTestVisible = false,
				};
				Canvas.SetTop(label, top);
				barColumn.Children.Add(label);
			}
		}

		/// <summary>
		/// The rows of the lyrics, headings included (a wrapped line has several), top to bottom: where
		/// each starts and ends, and where its bar goes: the middle of its chords on a chord line, else of
		/// its words.
		/// </summary>
		private List<(double Top, double Bottom, double TextY)> BarRows()
		{
			var rows = new List<(double Top, double Bottom, double TextY)>();
			if (lyricsContent == null)
			{
				return rows;
			}

			foreach (var line in lines)
			{
				if (line.Classes.Contains(LyricsClasses.Gap) || line.Bounds.Height <= 0
				    || line.TranslatePoint(default, lyricsContent) is not { } place)
				{
					continue;
				}

				if (line is TextBlock block)
				{
					var y = place.Y + block.Padding.Top;
					foreach (var row in block.TextLayout.TextLines)
					{
						rows.Add((y, y + row.Height, y + row.Height / 2));
						y += row.Height;
					}
				}
				else if (line is Panel panel)
				{
					// A chord line: its pieces in rows (it wraps between words). A row's pieces end at
					// its bottom; a word without a chord starts lower (its margin is the chord's room).
					foreach (var row in panel.Children.Where(child => child.IsVisible)
						         .GroupBy(child => Math.Round(child.Bounds.Bottom))
						         .OrderBy(group => group.Key))
					{
						var top = place.Y + row.Min(child => child.Bounds.Top - child.Margin.Top);
						var bottom = place.Y + row.Max(child => child.Bounds.Bottom);
						// The bar level with the chords (the room above the words); with no chords in the row, with the words.
						var chordRoom = bottom - top - LyricLineHeight;
						rows.Add((top, bottom, chordRoom > 1 ? top + chordRoom / 2 : bottom - LyricLineHeight / 2));
					}
				}
			}

			return rows;
		}

		/// <summary>Whether the lyrics are scrolled all the way to the bottom (or fit without scrolling).</summary>
		public bool IsAtEnd => scroller is { } viewer && viewer.Offset.Y >= MaxOffset(viewer) - 1;

		private static double MaxOffset(ScrollViewer viewer) => Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);

		protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
		{
			base.OnDetachedFromVisualTree(e);
			LyricsHeader.Changed -= OnLyricsHeaderChanged;
			DisplaySettings.CapoModeChanged -= OnCapoModeChanged;
			DisplaySettings.TransposeButtonChanged -= OnCapoModeChanged;
			UserSettings.Changed -= OnCapoModeChanged;
			DisplaySettings.ChordGridButtonChanged -= OnChordGridButtonChanged;
			UserSettings.Changed -= OnChordGridButtonChanged;
			clockTimer.Stop();
			if (App.SoundStore is { } sounds)
			{
				sounds.PlayingChanged -= OnSoundPlayingChanged;
			}

			// Left for another page while playing: the play goes on (its clock, its sound file, the band's play),
			// and the lyrics go on from where the song is when they show again.
			if (scrollTimer.IsEnabled)
			{
				HoldPlay();
			}

			scrollTimer.Stop();
			StopNudge();
			// A sound started here stops with the song (going to the next one, say); where it was is
			// remembered, for when this song is shown again before another one. Not when it plays on
			// while the lyrics are left for a while (see KeepPlaying).
			if (startedSound && heldPlay == null && !KeepPlaying)
			{
				startedSound = false;
				RememberSoundPosition();
				App.SoundStore?.Stop();
			}
		}

		/// <summary>The band's lyrics header changed: the lyrics again with it (not while editing: the editor keeps what's typed).</summary>
		private void OnLyricsHeaderChanged()
		{
			if (!IsEditing)
			{
				ShowLyrics();
			}
		}

		// The lyrics' rows as last drawn, with their lines in the text shown (header included), how many of
		// those lines are the header's, and whether the lyrics are the member's own (see MarkBarAsync).
		private IReadOnlyList<(Control Row, int Line)> shownRows = [];
		private int headerLines;
		private bool rowsAreMine;

		private void ShowLyrics()
		{
			StopNudge();
			shownRows = [];
			var lyrics = ShownLyrics;
			var hasLyrics = !string.IsNullOrWhiteSpace(lyrics);
			Control text;
			markers = [];
			timeline = null;
			// The chord grid button only for lyrics with chords; highlighted while the grid is on.
			// Lyrics with chords, or bar lines ("|"), can be shown as a chord grid.
			var hasChords = hasLyrics && (ChordPro.IsChordPro(lyrics) || ChordPro.HasBarLines(lyrics));
			// The button only when the member wants it (Settings); without it, no grid (it couldn't be left).
			var gridButton = DisplaySettings.ChordGridButton;
			var grid = hasChords && ChordGrid && gridButton;
			chordGridButton.IsVisible = hasChords && gridButton;
			shownGridButton = gridButton;
			ShowMySettingButtons(hasChords);
			if (grid)
			{
				chordGridButton.Classes.Add("accent");
				chordGridButton.ClearValue(BackgroundProperty);
			}
			else
			{
				chordGridButton.Classes.Remove("accent");
				chordGridButton.Background = Brushes.Transparent;
			}

			ToolTip.SetTip(chordGridButton, grid ? L.T("Show chords over the words") : L.T("Show a chord grid (chords only, by bar)"));

			// The band's header in front of the lyrics, so it scrolls, zooms and transposes with them.
			// Its [$key] is the key the lyrics are written in, as a chord moved with theirs; $key is the
			// playing key moved by the member's transpose, and $capo that transpose.
			var shown = hasLyrics
				? LyricsHeader.Prepend(LyricsHeader.Definition(LyricsHeader.Current), song, string.IsNullOrWhiteSpace(song.OriginalKey) ? song.PlayingKey : song.OriginalKey, lyrics, mySetting.ActiveTranspose)
				: lyrics;
			if (hasLyrics && ChordPro.HasFormatting(shown))
			{
				// Chords above the words they belong to (or the chord grid), headings, notes, and time tags for the scrolling.
				// The lyrics are written in the original key; the chords are shown in the playing key, moved
				// by the member's own transpose.
				var transposed = Transpose.Chords(shown, Transpose.Semitones(song.OriginalKey, song.PlayingKey) + mySetting.ActiveTranspose, ShownKey);
				var rendered = ChordPro.Render(transposed, fontSize: 24, lineHeight: 36, song.Tempo, song.Beat, chordGrid: grid);
				text = rendered.Content;
				markers = rendered.Markers;
				// For Ctrl+click (see MarkBarAsync): the rows, the header's lines in front of the lyrics, and whose lyrics.
				shownRows = rendered.Rows;
				headerLines = shown.Replace("\r\n", "\n").Split('\n').Length - lyrics.Replace("\r\n", "\n").Split('\n').Length;
				rowsAreMine = mySetting.HasLyrics && !ShowGroupLyrics;
			}
			else if (hasLyrics)
			{
				text = new TextBlock { Text = lyrics, FontSize = 24, LineHeight = 36, TextWrapping = TextWrapping.Wrap };
			}
			else
			{
				// No lyrics yet: the page as with lyrics, the band's header first, and where the lyrics would
				// start, that there are none yet (and the globe to find them online).
				var parts = new StackPanel();
				var header = SongHeader();
				if (header.Length > 0)
				{
					parts.Children.Add(ChordPro.HasFormatting(header)
						? ChordPro.Render(Transpose.Chords(header, Transpose.Semitones(song.OriginalKey, song.PlayingKey) + mySetting.ActiveTranspose, ShownKey), fontSize: 24, lineHeight: 36, song.Tempo, song.Beat).Content
						: new TextBlock { Text = header, FontSize = 24, LineHeight = 36, TextWrapping = TextWrapping.Wrap });
				}

				parts.Children.Add(new TextBlock
				{
					Text = L.T("There are no lyrics for this song yet. Add them with the pencil button."),
					FontSize = 24,
					LineHeight = 36,
					Opacity = 0.7,
					TextWrapping = TextWrapping.Wrap,
					// The empty line between the header and the lyrics.
					Margin = new Thickness(0, header.Length > 0 ? 36 : 0, 0, 0),
				});
				text = parts;

				// The globe, to find them online and bring them into the editor (a stored song's;
				// shown before the page connects to it, as the lyrics are made when the view is).
				if (song.Id != Guid.Empty && !WithoutToolbar)
				{
					var findOnline = new Button
					{
						Content = new StackPanel
						{
							Orientation = Orientation.Horizontal,
							Spacing = 6,
							Children = { AppIcons.Create(AppIcons.FindOnline, 18), new TextBlock { Text = L.T("Find online…"), VerticalAlignment = VerticalAlignment.Center } },
						},
						HorizontalAlignment = HorizontalAlignment.Left,
					};
					ToolTip.SetTip(findOnline, L.T("Searches for the song's lyrics online; the ones you pick go into the editor, to save"));
					findOnline.Click += (_, _) => FindOnlineRequested?.Invoke();
					findOnline.Margin = new Thickness(0, 12, 0, 0);
					parts.Children.Add(findOnline);
				}
			}

			text.Margin = new Thickness(0, 0, 0, 48);
			lyricsContent = text;
			FindParts(text);

			// Timed lyrics with a tempo: each row's bar, just left of it.
			Control content = text;
			barColumn = null;
			shownBars = [];
			// The column's room is kept without bars too, so all songs' lyrics start at the same place.
			var column = new Canvas { Width = BarColumnWidth, Margin = new Thickness(0, 0, 12, 0), ClipToBounds = false };
			Grid.SetColumn(text, 1);
			content = new Grid
			{
				ColumnDefinitions = new ColumnDefinitions("Auto,*"),
				Children = { column, text },
				// As wide as the song's widest line (still wrapping when that's wider than the view), in
				// the middle; the chord grid takes the whole width (its columns share it).
				HorizontalAlignment = grid ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
			};
			if (markers.Count > 0 && song.Tempo > 0)
			{
				barColumn = column;
				text.SizeChanged += (_, _) => ScheduleBars();
			}

			// The song shown again in the same view (transposed, another header, the chord grid on or off…):
			// in the same scroll view, where it was (no new view starting at the top, which would flicker).
			if (scroller is { } shownIn && zoomHost != null && positioned && body.Content == shownIn)
			{
				KeepPlace(shownIn, content, grid);
			}
			else
			{
				// Centred too (outside the zoom): the zoom lays its content out from the left, at the content's own size.
				// Room above and below (outside the zoom, so the same at any zoom), half the view's height once
				// laid out (see UpdateOverscroll): the first and last lines can scroll to the middle of the view.
				// They start with the first line just below the toolbar (the song's title is hidden with lyrics).
				overscroll = 0;
				overscrollBottom = 0;
				positioned = false;
				zoomHost = new LayoutTransformControl
				{
					LayoutTransform = new ScaleTransform(zoom, zoom),
					Child = content,
					HorizontalAlignment = grid ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
					// Hidden until the room above them is known and they're at their start (see UpdateOverscroll),
					// which is only after they've been laid out once: else they'd first show at the top.
					Opacity = 0,
				};
				var scroller = new ScrollViewer
				{
					// Transparent, so a tap anywhere in the lyrics area counts, not only on the letters.
					Background = Brushes.Transparent,
					Content = zoomHost,
				};
				AddZoomGestures(scroller);
				AddMouseDrag(scroller);
				// Scrolled by hand (wheel or touchpad, a drag, the scroll bar): the song's sound file goes along.
				scroller.AddHandler(PointerWheelChangedEvent, (_, _) =>
				{
					if (!wheelZooms)
					{
						ScrolledByHand();
					}
				}, RoutingStrategies.Bubble, handledEventsToo: true);
				scroller.AddHandler(InputElement.ScrollGestureEvent, (_, _) => ScrolledByHand(), RoutingStrategies.Bubble, handledEventsToo: true);
				scroller.AddHandler(Avalonia.Controls.Primitives.Thumb.DragDeltaEvent, (_, _) => ScrolledByHand(), RoutingStrategies.Bubble, handledEventsToo: true);
				// The timeline depends on the view's height too, and so does the room above and below the lyrics.
				scroller.SizeChanged += (_, e) =>
				{
					// Another width: the lyrics centred anew at their own width (see KeepPlace).
					if (e.WidthChanged && zoomHost != null)
					{
						zoomHost.MinWidth = 0;
					}

					ScheduleBars();
				};
				scroller.PropertyChanged += (_, e) =>
				{
					if (e.Property == ScrollViewer.ViewportProperty)
					{
						FitToViewWidth();
						// Right after this layout pass (changing the room lays the view out again).
						Dispatcher.UIThread.Post(() => UpdateOverscroll(), DispatcherPriority.Loaded);
					}
				};
				// A tap (not a drag to scroll) toggles focus mode.
				scroller.Tapped += (_, e) =>
				{
					e.Handled = true;
					// The end of a drag with the mouse (see AddMouseDrag) isn't a tap.
					if (mouseDragged)
					{
						mouseDragged = false;
						return;
					}

					// In focus mode a tap leaves it; else the song goes to the line tapped (see GoToLine),
					// and where it can't, a tap toggles focus mode as before.
					if (inFocusMode || lyricsContent == null || !GoToLine(e.GetPosition(lyricsContent)))
					{
						FocusModeToggled?.Invoke();
					}
					else
					{
						// Once the view is there (after this layout pass), so the place sent is the new one.
						Dispatcher.UIThread.Post(() => PlayPositionChosen?.Invoke(), DispatcherPriority.Background);
					}
				};
				body.Content = scroller;
				this.scroller = scroller;
			}
			// The capo's button back in its place among the lyrics' tools (the editor had it).
			if (!lyricsActions.Children.Contains(transposeButton))
			{
				(transposeButton.Parent as Panel)?.Children.Remove(transposeButton);
				lyricsActions.Children.Insert(Math.Max(0, lyricsActions.Children.IndexOf(chordGridButton)), transposeButton);
			}

			titleActions.Content = lyricsActions;
			bringIntoEditor = null; // The editor's closed.
			ShowMySettingButtons(hasChords);
			// The link may have been changed in the editor.
			showMediaLink();
			addDroppedSound = addSoundBesidePencil;
			addDroppedLink = addLinkBesidePencil;
			editHeader = null;
			ShowTitle();
			// The editor closed (saved or cancelled) while the play went on: the lyrics go on from where the song is.
			ResumeHeldPlay();
		}

		/// <summary>
		/// Keeps the lyrics no wider than the view (at their zoom): a line that can't wrap (e.g. guitar tab,
		/// in a fixed-width font) then runs past the view's right edge only, every line starting at its left.
		/// Wider, the lyrics would be centred past both edges, cutting off the start of every line.
		/// </summary>
		private void FitToViewWidth()
		{
			if (scroller is { } viewer && zoomHost?.Child is Control content && viewer.Viewport.Width > 0 && zoom > 0)
			{
				content.MaxWidth = viewer.Viewport.Width / zoom;
			}
		}

		/// <summary>
		/// Shows the lyrics' new content in the scroll view they're in, where they were: at their start if
		/// they were there, else with the same part of them in the middle of the view (as a share of their
		/// height: the lines may wrap otherwise now). Playing in time, the song's clock places them anyway.
		/// </summary>
		private void KeepPlace(ScrollViewer viewer, Control content, bool grid)
		{
			var atStart = viewer.Offset.Y <= StartOffset + 1;
			var anchor = viewer.Viewport.Height / 2;
			var oldHeight = viewer.Extent.Height - overscroll - overscrollBottom;
			var share = oldHeight > 0 ? (viewer.Offset.Y + anchor - overscroll) / oldHeight : 0;
			// Not moving sideways either: centred at the widest they've been (moved chords make the lines a
			// little wider or narrower, which would centre them anew each time), the lines at its left.
			if (!grid)
			{
				zoomHost!.MinWidth = Math.Min(Math.Max(zoomHost.MinWidth, zoomHost.Bounds.Width), viewer.Viewport.Width);
				content.HorizontalAlignment = HorizontalAlignment.Left;
			}
			else
			{
				zoomHost!.MinWidth = 0;
			}

			zoomHost.Child = content;
			zoomHost.HorizontalAlignment = grid ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
			FitToViewWidth();
			viewer.UpdateLayout();
			if (scrollTimer.IsEnabled && IsTimed)
			{
				return;
			}

			var newHeight = viewer.Extent.Height - overscroll - overscrollBottom;
			var offset = atStart ? StartOffset : Math.Round(share * newHeight + overscroll - anchor);
			viewer.Offset = new Vector(viewer.Offset.X, Math.Clamp(offset, 0, MaxOffset(viewer)));
		}

		/// <summary>
		/// How much of a pinch's change in size goes to the zoom: 1 follows the fingers exactly, which
		/// is too touchy for lyrics; 0.6 needs a wider pinch for the same change.
		/// </summary>
		private const double PinchDamping = 0.6;

		/// <summary>The longest pause (ms) between wheel steps of one gesture (a scroll with its inertia, or a zoom).</summary>
		private const ulong WheelGestureGap = 200;

		// The wheel gesture going on: when its last step came, and whether it zooms (else it scrolls).
		private ulong lastWheelTimestamp;
		private bool wheelZooms;

		/// <summary>Pinch (touch screen or touchpad) and Ctrl/⌘ + mouse wheel zoom the lyrics.</summary>
		// A drag with the mouse on the lyrics (see AddMouseDrag): where it started and the scroll offset
		// then, while the button is down; and whether it has scrolled (so its release isn't a tap).
		private Point? mouseDragStart;
		private double mouseDragOffset;
		private bool mouseDragging;
		private bool mouseDragged;

		/// <summary>
		/// The lyrics scroll with a drag of the mouse (the left button held), as with a finger: once it's
		/// moved a few pixels more up or down than sideways, the lyrics follow it until the button is let
		/// go. Mostly sideways it's left to the swipe to another song (see HomeView), which then holds the
		/// pointer. It counts as scrolling by hand (the song's sound file goes along), and its release isn't
		/// a tap (focus mode stays as it is).
		/// </summary>
		private void AddMouseDrag(ScrollViewer viewer)
		{
			// Before a press on a line or button inside handles it, and also when one did.
			viewer.AddHandler(PointerPressedEvent, (_, e) =>
			{
				mouseDragStart = null;
				mouseDragging = false;
				mouseDragged = false;
				// Ctrl (⌘) and the left button, while one of the song's sound files plays: the line clicked
				// gets the bar the song is at in it (see MarkBarAsync). Otherwise it's a click as any.
				if ((e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
				    && e.GetCurrentPoint(viewer).Properties.IsLeftButtonPressed && !IsEditing && lyricsContent != null && PlayingSound != null)
				{
					e.Handled = true;
					mouseDragged = true; // Not a tap (focus mode stays).
					_ = MarkBarAsync(e.GetPosition(lyricsContent));
					return;
				}
				if (e.Pointer.Type == PointerType.Mouse && e.GetCurrentPoint(viewer).Properties.IsLeftButtonPressed && !IsEditing)
				{
					mouseDragStart = e.GetPosition(viewer);
					mouseDragOffset = viewer.Offset.Y;
				}
			}, RoutingStrategies.Tunnel, handledEventsToo: true);

			viewer.AddHandler(PointerMovedEvent, (_, e) =>
			{
				if (mouseDragStart is not { } start || e.Pointer.Type != PointerType.Mouse)
				{
					return;
				}

				// Taken by something outside the lyrics meanwhile (a swipe to another song holds the pointer):
				// not a scroll. (A press is held by what was pressed, e.g. a line of the lyrics: that's ours.)
				if (e.Pointer.Captured is Visual holder && holder != viewer && !viewer.IsVisualAncestorOf(holder))
				{
					mouseDragStart = null;
					return;
				}

				var at = e.GetPosition(viewer);
				var dx = at.X - start.X;
				var dy = at.Y - start.Y;
				if (!mouseDragging)
				{
					if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < MouseDragLock || Math.Abs(dy) < Math.Abs(dx))
					{
						return;
					}

					mouseDragging = true;
					mouseDragged = true;
					e.Pointer.Capture(viewer);
				}

				e.Handled = true;
				viewer.Offset = new Vector(viewer.Offset.X, Math.Clamp(mouseDragOffset - dy, 0, MaxOffset(viewer)));
				ScrolledByHand();
			}, RoutingStrategies.Tunnel, handledEventsToo: true);

			void End(PointerEventArgs e)
			{
				if (mouseDragging)
				{
					e.Pointer.Capture(null);
				}

				mouseDragStart = null;
				mouseDragging = false;
			}

			viewer.AddHandler(PointerReleasedEvent, (_, e) => End(e), RoutingStrategies.Tunnel, handledEventsToo: true);
			viewer.AddHandler(PointerCaptureLostEvent, (_, _) =>
			{
				mouseDragStart = null;
				mouseDragging = false;
			}, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
		}

		// How far a press moves before it counts as a drag (as the swipe's lock, see HomeView).
		private const double MouseDragLock = 5;

		/// <summary>
		/// Ctrl (⌘) + click on a line of the lyrics: the line starts at the bar the song is at now (the next
		/// one in a bar's last quarter, so a click a little early or late still marks the bar the line begins in):
		/// a bar mark such as [12] at its start, instead of a time or bar mark there before. Saved to the
		/// lyrics shown (the band's, or the member's own), which are then shown with it, the scrolling
		/// following the song's timeline from it. Only while one of the song's sound files plays (the bar
		/// is where it is in the recording); not on the header.
		/// </summary>
		/// <param name="at">Where it was clicked, in the lyrics' content.</param>
		private async Task MarkBarAsync(Point at)
		{
			if (lyricsContent == null || shownRows.Count == 0)
			{
				return;
			}

			if (SongSeconds is not { } seconds || song.Tempo <= 0)
			{
				ShowProblemAt(mediaButtons, song.Tempo <= 0
					? L.T("The song needs a tempo for bar marks.")
					: L.T("Play the song, then Ctrl+click (⌘+click) the line that's being sung: it gets the bar the song is at."));
				return;
			}

			var line = (RowAt(at)?.Line ?? -1) - headerLines;
			var text = (rowsAreMine ? mySetting.Lyrics : song.Lyrics).Replace("\r\n", "\n");
			var lines = text.Split('\n');
			if (line < 0 || line >= lines.Length)
			{
				return; // The header (or nothing).
			}

			// The bar it's in; in its last quarter, the next one (clicked a little early, for the line's first beat).
			var beatsPerBar = Math.Max(1, ChordPro.BeatsPerBar(song.Beat));
			var bars = Math.Max(0, seconds * song.Tempo / 60 / beatsPerBar);
			var bar = (int)Math.Floor(bars) + 1 + (bars - Math.Floor(bars) >= 0.75 ? 1 : 0);
			lines[line] = $"[{bar}]" + LeadingTimeTags().Replace(lines[line], "");
			var changed = string.Join("\n", lines);
			try
			{
				if (rowsAreMine)
				{
					if (SaveMySetting is not { } saveMine)
					{
						return;
					}

					var mine = mySetting with { Lyrics = changed };
					await saveMine(mine);
					mySetting = mine;
				}
				else
				{
					song = await saveSong(song with { Lyrics = changed });
					SongSaved?.Invoke(song);
				}
			}
			catch (Exception ex)
			{
				ShowProblemAt(mediaButtons, L.T("Couldn't save the bar mark. {0}", ex.Message));
				return;
			}

			ShowLyrics();
		}

		/// <summary>The row of the lyrics at <paramref name="at"/> (in the lyrics' content): the last one starting at or above it; null when none.</summary>
		private (Control Row, int Line)? RowAt(Point at)
		{
			(Control Row, int Line)? found = null;
			foreach (var row in shownRows)
			{
				if (lyricsContent != null && row.Row.TranslatePoint(default, lyricsContent) is { } top && top.Y <= at.Y + 0.5)
				{
					found = row;
				}
			}

			return found;
		}

		/// <summary>
		/// A click (or tap) on a line: the song goes there, the lyrics and its sound file alike. Where the
		/// line is in the song: by the song's timeline when it has time or bar marks, else by how far down
		/// the lyrics it is, matched to the sound file between its start and stop (as the lyrics follow
		/// it). While a sound file plays it jumps there (the lyrics follow); while the lyrics scroll by
		/// the clock they go on from the line; stopped, the line goes to the middle of the view, and
		/// the sound file starts there when played. False when there's no line there.
		/// </summary>
		/// <param name="at">Where it was clicked, in the lyrics' content.</param>
		private bool GoToLine(Point at)
		{
			if (scroller is not { } viewer || RowAt(at) is not { } row || row.Row.TranslatePoint(default, lyricsContent!) is not { } rowTop)
			{
				return false;
			}

			// The line's middle in the scrolled content (zoomed, as the timeline counts it).
			var lineY = (rowTop.Y + row.Row.Bounds.Height / 2) * zoom;
			var playing = IsAutoScrolling || SongSoundPlays;
			// The scroll offset that puts the line where the song is read: the middle of the view, playing or
			// stopped (as far as the lyrics can scroll; stopped, there's no room past their ends).
			var offset = Math.Clamp(OffsetCentering(lineY), 0, MaxOffset(viewer));
			double? seconds = IsTimed && Timeline() is { } points ? TimeAt(points, lineY) : null;

			// The sound file's place for the line: its time, else its share of the lyrics (as FollowMedia maps it).
			double? SoundSeconds(SoundFile sound, double? duration)
			{
				var start = sound.Start ?? 0;
				if (seconds is { } time)
				{
					return start + time;
				}

				var end = sound.Stop ?? duration;
				var range = MaxOffset(viewer) - StartOffset;
				return end is { } last && last > start && range > 0
					? start + Math.Clamp((offset - StartOffset) / range, 0, 1) * (last - start)
					: null;
			}

			if (PlayingSound is { } sound && App.SoundStore is { } sounds)
			{
				if (SoundSeconds(sound, sounds.Duration?.TotalSeconds) is not { } place)
				{
					return false;
				}

				sounds.Seek(TimeSpan.FromSeconds(place));
				handScrolledAt = long.MinValue / 2; // The lyrics follow it at once.
				return true;
			}

			if (IsAutoScrolling && seconds is { } now)
			{
				// Timed lyrics: the song's clock goes there (the lyrics follow it).
				playbackStart = now - ScrollSeconds;
				return true;
			}

			viewer.Offset = new Vector(viewer.Offset.X, offset);
			scrollPosition = null;
			ScrolledByHand();
			// Stopped: the song's sound file starts there when played (where it's known).
			if (!playing && ActiveSound is { } active && SoundSeconds(active, null) is { } from)
			{
				soundResume = (song.Id, active.Id, TimeSpan.FromSeconds(from));
			}

			return true;
		}

		// The editor's tools for all chords a semitone down and up: a minus and a plus.
		private static string MinusIcon => AppIcons.Load("minus");
		private static string PlusIcon => AppIcons.Load("add");

		// Time and bar marks at a line's start ("[1:23]", "[12]", "[+1]", one or more), with the spaces after them.
		[System.Text.RegularExpressions.GeneratedRegex(@"^\s*(?:\[(?:\+?\d+(?::\d+(?:\.\d+)?)?)\]\s*)+")]
		private static partial System.Text.RegularExpressions.Regex LeadingTimeTags();

		private void AddZoomGestures(ScrollViewer viewer)
		{
			viewer.GestureRecognizers.Add(new PinchGestureRecognizer());
			viewer.AddHandler(InputElement.PinchEvent, (_, e) =>
			{
				if (!pinching)
				{
					pinching = true;
					pinchStartZoom = pendingZoom ?? zoom; // The pinch's scale is from where it started.
				}

				e.Handled = true;
				RequestZoom(pinchStartZoom * Math.Pow(e.Scale, PinchDamping), e.ScaleOrigin.Y);
			});
			viewer.AddHandler(InputElement.PinchEndedEvent, (_, _) => pinching = false);
			// macOS touchpads: a magnify gesture, its delta the change (0.1 = 10 % bigger).
			viewer.AddHandler(InputElement.PointerTouchPadGestureMagnifyEvent, (_, e) =>
			{
				e.Handled = true;
				RequestZoom((pendingZoom ?? zoom) * Math.Pow(1 + e.Delta.X, PinchDamping), e.GetPosition(viewer).Y);
			});
			// Before the scroll viewer scrolls with it. Zoom or scroll is decided once per wheel gesture
			// (wheel steps close together): by Ctrl/⌘ at its first step. So a quick scroll's inertia that
			// goes on after Ctrl/⌘ is pressed keeps scrolling, and a zoom keeps zooming to its end.
			viewer.AddHandler(PointerWheelChangedEvent, (_, e) =>
			{
				var newGesture = e.Timestamp - lastWheelTimestamp > WheelGestureGap;
				lastWheelTimestamp = e.Timestamp;
				if (newGesture)
				{
					wheelZooms = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
				}

				if (!wheelZooms || e.Delta.Y == 0)
				{
					return;
				}

				e.Handled = true;
				// A mouse wheel's notch (1) is 10 %. A touchpad's pinch on Windows comes as many small
				// wheel steps with Ctrl: each counts for its size (damped like a pinch), not a whole notch.
				var notches = Math.Clamp(e.Delta.Y, -1, 1);
				if (Math.Abs(notches) < 1)
				{
					notches *= PinchDamping;
				}

				RequestZoom((pendingZoom ?? zoom) * Math.Pow(1.1, notches), e.GetPosition(viewer).Y);
			}, RoutingStrategies.Tunnel);
		}

		/// <summary>
		/// Zooms the lyrics, keeping what's at <paramref name="anchorY"/> (in the view) in place. Quick
		/// changes (a pinch sends many) are applied together, once per layout.
		/// </summary>
		private void RequestZoom(double value, double anchorY)
		{
			value = Math.Clamp(value, MinZoom, MaxZoom);
			var first = pendingZoom == null;
			pendingZoom = value;
			pendingZoomAnchor = anchorY;
			if (first)
			{
				Dispatcher.UIThread.Post(ApplyZoom, DispatcherPriority.Input);
			}
		}

		private void ApplyZoom()
		{
			if (pendingZoom is not { } value || scroller == null || zoomHost == null)
			{
				pendingZoom = null;
				return;
			}

			pendingZoom = null;
			if (Math.Abs(value - zoom) < 0.001)
			{
				return;
			}

			// Where the anchor is, as a share of the lyrics' height: the lines rewrap, so this keeps the
			// same words there better than scaling the offset.
			var anchor = Math.Clamp(pendingZoomAnchor, 0, scroller.Viewport.Height);
			// (Of the lyrics themselves: the room above and below them doesn't zoom.)
			var lyricsHeight = scroller.Extent.Height - overscroll - overscrollBottom;
			var share = lyricsHeight > 0 ? (scroller.Offset.Y + anchor - overscroll) / lyricsHeight : 0;
			zoom = value;
			LyricsZoom = value;
			// Another size: centred anew at their own width (see KeepPlace).
			zoomHost.MinWidth = 0;
			zoomHost.LayoutTransform = new ScaleTransform(zoom, zoom);
			FitToViewWidth();
			scroller.UpdateLayout();
			if (!scrollTimer.IsEnabled || !IsTimed)
			{
				scroller.Offset = new Vector(scroller.Offset.X, Math.Clamp(Math.Round(share * (scroller.Extent.Height - overscroll - overscrollBottom) + overscroll - anchor), 0, MaxOffset(scroller)));
			}

			ScheduleBars();
		}

		/// <summary>
		/// Once the song is saved with a sound file kept here as its new media link, the file goes to
		/// the server too, for the band's other devices (see <see cref="SoundSync"/>). Done after the
		/// save, as a new song only gets its id then.
		/// </summary>
		private static void UploadNewSound(string previousLink, SongDetails saved)
		{
			var before = MediaLinks.SoundsOf(previousLink).Select(sound => sound.Id).ToHashSet();
			foreach (var sound in MediaLinks.SoundsOf(saved.MediaLink).Where(sound => !before.Contains(sound.Id)))
			{
				SoundSync.Upload(saved.Id, sound.Id);
			}
		}

		/// <summary>A media icon (see <see cref="MediaLinks.Icon"/>) at the size of the toolbar's media buttons: 0.7 of its own.</summary>
		private static Control ToolbarMediaIcon(Control icon)
		{
			icon.Width = Math.Round(icon.Width * 0.7);
			icon.Height = Math.Round(icon.Height * 0.7);
			return icon;
		}

		/// <summary>
		/// A song's media buttons (beside the pencil, and in the editor beside Save): one for each of its
		/// media links (see <see cref="MediaLinks.Split"/>): a recording to listen to or watch, or a sound
		/// file kept on this device (see <see cref="ISoundStore"/>), whose button turns the media player
		/// on or off for it (see <see cref="ToggleMedia"/>): on, it plays and stops with the lyrics (on from
		/// where it stopped, until another song is shown), which follow it (see <see cref="FollowMedia"/>),
		/// and the playback toolbar shows its progress, speed and pitch. Each shows Spotify's or YouTube's icon, a waveform for
		/// a sound file, else a note. A longclick (or right-click) on one shows a menu: remove that link,
		/// and add another: search Spotify or YouTube for the song (its name and artist: the
		/// song's, else the one the lyrics name), paste a link from the clipboard, or pick a sound file. A song
		/// without links has one note button, which shows that menu. Links and sound files can also be
		/// dropped anywhere on the view (see <see cref="OnMediaDropped"/>), and links pasted with
		/// Ctrl/⌘+V (see <see cref="PasteMediaAsync"/>).
		/// </summary>
		/// <param name="getLinks">The media link field now (one link per line).</param>
		/// <param name="setLinks">Sets the media link field (in the editor until Save; beside the pencil, saved at once).</param>
		/// <param name="showProblem">Says what went wrong (e.g. the browser couldn't be opened), at the control.</param>
		/// <returns>
		/// The buttons; what to call when the links were changed elsewhere (to show them); what keeps a
		/// sound file on the device and adds it (for one dropped on the view); and what adds a link.
		/// </returns>
		private (StackPanel Buttons, Action ShowLinks, Func<IStorageFile, Task> AddSound, Func<string, Task> AddLink) MediaButtons(
			Func<string> getLinks, Func<string, Task> setLinks, Func<string> name, Func<string> lyrics, Func<string> artist, Action<Control, string> showProblem,
			Action<SoundFile, string>? openWaveform = null)
		{
			var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
			var sounds = App.SoundStore;

			// Problems from a drop or a paste are shown at the first button.
			Control Anchor() => buttons.Children.Count > 0 ? buttons.Children[0] : buttons;

			void ShowLinks()
			{
				buttons.Children.Clear();
				var links = MediaLinks.Split(getLinks());
				if (links.Count == 0)
				{
					buttons.Children.Add(EmptyButton());
				}

				foreach (var link in links)
				{
					buttons.Children.Add(LinkButton(link));
				}
			}

			// The waveform turns into a stop sign while its sound plays, whoever started it.
			void OnPlayingChanged() => Dispatcher.UIThread.Post(ShowLinks);
			// A Spotify or YouTube link started or stopped in the app's player: its button is checked or not.
			MediaPlayerLayer? players = null;
			buttons.AttachedToVisualTree += (_, _) =>
			{
				players = MediaPlayerLayer.Current;
				if (sounds != null)
				{
					sounds.PlayingChanged += OnPlayingChanged;
				}

				if (players != null)
				{
					players.SourceChanged += OnPlayingChanged;
				}

				ShowLinks();
			};
			buttons.DetachedFromVisualTree += (_, _) =>
			{
				if (sounds != null)
				{
					sounds.PlayingChanged -= OnPlayingChanged;
				}

				if (players != null)
				{
					players.SourceChanged -= OnPlayingChanged;
				}
			};

			// As big as the toolbar's other tools (a 24 px icon with 8 of room around it: 40 by 40), the
			// (smaller) media icon in its middle.
			LongClickButton NewButton() => new()
			{
				Width = 40,
				Height = 40,
				Padding = new Thickness(0),
				HorizontalContentAlignment = HorizontalAlignment.Center,
				VerticalContentAlignment = VerticalAlignment.Center,
				Background = Brushes.Transparent,
				BorderThickness = new Thickness(0),
			};

			// No links yet: a note, whose click (or longclick) shows how to add one.
			LongClickButton EmptyButton()
			{
				var button = NewButton();
				button.Content = ToolbarMediaIcon(MediaLinks.Icon(MediaSite.Other));
				var tip = L.T("Media: search Spotify or YouTube, paste a link or pick a sound file (or drop one here, or paste a link with Ctrl/⌘+V)");
				ToolTip.SetTip(button, tip);
				Avalonia.Automation.AutomationProperties.SetName(button, tip);
				var menu = Menu(button, null);
				button.Click += (_, _) => menu.ShowAt(button);
				button.LongClick += () => menu.ShowAt(button);
				return button;
			}

			LongClickButton LinkButton(string link)
			{
				var button = NewButton();
				var sound = MediaLinks.SoundOf(link);
				var uri = MediaLinks.Parse(link);
				var site = sound != null ? MediaSite.Sound : MediaLinks.SiteOf(uri);
				// A Spotify or YouTube song plays in the app's player (null: one that opens outside).
				var embed = uri != null && sound == null ? MediaLinks.PlayerFor(uri) : null;
				if (embed == uri)
				{
					embed = null;
				}

				// The media buttons are radio buttons that can also be unchecked: the sound the media player is
				// on for, or the link playing in the app's player, is the checked one.
				var linkOn = embed != null && MediaPlayerLayer.Current is { } layerNow && layerNow.Source == embed && layerNow.SongId == song.Id;
				var active = (sound != null && ActiveSound?.Id == sound.Id) || linkOn;
				// The sound's waveform also while it plays (not a stop sign): its click turns the media
				// player on or off, and the highlight already says it's the one that plays.
				button.Content = ToolbarMediaIcon(MediaLinks.Icon(site));
				// The checked one: a highlighted button (the highlight's fill, darker or lighter when pointed
				// at, and the colour for its icon on it), instead of a see-through one.
				if (active)
				{
					button.ClearValue(BackgroundProperty);
					button.Classes.Add("accent");
				}
				// Played slower or faster, or in another key: said, so it's no surprise.
				var tuned = sounds != null && (Math.Abs(sounds.Speed - 1) > 0.001 || Math.Abs(sounds.Pitch) > 0.001)
					? $" at {SoundTuning.DescribeSpeed(sounds.Speed)}, {SoundTuning.DescribePitch(sounds.Pitch).ToLowerInvariant()}"
					: "";
				var tip = sound != null
					? active
						? L.T("Media player on for {0}{1}: it plays and stops with the lyrics. Click to turn off (hold for more)", sound.Name, tuned)
						: L.T("Turn the media player on for {0}: it plays and stops with the lyrics (hold for more)", sound.Name)
					: site switch
					{
						MediaSite.Spotify when linkOn => L.T("Playing on Spotify. Click to stop (hold for more)"),
						MediaSite.YouTube when linkOn => L.T("Playing on YouTube. Click to stop (hold for more)"),
						MediaSite.Spotify => L.T("Play on Spotify (hold for more)"),
						MediaSite.YouTube => L.T("Play on YouTube (hold for more)"),
						_ => L.T("Open {0} (hold for more)", link),
					};
				ToolTip.SetTip(button, tip);
				Avalonia.Automation.AutomationProperties.SetName(button, tip);

				var menu = Menu(button, link);
				button.LongClick += () => menu.ShowAt(button);
				button.Click += (_, _) =>
				{
					if (sound != null)
					{
						// Checking a sound unchecks a link playing in the app's player.
						if (!active && MediaPlayerLayer.Current is { } player && player.SongId == song.Id)
						{
							player.Stop();
						}

						ToggleMedia(sound);
					}
					else if (embed != null && MediaPlayerLayer.Current is { } layer)
					{
						if (linkOn)
						{
							// Checked: unchecked, which stops it.
							layer.Stop();
						}
						else
						{
							// A Spotify or YouTube song in its single-song player, under this button (the app's player,
							// which plays on over other pages). It unchecks the sound the media player was on for.
							if (ActiveSound is { } on)
							{
								ToggleMedia(on);
							}

							layer.Show(embed, button, song.Id);
						}
					}
					else if (uri != null)
					{
						// Anything else (an album, another site) opens outside, and isn't checked.
						_ = OpenAsync(button, uri);
					}
					else
					{
						showProblem(button, L.T("\"{0}\" isn't a link that can be opened. Hold the button to remove it.", link));
					}
				};
				return button;
			}

			async Task OpenAsync(Control button, Uri uri)
			{
				if (TopLevel.GetTopLevel(this) is not { } topLevel || !await topLevel.Launcher.LaunchUriAsync(uri))
				{
					showProblem(button, L.T("Couldn't open {0}.", uri));
				}
			}

			async Task ChangeAsync(Control at, string field)
			{
				try
				{
					await setLinks(field);
				}
				catch (Exception ex)
				{
					showProblem(at, L.T("Couldn't save the media links. {0}", ex.Message));
				}

				ShowLinks();
			}

			async Task AddLinkAsync(Control at, string link)
			{
				if (MediaLinks.With(getLinks(), link, MaxMediaLinkLength, out var problem) is { } field)
				{
					await ChangeAsync(at, field);
				}
				else
				{
					showProblem(at, problem!);
				}
			}

			async Task PasteAsync(Control at)
			{
				var text = TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard
					? await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard)
					: null;
				if (!MediaLinks.IsMediaLink(text))
				{
					showProblem(at, string.IsNullOrWhiteSpace(text)
						? L.T("There's no link on the clipboard to paste.")
						: L.T("What's on the clipboard isn't a link (a Spotify or YouTube link, or another web address)."));
					return;
				}

				await AddLinkAsync(at, text!.Trim());
			}

			async Task AddSoundAsync(Control at, IStorageFile file)
			{
				if (sounds == null)
				{
					showProblem(at, L.T("Sound files can't be kept here."));
					return;
				}

				if (!MediaLinks.IsSoundFile(file.Name))
				{
					showProblem(at, L.T("{0} isn't a sound file this app keeps ({1}).", file.Name, string.Join(", ", MediaLinks.SoundExtensions)));
					return;
				}

				try
				{
					// The same sound as a file already here (whatever its name): that one, not a copy (see SoundKeeping).
					var kept = await SoundKeeping.KeepAsync(sounds, file);
					if (kept.TooBig || kept.Sound is not { } sound)
					{
						showProblem(at, L.T("{0} is too big: a sound file can be at most {1} MB.", file.Name, MediaLinks.MaxSoundSize / (1024 * 1024)));
						return;
					}

					// Linked once: other links to the same sound go (the first stays, with its start and stop).
					var links = getLinks();
					if (SoundKeeping.Linked(links, sound, kept.SameIds, MaxMediaLinkLength, out var problem) is not { } field)
					{
						showProblem(at, problem!);
					}
					else if (field == links)
					{
						showProblem(at, L.T("{0} is linked to the song already.", file.Name));
					}
					else
					{
						await ChangeAsync(at, field);
					}

					// No lyrics yet: those of an LRC file with the sound file's name (dropped with it, or beside it).
					await AddLrcLyricsAsync(file);

					// The other copies of the sound: the band's songs link the kept one instead, and they're deleted.
					await SoundKeeping.ReplaceSameAsync(sounds, kept, song.Id, MaxMediaLinkLength);
				}
				catch (Exception ex)
				{
					showProblem(at, L.T("Couldn't keep {0}. {1}", file.Name, ex.Message));
				}
			}

			async Task PickSoundAsync(Control at)
			{
				if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
				{
					showProblem(at, L.T("Files can't be picked here."));
					return;
				}

				var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
				{
					Title = L.T("Pick sound files for the song"),
					AllowMultiple = true,
					FileTypeFilter =
					[
						new FilePickerFileType(L.T("Sound files"))
						{
							Patterns = MediaLinks.SoundExtensions.Select(extension => "*" + extension).ToArray(),
							MimeTypes = ["audio/*"],
						},
					],
				});
				foreach (var file in files)
				{
					await AddSoundAsync(at, file);
				}
			}

			MenuItem Item(string header, Func<Task> action)
			{
				var item = new MenuItem { Header = header };
				item.Click += (_, _) => _ = action();
				return item;
			}

			// One link's menu (or, without a link, adding one): its own items first, then adding another.
			MenuFlyout Menu(LongClickButton button, string? link)
			{
				var menu = new MenuFlyout();
				if (link != null)
				{
					// A sound file: its waveform, to set where the song starts and stops in it and its tempo.
					if (openWaveform != null && MediaLinks.SoundOf(link) is { } shown && sounds != null)
					{
						menu.Items.Add(Item(L.T("Waveform: start, stop and tempo…"), () =>
						{
							openWaveform(shown, link);
							return Task.CompletedTask;
						}));
					}

					menu.Items.Add(Item(MediaLinks.SoundOf(link) is { } sound ? $"Remove {sound.Name}" : L.T("Remove this link"),
						() => ChangeAsync(button, MediaLinks.Without(getLinks(), link))));
					menu.Items.Add(new Separator());
				}

				// ("another" link or sound file when there's one already.)
				menu.Items.Add(Item(L.T("Search on Spotify"), () => OpenAsync(button, MediaLinks.Search(MediaSite.Spotify, MediaLinks.Query(name(), lyrics(), artist())))));
				menu.Items.Add(Item(L.T("Search on YouTube"), () => OpenAsync(button, MediaLinks.Search(MediaSite.YouTube, MediaLinks.Query(name(), lyrics(), artist())))));
				menu.Items.Add(Item(link == null ? L.T("Paste link from clipboard") : L.T("Paste another link from clipboard"), () => PasteAsync(button)));
				if (sounds != null)
				{
					menu.Items.Add(Item(link == null ? L.T("Pick sound file…") : L.T("Pick another sound file…"), () => PickSoundAsync(button)));
				}

				return menu;
			}

			ShowLinks();
			return (buttons, ShowLinks, file => AddSoundAsync(Anchor(), file), link => AddLinkAsync(Anchor(), link));
		}

		/// <summary>
		/// Ctrl/⌘+V on the lyrics (not while editing): a link on the clipboard (Spotify, YouTube or
		/// another web address) is added to the song's media links, as are sound files copied to it.
		/// Anything else is left alone; false then, so the key can do its usual thing.
		/// </summary>
		public async Task<bool> PasteMediaAsync()
		{
			if (IsEditing || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
			{
				return false;
			}

			try
			{
				var files = await Avalonia.Input.Platform.ClipboardExtensions.TryGetFilesAsync(clipboard);
				var soundFiles = files?.OfType<IStorageFile>().Where(file => MediaLinks.IsSoundFile(file.Name)).ToList() ?? [];
				if (soundFiles.Count > 0)
				{
					foreach (var file in soundFiles)
					{
						await addSoundBesidePencil(file);
					}

					return true;
				}

				var text = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard);
				if (!MediaLinks.IsMediaLink(text))
				{
					return false;
				}

				await addLinkBesidePencil(text!.Trim());
				return true;
			}
			catch (Exception ex)
			{
				// E.g. the browser didn't allow reading the clipboard.
				System.Diagnostics.Debug.WriteLine($"Couldn't paste a media link: {ex.Message}");
				return false;
			}
		}

		// Where the song's sound file was when it stopped (or the view went away), to play on from
		// there; forgotten once another song is shown.
		private static (Guid SongId, string SoundId, TimeSpan Position)? soundResume;

		// While the song's sound file plays, the lyrics follow it (see FollowMedia); scrolled by hand,
		// they're left where they were put for a moment (to look ahead, say), then follow again.
		private const long HandScrollPause = 3000;
		private long handScrolledAt = long.MinValue / 2;

		/// <summary>Remembers where the song's sound file is, if one of its sounds plays now.</summary>
		private void RememberSoundPosition()
		{
			if (App.SoundStore is { Playing: { } playing } sounds && SongSounds().Any(sound => sound.Id == playing) && sounds.Position is { } position)
			{
				soundResume = (song.Id, playing, position);
			}
		}

		/// <summary>The sound files among the song's media links.</summary>
		private IEnumerable<SoundFile> SongSounds() => MediaLinks.SoundsOf(song.MediaLink);

		/// <summary>Whether one of the song's sound files plays now (in the app).</summary>
		private bool SongSoundPlays => App.SoundStore?.Playing is { } playing && SongSounds().Any(sound => sound.Id == playing);

		/// <summary>The song's sound file playing now (in the app), with where the song starts and stops in it; null when none does.</summary>
		private SoundFile? PlayingSound => App.SoundStore?.Playing is { } playing ? SongSounds().FirstOrDefault(sound => sound.Id == playing) : null;

		/// <summary>Where the song is in its sound file playing now, from where the song starts in it (seconds); null when none plays (or it isn't known).</summary>
		private double? SongSoundSeconds => PlayingSound is { } sound && App.SoundStore?.Position is { } position ? position.TotalSeconds - (sound.Start ?? 0) : null;

		/// <summary>Plays on from where the sound stopped before (until another song was shown), unless that's the very end.</summary>
		private void PlayOnFromRemembered(SoundFile sound)
		{
			if (App.SoundStore is { } sounds && soundResume is { } resume && resume.SongId == song.Id && resume.SoundId == sound.Id)
			{
				soundResume = null;
				if (sounds.Duration is not { } duration || resume.Position < duration - TimeSpan.FromSeconds(1))
				{
					sounds.Seek(resume.Position);
				}
			}
		}

		// The media player: on (for every song, until turned off) or off. On, a song's sound file plays
		// and stops with its lyrics, and the playback toolbar shows its progress, speed and pitch. Kept
		// over the app's restarts (see MediaState).
		private static bool mediaOn
		{
			// Read once, at its first use (the device's settings are there by then).
			get => mediaOnNow ??= MediaState.On;
			set => mediaOnNow = value;
		}

		private static bool? mediaOnNow;

		// The sound file of this song the media player plays: the one picked last (kept, see MediaState), else its first.
		private string? pickedSoundId;

		/// <summary>The song's sound file the media player plays; null when it's off, or the song has none (or sounds can't be played here).</summary>
		public SoundFile? ActiveSound
		{
			get
			{
				if (!mediaOn || App.SoundStore == null)
				{
					return null;
				}

				var songSounds = SongSounds().ToList();
				return songSounds.FirstOrDefault(sound => sound.Id == pickedSoundId) ?? songSounds.FirstOrDefault();
			}
		}

		/// <summary>Raised when the media player is turned on or off, or another sound file is picked.</summary>
		public event Action? MediaChanged;

		/// <summary>
		/// A sound file's button: turns the media player on for that sound, or off when it's on for it
		/// already. While the lyrics scroll, turning it off only stops the sound (the lyrics play on from
		/// where they are, by their clock), and turning it on starts the sound at once, where the lyrics
		/// are (see <see cref="StartMediaAsync"/>).
		/// </summary>
		private void ToggleMedia(SoundFile sound)
		{
			if (ActiveSound?.Id == sound.Id)
			{
				mediaOn = false;
				MediaState.On = false;
				StopMediaOnly();
			}
			else
			{
				// Another of the song's sounds playing stops; while the lyrics scroll, this one starts instead.
				if (SongSoundPlays && App.SoundStore?.Playing != sound.Id)
				{
					StopMediaOnly();
				}

				pickedSoundId = sound.Id;
				mediaOn = true;
				MediaState.On = true;
				MediaState.Pick(song.Id, sound.Id);
				if (IsAutoScrolling)
				{
					_ = StartMediaAsync();
				}
				else
				{
					_ = FetchActiveSoundAsync();
				}
			}

			MediaChanged?.Invoke();
			showMediaLink();
		}

		/// <summary>
		/// The song's sound file the media player is on for, fetched from the server ahead when it isn't
		/// on this device yet (added on another device), so it plays at once when play is pressed.
		/// </summary>
		private async Task FetchActiveSoundAsync()
		{
			if (App.SoundStore is not { } sounds || ActiveSound is not { } sound)
			{
				return;
			}

			try
			{
				await using (var here = await sounds.OpenAsync(sound.Id))
				{
					if (here != null)
					{
						_ = LearnSoundLengthAsync(sound, sounds);
						return;
					}
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't open {sound.Name}: {ex.Message}");
			}

			if (await DownloadSoundAsync(sound))
			{
				_ = LearnSoundLengthAsync(sound, sounds);
			}
		}

		// How long the sound files are (seconds), by id: learnt once (decoded, or while one plays), for
		// the playback toolbar to show where a sound would start before it plays.
		private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> soundLengths = new();

		/// <summary>Learns how long the sound file is (decoding it, once), then tells the toolbar (see <see cref="StoppedMediaPlace"/>).</summary>
		private async Task LearnSoundLengthAsync(SoundFile sound, ISoundStore sounds)
		{
			if (soundLengths.ContainsKey(sound.Id))
			{
				return;
			}

			try
			{
				if (await sounds.ReadWaveAsync(sound.Id) is { Seconds: > 0 } wave)
				{
					soundLengths[sound.Id] = wave.Seconds;
					Dispatcher.UIThread.Post(() => MediaChanged?.Invoke());
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't read how long {sound.Name} is: {ex.Message}");
			}
		}

		/// <summary>
		/// While the media player is on for the song but its sound file doesn't play: where in the sound
		/// it would start (where the lyrics are, see <see cref="StartMediaAsync"/>) and how long the sound
		/// is, for the playback toolbar. Null while it plays, or when that isn't known (yet).
		/// </summary>
		public (TimeSpan Position, TimeSpan Duration)? StoppedMediaPlace
		{
			get
			{
				if (SongSoundPlays || ActiveSound is not { } sound || !soundLengths.TryGetValue(sound.Id, out var length)
					|| SoundPlaceOfLyrics(sound, length) is not { } place)
				{
					return null;
				}

				return (TimeSpan.FromSeconds(Math.Clamp(place, 0, length)), TimeSpan.FromSeconds(length));
			}
		}

		/// <summary>
		/// Fetches the song's sound file from the server and keeps it on this device (added on another
		/// device): the media buttons dimmed, saying so, meanwhile; a problem is shown at them. False when
		/// it couldn't be had.
		/// </summary>
		private async Task<bool> DownloadSoundAsync(SoundFile sound)
		{
			var tip = ToolTip.GetTip(mediaButtons);
			mediaButtons.Opacity = 0.5;
			ToolTip.SetTip(mediaButtons, L.T("Downloading {0}…", sound.Name));
			try
			{
				if (await SoundSync.FetchAsync(sound.Id))
				{
					return true;
				}

				ShowProblemAt(mediaButtons, L.T("{0} isn't on this device or the server (yet).", sound.Name));
			}
			catch (Exception ex)
			{
				ShowProblemAt(mediaButtons, L.T("Couldn't download {0}. {1}", sound.Name, ex.Message));
			}
			finally
			{
				mediaButtons.Opacity = 1;
				ToolTip.SetTip(mediaButtons, tip);
			}

			return false;
		}

		/// <summary>
		/// Pressing play: starts the song's sound file too, when the media player is on for it (see
		/// <see cref="ActiveSound"/>), at the place in it where the lyrics are, so the two play in step;
		/// where that isn't known, on from where it stopped. One added on another device is fetched from
		/// the server first. Nothing when one of its sounds plays already.
		/// </summary>
		public async Task StartMediaAsync()
		{
			if (App.SoundStore is not { } sounds || SongSoundPlays || ActiveSound is not { } sound)
			{
				return;
			}

			try
			{
				if (!await sounds.PlayAsync(sound.Id) && !(await DownloadSoundAsync(sound) && await sounds.PlayAsync(sound.Id)))
				{
					return; // Not on this device, nor (yet) on the server (said at the media buttons).
				}

				startedSound = true;
				if (await SoundPlaceOfLyricsAsync(sound, sounds) is { } place)
				{
					// Where the lyrics are: the place remembered from before no longer counts.
					if (soundResume?.SongId == song.Id)
					{
						soundResume = null;
					}

					sounds.Seek(TimeSpan.FromSeconds(place));
					return;
				}

				PlayOnFromRemembered(sound);
				// From where the song starts in it (unless it played on from later).
				if (sound.Start is { } start && (sounds.Position is not { } at || at.TotalSeconds < start))
				{
					sounds.Seek(TimeSpan.FromSeconds(start));
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't play {sound.Name}: {ex.Message}");
			}
		}

		/// <summary>
		/// Back to the start: the song's sound file playing goes back to its start (true then); one
		/// stopped plays from its start the next time (where it stopped is forgotten).
		/// </summary>
		private bool RestartMedia()
		{
			if (SongSoundPlays)
			{
				App.SoundStore!.Seek(TimeSpan.FromSeconds(PlayingSound?.Start ?? 0));
				return true;
			}

			if (soundResume?.SongId == song.Id)
			{
				soundResume = null;
			}

			return false;
		}

		/// <summary>Pressing stop: stops the song's sound file too, if one plays (remembering where, to play on from there).</summary>
		public void StopMedia()
		{
			if (SongSoundPlays)
			{
				RememberSoundPosition();
				App.SoundStore?.Stop();
			}
		}

		/// <summary>
		/// Stops the song's sound file without stopping the lyrics: they play on by their clock from where
		/// the sound had them, and the stop isn't told as one that ends the playing (see <see cref="MediaPlayingChanged"/>).
		/// </summary>
		private void StopMediaOnly()
		{
			if (!SongSoundPlays)
			{
				return;
			}

			// The clock goes on from where the sound is: timed lyrics by its time, the others from here.
			if (IsTimed && SongSoundSeconds is { } seconds)
			{
				playbackStart = seconds - ScrollSeconds;
			}

			lastStepSeconds = ScrollSeconds;
			scrollPosition = null;
			StopMedia();
			songSoundPlayed = false;
		}

		/// <summary>The lyrics were scrolled by hand: they stay there a moment before following the sound file again.</summary>
		private void ScrolledByHand() => handScrolledAt = Environment.TickCount64;

		/// <summary>
		/// The place in the sound file (seconds from its start) where the lyrics are now, the way
		/// <see cref="FollowMedia"/> maps the sound to the lyrics: by the song's clock or timeline when it
		/// has time tags (counted from where the song starts in the sound), else by how far down the
		/// lyrics are, between where the song starts and stops in it. Null when that isn't known (the
		/// sound's length still unknown a moment after it started).
		/// </summary>
		private async Task<double?> SoundPlaceOfLyricsAsync(SoundFile sound, ISoundStore sounds)
		{
			// Without time tags the length is needed (unless the song's stop is set): the player knows it soon after starting.
			for (var tries = 0; !IsTimed && sound.Stop == null && sounds.Duration == null && tries < 20; tries++)
			{
				await Task.Delay(50);
			}

			if (sounds.Duration is { TotalSeconds: > 0 } duration)
			{
				soundLengths[sound.Id] = duration.TotalSeconds;
			}

			return SoundPlaceOfLyrics(sound, sounds.Duration?.TotalSeconds ?? (soundLengths.TryGetValue(sound.Id, out var known) ? known : null));
		}

		/// <summary>
		/// The place in the sound file (seconds from its start) where the lyrics are now (see
		/// <see cref="SoundPlaceOfLyricsAsync"/>), with the sound <paramref name="length"/> seconds long
		/// (when known). Null when it can't be told.
		/// </summary>
		private double? SoundPlaceOfLyrics(SoundFile sound, double? length)
		{
			if (scroller is not { } viewer || viewer.Extent.Height <= 0)
			{
				return null;
			}

			var start = sound.Start ?? 0;
			if (IsTimed && (scrollTimer.IsEnabled ? playbackStart + ScrollSeconds : PlayPosition) is { } seconds)
			{
				return start + Math.Max(0, seconds);
			}

			if ((sound.Stop ?? length) is not { } end || end <= start)
			{
				return null;
			}

			var range = MaxOffset(viewer) - StartOffset;
			var share = range > 0 ? Math.Clamp((viewer.Offset.Y - StartOffset) / range, 0, 1) : 0;
			return start + share * (end - start);
		}

		/// <summary>
		/// While the song's sound file plays, the lyrics go where it is (instead of by the clock): by the
		/// song's timeline when it has time tags (that time at the middle of the view), else by how far
		/// into the sound it is (its start at the top, its end at the bottom). False when no sound of the
		/// song plays (or where it is isn't known); true, without moving, for a moment after scrolling by hand.
		/// </summary>
		private bool FollowMedia(ScrollViewer viewer)
		{
			if (PlayingSound is not { } playing || App.SoundStore is not { Position: { } position } sounds)
			{
				return false;
			}

			// Past where the song stops in it: it stops (and the lyrics with it).
			if (playing.Stop is { } stop && position.TotalSeconds >= stop)
			{
				StopMedia();
				return true;
			}

			if (Environment.TickCount64 - handScrolledAt < HandScrollPause)
			{
				return true;
			}

			// The song's time counts from where it starts in the sound.
			var songSeconds = position.TotalSeconds - (playing.Start ?? 0);
			double target;
			if (IsTimed && Timeline() is { } points)
			{
				ShowCurrentPart(songSeconds);
				target = OffsetCentering(CenterAt(points, songSeconds));
				timedPoints = points;
			}
			else if ((playing.Stop ?? sounds.Duration?.TotalSeconds) is { } end && end - (playing.Start ?? 0) > 0)
			{
				// From the start (the first line just below the toolbar) to the end of the song in the sound.
				target = StartOffset + Math.Clamp(songSeconds / (end - (playing.Start ?? 0)), 0, 1) * Math.Max(0, MaxOffset(viewer) - StartOffset);
			}
			else
			{
				return false;
			}

			target = OnScreenPixel(Math.Clamp(target, 0, MaxOffset(viewer)));
			viewer.Offset = new Vector(viewer.Offset.X, target);
			timedOffset = target;
			return true;
		}

		/// <summary>Raised (true or false) when one of the song's sound files starts or stops playing, so scrolling can start or stop with it.</summary>
		public event Action<bool>? MediaPlayingChanged;

		// Whether a sound of the song played at the last change, so only a start or a stop is told.
		private bool songSoundPlayed;

		private void OnSoundPlayingChanged() => Dispatcher.UIThread.Post(() =>
		{
			// Played or stopped in the waveform view: told when it closes (see OpenWaveform).
			if (!waveformShown)
			{
				TellSoundPlaying();
			}
		});

		/// <summary>Tells when one of the song's sound files has started or stopped playing since it was last told (see <see cref="MediaPlayingChanged"/>).</summary>
		private void TellSoundPlaying()
		{
			var plays = SongSoundPlays;
			if (plays != songSoundPlayed)
			{
				songSoundPlayed = plays;
				MediaPlayingChanged?.Invoke(plays);
			}
		}

		// LRC files dropped with a sound file, while it's added (see AddLrcLyricsAsync).
		private IReadOnlyList<IStorageFile> droppedLrcFiles = [];

		/// <summary>
		/// A sound file added to a song without lyrics: the lyrics of an LRC file with its name (dropped with it,
		/// or beside it in its folder), timed (see <see cref="LrcLyrics"/>). Saved at once; in the open editor, put
		/// in its lyrics box (to save) instead. Nothing when the song has lyrics or there's no LRC file.
		/// </summary>
		private async Task AddLrcLyricsAsync(IStorageFile sound)
		{
			if (!string.IsNullOrWhiteSpace(song.Lyrics) || await LrcLyrics.ReadForAsync(sound, droppedLrcFiles) is not { } lyrics)
			{
				return;
			}

			if (IsEditing)
			{
				EditWithLyrics(lyrics);
				return;
			}

			try
			{
				song = await saveSong(song with { Lyrics = lyrics });
				ShowSongHeader();
				ShowLyrics();
				SongSaved?.Invoke(song);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't save the lyrics from the LRC file: {ex.Message}");
			}
		}

		/// <summary>
		/// MIDI that came in while learning (see <see cref="MidiLearning"/>): put in the MIDI tag at the start of
		/// the lyrics (see <see cref="Midi.WithLearned"/>) and saved at once. Not while the editor is open (its
		/// text would be saved over it), and nothing when it changes nothing.
		/// </summary>
		public async Task LearnMidiAsync(IReadOnlyList<byte[]> messages)
		{
			if (IsEditing)
			{
				return;
			}

			var lyrics = Midi.WithLearned(song.Lyrics, messages, MidiExpressions);
			if (lyrics == (song.Lyrics ?? ""))
			{
				return;
			}

			try
			{
				// Shown as a change from elsewhere is: a playing song goes on where it is.
				var saved = await saveSong(song with { Lyrics = lyrics });
				ShowChangedSong(saved);
				song = saved;
				SongSaved?.Invoke(song);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't save the learned MIDI tag: {ex.Message}");
			}
		}

		// This view started a sound playing (in the app): it's stopped when the view goes away.
		private bool startedSound;

		// Keep a dropped sound file, and add a dropped link, to the song's media links: the editor's
		// while editing (until Save), else the media buttons beside the pencil's (saved at once).
		private Func<IStorageFile, Task>? addDroppedSound;
		private Func<string, Task>? addDroppedLink;

		/// <summary>Sound files or a link dragged over the view: they can be dropped (anywhere) to be added to the song's media links.</summary>
		// One sound file dropped is the song's; several go on to be matched to the songbook's songs (see HomeView.LinkDroppedSounds).
		private void OnMediaDraggedOver(object? sender, DragEventArgs e)
		{
			var sounds = DroppedSounds(e).Count;
			if ((addDroppedSound != null && sounds == 1) || (addDroppedLink != null && sounds == 0 && DroppedLink(e) != null))
			{
				e.DragEffects = DragDropEffects.Copy;
				e.Handled = true;
			}
		}

		private async void OnMediaDropped(object? sender, DragEventArgs e)
		{
			var dropped = DroppedSounds(e);
			if (dropped.Count > 1)
			{
				return;
			}

			var files = addDroppedSound != null ? dropped : [];
			var link = addDroppedLink != null && dropped.Count == 0 ? DroppedLink(e) : null;
			if (files.Count == 0 && link == null)
			{
				return;
			}

			e.Handled = true;
			// LRC files dropped with it: the lyrics for a song without any (see AddLrcLyricsAsync).
			droppedLrcFiles = e.DataTransfer.TryGetFiles()?.OfType<IStorageFile>().Where(file => LrcLyrics.IsLrcFile(file.Name)).ToList() ?? [];
			foreach (var file in files)
			{
				await addDroppedSound!(file);
			}

			droppedLrcFiles = [];

			if (link != null)
			{
				await addDroppedLink!(link);
			}
		}

		/// <summary>The sound files among what's dragged.</summary>
		private static IReadOnlyList<IStorageFile> DroppedSounds(DragEventArgs e)
			=> e.DataTransfer.TryGetFiles()?.OfType<IStorageFile>().Where(file => MediaLinks.IsSoundFile(file.Name)).ToList() ?? [];

		/// <summary>A link dragged (e.g. from the browser's address bar, or Spotify's Share); null if there's none.</summary>
		private static string? DroppedLink(DragEventArgs e)
			=> e.DataTransfer.TryGetText() is { } text && MediaLinks.IsMediaLink(text) ? text.Trim() : null;

		/// <summary>A problem beside the lyrics' media button, where there's no room for an error line.</summary>
		private static void ShowProblemAt(Control button, string message)
		{
			var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 280 };
			text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable(LyriousTheme.ErrorBrush));
			new Flyout { Content = text }.ShowAt(button);
		}

		/// <summary>
		/// The song's name, key, tempo and beat, and its lyrics in a text box (with the error above, if
		/// saving fails); Save and Cancel go beside the title. This is the one place a song is edited.
		/// </summary>
		// The open editor's Save button (for Ctrl/⌘+S).
		private Button? editorSave;

		// The open editor's Tab key: the next item to edit (see ShowEditor).
		private EventHandler<KeyEventArgs>? editTabHandler;

		/// <summary>Ctrl/⌘+E: opens the song's editor, as the pencil does; false when it's open already.</summary>
		public bool EditFromKey()
		{
			if (IsEditing || !editButton.IsEffectivelyVisible || !editButton.IsEnabled)
			{
				return false;
			}

			ShowEditor();
			return true;
		}

		/// <summary>Ctrl/⌘+S: saves the song being edited, as Save does (when it can be, e.g. it has a name).</summary>
		public bool SaveFromKey()
		{
			if (!IsEditing || editorSave is not { IsEnabled: true } save)
			{
				return false;
			}

			save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
			return true;
		}

		/// <summary>
		/// The line of the lyrics shown (the band's or the member's own, from 0, without the header) the song
		/// is at: while it plays, the line in the middle of the view; else the first line below the toolbar.
		/// Null when it isn't known (not shown with rows, or on the header).
		/// </summary>
		private int? ReadingLine()
		{
			if (scroller is not { } viewer || lyricsContent == null || shownRows.Count == 0)
			{
				return null;
			}

			var y = IsAutoScrolling ? viewer.Viewport.Height / 2 : RoomForToolbar + 1;
			if (viewer.TranslatePoint(new Point(0, y), lyricsContent) is not { } at)
			{
				return null;
			}

			(Control Row, int Line)? reading = null;
			foreach (var row in shownRows)
			{
				if (row.Row.TranslatePoint(default, lyricsContent) is { } top && top.Y <= at.Y)
				{
					reading = row;
				}
			}

			return reading is { } found && found.Line - headerLines is var line and >= 0 ? line : null;
		}

		/// <summary>Where line <paramref name="line"/> (from 0) of <paramref name="text"/> starts; its end when there are fewer lines.</summary>
		private static int StartOfLine(string text, int line)
		{
			var index = 0;
			for (var i = 0; i < line; i++)
			{
				var next = text.IndexOf('\n', index);
				if (next < 0)
				{
					return text.Length;
				}

				index = next + 1;
			}

			return index;
		}

		private void ShowEditor()
		{
			// The line the song is at, and in whose lyrics, for the editor's caret (taken before the lyrics go).
			var startLine = ReadingLine();
			// And where the song is, to be there again when the lyrics show after editing.
			editPlace = (SongSeconds, ShareDown());
			var startInMine = rowsAreMine;
			// Playing on through the editor (see KeepPlaying); else editing stops the play.
			if (KeepPlaying && scrollTimer.IsEnabled)
			{
				HoldPlay();
			}
			else if (heldPlay == null)
			{
				SetAutoScroll(false);
			}

			StopNudge();
			scroller = null;
			var name = new TextBox { Text = song.Name, MaxLength = MaxNameLength, PlaceholderText = L.T("Song name") };
			var artist = new TextBox { Text = song.Artist, MaxLength = 100, PlaceholderText = L.T("Artist"), MinWidth = 200 };
			var key = KeyChoice(song.PlayingKey, NoKey);
			var originalKey = KeyChoice(song.OriginalKey, NoOriginalKey);
			var beat = BeatChoice(song.Beat);
			var tempo = new NumericUpDown { Value = Math.Round((decimal)Math.Clamp(song.Tempo, 20, 300), 2), Minimum = 20, Maximum = 300, Increment = 1, FormatString = "0.##", MinWidth = 140 };
			// Its tags in brackets dimmed (see LyricsTextBox).
			var editor = new LyricsTextBox
			{
				AcceptsReturn = true,
				TextWrapping = TextWrapping.Wrap,
				MaxLength = MaxLyricsLength,
				FontSize = 18,
				MinHeight = 120,
				VerticalContentAlignment = VerticalAlignment.Top,
				PlaceholderText = L.T("Type or paste the lyrics"),
			};

			// The band's lyrics, the member's own, or (for the band's admins) another member's: several
			// texts in one box; switching keeps what was typed in each. A version of one's own starts as
			// a copy of the band's.
			var groupText = song.Lyrics;
			string? myText = mySetting.HasLyrics ? mySetting.Lyrics : null;
			var canHaveMine = SaveMySetting != null && song.Id != Guid.Empty;
			var editingMine = canHaveMine && mySetting.HasLyrics && !ShowGroupLyrics;
			Guid? editingMember = null;

			// The chords are edited as the lyrics show them: in the playing key, moved by the member's own
			// transpose or capo too; they're kept in the original key, so they're moved back when taken from
			// the box. The keys and transpose are those when the editor opened. A text left as it was is kept
			// as it was stored (moving the chords there and back could spell some of them otherwise, e.g. A# as Bb).
			var shownSemitones = Transpose.Semitones(song.OriginalKey, song.PlayingKey) + mySetting.ActiveTranspose;
			var (openKey, openOriginalKey) = (ShownKey, song.OriginalKey);
			string? loadedStored = null;
			string? loadedShown = null;
			void Load(string? stored)
			{
				loadedStored = stored ?? "";
				loadedShown = shownSemitones == 0 ? loadedStored : Transpose.Chords(loadedStored, shownSemitones, openKey);
				editor.Text = loadedShown;
			}

			string FromBox()
			{
				var typed = editor.Text ?? "";
				if (typed == loadedShown && loadedStored != null)
				{
					return loadedStored;
				}

				return shownSemitones == 0 ? typed : Transpose.Chords(typed, -shownSemitones, openOriginalKey);
			}

			Load(editingMine ? myText : song.Lyrics);
			// The caret is put by the editor itself (at the line the song is at, or kept by the tools below).
			TextBoxFocus.KeepCaret(editor);

			// Tools for the lyrics, right above the box: all chords a semitone down or up (only the text:
			// the song's keys and the member's transpose stay), and the bar marks all relative or all
			// absolute. With a selection, they change only what's selected.
			// They don't take the focus: the box keeps it, and what's selected in it (see TextBoxFocus.KeepsFocusProperty).
			var chordsDown = new Button { Content = AppIcons.Create(MinusIcon, 16), MinWidth = 36, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Focusable = false };
			var chordsUp = new Button { Content = AppIcons.Create(PlusIcon, 16), MinWidth = 36, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Focusable = false };
			var flipBars = new Button { Focusable = false };
			// The box emptied: the globe, to find the lyrics online (they come into this box, see EditWithLyrics).
			var findOnline = new Button
			{
				Focusable = false,
				Content = new StackPanel
				{
					Orientation = Orientation.Horizontal,
					Spacing = 6,
					Children = { AppIcons.Create(AppIcons.FindOnline, 18), new TextBlock { Text = L.T("Find online…"), VerticalAlignment = VerticalAlignment.Center } },
				},
			};
			ToolTip.SetTip(findOnline, L.T("Searches for the song's lyrics online; the ones you pick go into the editor, to save"));
			findOnline.Click += (_, _) => FindOnlineRequested?.Invoke();
			void ShowFindOnline() => findOnline.IsVisible = string.IsNullOrWhiteSpace(editor.Text) && song.Id != Guid.Empty;
			editor.TextChanged += (_, _) => ShowFindOnline();
			ShowFindOnline();

			// Lyrics brought in (found online): in the box in their own key, which becomes the song's
			// original and playing key (their first chord's), so they're saved as they are (not moved back).
			bringIntoEditor = brought =>
			{
				if (ChordPro.FirstChordKey(brought) is { } broughtKey)
				{
					originalKey.Text = broughtKey;
					key.Text = broughtKey;
					shownSemitones = 0;
				}

				loadedShown = null;
				editor.Text = brought;
				editor.Focus();
			};
			ToolTip.SetTip(chordsDown, L.T("All chords a semitone down (or the selected ones); the song's key and transpose stay"));
			ToolTip.SetTip(chordsUp, L.T("All chords a semitone up (or the selected ones); the song's key and transpose stay"));
			ToolTip.SetTip(flipBars, L.T("The bar marks all relative ([+4]: bars after the mark before) or all absolute ([12]: bar 12 of the song), or the selected ones; each stays at the same place"));
			// The selection (start before end); the whole text when nothing is selected.
			(int Start, int End) Selected()
			{
				var (a, b) = (editor.SelectionStart, editor.SelectionEnd);
				return (Math.Min(a, b), Math.Max(a, b));
			}

			// The flip makes the marks the kind there are fewer of (relative when they're mostly absolute).
			bool FlipToRelative()
			{
				var (start, end) = Selected();
				var (relative, absolute) = ChordPro.CountBarMarks(editor.Text ?? "", start, end);
				return absolute >= relative;
			}

			void ShowFlipBars()
			{
				var (start, end) = Selected();
				var (relative, absolute) = ChordPro.CountBarMarks(editor.Text ?? "", start, end);
				flipBars.IsEnabled = relative + absolute > 0;
				flipBars.Content = absolute >= relative ? L.T("Bars → relative") : L.T("Bars → absolute");
			}

			// Changes the selection (or the whole text) with change, and selects what it became.
			void ChangeText(Func<string, int, int, string> change)
			{
				var text = editor.Text ?? "";
				var (start, end) = Selected();
				var whole = start == end;
				var changed = change(text, whole ? 0 : start, whole ? text.Length : end);
				var newEnd = whole ? changed.Length : end + changed.Length - text.Length;
				editor.Text = changed;
				editor.Focus();
				if (!whole)
				{
					editor.SelectionStart = start;
					editor.SelectionEnd = newEnd;
				}

				ShowFlipBars();
			}

			// Chords moved within part of the text, the rest as it is.
			string MoveChords(string text, int start, int end, int semitones)
				=> text[..start] + Transpose.Chords(text[start..end], semitones, openKey) + text[end..];

			chordsDown.Click += (_, _) => ChangeText((text, start, end) => MoveChords(text, start, end, -1));
			chordsUp.Click += (_, _) => ChangeText((text, start, end) => MoveChords(text, start, end, 1));
			flipBars.Click += (_, _) =>
			{
				var toRelative = FlipToRelative();
				var beatsPerBar = ChordPro.BeatsPerBar(song.Beat);
				ChangeText((text, start, end) => ChordPro.FlipBarMarks(text, start, start == 0 && end == text.Length ? 0 : end, toRelative, song.Tempo, beatsPerBar));
			};
			editor.TextChanged += (_, _) => ShowFlipBars();
			editor.PropertyChanged += (_, e) =>
			{
				if (e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty)
				{
					ShowFlipBars();
				}
			};
			ShowFlipBars();
			var lyricsTools = new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Spacing = 6,
				HorizontalAlignment = HorizontalAlignment.Right,
				VerticalAlignment = VerticalAlignment.Top,
				Margin = new Thickness(8, 0, 0, 8),
				Children = { findOnline, chordsDown, chordsUp, flipBars },
			};
			lyricsTools.SetValue(TextBoxFocus.KeepsFocusProperty, true);
			DockPanel.SetDock(lyricsTools, Dock.Right);

			// Other members' lyrics, as stored and as typed here.
			var membersLyrics = new List<MemberLyrics>();
			var memberTexts = new Dictionary<Guid, string>();

			var groupChoice = new Avalonia.Controls.Primitives.ToggleButton { Content = L.T("The group's lyrics") };
			var myChoice = new Avalonia.Controls.Primitives.ToggleButton { Content = L.T("My lyrics") };
			var memberChoice = new ComboBox { IsVisible = false, MinWidth = 160, MaxDropDownHeight = 320 };
			var removeMineText = new TextBlock { Text = L.T("Remove my lyrics"), VerticalAlignment = VerticalAlignment.Center };
			var removeMine = new Button
			{
				Content = new StackPanel
				{
					Orientation = Orientation.Horizontal,
					Spacing = 6,
					Children = { AppIcons.Create(AppIcons.Trash, 16), removeMineText },
				},
			};
			// Red when hovered, and asks first: removing a version of the lyrics can't be undone after Save.
			PageLayout.RedOnHover(removeMine);
			var removeQuestion = new TextBlock { TextWrapping = TextWrapping.Wrap };
			var confirmRemove = PageLayout.DangerButton(L.T("Remove"));
			var keepVersion = new Button { Content = L.T("Cancel") };
			var removeFlyout = new Flyout
			{
				Content = new StackPanel
				{
					Spacing = 12,
					MaxWidth = 280,
					Children =
					{
						removeQuestion,
						new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { confirmRemove, keepVersion } },
					},
				},
			};
			keepVersion.Click += (_, _) => removeFlyout.Hide();
			removeMine.Flyout = removeFlyout;
			ToolTip.SetTip(groupChoice, L.T("The lyrics everyone in the group sees"));
			ToolTip.SetTip(myChoice, L.T("Your own version of the lyrics, seen only by you"));
			ToolTip.SetTip(memberChoice, L.T("As the group's admin: see, change or add a member's own lyrics"));
			var lyricsChoice = new WrapPanel
			{
				Orientation = Orientation.Horizontal,
				ItemSpacing = 6,
				LineSpacing = 6,
				Margin = new Thickness(0, 0, 0, 8),
				IsVisible = canHaveMine,
				Children = { groupChoice, myChoice, memberChoice, removeMine },
			};

			// Set while the member list's selection is set here, not chosen.
			var settingMemberChoice = false;

			string MemberName(Guid id) => membersLyrics.FirstOrDefault(m => m.MemberId == id)?.Name ?? "";

			void ShowLyricsChoice()
			{
				groupChoice.IsChecked = !editingMine && editingMember == null;
				myChoice.IsChecked = editingMine;
				settingMemberChoice = true;
				memberChoice.SelectedIndex = editingMember is { } m ? membersLyrics.FindIndex(x => x.MemberId == m) + 1 : 0;
				settingMemberChoice = false;
				removeMine.IsVisible = editingMine || editingMember != null;
				removeMineText.Text = editingMember is { } member ? L.T("Remove {0}'s lyrics", MemberName(member)) : L.T("Remove my lyrics");
				removeQuestion.Text = editingMember is { } whose
					? L.T("Remove {0}'s own lyrics? They see the group's lyrics again once the song is saved.", MemberName(whose))
					: L.T("Remove your own lyrics? You see the group's lyrics again once the song is saved.");
				ToolTip.SetTip(removeMine, editingMember is { } who
					? L.T("{0} sees the group's lyrics again", MemberName(who))
					: L.T("Show the group's lyrics to you again"));
			}

			// What's typed is kept with the version it belongs to.
			void KeepTyped()
			{
				if (editingMember is { } m)
				{
					memberTexts[m] = FromBox();
				}
				else if (editingMine)
				{
					myText = FromBox();
				}
				else
				{
					groupText = FromBox();
				}
			}

			void SwitchLyrics(bool mine, Guid? member = null)
			{
				if (mine != editingMine || member != editingMember)
				{
					KeepTyped();
					editingMine = mine;
					editingMember = member;
					Load(member is { } m
						? memberTexts.TryGetValue(m, out var theirs) && !string.IsNullOrWhiteSpace(theirs) ? theirs : groupText
						: mine ? (string.IsNullOrWhiteSpace(myText) ? groupText : myText) : groupText);
					editor.Focus();
				}

				ShowLyricsChoice();
			}

			groupChoice.Click += (_, _) => SwitchLyrics(false);
			myChoice.Click += (_, _) => SwitchLyrics(true);
			memberChoice.SelectionChanged += (_, _) =>
			{
				if (!settingMemberChoice && memberChoice.SelectedIndex > 0)
				{
					SwitchLyrics(false, membersLyrics[memberChoice.SelectedIndex - 1].MemberId);
				}
			};
			confirmRemove.Click += (_, _) =>
			{
				removeFlyout.Hide();
				// What's typed in that version is dropped; Save removes it.
				if (editingMember is { } m)
				{
					memberTexts[m] = "";
				}
				else
				{
					myText = "";
				}

				editingMine = false;
				editingMember = null;
				Load(groupText);
				ShowLyricsChoice();
			};
			ShowLyricsChoice();

			// For the band's admins: the other members, marked when they have lyrics of their own.
			async Task LoadMembersAsync(Func<Task<IReadOnlyList<MemberLyrics>>> load)
			{
				try
				{
					membersLyrics = (await load()).ToList();
				}
				catch (Exception ex)
				{
					System.Diagnostics.Debug.WriteLine($"Couldn't read the members' lyrics: {ex.Message}");
					return;
				}

				foreach (var member in membersLyrics.Where(m => !string.IsNullOrWhiteSpace(m.Lyrics)))
				{
					memberTexts[member.MemberId] = member.Lyrics;
				}

				var items = new List<string> { L.T("Another member's lyrics…") };
				items.AddRange(membersLyrics.Select(m => string.IsNullOrWhiteSpace(m.Lyrics) ? m.Name : L.T("{0} · own lyrics", m.Name)));
				settingMemberChoice = true;
				memberChoice.ItemsSource = items;
				settingMemberChoice = false;
				memberChoice.IsVisible = membersLyrics.Count > 0;
				ShowLyricsChoice();
			}

			if (canHaveMine && LoadMembersLyrics is { } loadMembers && SaveMemberLyrics != null)
			{
				_ = LoadMembersAsync(loadMembers);
			}
			var save = PageLayout.OkButton(L.T("Save song"));
			editorSave = save;
			// Escape cancels too (before the page's ✕).
			var cancel = EscapeKey.MarkAsClose(HomeView.IconButton(CancelIcon, L.T("Cancel editing")), first: true);
			var error = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 0, 0, 12) };
			error.Bind(TextBlock.ForegroundProperty, error.GetResourceObservable(LyriousTheme.ErrorBrush));
			// What in the MIDI tags can't be sent (with the band's expressions), as the lyrics are typed.
			var midiNotes = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 0, 0, 12) };
			midiNotes.Bind(TextBlock.ForegroundProperty, midiNotes.GetResourceObservable(LyriousTheme.WarningBrush));
			void ShowMidiNotes()
			{
				// Only with MIDI on (else the tags are only text, sent nowhere).
				var problems = MidiModule.Enabled ? Midi.Problems(editor.Text, MidiExpressions) : [];
				midiNotes.Text = string.Join("\n", problems.Select(problem => "MIDI: " + problem));
				midiNotes.IsVisible = problems.Count > 0;
			}

			editor.TextChanged += (_, _) => ShowMidiNotes();
			MidiExpressionsChanged = ShowMidiNotes;
			ShowMidiNotes();
			// Changed from the media button's menu, kept until Save like the rest.
			var mediaLink = song.MediaLink;
			var (media, _, addSound, addLink) = MediaButtons(
				() => mediaLink,
				link =>
				{
					mediaLink = link;
					return Task.CompletedTask;
				},
				() => string.IsNullOrWhiteSpace(name.Text) ? song.Name : name.Text,
				() => editor.Text ?? "",
				() => artist.Text ?? "",
				(_, message) =>
				{
					error.Text = message;
					error.IsVisible = true;
				});
			// Sound files and links dropped while editing are added here, until Save.
			addDroppedSound = addSound;
			addDroppedLink = addLink;

			// The name is plain text, as in the title; clicking it puts the text box in its place, and
			// leaving the box (or Enter) brings the text back.
			var nameText = new TextBlock
			{
				FontSize = 28,
				FontWeight = FontWeight.Bold,
				TextWrapping = TextWrapping.Wrap,
				Background = Brushes.Transparent,
				Cursor = new Cursor(StandardCursorType.Hand),
			};
			ToolTip.SetTip(nameText, L.T("Click to rename"));
			var nameSlot = new ContentControl { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 12, 0) };
			name.FontSize = 22;
			name.FontWeight = FontWeight.Bold;
			name.MinWidth = 240;

			void ShowNameText()
			{
				nameText.Text = string.IsNullOrWhiteSpace(name.Text) ? NewSongTitle : name.Text.Trim();
				nameSlot.Content = nameText;
			}

			void ShowNameBox()
			{
				nameSlot.Content = name;
				Dispatcher.UIThread.Post(() => name.Focus());
			}

			nameText.Tapped += (_, e) =>
			{
				e.Handled = true;
				ShowNameBox();
			};
			name.LostFocus += (_, _) => ShowNameText();
			name.KeyDown += (_, e) =>
			{
				if (e.Key == Avalonia.Input.Key.Enter)
				{
					e.Handled = true;
					editor.Focus();
				}
			};

			// Key, tempo and beat likewise: text until clicked, then their inputs, side by side on one
			// line (so without labels and spin buttons), until none of them has the focus any more.
			tempo.MinWidth = 0;
			tempo.Width = 72;
			tempo.ShowButtonSpinner = false;
			ToolTip.SetTip(key, L.T("Playing key: the key the group plays the song in"));
			ToolTip.SetTip(originalKey, L.T("Original key: the key the song was written or recorded in"));
			ToolTip.SetTip(tempo, L.T("Tempo (bpm)"));
			ToolTip.SetTip(beat, L.T("Beat"));
			var originalLabel = new TextBlock { Text = L.T("orig."), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
			// Tempo, beat, then the keys (as the details read in the editor).
			var detailsInputs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { tempo, beat, key, originalLabel, originalKey } };

			// The song with the keys, tempo and beat as they are in the inputs.
			SongDetails WithDetails() => song with
			{
				PlayingKey = KeyOf(key),
				OriginalKey = KeyOf(originalKey),
				Beat = BeatOf(beat, song.Beat),
				Tempo = (float)Math.Round(tempo.Value ?? (decimal)song.Tempo, 2),
			};

			// The playing key moved by the member's transpose, with the amount, as in the song's header.
			var info = PageLayout.SongInfo(song, mySetting.ActiveTranspose);
			var detailsText = new TextBlock
			{
				Opacity = 0.7,
				Background = Brushes.Transparent,
				Cursor = new Cursor(StandardCursorType.Hand),
				Margin = new Thickness(0, 0, 0, 5),
			};
			// The playing key larger, as everywhere.
			PageLayout.SetDetailsText(detailsText, string.IsNullOrEmpty(info) ? L.T("Set tempo, beat and keys") : info, PageLayout.MovedKey(song.PlayingKey, mySetting.ActiveTranspose));
			ToolTip.SetTip(detailsText, L.T("Click to change the tempo, beat, playing key and original key"));
			var detailsSlot = new ContentControl { VerticalAlignment = VerticalAlignment.Bottom, Content = detailsText };
			detailsText.Tapped += (_, e) =>
			{
				e.Handled = true;
				detailsSlot.Content = detailsInputs;
				Dispatcher.UIThread.Post(() => tempo.Focus());
			};

			// Whether the focus is in one of the three inputs: in the input itself, or in the open
			// list of a drop-down (which is in a window of its own, but logically inside the drop-down).
			bool FocusInDetails()
			{
				if (key.IsDropDownOpen || originalKey.IsDropDownOpen || beat.IsDropDownOpen)
				{
					return true;
				}

				var focused = TopLevel.GetTopLevel(detailsInputs)?.FocusManager?.GetFocusedElement();
				if (focused is Visual visual && (visual == detailsInputs || detailsInputs.IsVisualAncestorOf(visual)))
				{
					return true;
				}

				for (var logical = focused as ILogical; logical != null; logical = logical.LogicalParent)
				{
					if (logical == detailsInputs)
					{
						return true;
					}
				}

				return false;
			}

			// The details as edited so far, the key moved by the member's own transpose (with its value):
			// also when that changes while editing (the capo is there too, see ApplyMySetting).
			void ShowDetailsText()
			{
				var details = WithDetails();
				var edited = PageLayout.SongInfo(details, mySetting.ActiveTranspose);
				PageLayout.SetDetailsText(detailsText, string.IsNullOrEmpty(edited) ? L.T("Set tempo, beat and keys") : edited, PageLayout.MovedKey(details.PlayingKey, mySetting.ActiveTranspose));
			}

			showEditorDetails = ShowDetailsText;

			// Checked a moment after the focus left one of them: by then it is where it went.
			void CheckDetailsFocus() => Dispatcher.UIThread.Post(() =>
			{
				if (detailsSlot.Content == detailsInputs && !FocusInDetails())
				{
					ShowDetailsText();
					detailsSlot.Content = detailsText;
				}
			});
			detailsInputs.LostFocus += (_, _) => CheckDetailsFocus();
			key.DropDownClosed += (_, _) => CheckDetailsFocus();
			originalKey.DropDownClosed += (_, _) => CheckDetailsFocus();
			beat.DropDownClosed += (_, _) => CheckDetailsFocus();

			// The tags likewise: chips (or "Add tags") until clicked, then a text box of tags separated
			// by commas, until it loses the focus or Enter is pressed.
			var tagsBox = new TextBox
			{
				Text = SongTags.Tidy(song.Tags),
				PlaceholderText = L.T("Tags, separated by spaces"),
				MinWidth = 240,
				MaxLength = 500,
			};
			ToolTip.SetTip(tagsBox, L.T("Tags, separated by spaces (e.g. ballad christmas)"));
			// The artist likewise: "by …" (or "Add artist") until clicked, then its text box, until it
			// loses the focus or Enter is pressed.
			var artistSlot = new ContentControl { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 12, 5) };
			void ShowArtistText()
			{
				// Taken without spaces at the ends (also when left by clicking elsewhere).
				var text = artist.Text?.Trim() ?? "";
				if (artist.Text != text)
				{
					artist.Text = text;
				}

				var shown = new TextBlock
				{
					Text = text.Length == 0 ? L.T("Add artist") : L.T("by {0}", text),
					Opacity = 0.7,
					FontStyle = text.Length == 0 ? FontStyle.Italic : FontStyle.Normal,
					Background = Brushes.Transparent,
					Cursor = new Cursor(StandardCursorType.Hand),
				};
				ToolTip.SetTip(shown, L.T("Click to change the artist"));
				shown.Tapped += (_, e) =>
				{
					e.Handled = true;
					ShowArtistBox();
				};
				artistSlot.Content = shown;
			}

			// The artist as it was when its box opened (for its ✓, shown once it's changed).
			var artistWhenOpened = artist.Text ?? "";
			// Hides the ✓ as the box opens (nothing's changed yet); set once the ✓ is made, below.
			Action hideArtistOk = () => { };
			void ShowArtistBox()
			{
				artistWhenOpened = artist.Text ?? "";
				hideArtistOk();
				artistSlot.Content = artist;
				Dispatcher.UIThread.Post(() => artist.Focus());
			}

			artist.LostFocus += (_, _) => ShowArtistText();
			// A ✓ in the box once the artist is changed: it takes it, as Enter does (the lyrics get the
			// focus). It doesn't take the focus itself, so pressing it doesn't first leave the box.
			var artistOk = PageLayout.OkButton(L.T("Take the artist"));
			artistOk.Focusable = false;
			PageLayout.OkInBox(artist, artistOk, () => (artist.Text ?? "") != artistWhenOpened);
			artistOk.Click += (_, _) => editor.Focus();
			hideArtistOk = () => artistOk.IsVisible = false;
			artist.KeyDown += (_, e) =>
			{
				if (e.Key == Avalonia.Input.Key.Enter)
				{
					e.Handled = true;
					editor.Focus();
				}
			};
			ShowArtistText();

			// 12px after it, as after the name and the artist (the details come next).
			var tagsSlot = new ContentControl { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 12, 3) };

			// Below the box, the songbook's tags that the song doesn't have yet, narrowed to the ones
			// containing what's typed after the last space; clicking one puts it in the box.
			var usedTagsList = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6, MaxWidth = 360 };
			var usedTagsFrame = new Border
			{
				Padding = new Thickness(8),
				CornerRadius = new CornerRadius(6),
				BorderThickness = new Thickness(1),
				Child = usedTagsList,
			};
			usedTagsFrame.Bind(Border.BackgroundProperty, usedTagsFrame.GetResourceObservable("FlyoutPresenterBackground"));
			usedTagsFrame.Bind(Border.BorderBrushProperty, usedTagsFrame.GetResourceObservable("FlyoutBorderThemeBrush"));
			var usedTagsPopup = new Avalonia.Controls.Primitives.Popup
			{
				PlacementTarget = tagsBox,
				Placement = PlacementMode.BottomEdgeAlignedLeft,
				VerticalOffset = 4,
				Child = usedTagsFrame,
			};
			var tagsEditor = new Panel { Children = { tagsBox, usedTagsPopup } };
			IReadOnlyList<string>? usedTags = null;
			// Set while a tag in the popup is being clicked, so the box keeps showing.
			var pickingTag = false;

			// The text after the last space (or comma): the tag being typed.
			string TypedTag()
			{
				var text = tagsBox.Text ?? "";
				return text[(text.LastIndexOfAny(SongTags.Separators) + 1)..].Trim().TrimStart('#');
			}

			void PickTag(string tag)
			{
				var text = tagsBox.Text ?? "";
				var kept = text[..(text.LastIndexOfAny(SongTags.Separators) + 1)];
				tagsBox.Text = SongTags.Join(SongTags.Parse(kept).Append(tag)) + " ";
				tagsBox.CaretIndex = tagsBox.Text.Length;
				tagsBox.Focus();
			}

			void ShowUsedTags()
			{
				var typed = TypedTag();
				var have = SongTags.Parse(tagsBox.Text);
				var offered = (usedTags ?? [])
					.Where(tag => !have.Contains(tag, StringComparer.CurrentCultureIgnoreCase) || tag.Equals(typed, StringComparison.CurrentCultureIgnoreCase))
					.Where(tag => typed.Length == 0 || tag.Contains(typed, StringComparison.CurrentCultureIgnoreCase))
					.Where(tag => !tag.Equals(typed, StringComparison.CurrentCultureIgnoreCase))
					.ToArray();
				usedTagsList.Children.Clear();
				foreach (var tag in offered)
				{
					var chip = PageLayout.TagChip(tag, 13);
					chip.Cursor = new Cursor(StandardCursorType.Hand);
					chip.Padding = new Thickness(10, 3);
					ToolTip.SetTip(chip, L.T("Add {0}", tag));
					chip.PointerPressed += (_, e) =>
					{
						pickingTag = true;
						e.Handled = true;
					};
					chip.PointerReleased += (_, e) =>
					{
						e.Handled = true;
						PickTag(tag);
						pickingTag = false;
					};
					usedTagsList.Children.Add(chip);
				}

				usedTagsPopup.IsOpen = offered.Length > 0 && tagsSlot.Content == tagsEditor;
			}

			tagsBox.GotFocus += async (_, _) =>
			{
				if (usedTags == null && LoadUsedTags is { } load)
				{
					try
					{
						usedTags = await load();
					}
					catch (Exception ex)
					{
						usedTags = [];
						System.Diagnostics.Debug.WriteLine($"Couldn't get the songbook's tags: {ex.Message}");
					}
				}

				ShowUsedTags();
			};
			tagsBox.TextChanged += (_, _) =>
			{
				if (tagsBox.IsFocused)
				{
					ShowUsedTags();
				}
			};

			void ShowTagsText()
			{
				usedTagsPopup.IsOpen = false;
				// Taken tidied: each tag without spaces round it, once, one space between them, and written
				// as the songbook already has it ("rock" typed for its "Rock" is "Rock").
				var known = usedTags ?? [];
				var tidied = SongTags.Join(SongTags.Parse(tagsBox.Text)
					.Select(tag => known.FirstOrDefault(existing => existing.Equals(tag, StringComparison.CurrentCultureIgnoreCase)) ?? tag));
				if ((tagsBox.Text ?? "") != tidied)
				{
					tagsBox.Text = tidied;
				}

				var tags = SongTags.Sorted(tagsBox.Text); // As they'll be saved.
				Control shown = tags.Count == 0
					? new TextBlock { Text = L.T("Add tags"), Opacity = 0.7, FontStyle = FontStyle.Italic, Margin = new Thickness(0, 0, 0, 2) }
					: PageLayout.TagChips(tags);
				var holder = new Border { Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand), Child = shown };
				ToolTip.SetTip(holder, L.T("Click to change the tags"));
				holder.Tapped += (_, e) =>
				{
					e.Handled = true;
					ShowTagsBox();
				};
				tagsSlot.Content = holder;
			}

			// The tags as they were when the box opened (for its ✓, shown once they're changed).
			var tagsWhenOpened = tagsBox.Text ?? "";
			// Hides the ✓ as the box opens (nothing's changed yet); set once the ✓ is made, below.
			Action hideTagsOk = () => { };
			void ShowTagsBox()
			{
				tagsWhenOpened = tagsBox.Text ?? "";
				hideTagsOk();
				tagsSlot.Content = tagsEditor;
				Dispatcher.UIThread.Post(() =>
				{
					tagsBox.Focus();
					tagsBox.CaretIndex = tagsBox.Text?.Length ?? 0;
				});
			}

			// Checked a moment after the focus left: a tag clicked in the popup brings it back.
			tagsBox.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
			{
				if (!pickingTag && !tagsBox.IsFocused)
				{
					ShowTagsText();
				}
			});
			// A ✓ in the box once the tags are changed: it takes them, as Enter does.
			var tagsOk = PageLayout.OkButton(L.T("Take the tags"));
			tagsOk.Focusable = false;
			PageLayout.OkInBox(tagsBox, tagsOk, () => (tagsBox.Text ?? "") != tagsWhenOpened);
			tagsOk.Click += (_, _) => editor.Focus();
			hideTagsOk = () => tagsOk.IsVisible = false;
			tagsBox.KeyDown += (_, e) =>
			{
				if (e.Key == Avalonia.Input.Key.Enter)
				{
					e.Handled = true;
					editor.Focus();
				}
				else if (e.Key == Avalonia.Input.Key.Escape && usedTagsPopup.IsOpen)
				{
					e.Handled = true;
					usedTagsPopup.IsOpen = false;
				}
			};
			ShowTagsText();

			// Tab opens the next item to edit (Shift+Tab the one before), round in this order: the name,
			// the artist, the tags, the tempo and beat, the playing and original keys, and the lyrics.
			Control[] tabOrder = [name, artist, tagsBox, tempo, beat, key, originalKey, editor];
			void OpenForEditing(int index)
			{
				switch (index)
				{
					case 0:
						ShowNameBox();
						break;
					case 1:
						ShowArtistBox();
						break;
					case 2:
						ShowTagsBox();
						break;
					case 7:
						editor.Focus();
						break;
					default:
						detailsSlot.Content = detailsInputs;
						var input = tabOrder[index];
						Dispatcher.UIThread.Post(() => input.Focus());
						break;
				}
			}

			if (editTabHandler != null)
			{
				RemoveHandler(KeyDownEvent, editTabHandler);
			}

			editTabHandler = (_, e) =>
			{
				var backwards = e.KeyModifiers == KeyModifiers.Shift;
				if (e.Key != Key.Tab || !(backwards || e.KeyModifiers == KeyModifiers.None) || !IsEditing
				    || key.IsDropDownOpen || originalKey.IsDropDownOpen || beat.IsDropDownOpen)
				{
					return;
				}

				// Where the focus is now (the tempo's own text box is inside it); nowhere: before the name.
				var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
				var at = Array.FindIndex(tabOrder, control => focused != null && (control == focused || control.IsVisualAncestorOf(focused)));
				if (at < 0 && !backwards)
				{
					at = tabOrder.Length - 1;
				}

				e.Handled = true;
				OpenForEditing(((at < 0 ? 0 : at) + (backwards ? -1 : 1) + tabOrder.Length) % tabOrder.Length);
			};
			AddHandler(KeyDownEvent, editTabHandler, Avalonia.Interactivity.RoutingStrategies.Tunnel);

			// Beside the tools as far as they fit; what doesn't goes on the next line, which takes the
			// whole width, under the tools too.
			// The name, the artist, the tags, then tempo, beat and keys.
			editHeader = new CornerWrapPanel { VerticalAlignment = VerticalAlignment.Top, Children = { nameSlot, artistSlot, tagsSlot, detailsSlot } };

			// The media button, the capo, Save and Cancel take the pencil's place at the right of the title.
			// (The capo's button moves here from the lyrics' tools, and back when the lyrics show again.)
			(transposeButton.Parent as Panel)?.Children.Remove(transposeButton);
			titleActions.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { media, transposeButton, save, cancel } };
			ShowMySettingButtons(shownWithChords);
			ShowTitle();

			// A song needs a name.
			save.IsEnabled = !string.IsNullOrWhiteSpace(song.Name);
			name.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(name.Text);

			cancel.Click += (_, _) =>
			{
				ShowLyrics();
				EditCancelled?.Invoke();
			};
			save.Click += async (_, _) =>
			{
				KeepTyped();

				var edited = WithDetails() with
				{
					Name = name.Text!.Trim(),
					Lyrics = groupText,
					MediaLink = mediaLink.Trim(),
					Tags = SongTags.Tidy(tagsBox.Text),
					Artist = artist.Text?.Trim() ?? "",
				};

				var inputs = new Control[] { save, cancel, media, name, artist, key, originalKey, tempo, beat, tagsBox, editor, groupChoice, myChoice, memberChoice, removeMine };
				foreach (var input in inputs)
				{
					input.IsEnabled = false;
				}

				error.IsVisible = false;
				try
				{
					var before = song.MediaLink;
					var keyBefore = song.PlayingKey;
					song = await saveSong(edited);
					UploadNewSound(before, song);

					// The playing key changed while the member's capo or transpose is on: their transpose
					// moves the other way, so the key they play (and their chords) stay as they were.
					if (mySetting is { Transpose: not 0, TransposeOff: false } && SaveMySetting is { } saveTranspose
					    && Transpose.Semitones(keyBefore, song.PlayingKey) is var moved and not 0)
					{
						var kept = mySetting.Transpose - moved;
						kept = kept > MySongSetting.MaxTranspose ? kept - 12 : kept < MySongSetting.MinTranspose ? kept + 12 : kept;
						var changed = mySetting with { Transpose = kept };
						await saveTranspose(changed);
						mySetting = changed;
					}

					// Their own lyrics: stored if changed (a copy of the band's left as it was isn't a version of their own).
					if (myText != null && SaveMySetting is { } saveMine)
					{
						var mine = string.IsNullOrWhiteSpace(myText) || (!mySetting.HasLyrics && myText == groupText) ? "" : myText;
						if (mine != mySetting.Lyrics)
						{
							var changed = mySetting with { Lyrics = mine };
							await saveMine(changed);
							mySetting = changed;
						}
					}

					// Other members' lyrics (by an admin): stored if changed, as for their own.
					if (SaveMemberLyrics is { } saveTheirs)
					{
						foreach (var member in membersLyrics)
						{
							if (!memberTexts.TryGetValue(member.MemberId, out var typed))
							{
								continue;
							}

							var theirs = string.IsNullOrWhiteSpace(typed) || (string.IsNullOrWhiteSpace(member.Lyrics) && typed == groupText) ? "" : typed;
							if (theirs != member.Lyrics)
							{
								await saveTheirs(member.MemberId, theirs);
							}
						}
					}

					// The lyrics page shows the version just edited (one's own or the band's).
					if (mySetting.HasLyrics && editingMember == null)
					{
						ShowGroupLyrics = !editingMine;
					}

					ShowSongHeader();
					ShowLyrics();
					SongSaved?.Invoke(song);
				}
				catch (Exception ex)
				{
					// The edits stay in the boxes, so nothing is lost; Save can be tried again.
					error.Text = L.T("Couldn't save. {0}", ex.Message);
					error.IsVisible = true;
					foreach (var input in inputs)
					{
						input.IsEnabled = true;
					}
				}
			};

			// The name and details are in the title; the lyrics take the page.
			Grid.SetRow(editor, 1);
			body.Content = new Grid
			{
				Margin = new Thickness(0, 0, 0, 16),
				RowDefinitions = new RowDefinitions("Auto,*"),
				Children = { new StackPanel { Children = { error, midiNotes, new DockPanel { Children = { lyricsTools, lyricsChoice } } } }, editor },
			};

			// A song without a name yet (a new one) starts in the name's box, others in the lyrics.
			if (string.IsNullOrWhiteSpace(song.Name))
			{
				nameSlot.Content = name;
				name.AttachedToVisualTree += (_, _) => name.Focus();
			}
			else
			{
				ShowNameText();
				// The caret at the start of the line the song is at (in the lyrics it was shown in), in sight.
				var caret = startLine is { } line && startInMine == editingMine ? StartOfLine(editor.Text ?? "", line) : (int?)null;
				editor.Focus();
				if (caret is { } index)
				{
					Dispatcher.UIThread.Post(() =>
					{
						// (Putting the caret there scrolls the box to it.)
						editor.SelectionStart = editor.SelectionEnd = index;
						editor.CaretIndex = index;
					}, DispatcherPriority.Loaded);
				}
			}
		}

		// A key as typed: a note A to G, then # or b, then m (minor); e.g. "F#m", "Bb", "C".
		private static readonly System.Text.RegularExpressions.Regex KeyPattern = new("^[A-G][#b]?m?$");

		/// <summary>
		/// A key as pasted or picked, written the way keys are: the note in capitals, minor as "m" (so
		/// "f#M" is "F#m"). Not checked; see <see cref="KeyPattern"/>.
		/// </summary>
		private static string TidyKey(string? text)
		{
			text = text?.Trim() ?? "";
			return text.Length == 0 ? "" : char.ToUpperInvariant(text[0]) + text[1..].Replace('M', 'm');
		}

		/// <summary>
		/// What typing <paramref name="typed"/> over the selection (or at the caret) of a key's text makes
		/// of it, with the caret after it; null if that isn't a key, so it isn't typed. A note typed first
		/// in lower case is minor, the caret before the "m" for a # or b ("f" is "F|m"); "M" is "m"; "#"
		/// is sharp and "b" (after the note) flat.
		/// </summary>
		private static (string Text, int Caret)? TypeInKey(string text, int start, int end, string typed)
		{
			foreach (var c in typed)
			{
				var before = text[..start];
				var after = text[end..];
				string? result = null;
				var caret = 0;
				if (start == 0 && c is >= 'a' and <= 'g' or >= 'A' and <= 'G')
				{
					// The note. In lower case it's minor (unless the rest says so already): the caret before
					// the "m", for a # or b to go in.
					var note = char.ToUpperInvariant(c).ToString();
					var minor = char.IsLower(c) && !after.Contains('m');
					result = note + (minor ? "m" : "") + after;
					caret = 1;
				}
				else if (start > 0)
				{
					var put = c == 'M' ? 'm' : c;
					result = before + put + after;
					caret = start + 1;
				}

				if (result == null || !KeyPattern.IsMatch(result))
				{
					return null;
				}

				text = result;
				start = end = caret;
			}

			return (text, start);
		}

		/// <summary>
		/// A key to type or pick: a drop-down of <see cref="Keys"/> whose text can be typed too, but only
		/// as a key (a note A to G, then # or b, then m): what wouldn't make a key can't be typed (see
		/// <see cref="TypeInKey"/>). Empty is no key (<paramref name="none"/> shows then). The key typed
		/// or picked: <see cref="KeyOf"/>.
		/// </summary>
		private static ComboBox KeyChoice(string current, string none)
			=> TypedChoice(Keys, current, L.T(none), TypeInKey, TidyKey, key => key.Length == 0 || KeyPattern.IsMatch(key));

		/// <summary>The key in a <see cref="KeyChoice"/>: what's typed or picked, empty for none.</summary>
		private static string KeyOf(ComboBox box) => TidyKey(box.Text) is var key && KeyPattern.IsMatch(key) ? key : "";

		// A beat (time signature) as it's typed, part-way too: beats per bar, then "/" and the note value ("6", "6/", "6/8").
		private static readonly System.Text.RegularExpressions.Regex BeatTyping = new(@"^[1-9][0-9]?(/([1-9][0-9]?)?)?$");

		// A whole beat: beats per bar (1 to 99) over a note value of 2, 4, 8, 16 or 32 ("4/4", "6/8", "12/8").
		private static readonly System.Text.RegularExpressions.Regex BeatPattern = new(@"^[1-9][0-9]?/(2|4|8|16|32)$");

		/// <summary>What typing <paramref name="typed"/> over the selection of a beat's text makes of it, with the caret after it; null if that can't be a beat.</summary>
		private static (string Text, int Caret)? TypeInBeat(string text, int start, int end, string typed)
		{
			var result = text[..start] + typed + text[end..];
			return BeatTyping.IsMatch(result) ? (result, start + typed.Length) : null;
		}

		/// <summary>
		/// A beat to type or pick, as a key is (see <see cref="KeyChoice"/>): a drop-down of <see cref="Beats"/>
		/// whose text can be typed too, but only as a beat ("6/8"). The beat: <see cref="BeatOf"/>.
		/// </summary>
		private static ComboBox BeatChoice(string current)
			=> TypedChoice(Beats, current, null, TypeInBeat, text => text?.Trim() ?? "", beat => beat.Length == 0 || BeatTyping.IsMatch(beat));

		/// <summary>The beat in a <see cref="BeatChoice"/>; <paramref name="fallback"/> while it isn't a whole beat (e.g. "6/").</summary>
		private static string BeatOf(ComboBox box, string fallback) => (box.Text?.Trim() ?? "") is var beat && BeatPattern.IsMatch(beat) ? beat : fallback;

		/// <summary>
		/// A drop-down of <paramref name="options"/> whose text can be typed too, but only as
		/// <paramref name="typeIn"/> allows: what it refuses can't be typed (it's checked before it's in
		/// the text). Pasted, deleted or picked text is tidied with <paramref name="tidy"/>, and if
		/// <paramref name="allowed"/> refuses it, the text before stays. Narrow, highlighted while it has
		/// the focus as a text box is.
		/// </summary>
		/// <param name="typeIn">What typing text over a selection (start, end) makes of the text, with the caret; null to refuse it.</param>
		private static ComboBox TypedChoice(IEnumerable<string> options, string current, string? placeholder,
			Func<string, int, int, string, (string Text, int Caret)?> typeIn, Func<string?, string> tidy, Func<string, bool> allowed)
		{
			var items = new List<string>(options);
			if (!string.IsNullOrWhiteSpace(current) && !items.Contains(current))
			{
				items.Add(current);
			}

			var box = new ComboBox
			{
				ItemsSource = items,
				IsEditable = true,
				Text = current,
				PlaceholderText = placeholder,
			};
			HighlightWhileFocused(box);

			// Narrow (about 70% of a drop-down's usual width), room for "F#m": the text box inside may be
			// narrower than a text box's usual least width (else its text scrolls out of sight to the
			// left), with less room before the text; above and below it as in a text box, so the text
			// sits at the same height.
			box.Width = 76;
			PageLayout.CenterTypedText(box, leftPadding: 8);

			// Typing: checked before it's in the text, so only what's allowed can be typed.
			box.AddHandler(InputElement.TextInputEvent, (_, e) =>
			{
				if (e.Source is not TextBox input || string.IsNullOrEmpty(e.Text))
				{
					return;
				}

				e.Handled = true;
				var text = input.Text ?? "";
				var start = Math.Min(input.SelectionStart, input.SelectionEnd);
				var end = Math.Max(input.SelectionStart, input.SelectionEnd);
				if (typeIn(text, Math.Clamp(start, 0, text.Length), Math.Clamp(end, 0, text.Length), e.Text) is { } typed)
				{
					input.Text = typed.Text;
					input.SelectionStart = input.SelectionEnd = input.CaretIndex = typed.Caret;
				}
			}, RoutingStrategies.Tunnel);

			// Alt+Down and Alt+Up: the next or previous item, without the list (which they'd open otherwise);
			// from text that isn't an item, the first or last.
			box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
			{
				if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Down or Key.Up) || box.IsDropDownOpen || items.Count == 0)
				{
					return;
				}

				e.Handled = true;
				var index = items.IndexOf(box.Text ?? "");
				var next = index < 0
					? (e.Key == Key.Down ? 0 : items.Count - 1)
					: Math.Clamp(index + (e.Key == Key.Down ? 1 : -1), 0, items.Count - 1);
				box.SelectedIndex = next;
				// The item's text in the box, whole (and selected, to type over).
				box.Text = items[next];
				if (e.Source is TextBox input)
				{
					input.SelectAll();
				}
			}, RoutingStrategies.Tunnel);

			// Pasting, deleting or picking: tidied, and if that isn't allowed (e.g. the note deleted from
			// the key "F#m"), the text before stays.
			var accepted = current;
			var tidying = false;
			box.PropertyChanged += (_, e) =>
			{
				if (e.Property != ComboBox.TextProperty || tidying)
				{
					return;
				}

				var tidied = tidy(box.Text);
				tidying = true;
				try
				{
					if (allowed(tidied))
					{
						accepted = tidied;
						if (box.Text != tidied)
						{
							box.Text = tidied;
						}
					}
					else
					{
						// Not allowed: what was typed is left out, the text before stays.
						box.Text = accepted;
					}

					SelectMatching();
				}
				finally
				{
					tidying = false;
				}
			};

			// The list's selection follows the text (typed, pasted, or put back with Escape): the item it
			// is, or none, so picking any item (the one selected before too) always puts it in the text.
			void SelectMatching()
			{
				var match = items.FirstOrDefault(item => item == box.Text);
				if (Equals(box.SelectedItem, match))
				{
					return;
				}

				// No item: none selected, without the drop-down emptying its text as it does for no selection.
				var text = box.Text;
				box.SelectedItem = match;
				if (box.Text != text)
				{
					box.Text = text;
				}
			}

			return box;
		}

		/// <summary>
		/// The drop-down's border as a text box's while the focus is in it (in its text or its list): the
		/// theme's focused text box brush and thickness; the theme's own border again when it leaves.
		/// </summary>
		private static void HighlightWhileFocused(ComboBox box)
		{
			void Show()
			{
				// The drop-down's own border: the first border its template made.
				if (box.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.TemplatedParent == box) is not { } border)
				{
					return;
				}

				if (box.IsKeyboardFocusWithin || box.IsDropDownOpen)
				{
					if (box.TryFindResource("TextControlBorderBrushFocused", box.ActualThemeVariant, out var brush) && brush is IBrush b)
					{
						border.BorderBrush = b;
					}

					if (box.TryFindResource("TextControlBorderThemeThicknessFocused", box.ActualThemeVariant, out var thickness) && thickness is Thickness t)
					{
						border.BorderThickness = t;
					}
				}
				else
				{
					border.ClearValue(Border.BorderBrushProperty);
					border.ClearValue(Border.BorderThicknessProperty);
				}
			}

			box.PropertyChanged += (_, e) =>
			{
				if (e.Property == IsKeyboardFocusWithinProperty || e.Property == ComboBox.IsDropDownOpenProperty)
				{
					Show();
				}
			};
		}


		private static Control Field(string label, Control input) => new StackPanel
		{
			Spacing = 4,
			Margin = new Thickness(0, 0, 16, 0),
			Children = { new TextBlock { Text = label, FontSize = 13, Opacity = 0.75 }, input },
		};
	}
}
