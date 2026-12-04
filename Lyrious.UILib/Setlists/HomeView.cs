using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lyrious.UILib.Login;
using Path = Avalonia.Controls.Shapes.Path;
using Shape = Avalonia.Controls.Shapes.Shape;
using ToggleButton = Avalonia.Controls.Primitives.ToggleButton;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// The signed-in app: the current page with two drawers, opened from buttons in the top corners.
	/// The left drawer holds the member, buttons showing the current band, setlist and song (each opens a
	/// list on the page to choose another) and account actions; the right drawer lists the
	/// current setlist's songs with key, tempo and beat, for jumping to another song. Each drawer can be
	/// pinned: it then docks beside the page and stays open, instead of sliding over it and closing
	/// after use. Opens on the page chosen by <see cref="StartPage.DetermineAsync"/> and saves the
	/// selected setlist and song to the group, so the next login resumes there. Tapping the lyrics
	/// turns focus mode on or off: drawers and their buttons are hidden, leaving just the song.
	/// The band shown is the member's joined band (<c>Member.JoinedGroup</c>): the one they follow
	/// live. Joining another band in one session switches all the member's sessions to it. When another member changes its current setlist or song, or starts or stops playing,
	/// the app follows.
	/// </summary>
	public sealed class HomeView : UserControl
	{
		private static string MenuIcon => AppIcons.Load("menu");
		// A list icon: three lines with a dot in front of each.
		private static string ListIcon => AppIcons.Load("list");
		private static string NoSong => L.T("Choose a song");

		/// <summary>A page's room at the sides, clear of the drawer buttons over the top corners (4 of margin plus 40 wide).</summary>
		internal static readonly Thickness PageMargin = new(44, 0);

		private static string AddIcon => AppIcons.Load("add");
		private static string CloseIcon => AppIcons.Load("close");
		// A magnifying glass: the lens and its handle.
		private static string SearchIcon => AppIcons.Search;
		// A pushpin: head, body widening to a base, and the needle.
		private static string ToolsIcon => AppIcons.Load("tools");
		private static string MoveIcon => AppIcons.Load("move");
		private static string ImportIcon => AppIcons.Load("import");
		private static string PinIcon => AppIcons.Load("pin");

		private readonly ISetlistService service;
		private readonly TextBlock groupName = new() { Text = L.T("Choose a group"), FontSize = 18, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
		private readonly TextBlock setlistTitle = new() { Text = L.T("Setlist"), FontSize = 20, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
		private readonly ContentControl setlistDrawerBody = new();
		private readonly TextBlock currentSetlistName = new() { Text = L.T("Choose a setlist"), FontSize = 18, FontWeight = FontWeight.Normal, FontStyle = FontStyle.Italic, TextTrimming = TextTrimming.CharacterEllipsis };
		private readonly TextBlock currentSongName = new() { Text = NoSong, FontSize = 18, FontWeight = FontWeight.Normal, FontStyle = FontStyle.Italic, TextTrimming = TextTrimming.CharacterEllipsis };
		private readonly Button chooseSetlistButton;
		private readonly Button chooseSongButton;
		private readonly Button findSongButton;
		private readonly Button playlogButton;
		private readonly Button chooseGroupButton;
		private readonly TextBlock syncStatus = new() { FontSize = 13, Opacity = 0.7 };
		// The address for the other devices while the app is shared on the local network, shown as a QR code
		// under Sync (see ShowSharingCode); null when it isn't shared.
		private string? sharingCodeAddress;
		// The left drawer's Sync button: highlighted while changes made here haven't reached the server.
		private Button? syncButton;
		// The right drawer's tools button: enabled while songs can be moved in and added to the current
		// setlist (not the songbook shown as one); the setlist's tools follow it.
		private readonly Button setlistToolsButton = IconButton(ToolsIcon, L.T("Setlist tools"));
		// The right drawer's search: the box takes the place of the setlist's name and the tools, and
		// only the songs with the text in their name are listed.
		private readonly TextBox setlistSearchBox = PageLayout.WithClearButton(new TextBox { PlaceholderText = L.T("Search songs and tags"), VerticalAlignment = VerticalAlignment.Center, IsVisible = false });
		private readonly ContentControl page = new();
		private readonly SplitView menuDrawer;
		private readonly SplitView setlistDrawer;
		private readonly Grid topRow;
		private readonly PlaybackBar playbackBar = new() { IsVisible = false };

		// A short message over the bottom of the page, e.g. why something can't be done right now.
		private readonly TextBlock noticeText = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
		private readonly Border notice;
		private int noticeVersion;

		// The pages shown before the current one, for the ✕ on the middle pages (newest last).
		private readonly List<Control> history = [];
		private bool goingBack;
		private const int HistoryLimit = 20;

		// A band change of song that arrived while playing, to follow once playing stops.
		private GroupSummary? pendingFollow;

		// The waiting change is a catch-up (band sync turned on): the band's values win over this member's.
		private bool pendingCatchUp;

		// The play being timed (added to the playlog on pressing play): its length is stored when
		// that lyrics page stops scrolling.
		private (LyricScrollView View, Task<Guid?> Play, DateTime Started)? timedPlay;
		// The lyrics whose play goes on while Find online is open (see FindLyricsOnlineAsync); null when none.
		private LyricScrollView? playingAway;

		// Records the band while a song plays, when this device records plays (a device setting).
		private PlayRecorder? playRecorder;
		private PlayRecorder Recorder => playRecorder ??= new PlayRecorder(service, text => Dispatcher.UIThread.Post(() => ShowNotice(text)));

		/// <summary>
		/// Band sync (the globe in the play toolbar): follow the joined band's current song, setlist and
		/// play/stop, and send this member's. Off, the member picks songs and plays on their own.
		/// </summary>
		private bool groupSync = PlaybackSettings.GroupSync;

		// The current setlist's songs, for the next song in the playback toolbar.
		private IReadOnlyList<SetlistEntry> playbackEntries = [];

		// A group the member joined in another session, to switch to once they're done editing.
		private Guid? pendingJoinedGroup;

		// Focus mode: only the lyrics page, without drawers or their buttons. How each drawer was
		// hidden is remembered, to bring it back afterwards; pinned drawers stay pinned.
		private bool focusMode;
		private DrawerHiding menuHiding;
		private DrawerHiding setlistHiding;

		private enum DrawerHiding { None, Closed, Invisible }

		// What the app is showing, so the setlist drawer knows which setlist and song are current.
		private GroupSummary? currentGroup;
		private SetlistSummary? currentSetlist;
		private Guid? currentEntryId;
		private Guid? currentSongId;

		// What the right drawer is showing: the setlist, and its song rows by entry id (for moving the highlight).
		private Guid? drawerSetlistId;
		private readonly Dictionary<Guid, Button> drawerRows = new();

		// While searching the right drawer: the tags of its songs to choose from, and the chosen ones
		// (a song is listed when it has all of them).
		private readonly WrapPanel drawerTagFilter = new() { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6, Margin = new Thickness(8, 0, 0, 8), IsVisible = false };
		private readonly HashSet<string> drawerChosenTags = new(StringComparer.CurrentCultureIgnoreCase);
		// And those longclicked: a song is listed when it has none of them.
		private readonly HashSet<string> drawerWithoutTags = new(StringComparer.CurrentCultureIgnoreCase);
		private int drawerLoad;

		/// <summary>Raised with the new password once the user has changed it on the profile page.</summary>
		public event Action<string>? PasswordChanged;

		/// <summary>Raised when the user wants to see or change the server (host) the app syncs with.</summary>
		public event Action? SyncRequested;

		/// <summary>Raised when the user wants to log out.</summary>
		public event Action? LogOutRequested;

		/// <summary>Raised when the user, using the app without an account, wants to log in.</summary>
		public event Action? LogInRequested;

		/// <summary>Raised when the user wants the password saved on this device removed.</summary>
		public event Action? ForgetSavedPasswordRequested;

		private readonly AuthenticatedUser user;
		// Offered on the profile page until used.
		private bool offerForgetSavedPassword;
		// The member's name, under "Profile" in the left drawer; follows a change of name on the profile page.
		private readonly TextBlock memberName = new() { FontSize = 13, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };

		/// <param name="offerForgetSavedPassword">Shows "Forget saved password" on the profile page (when a password is saved and the app can remove it).</param>
		/// <param name="skipOnboarding">Leaves out the screen of what's new (the view is made anew, e.g. in another language).</param>
		/// <param name="openSettings">Opens the settings page after the start page (made anew from Settings, e.g. after choosing another language there).</param>
		public HomeView(AuthenticatedUser user, ISetlistService service, bool offerForgetSavedPassword = false, bool skipOnboarding = false, bool openSettings = false)
		{
			this.service = service;
			this.user = user;
			// Without an account (or before logging in) there's no band to follow.
			if (user.IsGuest || user.NeedsLogin)
			{
				groupSync = false;
			}

			this.openSettings = openSettings;
			this.skipOnboarding = skipOnboarding;
			this.offerForgetSavedPassword = offerForgetSavedPassword;
			memberName.Text = user.DisplayName;
			// Sound files added here while offline go to the server once it can be reached.
			SoundSync.Watch(service);
			// The sound files' speed and pitch as they were (kept over restarts, see MediaState).
			if (App.SoundStore is { } tunedSounds)
			{
				MediaState.RestoreTuning(tunedSounds);
			}

			// The member's MIDI routing on this device (while MIDI is on), and its page from the MIDI popup.
			MidiRouting.Watch();
			MidiRouting.OpenRequested += OnMidiRoutingRequested;
			// MIDI tags learned from what comes in (while that's on): into the open song's lyrics.
			MidiLearning.Watch();
			MidiLearning.Learned += OnMidiLearned;
			// The sound files here get their fingerprints (once), to find the same sound added again (see SoundKeeping).
			if (App.SoundStore is { } soundStore)
			{
				_ = SoundKeeping.FillHashesAsync(soundStore);
			}
			// What they open is in their sub items (see MenuDrawerContent).
			chooseSetlistButton = DrawerPicker(L.T("Setlist"), currentSetlistName, L.T("Choose a setlist"));
			chooseSetlistButton.IsEnabled = false;
			chooseSongButton = DrawerPicker(L.T("Songbook"), currentSongName, L.T("Choose a song from the songbook"));
			chooseSongButton.IsEnabled = false;
			findSongButton = DrawerItem(L.T("Find online"));
			findSongButton.IsEnabled = false;
			findSongButton.Click += (_, _) => OpenInternetSearch();
			playlogButton = DrawerItem(L.T("Sessions"));
			playlogButton.IsEnabled = false;
			chooseGroupButton = DrawerPicker(L.T("Group"), groupName, L.T("Choose a group"));

			var menuButton = IconButton(MenuIcon, L.T("Open menu"));
			menuButton.HorizontalAlignment = HorizontalAlignment.Left;

			var setlistButton = IconButton(ListIcon, L.T("Open setlist"));
			setlistButton.HorizontalAlignment = HorizontalAlignment.Right;

			// The drawer buttons float over the top corners instead of taking a row of their own, so
			// pages start at the same height with or without them (as in focus mode). The page keeps
			// clear of the corners at the sides, so narrow windows don't put text under the buttons.
			topRow = new Grid { Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Top, Children = { menuButton, setlistButton } };
			drawerButtons = (menuButton, setlistButton);
			// A press on a drawer's button while the other drawer is open: that one closes and this one opens,
			// in the same press (the open drawer would otherwise take it, only to close). First, before the swipes.
			AddHandler(PointerPressedEvent, OnDrawerSwitchPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			AddHandler(PointerReleasedEvent, (_, e) =>
			{
				if (drawerSwitch == e.Pointer)
				{
					drawerSwitch = null;
					e.Handled = true; // Else it would close the drawer just opened.
				}
			}, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			// Swiping sideways on the lyrics: another song, or from the edges, the drawers (see OnSwipe*).
			AddHandler(PointerPressedEvent, OnSwipePressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			AddHandler(PointerMovedEvent, OnSwipeMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			// Two fingers sideways on a touchpad (sideways wheel steps) likewise.
			AddHandler(PointerWheelChangedEvent, OnSwipeWheel, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			AddHandler(PointerReleasedEvent, OnSwipeReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			AddHandler(PointerCaptureLostEvent, (_, e) =>
			{
				// Taken away (not let go): the song slides back.
				if (swipe is { } current && current.Pointer == e.Pointer)
				{
					swipe = null;
					if (slidePreview != null && slideTimer == null)
					{
						FinishSlide(current.Dx, go: false);
					}
				}
			}, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
			page.Margin = PageMargin;
			pageFrame.Child = page;
			pageHost.Children.Add(pageFrame);

			setlistDrawer = Drawer(SplitViewPanePlacement.Right, DrawerWidth);
			// The playback toolbar sits under the lyrics page, also in focus mode.
			DockPanel.SetDock(playbackBar, Dock.Bottom);
			notice = new Border
			{
				Child = noticeText,
				Padding = new Thickness(16, 10),
				CornerRadius = new CornerRadius(8),
				Margin = new Thickness(16, 0, 16, 64), // Above the playback toolbar.
				MaxWidth = 480,
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Bottom,
				IsVisible = false,
				IsHitTestVisible = false,
			};
			notice.Bind(Border.BackgroundProperty, notice.GetResourceObservable(LyriousTheme.CardBrush));
			// Over the pages: the media player, which plays on whichever page shows (see MediaPlayerLayer).
			var mediaPlayer = new MediaPlayerLayer();
			MediaPlayerLayer.Current = mediaPlayer;
			mediaPlayer.PlayingChanged += OnMediaPlayingChanged;
			setlistDrawer.Content = new Grid { Children = { new DockPanel { Children = { playbackBar, pageHost } }, mediaPlayer, topRow, notice } };
			playbackBar.PlayPauseRequested += () => PlayPause();
			// The bar counter: the lyrics page's song, where it is.
			playbackBar.BarAndBeat = () => (page.Content as LyricScrollView)?.BarAndBeat;
			playbackBar.StoppedPlace = () => (page.Content as LyricScrollView)?.StoppedMediaPlace;
			playbackBar.RestartRequested += () =>
			{
				(page.Content as LyricScrollView)?.ScrollToStart();
				// The band goes back to the start too (those following the place in the song).
				_ = SendPlaybackPositionAsync();
			};
			playbackBar.NextRequested += NextSong;
			// The MIDI button (shown while MIDI is on): the keyboard's sounds, to choose the open song's, in
			// a popup from the button, over the page (the lyrics stay).
			playbackBar.MidiRequested += button =>
			{
				var lyrics = page.Content as LyricScrollView;
				var open = lyrics is { IsEditing: false } ? lyrics : null;
				var midi = new MidiSoundsView(open, open?.SongName, popup: true);
				var popup = new Flyout { Content = midi, Placement = PlacementMode.TopEdgeAlignedRight };
				// Its ✕, or Escape: in the popup (it presses the ✕), or in the window under it while it's open
				// (the focus may have stayed there), before anything there takes the key.
				midi.CloseRequested += popup.Hide;
				var window = TopLevel.GetTopLevel(this);
				void OnEscape(object? sender, Avalonia.Input.KeyEventArgs e)
				{
					if (e.Key == Avalonia.Input.Key.Escape && e.KeyModifiers == Avalonia.Input.KeyModifiers.None)
					{
						e.Handled = true;
						popup.Hide();
					}
				}

				popup.Opened += (_, _) => window?.AddHandler(KeyDownEvent, OnEscape, Avalonia.Interactivity.RoutingStrategies.Tunnel);
				popup.Closed += (_, _) => window?.RemoveHandler(KeyDownEvent, OnEscape);
				popup.ShowAt(button);
			};
			playbackBar.SetGroupSync(groupSync);
			// Longclick on the globe: band sync on, with this member's setlist and song sent to the band.
			playbackBar.GroupSyncSendRequested += () =>
			{
				if (user.IsGuest || user.NeedsLogin)
				{
					AskToLogIn(playbackBar.GroupSyncButton, GroupSyncNeedsLogin);
					return;
				}

				groupSync = true;
				PlaybackSettings.GroupSync = true;
				playbackBar.SetGroupSync(true);
				pendingFollow = null; // This member's values win: nothing of the band's waits to apply.
				pendingCatchUp = false;
				_ = SendToGroupAsync();
			};
			playbackBar.GroupSyncToggled += on =>
			{
				if (on && (user.IsGuest || user.NeedsLogin))
				{
					playbackBar.SetGroupSync(false);
					AskToLogIn(playbackBar.GroupSyncButton, GroupSyncNeedsLogin);
					return;
				}

				groupSync = on;
				PlaybackSettings.GroupSync = on;
				if (on)
				{
					_ = CatchUpWithGroupAsync();
				}
				else
				{
					// A band change that waited for the stop no longer applies.
					pendingFollow = null;
					pendingCatchUp = false;
				}
			};
			setlistDrawer.Pane = SetlistDrawerContent(setlistButton);

			menuDrawer = Drawer(SplitViewPanePlacement.Left, DrawerWidth);
			menuDrawer.Content = setlistDrawer;
			menuDrawer.Pane = MenuDrawerContent(user, menuButton, offerForgetSavedPassword);
			// A drawer swiped in from the edge stays open when the swipe is let go.
			menuDrawer.PaneClosing += (_, e) => KeepSwipedDrawerOpen(menuDrawer, e);
			// Wide on a narrow window (see UpdateDrawerWidths): as the window changes, and a drawer is pinned or unpinned.
			SizeChanged += (_, e) =>
			{
				if (e.WidthChanged)
				{
					UpdateDrawerWidths();
				}
			};
			foreach (var drawer in new[] { menuDrawer, setlistDrawer })
			{
				drawer.PropertyChanged += (_, e) =>
				{
					if (e.Property == SplitView.DisplayModeProperty)
					{
						UpdateDrawerWidths();
					}
				};
			}
			setlistDrawer.PaneClosing += (_, e) => KeepSwipedDrawerOpen(setlistDrawer, e);

			menuButton.Click += (_, _) => menuDrawer.IsPaneOpen = true;
			setlistButton.Click += (_, _) =>
			{
				setlistDrawer.IsPaneOpen = true;
				_ = LoadSetlistDrawerAsync(centerSong: true);
			};
			// Opened again some other way (e.g. after focus mode): the current song in the middle too.
			// (Not when it slides back in after a press during its slide away: the list stays where it was.)
			setlistDrawer.PaneOpened += (_, _) =>
			{
				if (keepDrawerScroll)
				{
					keepDrawerScroll = false;
					return;
				}

				CenterDrawerSong();
			};
			// The computer may have changed networks since.
			menuDrawer.PaneOpened += (_, _) => ShowSharingCode();
			// The sub items showing in the menu may have changed since.
			menuDrawer.PaneOpened += (_, _) => _ = refreshDrawerGroup?.Invoke();
			// Sound files dropped anywhere a page doesn't take them itself (the start page, the drawers, …):
			// linked to the band's songbook songs their names fit (see LinkDroppedSounds).
			LinkDroppedSounds(
				this,
				async () => currentGroup is { } group ? await service.GetSongbookSongsAsync(group.Id) : [],
				() => currentGroup?.Name ?? "",
				() =>
				{
					GoBack();
					return Task.CompletedTask;
				},
				fallback: true);
			// A drawer Escape opened, closed again by Escape with nothing else done in between: the next
			// Escape opens the other drawer (see OnLyricsEscape). Any close ends what Escape opened.
			// Only a drawer's own closing counts: the right drawer is inside the left one's content, so
			// its closing reaches the left drawer too (the event goes up through it).
			foreach (var drawer in new[] { menuDrawer, setlistDrawer })
			{
				drawer.PaneClosing += (_, e) =>
				{
					if (e.Source != drawer)
					{
						return;
					}

					if (openedByEscape == drawer && escapeKeyDown)
					{
						escapeDrawer = drawer == menuDrawer ? setlistDrawer : menuDrawer;
					}

					openedByEscape = null;
				};
			}

			Content = menuDrawer;

			// A middle page's ✕: back to the page before.
			page.AddHandler(PageLayout.CloseRequestedEvent, (_, e) =>
			{
				e.Handled = true;
				GoBack();
			});

			// Focus mode belongs to the lyrics page: leaving it (e.g. an error page) ends focus mode.
			// So do the playback toolbar and scrolling.
			page.PropertyChanged += (_, e) =>
			{
				if (e.Property != ContentControl.ContentProperty)
				{
					return;
				}

				// The menu beside the page (pinned): its sub items follow what's current or changed.
				if (menuDrawer.IsPaneOpen && refreshDrawerGroup != null)
				{
					Dispatcher.UIThread.Post(() => _ = refreshDrawerGroup?.Invoke(), DispatcherPriority.Background);
				}

				// Lyrics left while playing play on (see LyricScrollView's held play), also while another song's
				// lyrics show: back to them, they go on from where the song is. Only stop (on them), playing
				// another song, logging out or closing the app ends that play.
				if (e.OldValue is LyricScrollView { IsAutoScrolling: true, EditorOnly: false } leftPlaying && !ReferenceEquals(e.NewValue, leftPlaying))
				{
					if (playingAway is { } earlier && !ReferenceEquals(earlier, leftPlaying))
					{
						earlier.StopPlayingAway();
					}

					playingAway = leftPlaying;
				}

				// Remember the page left, for ✕ (pages only: not loading indicators or messages).
				// (Nor a song's editor opened by itself: it's done with once it's left.)
				// A page opened from the left drawer starts afresh: ✕ there goes back to the song, not to
				// the pages before it (loading indicators and messages on the way don't count).
				if (clearHistoryOnNextPage && e.NewValue is UserControl)
				{
					clearHistoryOnNextPage = false;
					history.Clear();
				}
				else if (!goingBack && e.OldValue is UserControl left && !ReferenceEquals(left, e.NewValue) && left is not LyricScrollView { EditorOnly: true })
				{
					history.Remove(left);
					history.Add(left);
					if (history.Count > HistoryLimit)
					{
						history.RemoveAt(0);
					}
				}

				// The play that went on during Find online stops when somewhere else than its lyrics is gone to.
				if (playingAway is { } away)
				{
					if (ReferenceEquals(e.NewValue, away))
					{
						// Back to its lyrics: they go on by themselves, and the play toolbar shows them playing.
						playingAway = null;
						playbackBar.SetPlaying(away.IsAutoScrolling);
						playbackBar.SetNextAllowed(!away.IsAutoScrolling);
					}
					else if (!away.IsAutoScrolling)
					{
						playingAway = null;
					}
				}

				// Left the lyrics while playing: a band change of song that waited for the stop applies now.
				if (pendingFollow is { } follow && e.NewValue is not LyricScrollView { IsAutoScrolling: true } && e.NewValue is not ProgressBar)
				{
					pendingFollow = null;
					var catchUp = pendingCatchUp;
					pendingCatchUp = false;
					Dispatcher.UIThread.Post(() => _ = FollowGroupAsync(follow, catchUp));
				}

				// (A song's editor opened by itself has nothing to play.)
				var isLyrics = e.NewValue is LyricScrollView { EditorOnly: false };
				// The lyrics (and their editor) use the whole width, under the drawer buttons; other pages keep clear of them.
				page.Margin = e.NewValue is LyricScrollView ? new Thickness(0) : PageMargin;
				playbackBar.IsVisible = isLyrics;
				// No drawer buttons while the songs and setlists are fetched (the singer's splash): nothing to open yet.
				topRow.IsVisible = e.NewValue is not SplashView;

				// The member joined another group in another session while busy here: switch now.
				if (pendingJoinedGroup != null && !IsBusy(e.NewValue) && e.NewValue is not ProgressBar)
				{
					Dispatcher.UIThread.Post(SwitchToJoinedGroup);
				}
				if (focusMode && !isLyrics)
				{
					SetFocusMode(false);
				}
			};
			// Escape also ends focus mode (the view takes keyboard focus when focus mode starts).
			Focusable = true;
			KeyDown += (_, e) =>
			{
				if (e.Key == Avalonia.Input.Key.Escape && focusMode)
				{
					SetFocusMode(false);
					e.Handled = true;
				}
			};

			// Follow the joined band's current setlist and song, and its play/stop, when another member changes them.
			service.GroupChanged += OnGroupChanged;
			service.SongChanged += OnSongChanged;
			service.PlaybackChanged += OnPlaybackChanged;
			service.PlaybackPositionChanged += OnPlaybackPositionChanged;
			service.MemberConnectionChanged += OnMemberConnectionChanged;
			service.MembersChanged += OnMembersChanged;
			service.StatusChanged += OnStatusChanged;
			service.JoinedGroupChanged += OnJoinedGroupChanged;
			service.MySongSettingChanged += OnMySongSettingChanged;
			service.GuestDataMoved += OnGuestDataMoved;
			// The user's colours, the same on all their devices (without an account, on this one only).
			if (user.IsGuest)
			{
				UserSettings.Detach();
			}
			else
			{
				UserSettings.Attach(service, user.UserName);
			}

			OnStatusChanged();
			_ = StartLiveUpdatesAsync();
			// Recording (when this device records) from logging in until logging out, or while it's turned on.
			PlaybackSettings.RecordPlaysChanged += OnRecordPlaysChanged;
			OnRecordPlaysChanged();

			_ = StartAsync();
		}

		/// <summary>Starts receiving other members' changes; the app works without them if the hub can't be reached.</summary>
		private async Task StartLiveUpdatesAsync()
		{
			try
			{
				await service.StartLiveUpdatesAsync();
				// Connected now: this member is there too.
				_ = ShowPresentMembersAsync();
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Live updates aren't available: {ex.Message}");
			}
		}

		/// <summary>Stops following other members' changes, e.g. before switching to another server.</summary>
		public void Close() => StopLiveUpdates();

		/// <summary>Stops following other members' changes (on logout); the service outlives this view.</summary>
		private void StopLiveUpdates()
		{
			service.GroupChanged -= OnGroupChanged;
			service.SongChanged -= OnSongChanged;
			service.PlaybackChanged -= OnPlaybackChanged;
			service.PlaybackPositionChanged -= OnPlaybackPositionChanged;
			service.MemberConnectionChanged -= OnMemberConnectionChanged;
			service.MembersChanged -= OnMembersChanged;
			service.StatusChanged -= OnStatusChanged;
			service.JoinedGroupChanged -= OnJoinedGroupChanged;
			// Logged out (or the app closing): recording stops, and what was recorded is kept.
			_ = playRecorder?.EndAsync();
			PlaybackSettings.RecordPlaysChanged -= OnRecordPlaysChanged;
			MidiRouting.OpenRequested -= OnMidiRoutingRequested;
			MidiLearning.Learned -= OnMidiLearned;
			service.MySongSettingChanged -= OnMySongSettingChanged;
			service.GuestDataMoved -= OnGuestDataMoved;
			App.AuthService.SiteManagerChanged -= OnSiteManagerChanged;
			UserSettings.Detach();
			_ = service.StopLiveUpdatesAsync();
		}

		private void OnJoinedGroupChanged(Guid groupId) => Dispatcher.UIThread.Post(() =>
		{
			if (currentGroup?.Id == groupId)
			{
				return;
			}

			// Don't pull the page away while the member is busy; switch when they move on.
			if (IsBusy(page.Content))
			{
				pendingJoinedGroup = groupId;
				return;
			}

			SwitchToJoinedGroup();
		});

		/// <summary>Opens the start page of the member's joined group (joined in another session).</summary>
		private void SwitchToJoinedGroup()
		{
			pendingJoinedGroup = null;
			_ = RunAsync(() => OpenStartPageAsync());
		}

		/// <summary>Pages where the member is in the middle of something that a switch would throw away.</summary>
		private static bool IsBusy(object? content)
			=> content is AddSongsView or InternetSongView or LyricScrollView { IsEditing: true };

		private bool? wasOnline;

		private void OnStatusChanged() => Dispatcher.UIThread.Post(() =>
		{
			var status = service.Status;
			syncStatus.Text = user.IsGuest ? L.T("Only on this device") : user.NeedsLogin ? L.T("Not logged in: changes wait on this device") : SyncStatusText.Short(status);
			// Gone offline or back online: who's there is different.
			if (status.Online != wasOnline)
			{
				var lost = wasOnline == true && !status.Online;
				wasOnline = status.Online;
				_ = ShowPresentMembersAsync();
				// The network lost (not for a session that's offline anyway): a short toast, and the app goes on as
				// it was, offline; it connects again by itself in the background once the server can be reached.
				if (lost && !user.IsGuest && !user.NeedsLogin)
				{
					ShowNotice(L.T("Network lost: going on offline"));
				}
			}

			if (syncButton != null)
			{
				syncButton.Classes.Set("accent", status.PendingChanges > 0);
			}
		});

		/// <summary>
		/// Band sync turned on: catch up with the band's current setlist and song, which win over the
		/// ones picked here while it was off. First what this device knows (at once), then again after
		/// fetching the server's latest, in case the band moved on meanwhile.
		/// </summary>
		private async Task CatchUpWithGroupAsync()
		{
			try
			{
				if (await service.GetCurrentGroupAsync() is { } known)
				{
					await FollowGroupAsync(known, catchUp: true);
				}

				await service.SyncNowAsync();
				if (groupSync && await service.GetCurrentGroupAsync() is { } latest)
				{
					await FollowGroupAsync(latest, catchUp: true);
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't catch up with the band: {ex.Message}");
			}
		}

		/// <summary>
		/// Band sync turned on with a longclick: this member's current setlist and song become the
		/// band's (the other members that follow switch to them), and so does play/stop on the lyrics page.
		/// </summary>
		private async Task SendToGroupAsync()
		{
			if (currentGroup is not { } group || currentSetlist is not { } setlist)
			{
				ShowNotice(L.T("Group sync on; no setlist picked here to send"));
				return;
			}

			try
			{
				if (currentEntryId is { } entryId && await service.GetEntryAsync(entryId) is { } entry)
				{
					await service.SelectSongAsync(group.Id, entry);
					ShowNotice(L.T("Sent to the group: {0}", entry.Song.Name));
				}
				else
				{
					await service.SelectSetlistAsync(group.Id, setlist.Id);
					ShowNotice(L.T("Sent to the group: {0}", setlist.Name));
				}

				if (page.Content is LyricScrollView lyrics)
				{
					await SendPlaybackAsync(lyrics.IsAutoScrolling);
				}
			}
			catch (Exception ex)
			{
				ShowNotice(L.T("Couldn't send to the group: {0}", ex.Message));
			}
		}

		private async Task SendPlaybackAsync(bool playing)
		{
			if (!groupSync)
			{
				return;
			}

			try
			{
				// A song played from outside the band's setlist (the songbook, or a search): the band's
				// current song first, so the others open it before it plays.
				if (playing && currentGroup is { } group && currentSongId is { } songId && currentEntryId == null)
				{
					var groupSetlist = currentSetlist?.Id ?? group.CurrentSetlistId;
					await service.SelectOutsideSongAsync(group.Id, groupSetlist, songId);
				}

				// Where in the song first: the others go there, then start or stop.
				await SendPlaybackPositionAsync();
				await service.SendPlaybackAsync(playing);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't send play/stop to the band: {ex.Message}");
			}
		}

		/// <summary>With band sync on, tells the others where in the song the lyrics shown here are (see <see cref="LyricScrollView.PlayPosition"/>).</summary>
		private async Task SendPlaybackPositionAsync()
		{
			if (!groupSync || page.Content is not LyricScrollView { IsEditing: false, PlayPosition: { } position })
			{
				return;
			}

			try
			{
				await service.SendPlaybackPositionAsync(position);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't send the place in the song to the band: {ex.Message}");
			}
		}

		// The window this view is in, for its keys (see OnLyricsKey).
		private TopLevel? keyWindow;

		protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
		{
			base.OnAttachedToVisualTree(e);
			// Listened to on the whole window, so the keys also work when nothing has keyboard focus
			// (then they don't pass through this view). Tunnelling: seen before the focused control.
			keyWindow = TopLevel.GetTopLevel(this);
			if (App.LanSharing is { } sharing)
			{
				sharing.Changed += OnSharingChanged;
			}

			ShowSharingCode();
			keyWindow?.AddHandler(KeyDownEvent, OnLyricsKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
			// Watching what's done between Escape opening a drawer and closing it (see OnLyricsEscape):
			// keys first of all, presses too (also those something else takes).
			keyWindow?.AddHandler(KeyDownEvent, OnEscapeSequenceKey, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			keyWindow?.AddHandler(PointerPressedEvent, OnEscapeSequencePress, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			// Bubbling: after everything else had its go at the key (see OnLyricsEscape).
			keyWindow?.AddHandler(KeyDownEvent, OnLyricsEscape, Avalonia.Interactivity.RoutingStrategies.Bubble);
			// Last of all: the Escape press is over.
			keyWindow?.AddHandler(KeyDownEvent, OnEscapeKeyDone, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
			keyWindow?.AddHandler(KeyDownEvent, OnLyricsPaste, Avalonia.Interactivity.RoutingStrategies.Bubble);
			keyWindow?.AddHandler(KeyDownEvent, OnSiteManagerKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
			keyWindow?.AddHandler(KeyDownEvent, OnEditSongKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
			keyWindow?.AddHandler(KeyDownEvent, OnDrawerSearchKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
		}

		// Shows the right drawer's search box, or ends the search when it shows (see the drawer's set-up).
		private Action? toggleDrawerSearch;

		/// <summary>
		/// Tab while the right (setlist) drawer is open: shows its search box, or ends the search. Not
		/// while typing in another box, or editing a song (there Tab moves between its items).
		/// </summary>
		private void OnDrawerSearchKey(object? sender, Avalonia.Input.KeyEventArgs e)
		{
			if (e.Key != Avalonia.Input.Key.Tab || e.KeyModifiers != Avalonia.Input.KeyModifiers.None || !setlistDrawer.IsPaneOpen
			    || page.Content is LyricScrollView { IsEditing: true } || (e.Source is TextBox box && box != setlistSearchBox))
			{
				return;
			}

			e.Handled = true;
			toggleDrawerSearch?.Invoke();
		}

		/// <summary>On a song's page: Ctrl/⌘+E opens its editor, Ctrl/⌘+S saves what's edited (also while typing in it).</summary>
		private void OnEditSongKey(object? sender, Avalonia.Input.KeyEventArgs e)
		{
			var command = e.KeyModifiers == Avalonia.Input.KeyModifiers.Control || e.KeyModifiers == Avalonia.Input.KeyModifiers.Meta;
			if (!command || page.Content is not LyricScrollView lyrics)
			{
				return;
			}

			if ((e.Key == Avalonia.Input.Key.E && lyrics.EditFromKey()) || (e.Key == Avalonia.Input.Key.S && lyrics.SaveFromKey()))
			{
				e.Handled = true;
			}
		}

		/// <summary>The Site manager page with every band, or every member, for a member logged in elevated.</summary>
		private void OpenSiteManager(bool members = false)
		{
			page.Content = new SiteManagerView(service, ShowGroupMembersInlineAsync, ShowGroupSettingsAsync, members, user.UserName);
		}

		// Ctrl/⌘+M asked for the Site manager page before logging in elevated: it opens once they have.
		private bool openSiteManagerWhenElevated;

		/// <summary>
		/// Ctrl/⌘+M, for a member who may log in elevated (listed as a site manager): the Site manager
		/// page; first the popup to log in as site manager when they haven't yet.
		/// </summary>
		private void OnSiteManagerKey(object? sender, Avalonia.Input.KeyEventArgs e)
		{
			var command = e.KeyModifiers == Avalonia.Input.KeyModifiers.Control || e.KeyModifiers == Avalonia.Input.KeyModifiers.Meta;
			if (e.Key != Avalonia.Input.Key.M || !command || !App.AuthService.CanElevate)
			{
				return;
			}

			e.Handled = true;
			if (App.AuthService.IsSiteManager)
			{
				OpenSiteManager();
				return;
			}

			openSiteManagerWhenElevated = true;
			var popup = ProfileView.ElevateFlyout(App.AuthService);
			popup.Placement = Avalonia.Controls.PlacementMode.Center;
			popup.Closed += (_, _) =>
			{
				if (!App.AuthService.IsSiteManager)
				{
					openSiteManagerWhenElevated = false;
				}
			};
			popup.ShowAt(this);
		}

		// The drawer Escape opens on the lyrics page: the left one at first (null), the other one once
		// Escape has opened it and closed it again with nothing else done in between.
		private SplitView? escapeDrawer;

		// The drawer Escape just opened, while nothing else has been done since (a key or a press, or
		// it was closed); null otherwise.
		private SplitView? openedByEscape;

		// Whether an Escape press is being handled now: a drawer closed meanwhile was closed by Escape.
		private bool escapeKeyDown;

		/// <summary>An Escape press starts (see <see cref="escapeKeyDown"/>); any other key is something else done, after Escape opened a drawer.</summary>
		private void OnEscapeSequenceKey(object? sender, Avalonia.Input.KeyEventArgs e)
		{
			if (e.Key == Avalonia.Input.Key.Escape && e.KeyModifiers == Avalonia.Input.KeyModifiers.None)
			{
				escapeKeyDown = true;
			}
			else
			{
				openedByEscape = null;
			}
		}

		/// <summary>A press (anywhere) is something else done, after Escape opened a drawer.</summary>
		private void OnEscapeSequencePress(object? sender, Avalonia.Input.PointerPressedEventArgs e) => openedByEscape = null;

		/// <summary>The Escape press has been handled by everything that wanted it.</summary>
		private void OnEscapeKeyDone(object? sender, Avalonia.Input.KeyEventArgs e)
		{
			if (e.Key == Avalonia.Input.Key.Escape)
			{
				escapeKeyDown = false;
			}
		}

		/// <summary>
		/// Escape on the lyrics page, when nothing else used it (a close button on screen, see
		/// <see cref="EscapeKey"/>, a text box, ending focus mode): opens a drawer, the left one at first.
		/// There, Escape closes it again; done so with nothing else in between, the next Escape opens the
		/// other drawer instead (see <see cref="escapeDrawer"/>).
		/// </summary>
		private void OnLyricsEscape(object? sender, Avalonia.Input.KeyEventArgs e)
		{
			if (e.Key != Avalonia.Input.Key.Escape || e.KeyModifiers != Avalonia.Input.KeyModifiers.None || e.Handled
			    || focusMode || page.Content is not LyricScrollView { IsEditing: false })
			{
				return;
			}

			var drawer = escapeDrawer ?? menuDrawer;
			if (drawer.IsPaneOpen)
			{
				return; // Open already (e.g. pinned).
			}

			e.Handled = true;
			drawer.IsPaneOpen = true;
			openedByEscape = drawer;
			if (drawer == setlistDrawer)
			{
				// As its button does: the songs loaded, the current one in the middle.
				_ = LoadSetlistDrawerAsync(centerSong: true);
			}
		}

		/// <summary>
		/// Ctrl/⌘+V on the lyrics page (not while editing), when nothing else used it (a text box pastes
		/// its own): a link or sound files on the clipboard are added to the song's media links.
		/// </summary>
		private void OnLyricsPaste(object? sender, Avalonia.Input.KeyEventArgs e)
		{
			var command = e.KeyModifiers == Avalonia.Input.KeyModifiers.Control || e.KeyModifiers == Avalonia.Input.KeyModifiers.Meta;
			if (e.Key == Avalonia.Input.Key.V && command && !e.Handled && page.Content is LyricScrollView { IsEditing: false } lyrics)
			{
				e.Handled = true;
				_ = lyrics.PasteMediaAsync();
			}
		}

		protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
		{
			base.OnDetachedFromVisualTree(e);
			keyWindow?.RemoveHandler(KeyDownEvent, OnLyricsKey);
			keyWindow?.RemoveHandler(KeyDownEvent, OnLyricsEscape);
			keyWindow?.RemoveHandler(KeyDownEvent, OnEscapeSequenceKey);
			keyWindow?.RemoveHandler(PointerPressedEvent, OnEscapeSequencePress);
			keyWindow?.RemoveHandler(KeyDownEvent, OnEscapeKeyDone);
			keyWindow?.RemoveHandler(KeyDownEvent, OnLyricsPaste);
			keyWindow?.RemoveHandler(KeyDownEvent, OnSiteManagerKey);
			keyWindow?.RemoveHandler(KeyDownEvent, OnEditSongKey);
			keyWindow?.RemoveHandler(KeyDownEvent, OnDrawerSearchKey);
			keyWindow = null;
			if (App.LanSharing is { } sharing)
			{
				sharing.Changed -= OnSharingChanged;
			}
		}

		// Raised on any thread.
		private void OnSharingChanged() => Dispatcher.UIThread.Post(ShowSharingCode);

		/// <summary>
		/// While the app is shared on the local network (the Sync page), the menu's Sync item has a sub item:
		/// a QR code to point another device's camera at (see <see cref="SharingCode"/>). It follows when
		/// sharing starts, stops or gets another address.
		/// </summary>
		private void ShowSharingCode()
		{
			var address = App.LanSharing is { IsRunning: true } sharing ? sharing.Addresses.FirstOrDefault() : null;
			if (address == sharingCodeAddress)
			{
				return;
			}

			sharingCodeAddress = address;
			ShowSyncChevron();
			if (openDrawerItem == syncButton)
			{
				_ = refreshDrawerGroup?.Invoke();
			}
		}

		/// <summary>Whether there's a login to sync with.</summary>
		private bool CanSync => !user.IsGuest && !user.NeedsLogin;

		/// <summary>The menu's Sync item has a chevron while it has sub items.</summary>
		private void ShowSyncChevron()
		{
			if (syncButton?.Tag is Control chevron)
			{
				chevron.IsVisible = CanSync || sharingCodeAddress != null;
			}
		}

		/// <summary>Syncs with the server now (the menu's "Sync now"), and says how it went in a short message.</summary>
		private async Task SyncNowAsync()
		{
			await service.SyncNowAsync();
			ShowNotice(SyncStatusText.Short(service.Status));
		}

		/// <summary>
		/// The QR code that opens the web app on another device through this computer, and its address below it
		/// for typing. With several networks it's the first one's address; the Sync page lists them all.
		/// </summary>
		private static Control SharingCode(string address)
		{
			var code = QrCodeImage.Create(address, 160);
			code.HorizontalAlignment = HorizontalAlignment.Left;
			return new StackPanel
			{
				Spacing = 4,
				Children = { code, new TextBlock { Text = address, FontSize = 13, Opacity = 0.7, TextWrapping = TextWrapping.Wrap } },
			};
		}

		/// <summary>
		/// Keys on the lyrics page (not while editing or typing in a box): the space bar plays and stops,
		/// as the play/stop button does; up and down nudge the lyrics (4 bars for timed songs, else a
		/// line); Home, End, Page Up and Page Down go to the start, the end, and a page back and on;
		/// and, when not playing, left and right go to the previous and next song in the setlist. A
		/// learned pedal (see PedalSettings, e.g. an AirTurn) does what's chosen for it instead.
		/// Handled before the focused control sees them, so a focused button isn't also pressed by the
		/// space bar (the play button would undo it).
		/// </summary>
		private void OnLyricsKey(object? sender, Avalonia.Input.KeyEventArgs e)
		{
			var upOrDown = e.Key is Avalonia.Input.Key.Up or Avalonia.Input.Key.Down;

			// The open menu drawer (left) takes up and down first, on any page. The setlist drawer
			// (right) doesn't: there the keys stay with the lyrics.
			if (e.KeyModifiers == Avalonia.Input.KeyModifiers.None && upOrDown
			    && MoveInMenuDrawer(e.Key == Avalonia.Input.Key.Down ? 1 : -1))
			{
				e.Handled = true;
				return;
			}

			// On any other page, a list (not the right drawer's) takes up and down, to go through its
			// items, and the space bar, to check one; typing in a box keeps the space bar, and up and
			// down in a box of more than one line, or in a dropdown (see ListKeys).
			if (e.KeyModifiers == Avalonia.Input.KeyModifiers.None && (upOrDown || e.Key == Avalonia.Input.Key.Space)
			    && page.Content is Control shownPage and not LyricScrollView
			    && !(e.Source is TextBox typing && (e.Key == Avalonia.Input.Key.Space || typing.AcceptsReturn))
			    && e.Source is not (ComboBox or Slider or NumericUpDown or ListBox)
			    && !(e.Source is Visual source && (setlistDrawer.Pane as Visual)?.IsVisualAncestorOf(source) == true)
			    && ListKeys.Find(shownPage, keyWindow?.FocusManager?.GetFocusedElement()) is { } list)
			{
				if (upOrDown)
				{
					e.Handled = true;
					list.Step(e.Key == Avalonia.Input.Key.Down ? 1 : -1);
				}
				else if (list.ToggleCheck())
				{
					e.Handled = true;
				}

				return;
			}

			// Typing in a box keeps its keys, but for up and down in the setlist drawer's search box
			// (a single line, they do nothing there): those nudge the lyrics as well.
			if (e.KeyModifiers != Avalonia.Input.KeyModifiers.None || page.Content is not LyricScrollView { IsEditing: false } lyrics
			    || (e.Source is TextBox box && !(upOrDown && box == setlistSearchBox)))
			{
				return;
			}

			// A learned pedal's key does what's chosen for it.
			if (PedalSettings.ActionFor(e.Key) is { } pedal)
			{
				e.Handled = true;
				switch (pedal)
				{
					case PedalAction.PageForward:
						lyrics.ScrollPage(1);
						break;
					case PedalAction.PageBack:
						lyrics.ScrollPage(-1);
						break;
					case PedalAction.NextSong:
						StepSong(1);
						break;
					case PedalAction.PreviousSong:
						StepSong(-1);
						break;
					case PedalAction.PlayStop:
						PlayPause();
						break;
					case PedalAction.NudgeForward:
						lyrics.Nudge(1);
						break;
					case PedalAction.NudgeBack:
						lyrics.Nudge(-1);
						break;
					case PedalAction.StartOfSong:
						lyrics.ScrollHome();
						break;
				}

				return;
			}

			switch (e.Key)
			{
				case Avalonia.Input.Key.Space:
					e.Handled = true;
					PlayPause();
					break;
				case Avalonia.Input.Key.Up:
					e.Handled = true;
					lyrics.Nudge(-1);
					break;
				case Avalonia.Input.Key.Down:
					e.Handled = true;
					lyrics.Nudge(1);
					break;
				case Avalonia.Input.Key.Home:
					e.Handled = true;
					lyrics.ScrollHome();
					break;
				case Avalonia.Input.Key.End:
					e.Handled = true;
					lyrics.ScrollEnd();
					break;
				case Avalonia.Input.Key.PageUp:
					e.Handled = true;
					lyrics.ScrollPage(-1);
					break;
				case Avalonia.Input.Key.PageDown:
					e.Handled = true;
					lyrics.ScrollPage(1);
					break;
				case Avalonia.Input.Key.Left when !lyrics.IsAutoScrolling:
					e.Handled = true;
					StepSong(-1);
					break;
				case Avalonia.Input.Key.Right when !lyrics.IsAutoScrolling:
					e.Handled = true;
					StepSong(1);
					break;
			}
		}

		/// <summary>
		/// Up and down in the open menu drawer (left): the keyboard focus moves to the item above or
		/// below (the drawer's buttons with text, not the icon buttons in its header), which Enter
		/// then presses, as for any focused button. The first press goes to the current item, else
		/// the first or last one. When it slides over the page the drawer takes the keys whenever
		/// it's open; when pinned only once the focus is in it, so the keys keep working on the page
		/// beside it. False when the drawer didn't take the key.
		/// </summary>
		private bool MoveInMenuDrawer(int direction)
		{
			var focused = keyWindow?.FocusManager?.GetFocusedElement() as Visual;
			if (!menuDrawer.IsPaneOpen || menuDrawer.Pane is not Visual activePane
			    || (IsPinned(menuDrawer) && (focused == null || !activePane.IsVisualAncestorOf(focused))))
			{
				return false;
			}

			var items = activePane.GetVisualDescendants().OfType<Button>()
				.Where(button => button.Content is not Path && button.Focusable && button.IsEffectivelyVisible && button.IsEffectivelyEnabled)
				.ToList();
			if (items.Count == 0)
			{
				return false;
			}

			var at = focused is Button current ? items.IndexOf(current) : -1;
			Button next;
			if (at >= 0)
			{
				next = items[Math.Clamp(at + direction, 0, items.Count - 1)];
			}
			else
			{
				// Not on an item yet: the current one (highlighted), else the first or the last.
				next = items.FirstOrDefault(button => button.Classes.Contains("accent")) ?? (direction > 0 ? items[0] : items[^1]);
			}

			next.Focus(Avalonia.Input.NavigationMethod.Directional);
			next.BringIntoView();
			return true;
		}

		/// <summary>Play/pause on the lyrics page (the toolbar button, or the space bar).</summary>
		/// <summary>
		/// The media player started or stopped playing (play or pause pressed in it): the song's lyrics,
		/// if they're the page shown, start or stop scrolling with it, as with the play button (the
		/// band that's joined follows too). Stopping this way doesn't go on to the next song.
		/// </summary>
		private void OnMediaPlayingChanged(bool playing)
		{
			if (page.Content is not LyricScrollView { EditorOnly: false, IsEditing: false } lyrics
			    || lyrics.SongId != MediaPlayerLayer.Current?.SongId
			    || lyrics.IsAutoScrolling == playing)
			{
				return;
			}

			if (playing)
			{
				PlayPause();
			}
			else
			{
				lyrics.SetAutoScroll(false);
				_ = SendPlaybackAsync(false);
			}
		}

		/// <param name="goOnAtEnd">Stopping at the very end may go on to the next song (not when a media file ended by itself).</param>
		private void PlayPause(bool goOnAtEnd = true)
		{
			if (page.Content is LyricScrollView lyrics)
			{
				var stopping = lyrics.IsAutoScrolling;
				var atEnd = lyrics.IsAtEnd;
				lyrics.SetAutoScroll(!stopping);

				// The song's sound file (if it has one) starts and stops with it; the lyrics then follow it.
				if (lyrics.IsAutoScrolling)
				{
					_ = lyrics.StartMediaAsync();
				}
				else
				{
					lyrics.StopMedia();
				}

				// The other members that have joined the band start or stop too (sent first, before
				// the playlog is written).
				_ = SendPlaybackAsync(lyrics.IsAutoScrolling);
				if (lyrics.IsAutoScrolling)
				{
					StartPlay(lyrics);
				}

				// Stopping at the very end of the lyrics goes on to the next song (a band setting, on unless the band turned it off).
				if (goOnAtEnd && stopping && atEnd && currentGroup?.NextSongOnStopAtEnd != false)
				{
					NextSong();
				}
			}
		}

		/// <summary>
		/// Pressing play: the song goes into the band's playlog (not when following another member's
		/// play, so it's logged once), and is timed until scrolling stops.
		/// </summary>
		private void StartPlay(LyricScrollView lyrics)
		{
			if (currentGroup is not { } group || currentSongId is not { } songId)
			{
				return;
			}

			// The setlist it's played from goes with it, for the sessions (not the songbook shown as a setlist, which sessions don't show).
			// Another song playing on behind (left for other pages): one song plays at a time, so it ends now,
			// as with its stop (its play time, its recording), before this one starts.
			if (playingAway is { } earlier && !ReferenceEquals(earlier, lyrics))
			{
				playingAway = null;
				earlier.StopPlayingAway();
			}

			var setlistId = currentSetlist is { } setlist && !IsSongbookSetlist(setlist) ? setlist.Id : (Guid?)null;
			var play = AddPlayAsync(group.Id, songId, setlistId);
			timedPlay = (lyrics, play, DateTime.Now);
			// Recorded until it stops, kept with the play (when this device records plays).
			Recorder.Start(group.Id, songId, currentSongName.Text ?? "", play);
		}

		/// <summary>Ends the recording (kept if a song was played in it) and, when this device records, begins a new one (another band chosen).</summary>
		private async Task RestartRecordingAsync()
		{
			if (playRecorder is { } recorder)
			{
				await recorder.EndAsync();
			}

			OnRecordPlaysChanged();
		}

		/// <summary>The MIDI router asked for (from Settings): on a page of its own; its ✕ goes back.</summary>
		private void OnMidiRoutingRequested() => page.Content = new MidiRouterView();

		/// <summary>MIDI learned (see <see cref="MidiLearning"/>): into the lyrics of the song open, if one is.</summary>
		private void OnMidiLearned(IReadOnlyList<byte[]> messages)
		{
			if (page.Content is LyricScrollView lyrics)
			{
				_ = lyrics.LearnMidiAsync(messages);
			}
		}

		/// <summary>Recording turned on or off on this device (or logged in): recording starts, or stops and is kept.</summary>
		private void OnRecordPlaysChanged()
		{
			if (PlaybackSettings.RecordPlays)
			{
				Recorder.Begin();
			}
			else
			{
				_ = playRecorder?.EndAsync();
			}
		}

		private async Task<Guid?> AddPlayAsync(Guid groupId, Guid songId, Guid? setlistId)
		{
			try
			{
				return await service.AddPlayAsync(groupId, songId, setlistId);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't add the song to the playlog: {ex.Message}");
				return null;
			}
		}

		private async Task AddPlayTimeAsync(Task<Guid?> play, TimeSpan time)
		{
			try
			{
				if (await play is { } playId)
				{
					await service.AddPlayTimeAsync(playId, time);
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't store how long the song was played: {ex.Message}");
			}
		}

		// While the band's song from outside its setlist is being opened here (see FollowOutsideSongAsync):
		// a play or stop and a place in the song that came meanwhile, applied once it shows.
		private bool openingGroupSong;
		private (Guid GroupId, bool Playing)? heldPlayback;
		private (Guid GroupId, double Position)? heldPosition;

		private void OnPlaybackChanged(Guid groupId, bool playing) => Dispatcher.UIThread.Post(() =>
		{
			if (openingGroupSong)
			{
				heldPlayback = (groupId, playing);
				return;
			}

			// Only with band sync on, for the joined band, on its lyrics page (not while editing). Focus
			// mode follows, as when pressing play/pause here. Not sent on, so it doesn't bounce back and forth.
			// Not when the member chose not to follow play and stop (Settings → Band sync).
			if (groupSync && PlaybackSettings.FollowPlayback && currentGroup?.Id == groupId && page.Content is LyricScrollView { IsEditing: false } lyrics)
			{
				lyrics.SetAutoScroll(playing);
			}
		});

		/// <summary>
		/// Another member says where in the song they are (before their play or stop, or going back to
		/// the start): with band sync on, the lyrics go there, unless the member chose not to follow the
		/// place in the song (Settings → Band sync).
		/// </summary>
		private void OnPlaybackPositionChanged(Guid groupId, double position) => Dispatcher.UIThread.Post(() =>
		{
			if (openingGroupSong)
			{
				heldPosition = (groupId, position);
				return;
			}

			if (groupSync && PlaybackSettings.FollowPosition && currentGroup?.Id == groupId && page.Content is LyricScrollView { IsEditing: false } lyrics)
			{
				lyrics.GoToPlayPosition(position);
			}
		});

		/// <summary>A bandmate came online or went offline: the band page (if showing) shows it.</summary>
		private void OnMemberConnectionChanged(Guid memberId, bool connected) => Dispatcher.UIThread.Post(() =>
		{
			if (page.Content is GroupsView groups)
			{
				_ = RunAsync(() => ShowGroupsAsync(groups.SelectedGroupId, replace: true));
			}

			_ = ShowPresentMembersAsync();
		});

		/// <summary>A member or membership changed (a name, the band someone has joined): who's there may have too.</summary>
		private void OnMembersChanged() => Dispatcher.UIThread.Post(() => _ = ShowPresentMembersAsync());

		/// <summary>The member's own settings for a song changed on another of their devices: the lyrics showing it follow.</summary>
		private void OnMySongSettingChanged(Guid songId) => Dispatcher.UIThread.Post(async () =>
		{
			SongInfoLine.TransposeChanged(songId);
			if (page.Content is LyricScrollView lyrics && lyrics.SongId == songId && !lyrics.IsEditing)
			{
				try
				{
					var setting = await service.GetMySongSettingAsync(songId);
					if (page.Content == lyrics && !lyrics.IsEditing)
					{
						lyrics.MySetting = setting;
					}
				}
				catch (Exception ex)
				{
					System.Diagnostics.Debug.WriteLine($"Couldn't read the member's own song settings: {ex.Message}");
				}
			}
		});

		/// <summary>Gives the lyrics page the member's own transpose and lyrics for the song.</summary>
		private void UseMySetting(LyricScrollView view, Guid groupId, Guid songId)
		{
			// The band's admins also see, change and add the other members' own lyrics.
			view.LoadMembersLyrics = () => service.GetMembersLyricsAsync(groupId, songId);
			view.SaveMemberLyrics = (memberId, lyrics) => service.SaveMemberLyricsAsync(songId, memberId, lyrics);

			view.UseMySetting(() => service.GetMySongSettingAsync(songId), async setting =>
			{
				await service.SaveMySongSettingAsync(songId, setting);
				// The song lists (and the right drawer) show the key as the member transposes it.
				SongInfoLine.TransposeChanged(songId);
			});
		}

		private int presentMembersLoad;

		// The current band's members, in the menu drawer's header (see ShowPresentMembersAsync).
		private readonly MemberBadges groupMembers = new() { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 4, 0) };

		/// <summary>
		/// Shows, in the menu drawer's header, the current band's members (this member too) by their
		/// initials, coloured by whether they're playing with the band now, online, or offline. None
		/// without a band.
		/// </summary>
		private async Task ShowPresentMembersAsync()
		{
			var load = ++presentMembersLoad;
			IReadOnlyList<GroupMember> shown = [];
			try
			{
				if (currentGroup is { } group && (await service.GetGroupMembersAsync()).TryGetValue(group.Id, out var members))
				{
					shown = members.Where(member => member.Approved).ToArray();
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't get who's there: {ex.Message}");
			}

			// A newer one is on its way.
			if (load == presentMembersLoad)
			{
				groupMembers.Show(shown);
			}
		}

		/// <summary>
		/// Another member changed a song (e.g. added its lyrics while the band plays): the lyrics shown here
		/// show the change at once, playing on in step (see <see cref="LyricScrollView.ShowChangedSong"/>).
		/// </summary>
		private void OnSongChanged(SongDetails song) => Dispatcher.UIThread.Post(() =>
		{
			if (page.Content is LyricScrollView lyrics && lyrics.SongId == song.Id)
			{
				lyrics.ShowChangedSong(song);
			}

			if (song.Id == currentSongId)
			{
				SetCurrentSong(song, currentEntryId);
			}
		});

		private void OnGroupChanged(GroupSummary group) => Dispatcher.UIThread.Post(() =>
		{
			// The band's lyrics header, as its admin designed it (also without band sync: it's how the band's lyrics look).
			if (currentGroup?.Id == group.Id)
			{
				currentGroup = currentGroup with { LyricsHeader = group.LyricsHeader, NextSongOnStopAtEnd = group.NextSongOnStopAtEnd };
				LyricsHeader.Current = group.LyricsHeader;
			}

			if (groupSync)
			{
				_ = FollowGroupAsync(group);
			}
		});

		/// <summary>
		/// When another member changes the current setlist or song of the band this member has
		/// selected, follow: open the new current song, or the new setlist when no song in it is
		/// current. While playing, the new song plays on. Pages where the member is busy (editing,
		/// adding songs, searching, other lists) aren't replaced: the drawers and buttons switch, and
		/// the page stays until they move on.
		/// </summary>
		/// <param name="catchUp">
		/// Band sync was just turned on: the band's values replace this member's wherever they differ,
		/// also when the band has no current song (the setlist is shown) or no current setlist (the
		/// band's start page).
		/// </param>
		private async Task FollowGroupAsync(GroupSummary group, bool catchUp = false)
		{
			if (currentGroup?.Id != group.Id)
			{
				return;
			}

			// Only what the member chose to follow (Settings → Band sync): the setlist, the song, or both.
			var followSetlist = PlaybackSettings.FollowSetlist;
			var followSong = PlaybackSettings.FollowSong;

			// The band plays a song from outside its setlist (no setlist item current): that song.
			if (followSong && group.CurrentSetlistItemId == null && group.CurrentSongId is { } outside && outside != currentSongId)
			{
				// The song can't change while playing: follow once playing stops (as below).
				if (IsPlaying)
				{
					pendingFollow = group;
					pendingCatchUp |= catchUp;
					return;
				}

				await FollowOutsideSongAsync(group, outside, followSetlist && group.CurrentSetlistId is { } groupSetlist && groupSetlist != currentSetlist?.Id);
				return;
			}
			var setlistChanged = followSetlist && (catchUp
				? group.CurrentSetlistId != currentSetlist?.Id
				: group.CurrentSetlistId is { } newSetlistId && newSetlistId != currentSetlist?.Id);
			var songChanged = followSong && (catchUp
				? group.CurrentSetlistItemId != currentEntryId
				: group.CurrentSetlistItemId is { } newItemId && newItemId != currentEntryId);
			if (!setlistChanged && !songChanged)
			{
				return;
			}

			// The song can't change while playing: follow once playing stops (the latest change wins;
			// a catch-up still waiting stays one).
			if (IsPlaying)
			{
				pendingFollow = group;
				pendingCatchUp |= catchUp;
				return;
			}

			if (catchUp && followSetlist && group.CurrentSetlistId == null)
			{
				// The band has no current setlist: its start page (or, while busy here, just the drawers).
				var replace = page.Content is SetlistsView or NoSongView or LyricScrollView { IsEditing: false };
				await RunAsync(() => OpenStartPageAsync(showPage: replace));
				return;
			}

			try
			{
				var setlist = setlistChanged ? await service.GetSetlistAsync(group.CurrentSetlistId!.Value) : currentSetlist;
				if (setlist == null || currentGroup?.Id != group.Id)
				{
					return;
				}

				// The band's song only when following it, and only in the setlist shown here.
				var entry = followSong && group.CurrentSetlistItemId is { } itemId ? await service.GetEntryAsync(itemId) : null;
				if (entry?.SetlistId != setlist.Id)
				{
					entry = null;
				}

				// The new current song is gone already, or not in this setlist. (Catching up while following
				// only the song: the member's own song stays when the band's isn't in their setlist.)
				if (!setlistChanged && entry == null && (!catchUp || !followSetlist))
				{
					return;
				}

				// Not a setlist being looked at: it stays on that setlist (the drawers follow the band).
				var canReplacePage = page.Content is SetlistsView or NoSongView or LyricScrollView { IsEditing: false };
				if (!canReplacePage)
				{
					SetCurrentSetlist(setlist);
					SetCurrentSong(entry?.Song, entry?.Id);
					if (setlistChanged)
					{
						playbackEntries = [];
					}

					RefreshSetlistDrawer(reload: setlistChanged);
					return;
				}

				if (entry != null)
				{
					ShowLyrics(group, setlist, entry);
				}
				else
				{
					// The band's setlist, but no song in it yet: the page says a song is still to be chosen.
					SetCurrentSetlist(setlist);
					SetCurrentSong(null, null);
					playbackEntries = [];
					RefreshSetlistDrawer(reload: true);
					ShowNoSong();
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't follow the band's setlist or song: {ex.Message}");
			}
		}

		/// <summary>
		/// Opens the song the band plays from outside its setlist, from the band's songbook (its setlist
		/// too, when following it and it changed). Pages where the member is busy aren't replaced: the
		/// current song changes. A play or place in the song that comes meanwhile is held and applied once
		/// it shows, so the band's play doesn't start the song shown before.
		/// </summary>
		private async Task FollowOutsideSongAsync(GroupSummary group, Guid songId, bool setlistChanged)
		{
			openingGroupSong = true;
			try
			{
				var song = (await service.GetSongbookSongsAsync(group.Id)).FirstOrDefault(s => s.Id == songId);
				if (song == null || currentGroup?.Id != group.Id)
				{
					return; // Not in the band's songbook (any more).
				}

				if (setlistChanged && group.CurrentSetlistId is { } setlistId && await service.GetSetlistAsync(setlistId) is { } setlist)
				{
					SetCurrentSetlist(setlist);
					playbackEntries = [];
					RefreshSetlistDrawer(reload: true);
				}

				if (page.Content is SetlistsView or NoSongView or LyricScrollView { IsEditing: false })
				{
					ShowSongbookLyrics(group, song);
				}
				else
				{
					SetCurrentSong(song, null);
					RefreshSetlistDrawer();
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't follow the band's song: {ex.Message}");
			}
			finally
			{
				openingGroupSong = false;
				// What came meanwhile, now that the song shows.
				if (heldPosition is { } position)
				{
					heldPosition = null;
					OnPlaybackPositionChanged(position.GroupId, position.Position);
				}

				if (heldPlayback is { } playback)
				{
					heldPlayback = null;
					OnPlaybackChanged(playback.GroupId, playback.Playing);
				}
			}
		}

		/// <summary>The drawers' width, where the window has room for it.</summary>
		private const double DrawerWidth = 280;

		// The setlist drawer's content, as wide as the drawer (see UpdateDrawerWidths).
		private DockPanel? setlistDrawerContent;

		// The setlist's tools, sliding in over the right side of the right drawer (see ShowSetlistToolbox),
		// and whether they show.
		private readonly Border setlistToolbox = new() { Width = ToolboxWidth, HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(6), IsVisible = false };
		private readonly TranslateTransform setlistToolboxShift = new(ToolboxWidth + 24, 0);
		private bool setlistToolboxOpen;
		private const double ToolboxWidth = 56;

		// While the right drawer's songs are being moved or removed (the tools' Move songs, Remove songs): ends it;
		// true keeps the changes (as its ✓), false shows the songs as they were (as its ✕).
		private Action<bool>? endDrawerMove;
		// Songs are being removed in the right drawer (by swiping them): a swipe there doesn't close the drawer.
		private DrawerMode drawerMode;

		/// <summary>What's being done to the right drawer's songs: nothing, moving them, removing them, or both (a 2-second hold on a song).</summary>
		private enum DrawerMode
		{
			None,
			Move,
			Remove,
			MoveAndRemove,
		}

		// Starts moving and removing the drawer's songs, from a hold on this song (with the finger or button still
		// held, so the drag goes on; null for a right-click). Set up with the drawer (see SetlistDrawerContent).
		private Action<SetlistEntry, SetlistMoveList.HeldPointer?>? startDrawerMoveAndRemove;

		/// <summary>How long a song in the right drawer is held, without moving, to move and remove the songs.</summary>
		private static TimeSpan DrawerHoldToChange => SetlistMoveList.HoldToChange;

		// A press on the right drawer while its songs are moved (or the hold that started moving them, or a
		// click on the tools' background), until it's let go: the drawer doesn't close meanwhile (see
		// SetlistDrawerContent).
		private bool pressWhileMoving;
		// The tools' Move songs and Remove songs, highlighted while their mode shows (see ShowDrawerModeTool).
		private Button? moveTool;
		private Button? removeTool;

		/// <summary>
		/// A drawer that slides over the page and would cover more than three quarters of the window
		/// (a phone) takes all of it but the corner with the other drawer's button (see SwipeEdge), so that
		/// button still shows; else, and when pinned beside the page, its usual width.
		/// </summary>
		private void UpdateDrawerWidths()
		{
			var width = Bounds.Width;
			if (width <= 0)
			{
				return;
			}

			foreach (var drawer in new[] { menuDrawer, setlistDrawer })
			{
				var length = !IsPinned(drawer) && DrawerWidth > width * 0.75 ? Math.Max(0, width - SwipeEdge) : DrawerWidth;
				if (Math.Abs(drawer.OpenPaneLength - length) > 0.5)
				{
					drawer.OpenPaneLength = length;
				}
			}

			FitSetlistDrawerContent();
		}

		/// <summary>
		/// The right drawer's songs as wide as the open drawer (the tools slide in over them). While they're
		/// being moved or removed with the tools showing, the line with the hint and the ✓ ends at the tools,
		/// so the ✓ isn't under them; the songs stay as they are, so nothing in the list moves.
		/// </summary>
		private void FitSetlistDrawerContent()
		{
			if (setlistDrawerContent != null)
			{
				setlistDrawerContent.Width = Math.Max(0, setlistDrawer.OpenPaneLength - 8);
			}

			if (setlistTitle.Parent is Grid titleRow)
			{
				titleRow.Margin = new Thickness(8, 0, setlistToolboxOpen && endDrawerMove != null ? ToolboxWidth : 0, 4);
			}
		}

		/// <summary>
		/// Shows the list (the songs, or them being moved or removed) in the right drawer's scrolling view.
		/// The view, and the holder of the list in it, stay when one list takes another's place: a scrolling
		/// view given new content scrolls back to the top, so changing the holder's list keeps the scrolling.
		/// </summary>
		private void ShowDrawerList(Control list)
		{
			if (setlistDrawerBody.Content is ScrollViewer { Content: Decorator holder })
			{
				holder.Child = list;
			}
			else
			{
				setlistDrawerBody.Content = new ScrollViewer { Content = new Decorator { Child = list } };
			}
		}

		/// <summary>The room between the songs in the right drawer (also while they're moved or removed).</summary>
		private const double DrawerSongSpacing = 4;

		// While the right drawer's songs are moved or removed: ends that without keeping the changes, and
		// without showing the songs again, as the other mode takes its place at once.
		private Action? replaceDrawerMode;

		/// <summary>A drawer, unpinned: it slides over the page and closes when tapping outside it.</summary>
		private static SplitView Drawer(SplitViewPanePlacement placement, double width)
		{
			var drawer = new SplitView
			{
				DisplayMode = SplitViewDisplayMode.Overlay,
				PanePlacement = placement,
				OpenPaneLength = width,
				IsPaneOpen = false,
			};
			// The theme's drawer colour (light or dark), following a change of theme.
			drawer.Bind(SplitView.PaneBackgroundProperty, drawer.GetResourceObservable(LyriousTheme.DrawerBrush));
			return drawer;
		}

		private static bool IsPinned(SplitView drawer) => drawer.DisplayMode == SplitViewDisplayMode.Inline;

		/// <summary>
		/// The pin button for a drawer's header. Pinning docks the drawer beside the page (it stays
		/// open and the page makes room); unpinning makes it slide over the page again. There's no ✕:
		/// a swipe out or Escape closes the drawer (pinned, it stays pinned and docks again when
		/// reopened), and one sliding over the page also a tap beside it. While a pinned drawer is
		/// showing, its open button in the top corner is hidden.
		/// </summary>
		private static StackPanel DrawerButtons(SplitView drawer, Button openButton, string name, bool closeFirst = false)
		{
			var pinButton = IconButton(PinIcon, L.T("Pin {0}", name));
			// No ✕ to see, but Escape still closes the drawer in its turn (see EscapeKey, which presses
			// the close button that counts): a button for it that takes no room and can't be clicked.
			var closeButton = EscapeKey.MarkAsClose(new Button
			{
				Width = 0,
				Height = 0,
				MinWidth = 0,
				MinHeight = 0,
				Padding = default,
				BorderThickness = default,
				Opacity = 0,
				IsHitTestVisible = false,
				Focusable = false,
				IsTabStop = false,
			});
			closeButton.Click += (_, _) => drawer.IsPaneOpen = false;

			void Update()
			{
				var pinned = IsPinned(drawer);
				// Upright when pinned, tilted when not.
				((Path)pinButton.Content!).RenderTransform = pinned ? null : new RotateTransform(45);
				var description = pinned ? L.T("Unpin {0}", name) : L.T("Pin {0}", name);
				ToolTip.SetTip(pinButton, description);
				Avalonia.Automation.AutomationProperties.SetName(pinButton, description);
				openButton.IsVisible = !(pinned && drawer.IsPaneOpen);
			}

			pinButton.Click += (_, _) =>
			{
				drawer.DisplayMode = IsPinned(drawer) ? SplitViewDisplayMode.Overlay : SplitViewDisplayMode.Inline;
				Update();
			};
			drawer.PaneOpened += (_, _) => Update();
			drawer.PaneClosed += (_, _) => Update();
			Update();

			// (The hidden close button first in the left drawer, last in the right one, as the ✕ was.)
			return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Children = { closeFirst ? closeButton : pinButton, closeFirst ? pinButton : closeButton } };
		}

		// The next page shown was opened from the left drawer: the history of pages starts afresh.
		private bool clearHistoryOnNextPage;

		/// <summary>
		/// Shows a page the host made for a left drawer item (the Sync page) as the other pages are
		/// shown: between the drawers, starting a new history of pages.
		/// </summary>
		public void ShowDrawerPage(Control view)
		{
			clearHistoryOnNextPage = true;
			page.Content = view;
		}

		/// <summary>Leaves the page shown, as its ✕ does (back to the page before, or to the song).</summary>
		public void LeavePage() => GoBack();

		/// <summary>
		/// A left drawer item opens its page: the drawer closes (unless pinned), and the page starts a
		/// new history, so ✕ on it (and back from it) leads to the song, not to earlier pages.
		/// </summary>
		private void OpenFromDrawer()
		{
			CloseUnlessPinned(menuDrawer);
			clearHistoryOnNextPage = true;
		}

		/// <summary>
		/// The current setlist (the right drawer's) on its page, to edit it. The songbook shown as a setlist
		/// opens the songbook instead, with the setlist's songs checked when they aren't all its songs (all
		/// of them: none checked, as the setlist tool then uses them all).
		/// </summary>
		private async Task OpenCurrentSetlistAsync()
		{
			if (currentGroup is not { } group || currentSetlist is not { } setlist)
			{
				return;
			}

			CloseUnlessPinned(setlistDrawer);
			if (IsSongbookSetlist(setlist))
			{
				var songbook = await service.GetSongbookSongsAsync(group.Id);
				var inSetlist = (await service.GetEntriesAsync(setlist.Id)).Select(entry => entry.Song.Id).ToHashSet();
				SongsView.CheckOnly(songbook.Select(song => song.Id), songbook.All(song => inSetlist.Contains(song.Id)) ? [] : inSetlist);
				await ShowSongsAsync(group);
				return;
			}

			ShowSetlists(group, await service.GetSetlistsAsync(group.Id), selectedSetlistId: setlist.Id);
		}

		/// <summary>Closes the drawer after an action, unless it's pinned.</summary>
		private static void CloseUnlessPinned(SplitView drawer)
		{
			if (!IsPinned(drawer))
			{
				drawer.IsPaneOpen = false;
			}
		}

		/// <summary>
		/// A button at the top of the left drawer that shows what is current (the band, the setlist)
		/// under a small caption, and opens a list on the page to choose another.
		/// </summary>
		/// <summary>
		/// Puts an icon (see <see cref="AppIcons"/>) before a left drawer item's text (or its lines of
		/// text), in the item's text colour, so it follows the item's highlights.
		/// </summary>
		private static void WithDrawerIcon(Button item, string iconData)
		{
			var icon = AppIcons.Create(iconData, 20);
			icon.Margin = new Thickness(0, 0, 12, 0);
			icon.Opacity = 0.85;
			DockPanel.SetDock(icon, Dock.Left);
			Control content = item.Content as Control ?? new TextBlock { Text = item.Content?.ToString(), VerticalAlignment = VerticalAlignment.Center };
			item.Content = null;
			item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
			item.Content = new DockPanel { Children = { icon, content } };
		}

		/// <summary>A sub item in the menu: its text, what a click on it does, and whether it's the current one (highlighted, with the play icon).</summary>
		/// <param name="OpenTwice">What a double-click (or a longclick) does instead of <paramref name="Open"/>; null when it has none.</param>
		/// <param name="Tip">Its tooltip, if any.</param>
		/// <param name="Content">What it shows instead of its text.</param>
		private sealed record DrawerSub(string Text, Action Open, bool IsCurrent = false, Action? OpenTwice = null, string? Tip = null, Func<Control>? Content = null);

		// How long a click on a sub item waits for a second one, when a double-click does something else.
		private static readonly TimeSpan SecondClickTime = TimeSpan.FromMilliseconds(300);

		// The menu item whose sub items show (one at a time): how to hide them, and to read them again.
		private Action? closeDrawerGroup;
		private Func<Task>? refreshDrawerGroup;
		private Button? openDrawerItem;

		/// <summary>
		/// A menu item with sub items under it: a click on the item shows them (its chevron points down),
		/// and another click hides them again. Showing one item's sub items hides the others'.
		/// </summary>
		/// <param name="item">The item, with its icon already (see <see cref="WithDrawerIcon"/>).</param>
		/// <param name="load">Its sub items as they are now; none leaves the item closed.</param>
		/// <param name="openItself">What a click on the item does when it has no sub items.</param>
		private StackPanel DrawerGroup(Button item, Func<Task<IReadOnlyList<DrawerSub>>> load, Action? openItself = null)
		{
			var chevron = AppIcons.Create(AppIcons.Chevron, 16);
			chevron.Opacity = 0.7;
			chevron.VerticalAlignment = VerticalAlignment.Center;
			chevron.Margin = new Thickness(8, 0, 0, 0);
			DockPanel.SetDock(chevron, Dock.Right);
			Control content = item.Content as Control ?? new TextBlock { Text = item.Content?.ToString(), VerticalAlignment = VerticalAlignment.Center };
			item.Content = null;
			item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
			item.Content = new DockPanel { Children = { chevron, content } };
			// To hide it while the item has no sub items (see OpenStartPageAsync).
			item.Tag = chevron;

			// (Not virtualized: in a scrolling list inside the scrolling, scaled menu, the sub items that come into
			// view as the menu scrolls were left out.)
			var subs = new ItemsControl
			{
				ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<DrawerSub>((sub, _) => sub == null ? null : DrawerSubItem(sub)),
			};
			// Many of them scroll by themselves, so the menu's other items stay within reach.
			var list = new ScrollViewer
			{
				Content = subs,
				IsVisible = false,
				// Inset by the item's icon (20 px) and the room after it (12 px), so the texts line up.
				Margin = new Thickness(20 + 12, 0, 0, 0),
				MaxHeight = 360,
				HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
			};
			var open = false;
			var version = 0;

			void Close()
			{
				open = false;
				list.IsVisible = false;
				subs.ItemsSource = null;
				chevron.RenderTransform = null;
				closeDrawerGroup = null;
				refreshDrawerGroup = null;
				openDrawerItem = null;
			}

			Task LoadAsync() => ReadAsync(clicked: false);

			async Task ReadAsync(bool clicked)
			{
				var reading = ++version;
				try
				{
					var items = await load();
					if (!open || reading != version)
					{
						return;
					}

					if (items.Count == 0)
					{
						Close();
						if (clicked)
						{
							openItself?.Invoke();
						}

						return;
					}

					// Read again: the list stays where it was scrolled to. Just opened: at the current one.
					var opening = !list.IsVisible;
					var offset = list.Offset;
					subs.ItemsSource = items;
					list.IsVisible = true;
					Dispatcher.UIThread.Post(() =>
					{
						if (!opening)
						{
							list.Offset = offset;
						}
						else if (items.ToList().FindIndex(sub => sub.IsCurrent) is >= 0 and var current)
						{
							subs.ScrollIntoView(current);
						}
					}, DispatcherPriority.Background);
				}
				catch (Exception ex)
				{
					if (open && reading == version)
					{
						Close();
						ShowNotice(L.T("Something went wrong. {0}", ex.Message));
					}
				}
			}

			item.Click += async (_, _) =>
			{
				if (open)
				{
					Close();
					return;
				}

				closeDrawerGroup?.Invoke();
				open = true;
				closeDrawerGroup = Close;
				refreshDrawerGroup = LoadAsync;
				openDrawerItem = item;
				chevron.RenderTransform = new RotateTransform(90);
				await ReadAsync(clicked: true);
				// Its sub items in view, then the item itself (it may have moved as another's closed above it).
				Dispatcher.UIThread.Post(() =>
				{
					list.BringIntoView();
					item.BringIntoView();
				}, DispatcherPriority.Background);
			};
			return new StackPanel { Spacing = 4, Children = { item, list } };
		}

		/// <summary>A sub item in the menu: smaller than an item, its text in line with the item's text above it.</summary>
		private static Button DrawerSubItem(DrawerSub sub)
		{
			var button = DrawerItem(sub.Text);
			button.Content = sub.Content?.Invoke() ?? new TextBlock { Text = sub.Text, TextTrimming = TextTrimming.CharacterEllipsis };
			Avalonia.Automation.AutomationProperties.SetName(button, sub.Text);
			button.FontSize = 15;
			button.Padding = new Thickness(10, 5);
			if (sub.IsCurrent)
			{
				button.Classes.Add("accent");
				// The sign of the current one, as in the lists; no taller than the text, so the row is as high as the others.
				var icon = PageLayout.PlayIcon();
				icon.Margin = new Thickness(8, -2, 0, -2);
				DockPanel.SetDock(icon, Dock.Right);
				var content = (Control)button.Content;
				button.Content = null;
				button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
				content.VerticalAlignment = VerticalAlignment.Center;
				button.Content = new DockPanel { Children = { icon, content } };
			}

			ToolTip.SetTip(button, sub.Tip);
			IDisposable? firstClick = null;
			button.Click += (_, _) =>
			{
				if (sub.OpenTwice is not { } openTwice)
				{
					sub.Open();
				}
				else if (firstClick != null)
				{
					firstClick.Dispose();
					firstClick = null;
					openTwice();
				}
				else
				{
					// Opening closes the menu, and with it the way to click again: not until it's clear it's one click.
					firstClick = DispatcherTimer.RunOnce(() =>
					{
						firstClick = null;
						sub.Open();
					}, SecondClickTime);
				}
			};
			if (sub.OpenTwice is { } held)
			{
				HoldToOpen.Add(button, held);
			}

			return button;
		}

		/// <summary>The menu's bands: a click on one shows it on the band page, a double-click joins it.</summary>
		private async Task<IReadOnlyList<DrawerSub>> GroupSubItemsAsync()
		{
			if (user.IsGuest)
			{
				return [];
			}

			var groups = await service.GetGroupsAsync();
			return groups
				.Select(group => new DrawerSub(
					group.Name,
					() => ShowGroupFromDrawer(group),
					group.Id == currentGroup?.Id,
					OpenTwice: () => JoinFromDrawer(group),
					Tip: L.T("Click to show it, double-click to join it")))
				.ToList();
		}

		/// <summary>Shows a band picked in the menu on the band page, without joining it.</summary>
		private void ShowGroupFromDrawer(GroupSummary group)
		{
			OpenFromDrawer();
			_ = RunAsync(() => ShowGroupsAsync(group.Id));
		}

		/// <summary>
		/// Joins a band double-clicked in the menu (accepting an invitation) and opens its current song, not
		/// the band page. The band already joined just closes the menu.
		/// </summary>
		private void JoinFromDrawer(GroupSummary group)
		{
			if (group.Id == currentGroup?.Id)
			{
				CloseUnlessPinned(menuDrawer);
				return;
			}

			if (RefuseWhilePlaying())
			{
				return;
			}

			OpenFromDrawer();
			_ = RunAsync(async () =>
			{
				// A site manager sees bands they aren't in, which they can't join.
				var members = await service.GetGroupMembersAsync();
				if (members.GetValueOrDefault(group.Id)?.Any(member => member.IsMe) != true)
				{
					await ShowGroupsAsync(group.Id);
					return;
				}

				await JoinGroupAsync(group);
			});
		}

		/// <summary>Joins a band (accepting an invitation to it), which becomes the current one, and says so in a short message.</summary>
		/// <param name="showPage">Opens the band's current song; else the page shown stays.</param>
		private async Task JoinGroupAsync(GroupSummary group, bool showPage = true)
		{
			await service.SelectGroupAsync(group.Id);
			await OpenStartPageAsync(showPage);
			ShowNotice(L.T("You joined {0}", group.Name));
		}

		/// <summary>The menu's setlists: a click on one shows it on the setlist page, a double-click plays it and shows it there.</summary>
		private async Task<IReadOnlyList<DrawerSub>> SetlistSubItemsAsync()
		{
			if (currentGroup is not { } group)
			{
				return [];
			}

			return (await service.GetSetlistsAsync(group.Id))
				.Select(setlist => new DrawerSub(
					setlist.Name,
					() =>
					{
						OpenFromDrawer();
						_ = RunAsync(async () => ShowSetlists(group, await service.GetSetlistsAsync(group.Id), selectedSetlistId: setlist.Id));
					},
					setlist.Id == currentSetlist?.Id,
					OpenTwice: () => PlayFromDrawer(group, setlist),
					Tip: L.T("Click to show it, double-click to play it")))
				.ToList();
		}

		/// <summary>Plays a setlist double-clicked in the menu (it becomes the band's current one), and shows it on the setlist page.</summary>
		private void PlayFromDrawer(GroupSummary group, SetlistSummary setlist)
		{
			if (setlist.Id != currentSetlist?.Id && RefuseWhilePlaying())
			{
				return;
			}

			OpenFromDrawer();
			_ = RunAsync(async () =>
			{
				if (setlist.Id != currentSetlist?.Id)
				{
					await PlaySetlistAsync(group, setlist);
				}

				ShowSetlists(group, await service.GetSetlistsAsync(group.Id), selectedSetlistId: setlist.Id);
			});
		}

		/// <summary>Makes a setlist the current one, to play from: the right drawer and the band follow.</summary>
		private async Task PlaySetlistAsync(GroupSummary group, SetlistSummary setlist)
		{
			if (groupSync)
			{
				await service.SelectSetlistAsync(group.Id, setlist.Id);
			}

			SetCurrentSong(null, null);
			SetCurrentSetlist(setlist);
			playbackEntries = [];
			RefreshSetlistDrawer(reload: true);
			_ = UpdatePlaybackNavigationAsync();
		}

		/// <summary>Opens the menu with the band's setlists showing, to choose one.</summary>
		private void ChooseSetlistInMenu()
		{
			menuDrawer.IsPaneOpen = true;
			if (openDrawerItem != chooseSetlistButton)
			{
				chooseSetlistButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
			}
		}

		/// <summary>The songbook played as the setlist now (its id is its band's); null when none is.</summary>
		private Guid? PlayingSongbookId => currentSetlist is { } setlist && IsSongbookSetlist(setlist) ? setlist.GroupId : null;

		/// <summary>The menu's songbooks: the private one and the joined band's (the one played as the setlist is marked); none without a band joined.</summary>
		private async Task<IReadOnlyList<DrawerSub>> SongbookSubItemsAsync()
			=> (await SongbookChoicesAsync())
				.Select(songbook => new DrawerSub(songbook.IsPrivate ? L.T("Private") : songbook.Name, () => OpenSongbookFromDrawer(songbook), songbook.Id == PlayingSongbookId))
				.ToList();

		/// <summary>Opens a band's songbook (or the private one) from the menu.</summary>
		private void OpenSongbookFromDrawer(GroupSummary group)
		{
			OpenFromDrawer();
			_ = RunAsync(() => ShowSongsAsync(group));
		}

		/// <summary>The menu's sessions, newest first, each shown on the sessions page.</summary>
		private async Task<IReadOnlyList<DrawerSub>> SessionSubItemsAsync()
			=> currentGroup is { } group
				? (await service.GetPlaylogsAsync(group.Id)).Select(session => new DrawerSub(PlaylogView.ShortName(session), () => OpenSessions(session.Id))).ToList()
				: [];

		/// <summary>Opens the sessions page from the menu.</summary>
		/// <param name="sessionId">The session to show at its top; null for the latest.</param>
		private void OpenSessions(Guid? sessionId)
		{
			if (currentGroup is not { } group)
			{
				return;
			}

			OpenFromDrawer();
			_ = RunAsync(async () =>
			{
				var playlogs = await service.GetPlaylogsAsync(group.Id);
				page.Content = new PlaylogView(group, playlogs, await SetlistsUsedAsync(group.Id, playlogs), sessionId);
			});
		}

		/// <summary>The menu's settings: the sections of the settings page, each opened on that page.</summary>
		private Task<IReadOnlyList<DrawerSub>> SettingSubItemsAsync()
			=> Task.FromResult<IReadOnlyList<DrawerSub>>(SettingsView.SectionNames(currentGroup?.Name)
				.Select(section => new DrawerSub(section, () =>
				{
					OpenFromDrawer();
					ShowSettings(toCapo: false, section);
				}))
				.ToList());

		private static Button DrawerPicker(string caption, TextBlock current, string description)
		{
			var button = new Button
			{
				Content = new StackPanel
				{
					Children = { new TextBlock { Text = caption, FontSize = 13, Opacity = 0.75 }, current },
				},
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
				Padding = new Thickness(10, 5),
			};
			RoundedHighlight(button);
			ToolTip.SetTip(button, description);
			return button;
		}

		/// <summary>The setlist's name on the left drawer's button in bold; with none, "Choose a setlist" in italics.</summary>
		private void ShowSetlistName(string? name)
		{
			currentSetlistName.Text = name ?? L.T("Choose a setlist");
			currentSetlistName.FontWeight = name == null ? FontWeight.Normal : FontWeight.SemiBold;
			currentSetlistName.FontStyle = name == null ? FontStyle.Italic : FontStyle.Normal;
		}

		/// <summary>Records the setlist the app is showing, and shows its name on the left drawer's button.</summary>
		private void SetCurrentSetlist(SetlistSummary setlist)
		{
			currentSetlist = setlist;
			ShowSetlistName(setlist.Name);
			// Songs aren't added to the songbook shown as a setlist: it holds the songbook's songs.
			setlistToolsButton.IsEnabled = !IsSongbookSetlist(setlist);
		}

		/// <summary>
		/// Whether the setlist is the songbook shown as a setlist: the band's hidden setlist, never listed
		/// with its setlists (see <see cref="ISetlistService.ShowSongbookAsSetlistAsync"/>).
		/// </summary>
		private static bool IsSongbookSetlist(SetlistSummary setlist) => setlist.IsHidden;

		/// <summary>The setlist's songs.</summary>
		private Task<IReadOnlyList<SetlistEntry>> EntriesAsync(SetlistSummary setlist) => service.GetEntriesAsync(setlist.Id);

		/// <summary>A setlist entry by its id.</summary>
		private Task<SetlistEntry?> EntryAsync(Guid entryId) => service.GetEntryAsync(entryId);

		/// <summary>
		/// Shows the songs as the setlist in the right drawer: the band's hidden songbook setlist, holding
		/// just these songs (never listed with the band's setlists, nor in its sessions). With band sync on,
		/// the band follows it, as any setlist made the current one. The current song stays current when
		/// it's among them; the next and previous song go through them in their order.
		/// </summary>
		private async Task ShowSongbookAsSetlistAsync(GroupSummary group, IReadOnlyList<SongDetails> songs)
		{
			var setlist = await service.ShowSongbookAsSetlistAsync(group.Id, songs.Select(song => song.Id).ToList());
			var entries = await service.GetEntriesAsync(setlist.Id);
			if (groupSync)
			{
				await service.SelectSetlistAsync(group.Id, setlist.Id);
			}

			SetCurrentSetlist(setlist);
			playbackEntries = entries;
			if (currentSongId is { } songId && entries.FirstOrDefault(entry => entry.Song.Id == songId) is { } current)
			{
				currentEntryId = current.Id;
			}
			else
			{
				currentEntryId = null;
			}

			_ = UpdatePlaybackNavigationAsync();
			RefreshSetlistDrawer(reload: true);
			setlistDrawer.IsPaneOpen = true;
			_ = LoadSetlistDrawerAsync(centerSong: true);
			ShowNotice(L.Plural(songs.Count, "The songbook is the setlist ({0} song)", "The songbook is the setlist ({0} songs)"));
		}

		/// <summary>Records the song the app is showing (and its setlist entry, if it's shown from a setlist), for the Song button and the highlights.</summary>
		private void SetCurrentSong(SongDetails? song, Guid? entryId)
		{
			// Another song: the media player stops (unless it plays this song's link).
			if (song != null)
			{
				MediaPlayerLayer.Current?.StopUnlessSong(song.Id);
			}

			currentSongId = song?.Id;
			currentEntryId = entryId;
			currentSongName.Text = song?.Name ?? NoSong;
			// "Choose a song" (no song) in italics; a song's name in bold.
			currentSongName.FontWeight = song == null ? FontWeight.Normal : FontWeight.SemiBold;
			currentSongName.FontStyle = song == null ? FontStyle.Italic : FontStyle.Normal;
		}

		/// <summary>The left drawer: band, setlist and song first, then the account actions.</summary>
		private Control MenuDrawerContent(AuthenticatedUser user, Button openButton, bool offerForgetSavedPassword)
		{
			var buttons = DrawerButtons(menuDrawer, openButton, "menu", closeFirst: true);
			DockPanel.SetDock(buttons, Dock.Left);

			var settings = DrawerItem(L.T("Settings"));

			var sync = DrawerItem(L.T("Sync"));
			syncButton = sync;
			// Under "Sync": whether the server can be reached and how many changes are waiting.
			sync.Content = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = L.T("Sync") }, syncStatus } };
			WithDrawerIcon(sync, AppIcons.Sync);
			void OpenSync()
			{
				if (user.IsGuest)
				{
					AskToLogIn(sync, L.T("Syncing keeps your songs and setlists the same on all your devices, and safe on the server. Log in to sync."));
					return;
				}

				if (user.NeedsLogin)
				{
					AskToLogIn(sync, NotLoggedInYet);
					return;
				}

				// The host shows it (see ShowDrawerPage), as the other pages are shown.
				OpenFromDrawer();
				SyncRequested?.Invoke();
			}

			// Syncing now, the Sync page, and the QR code while the app is shared on the local network. Without a
			// login there's nothing to sync: only the code, else a click asks to log in.
			var syncGroup = DrawerGroup(sync, () =>
			{
				var items = new List<DrawerSub>();
				if (CanSync)
				{
					items.Add(new(L.T("Sync now"), () => _ = SyncNowAsync()));
					items.Add(new(L.T("Sync settings"), OpenSync));
				}

				if (sharingCodeAddress is { } address)
				{
					items.Add(new(address, OpenSync, Tip: L.T("Point another device's camera at the code to open Lyrious there. Click for the Sync page"), Content: () => SharingCode(address)));
				}

				return Task.FromResult<IReadOnlyList<DrawerSub>>(items);
			}, OpenSync);
			ShowSyncChevron();

			// The member's name, password, saved password and logging out; the name under "Profile".
			var profile = DrawerItem(L.T("Profile"));
			profile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
			profile.Content = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = L.T("Profile") }, memberName } };
			profile.Click += (_, _) =>
			{
				if (user.IsGuest)
				{
					AskToLogIn(profile, L.T("You're using Lyrious without an account, so your songs and setlists are kept on this device only. Log in, or create an account, to have them on all your devices and use groups; they come along into your account."));
					return;
				}

				if (user.NeedsLogin)
				{
					AskToLogIn(profile, NotLoggedInYet);
					return;
				}

				OpenFromDrawer();
				ShowProfile();
			};
			if (user.IsGuest)
			{
				memberName.Text = L.T("Not logged in");
			}
			else if (user.NeedsLogin)
			{
				memberName.Text = L.T("{0} · not logged in", user.DisplayName);
			}

			// An icon before each item's text (before its chevron is added).
			WithDrawerIcon(chooseGroupButton, AppIcons.Group);
			WithDrawerIcon(chooseSetlistButton, AppIcons.Setlist);
			WithDrawerIcon(chooseSongButton, AppIcons.Songbook);
			WithDrawerIcon(playlogButton, AppIcons.Playlog);
			WithDrawerIcon(settings, AppIcons.Settings);

			var header = new StackPanel
			{
				Spacing = 4,
				Children =
				{
					// The drawer's buttons (✕ and pin) at the left, 4px above the first item (the panel's spacing);
					// the band's members at the right, coloured by whether they're with the band now.
					new DockPanel { Children = { buttons, groupMembers } },
					DrawerGroup(chooseGroupButton, GroupSubItemsAsync, () =>
					{
						if (user.IsGuest)
						{
							AskToLogIn(chooseGroupButton, L.T("With an account you can make groups, invite the others and share songs and setlists with them. Log in to use groups."));
						}
						else
						{
							// No band to list: the band page, to add one.
							OpenFromDrawer();
							_ = RunAsync(ShowGroupsAsync);
						}
					}),
					DrawerGroup(chooseSetlistButton, SetlistSubItemsAsync, () =>
					{
						// No setlist to list: the setlist page, to add one.
						if (currentGroup is { } group)
						{
							OpenFromDrawer();
							_ = RunAsync(async () => ShowSetlists(group, await service.GetSetlistsAsync(group.Id)));
						}
					}),
					// Without a band joined there's only the private songbook: it opens at once.
					DrawerGroup(chooseSongButton, SongbookSubItemsAsync, () =>
					{
						if (currentGroup is { } group)
						{
							OpenSongbookFromDrawer(group);
						}
					}),
					findSongButton,
					// No session yet: the sessions page, which says so.
					DrawerGroup(playlogButton, SessionSubItemsAsync, () => OpenSessions(null)),
				},
			};

			// The account actions follow; the top margin is the gap between items.
			var account = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 0), Children = { DrawerGroup(settings, SettingSubItemsAsync), syncGroup } };

			// Last: about the app (version, release notes), the profile, and on desktop quitting it.
			var about = DrawerItem(L.T("About"));
			// The version under "About", as the status is under "Sync".
			about.HorizontalContentAlignment = HorizontalAlignment.Stretch;
			about.Content = new StackPanel
			{
				Spacing = 2,
				Children =
				{
					new TextBlock { Text = L.T("About") },
					new TextBlock { Text = L.T("Version {0}", ReleaseNotes.AppVersion), FontSize = 13, Opacity = 0.7 },
				},
			};
			// Its sub items: the release notes (the About page) and the user manual.
			WithDrawerIcon(about, AppIcons.About);
			account.Children.Add(DrawerGroup(about, () => Task.FromResult<IReadOnlyList<DrawerSub>>(
			[
				new(L.T("Release notes"), () =>
				{
					OpenFromDrawer();
					page.Content = new AboutView(service);
				}),
				new(L.T("User manual"), () =>
				{
					OpenFromDrawer();
					page.Content = new ManualView(back: () => page.Content = new AboutView(service));
				}),
			])));

			// Feedback: an email to Lyrious, in the device's email app, with the version in its subject.
			var feedback = DrawerItem(L.T("Feedback"));
			ToolTip.SetTip(feedback, L.T("Send us your ideas, questions or problems by email to {0}", FeedbackAddress));
			feedback.Click += async (_, _) =>
			{
				var subject = Uri.EscapeDataString(L.T("Feedback on Lyrious {0}", ReleaseNotes.AppVersion));
				var mail = new Uri($"mailto:{FeedbackAddress}?subject={subject}");
				if (TopLevel.GetTopLevel(this) is not { } topLevel || !await topLevel.Launcher.LaunchUriAsync(mail))
				{
					// No email app to open: the address to write to instead, selectable to copy it.
					new Flyout
					{
						Content = new SelectableTextBlock
						{
							Text = L.T("Couldn't open an email app. Write to {0}", FeedbackAddress),
							TextWrapping = TextWrapping.Wrap,
							MaxWidth = 280,
						},
					}.ShowAt(feedback);
				}
			};
			WithDrawerIcon(feedback, AppIcons.Feedback);
			account.Children.Add(feedback);
			account.Children.Add(profile);
			if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
			{
				var exit = DrawerItem(L.T("Exit"));
				exit.Click += (_, _) => desktop.Shutdown();
				WithDrawerIcon(exit, AppIcons.Exit);
				account.Children.Add(exit);
			}

			// The songs' sound files kept on this device: last of the upper part (under Sessions).
			if (App.SoundStore is { } sounds)
			{
				var soundFiles = DrawerItem(L.T("Sound files"));
				soundFiles.Click += (_, _) =>
				{
					if (user.IsGuest)
					{
						AskToLogIn(soundFiles, L.T("Sound files are kept on the server, so the whole group has them. Log in to use sound files."));
						return;
					}

					OpenFromDrawer();
					page.Content = new SoundFilesView(sounds, service);
				};
				WithDrawerIcon(soundFiles, AppIcons.SoundFiles);
				header.Children.Add(soundFiles);
			}

			// A site manager's pages: every band, every member (see SiteManagerView) and exporting, last of the upper part.
			// Shown only while logged in elevated (see OnSiteManagerChanged and the Profile page's tool).
			{
				var siteManager = DrawerItem(L.T("Site manager"));
				WithDrawerIcon(siteManager, AppIcons.SiteManager);
				siteManagerItem = DrawerGroup(siteManager, () => Task.FromResult<IReadOnlyList<DrawerSub>>(
				[
					new(L.T("Groups"), () =>
					{
						OpenFromDrawer();
						OpenSiteManager();
					}),
					new(L.T("Members"), () =>
					{
						OpenFromDrawer();
						OpenSiteManager(members: true);
					}),
					new(L.T("Export"), () =>
					{
						OpenFromDrawer();
						page.Content = new ExportView(service);
					}),
				]));
				siteManagerItem.IsVisible = App.AuthService.IsSiteManager;
				App.AuthService.SiteManagerChanged += OnSiteManagerChanged;
				header.Children.Add(siteManagerItem);
			}

			// An icon before each item's text.
			WithDrawerIcon(findSongButton, AppIcons.FindOnline);
			WithDrawerIcon(profile, AppIcons.Profile);

			// Scrolls when the items don't fit.
			return new ScrollViewer
			{
				Content = new StackPanel { Margin = new Thickness(4), Children = { header, account } },
				HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
			};
		}

		/// <summary>
		/// The "+" menu of ways to add a song to a setlist (the setlist
		/// pages'); each puts the song at the end of the setlist <paramref name="target"/> gives
		/// when the item is clicked, after <paramref name="before"/> (e.g. closing the drawer).
		/// </summary>
		private MenuFlyout AddSongsMenu(Func<(GroupSummary Group, SetlistSummary Setlist)?> target, Action? before = null)
		{
			MenuItem Item(string header, Func<GroupSummary, SetlistSummary, Task> add)
			{
				var item = new MenuItem { Header = header };
				item.Click += (_, _) =>
				{
					if (target() is { } chosen)
					{
						before?.Invoke();
						_ = add(chosen.Group, chosen.Setlist);
					}
				};
				return item;
			}

			var menu = new MenuFlyout();
			foreach (var (header, add) in AddSongWays())
			{
				menu.Items.Add(Item(header, add));
			}

			return menu;
		}

		/// <summary>The ways to add a song to a setlist, by name: for the "+" menu and the setlist's tools.</summary>
		/// <param name="fromDrawer">From the right drawer's tools: after adding songs from the songbook, back to the page before with the drawer open.</param>
		private IReadOnlyList<(string Header, Func<GroupSummary, SetlistSummary, Task> Add)> AddSongWays(bool fromDrawer = false) =>
		[
			(L.T("From the songbook…"), (group, setlist) => RunAsync(async () =>
			{
				var entries = await service.GetEntriesAsync(setlist.Id);
				ShowAddSongs(group, setlist, await service.GetSongbookSongsAsync(group.Id), entries.Select(entry => entry.Song.Id).ToHashSet(), fromDrawer);
			})),
			(L.T("New empty song…"), (group, setlist) =>
			{
				ShowNewSongEditor(group, setlist, fromDrawer);
				return Task.CompletedTask;
			}),
			(L.T("Import from file…"), (group, setlist) => ImportSongToSetlistAsync(group, setlist, fromDrawer)),
			(L.T("Find online…"), (group, setlist) =>
			{
				KeepPlayingDuringFindOnline();
				return RunAsync(async () => ShowInternetSearch(group, await service.GetSongbookSongsAsync(group.Id), setlist, fromDrawer));
			}),
		];

		/// <summary>Fills in a new song (name, key, tempo, beat, lyrics); saving adds it to the songbook and the setlist.</summary>
		/// <param name="fromDrawer">From the right drawer's tools: saved or cancelled, back to the page before with the drawer open.</param>
		private void ShowNewSongEditor(GroupSummary group, SetlistSummary setlist, bool fromDrawer = false)
		{
			var blank = new SongDetails(Guid.Empty, "", "", 120, "4/4", "");
			var view = new LyricScrollView(blank, async filled =>
			{
				var created = await service.CreateSongAsync(group.Id, filled.Name, filled.Lyrics, TimeSpan.Zero);
				return await service.UpdateSongAsync(filled with { Id = created.Id });
			}, startEditing: true) { EditorOnly = true };
			ShowMidiProblems(view, group.Id);
			if (fromDrawer)
			{
				view.EditCancelled += () =>
				{
					GoBack();
					ReopenSetlistDrawer();
				};
				// Closed with the page's ✕ (or Escape) instead: back with the drawer open too.
				view.AddHandler(PageLayout.CloseRequestedEvent, (_, _) => Dispatcher.UIThread.Post(() => ReopenSetlistDrawer()));
				view.SongSaved += song => _ = RunAsync(async () =>
				{
					await service.AddSongsAsync(setlist.Id, [song.Id]);
					GoBack();
					ReopenSetlistDrawer(showAdded: true);
					_ = UpdatePlaybackNavigationAsync();
				});
			}
			else
			{
				view.EditCancelled += () => _ = RunAsync(() => ShowSetlistAsync(group, setlist));
				view.SongSaved += song => _ = RunAsync(() => AddToSetlistAndShowAsync(group, setlist, song));
			}

			page.Content = view;
		}

		/// <summary>
		/// Imports a song from a file into the songbook and the setlist. The file is picked before
		/// the loading indicator can show, so cancelling the picker leaves the page as it was.
		/// </summary>
		/// <param name="fromDrawer">
		/// From the right drawer's tools: the page stays, and the drawer opens again afterwards, also when no
		/// file was picked (the song imported, if any, in sight at its end).
		/// </param>
		private async Task ImportSongToSetlistAsync(GroupSummary group, SetlistSummary setlist, bool fromDrawer = false)
		{
			ImportedSong? imported;
			try
			{
				imported = await SongFiles.PickAsync(this);
			}
			catch (InvalidOperationException ex)
			{
				ShowMessage(ex.Message);
				return;
			}

			if (imported == null)
			{
				if (fromDrawer)
				{
					ReopenSetlistDrawer();
				}

				return;
			}

			await RunAsync(async () =>
			{
				var song = await service.CreateSongAsync(group.Id, imported.Name, imported.Lyrics, TimeSpan.Zero);
				if (fromDrawer)
				{
					await service.AddSongsAsync(setlist.Id, [song.Id]);
					ReopenSetlistDrawer(showAdded: true);
					_ = UpdatePlaybackNavigationAsync();
					return;
				}

				await AddToSetlistAndShowAsync(group, setlist, song);
			});
		}

		private async Task AddToSetlistAndShowAsync(GroupSummary group, SetlistSummary setlist, SongDetails song)
		{
			await service.AddSongsAsync(setlist.Id, [song.Id]);
			await ShowSetlistAsync(group, setlist);
		}

		/// <summary>The right drawer: a fixed header (setlist name, search, pin and tools) and the song list.</summary>
		private Control SetlistDrawerContent(Button openButton)
		{
			var buttons = DrawerButtons(setlistDrawer, openButton, "setlist");
			DockPanel.SetDock(buttons, Dock.Right);

			setlistToolsButton.IsEnabled = false;

			// The magnifying glass, in front of the other tools: the search box takes the place of the
			// setlist's name and the tools, with only a ✕ beside it to end the search.
			var searchButton = IconButton(SearchIcon, L.T("Search the setlist"));
			buttons.Children.Insert(0, searchButton);
			// The tools (also a swipe in on the drawer), after pin (before the hidden close button).
			setlistToolsButton.Click += (_, _) => ShowSetlistToolbox(!setlistToolboxOpen);
			buttons.Children.Insert(buttons.Children.Count - 1, setlistToolsButton);
			// While the search shows, Escape only ends it: nothing else closes (see the box's KeyDown too).
			var endSearchButton = EscapeKey.MarkAsClose(IconButton(CloseIcon, L.T("End the search")), before: true);
			endSearchButton.IsVisible = false;

			void ShowSearch(bool searching)
			{
				if (setlistSearchBox.IsVisible == searching)
				{
					return;
				}

				setlistSearchBox.IsVisible = searching;
				endSearchButton.IsVisible = searching;
				setlistTitle.IsVisible = !searching;
				buttons.IsVisible = !searching;
				// The songs' tags to choose from, while searching (when they have any).
				drawerTagFilter.IsVisible = searching && drawerTagFilter.Children.Count > 0;
				if (searching)
				{
					// Once it's on screen.
					Dispatcher.UIThread.Post(() => setlistSearchBox.Focus(), DispatcherPriority.Background);
				}
				else
				{
					// Every song is listed again.
					drawerChosenTags.Clear();
					drawerWithoutTags.Clear();
					ShowDrawerTagButtons();

					setlistSearchBox.Text = string.Empty;
					FilterDrawerSongs();
					CenterDrawerSong();
				}
			}

			searchButton.Click += (_, _) => ShowSearch(true);
			endSearchButton.Click += (_, _) => ShowSearch(false);
			toggleDrawerSearch = () => ShowSearch(!setlistSearchBox.IsVisible);
			setlistSearchBox.TextChanged += (_, _) => FilterDrawerSongs();
			// Enter opens the first song found; Escape ends the search at once (the box hides, every song
			// listed again), rather than first only leaving the box as other text boxes do (see TextBoxFocus).
			setlistSearchBox.KeyDown += (_, e) =>
			{
				if (e.Key == Avalonia.Input.Key.Enter && FirstDrawerSongShown() is { } row)
				{
					e.Handled = true;
					row.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
				}
				else if (e.Key == Avalonia.Input.Key.Escape && e.KeyModifiers == Avalonia.Input.KeyModifiers.None)
				{
					e.Handled = true;
					ShowSearch(false);
				}
			};
			drawerStayTimer.Tick += (_, _) => SlideSetlistDrawerAway();
			// Tunnelling, so it's seen before the drawer's own closing (when the press is let go).
			AddHandler(PointerPressedEvent, OnPressWhileDrawerLingers, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			// The page scrolls with the mouse wheel or touchpad also while a drawer slides over it.
			AddHandler(PointerWheelChangedEvent, OnWheelBesideOpenDrawer, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			// (Not when it slides back in after a press during its slide away: that keeps its own slide.)
			setlistDrawer.PaneOpening += (_, _) =>
			{
				if (!drawerSlidingBack)
				{
					EndSlowDrawerSlide();
				}
			};
			// Closed some other way while it waited to slide away: nothing left to do.
			setlistDrawer.PaneClosed += (_, _) => drawerStayTimer.Stop();
			// A drawer that slid away opens without a search the next time.
			setlistDrawer.PaneClosed += (_, _) => ShowSearch(false);

			// A name cut short (…) is shown whole while hovered with a mouse or pen, or after a tap on a
			// touch screen until the next tap: the tools but ✕ step aside for it.
			var hiddenForTitle = new List<Control>();

			void ShowWholeTitle()
			{
				if (hiddenForTitle.Count > 0 || setlistTitle.TextLayout?.TextLines.Any(line => line.HasCollapsed) != true)
				{
					return;
				}

				// The header keeps its height without them (the name is less tall than the buttons).
				buttons.MinHeight = buttons.Bounds.Height;
				foreach (var tool in buttons.Children.Take(buttons.Children.Count - 1).Where(tool => tool.IsVisible).ToList())
				{
					tool.IsVisible = false;
					hiddenForTitle.Add(tool);
				}
			}

			void ShowTools()
			{
				foreach (var tool in hiddenForTitle)
				{
					tool.IsVisible = true;
				}

				hiddenForTitle.Clear();
				buttons.MinHeight = 0;
			}

			setlistTitle.PointerEntered += (_, e) =>
			{
				if (e.Pointer.Type != Avalonia.Input.PointerType.Touch)
				{
					ShowWholeTitle();
				}
			};
			setlistTitle.PointerExited += (_, e) =>
			{
				if (e.Pointer.Type != Avalonia.Input.PointerType.Touch)
				{
					ShowTools();
				}
			};
			setlistTitle.PointerReleased += (_, e) =>
			{
				if (e.Pointer.Type == Avalonia.Input.PointerType.Touch)
				{
					if (hiddenForTitle.Count > 0)
					{
						ShowTools();
					}
					else
					{
						ShowWholeTitle();
					}
				}
			};
			// The tools are back when the drawer opens again.
			setlistDrawer.PaneClosed += (_, _) => ShowTools();
			// A double click (or tap) on the name opens the setlist to edit it (see OpenCurrentSetlistAsync).
			setlistTitle.DoubleTapped += (_, e) =>
			{
				e.Handled = true;
				_ = RunAsync(OpenCurrentSetlistAsync);
			};

			Grid.SetColumn(buttons, 1);
			Grid.SetColumn(endSearchButton, 1);
			var titleRow = new Grid
			{
				ColumnDefinitions = new ColumnDefinitions("*,Auto"),
				Children = { setlistTitle, setlistSearchBox, buttons, endSearchButton },
			};
			titleRow.Margin = new Thickness(8, 0, 0, 4);
			DockPanel.SetDock(titleRow, Dock.Top);

			// As wide as the open drawer whatever room it has, so it slides in and out as it is instead
			// of being squeezed while the drawer opens or closes.
			setlistDrawerContent = new DockPanel
			{
				Margin = new Thickness(4, 4, 4, 0),
				Width = setlistDrawer.OpenPaneLength - 8,
				HorizontalAlignment = HorizontalAlignment.Left,
				Children = { titleRow, TopDocked(drawerTagFilter), setlistDrawerBody },
			};

			// Moving or removing the songs in the drawer (see StartMovingAsync, StartRemovingAsync): the list in
			// place of the songs, its hint in place of the setlist's name, and a ✓ in place of the tools; its
			// tool is highlighted meanwhile. Only the ✓ keeps the changes (save); any other ending (closing the
			// tools or the drawer, Escape, another tool) shows the songs as they were before, as nothing was saved.
			// The ✓ shows once there's something to keep: call the returned action at each change.
			// The list goes in the drawer's own scrolling view in place of the songs (and they in place of it
			// afterwards), so the scrolling stays as it is and nothing flickers.
			Action EnterDrawerMode(Control list, string hint, string doneText, DrawerMode mode, Func<Task> save)
			{
				var done = PageLayout.OkButton(doneText);
				done.VerticalAlignment = VerticalAlignment.Center;
				done.IsVisible = false;

				// Once only: the list taken away afterwards (e.g. by the next mode's list) ends nothing more.
				var ended = false;
				void End(bool keep, bool reload = true)
				{
					if (ended)
					{
						return;
					}

					ended = true;
					endDrawerMove = null;
					replaceDrawerMode = null;
					drawerMode = DrawerMode.None;
					FitSetlistDrawerContent();
					titleRow.Children.Remove(done);
					titleRow.MinHeight = 0;
					setlistTitle.FontWeight = FontWeight.Bold;
					ShowDrawerModeTool();
					buttons.IsVisible = true;
					// The songs as they are now (changed, or as they were), the name in place of the hint.
					setlistTitle.Text = currentSetlist?.Name ?? setlistTitle.Text;
					if (!reload)
					{
						return;
					}

					_ = RunAsync(async () =>
					{
						if (keep)
						{
							await save();
						}

						await LoadSetlistDrawerAsync();
					});
				}

				done.Click += (_, _) => End(true);
				// Escape cancels it (before the tools' ✕ or the drawer).
				EscapeKey.OnEscape(list, () => End(false));
				// Taken away some other way (the app left), it's as cancelled.
				list.DetachedFromVisualTree += (_, _) => End(false);
				endDrawerMove = keep => End(keep);
				replaceDrawerMode = () => End(false, reload: false);
				drawerMode = mode;
				Grid.SetColumn(done, 1);
				// The hint's line as high as with the tools beside the name, also before the ✓ shows.
				titleRow.MinHeight = buttons.Bounds.Height;
				buttons.IsVisible = false;
				titleRow.Children.Add(done);
				ShowDrawerModeTool();
				// The hint in plain text (the name is bold), in the middle of the line's height.
				setlistTitle.Text = hint;
				setlistTitle.FontWeight = FontWeight.Normal;
				ShowDrawerList(list);

				FitSetlistDrawerContent();
				return () => done.IsVisible = true;
			}

			// The same tool pressed again ends its mode, without keeping the changes. True when it did. (While
			// moving and removing, either tool changes to its own mode instead.)
			bool EndSameDrawerMode(DrawerMode mode)
			{
				if (endDrawerMove == null || drawerMode != mode)
				{
					return false;
				}

				endDrawerMove(false);
				return true;
			}

			// Moving the songs, in the drawer as on the setlist page: the songs are dragged where they go;
			// the new order is saved with the ✓ (see EnterDrawerMode). The tools stay, to switch or end it.
			async Task StartMovingAsync()
			{
				if (EndSameDrawerMode(DrawerMode.Move) || currentGroup is null || currentSetlist is not { } setlist)
				{
					return;
				}

				ShowSearch(false);
				var entries = await EntriesAsync(setlist);
				// The other mode, if it shows, gives way to this one at once (its changes not kept); a load of
				// the drawer's songs still going doesn't take this one's place.
				replaceDrawerMode?.Invoke();
				++drawerLoad;
				// The songs as the drawer shows them, each with the move symbol (none taken into view first).
				var moving = new SetlistMoveList(entries, null, currentEntryId, (entry, icon) => RoundedHighlight(DrawerSongButton(entry, icon)), DrawerSongSpacing, scrolls: false);
				IReadOnlyList<SetlistEntry>? order = null;
				Action? changed = null;
				moving.Moved += moved =>
				{
					order = moved;
					changed?.Invoke();
				};
				changed = EnterDrawerMode(moving, moving.Hint, L.T("Done moving songs"), DrawerMode.Move, async () =>
				{
					if (order != null)
					{
						await service.MoveSongsAsync(setlist.Id, order.Select(entry => entry.Id).ToList());
						if (setlist.Id == currentSetlist?.Id)
						{
							await UpdatePlaybackNavigationAsync();
						}
					}
				});
			}

			// Removing songs, in the drawer: a song swiped sideways turns red and, swiped on, leaves the list;
			// they're taken out of the setlist with the ✓ (see EnterDrawerMode).
			async Task StartRemovingAsync()
			{
				if (EndSameDrawerMode(DrawerMode.Remove) || currentGroup is null || currentSetlist is not { } setlist)
				{
					return;
				}

				ShowSearch(false);
				var entries = await EntriesAsync(setlist);
				replaceDrawerMode?.Invoke();
				++drawerLoad;
				var removing = new SetlistRemoveList(entries, (entry, icon) => RoundedHighlight(DrawerSongButton(entry, icon)), DrawerSongSpacing);
				var removed = new List<Guid>();
				Action? changed = null;
				removing.Removed += entry =>
				{
					removed.Add(entry.Id);
					changed?.Invoke();
				};
				changed = EnterDrawerMode(removing, removing.Hint, L.T("Done removing songs"), DrawerMode.Remove, async () =>
				{
					foreach (var entryId in removed)
					{
						await service.RemoveEntryAsync(entryId);
					}

					// The next song in the playback bar is the one after it now.
					if (removed.Count > 0 && setlist.Id == currentSetlist?.Id)
					{
						await UpdatePlaybackNavigationAsync();
					}
				});
			}

			// Moving and removing the songs together, from a 2-second hold on a song in the drawer (see SongRow):
			// a song dragged up or down moves, one swiped sideways turns red and leaves the list. Saved with
			// the ✓ (see EnterDrawerMode), removed songs first, then the new order. The drag goes on from the
			// hold while it's still held.
			async Task StartMovingAndRemovingAsync(SetlistEntry pressed, SetlistMoveList.HeldPointer? held)
			{
				if (endDrawerMove != null || currentGroup is null || currentSetlist is not { } setlist)
				{
					return;
				}

				ShowSearch(false);
				var entries = await EntriesAsync(setlist);
				++drawerLoad;
				// The songs as the drawer shows them, each with the move-and-remove icon (see SetlistMoveList).
				var face = (Func<SetlistEntry, Control, Button>)((entry, icon) => RoundedHighlight(DrawerSongButton(entry, icon)));
				var changing = new SetlistMoveList(entries, null, currentEntryId, face, DrawerSongSpacing, scrolls: false, removable: true);
				IReadOnlyList<SetlistEntry>? order = null;
				var removed = new List<Guid>();
				Action? changed = null;
				changing.Moved += moved =>
				{
					order = moved;
					changed?.Invoke();
				};
				changing.Removed += entry =>
				{
					removed.Add(entry.Id);
					order = order?.Where(other => other.Id != entry.Id).ToList();
					changed?.Invoke();
				};
				// The press that started it is let go on the new list: the drawer stays open (see below).
				pressWhileMoving = held != null;
				changed = EnterDrawerMode(changing, changing.Hint, L.T("Done changing songs"), DrawerMode.MoveAndRemove, async () =>
				{
					foreach (var entryId in removed)
					{
						await service.RemoveEntryAsync(entryId);
					}

					if (order != null)
					{
						await service.MoveSongsAsync(setlist.Id, order.Select(entry => entry.Id).ToList());
					}

					if (setlist.Id == currentSetlist?.Id && (removed.Count > 0 || order != null))
					{
						await UpdatePlaybackNavigationAsync();
					}
				});
				if (held != null)
				{
					changing.ContinueDrag(held, pressed.Id);
				}
			}

			startDrawerMoveAndRemove = (pressed, held) => _ = RunAsync(() => StartMovingAndRemovingAsync(pressed, held));

			// While moving the songs, a song let go doesn't close the drawer: the list puts it in its new
			// place at once, taking the row that was held out of the drawer, so the drawer would take
			// the release for one beside it. A press on the drawer is seen here first (tunnelling); until
			// it's let go (and the drawer has seen that), the drawer doesn't close.
			AddHandler(PointerPressedEvent, (_, e) => pressWhileMoving = endDrawerMove != null && OnPane(e, setlistDrawer),
				Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			AddHandler(PointerReleasedEvent, (_, _) =>
			{
				if (pressWhileMoving)
				{
					Dispatcher.UIThread.Post(() => pressWhileMoving = false);
				}
			}, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			setlistDrawer.PaneClosing += (_, e) =>
			{
				if (pressWhileMoving)
				{
					e.Cancel = true;
				}
			};

			// The drawer closed: so do its tools, and moving the songs ends.
			setlistDrawer.PaneClosed += (_, _) =>
			{
				ShowSetlistToolbox(false, at: false);
				endDrawerMove?.Invoke(false);
			};

			setlistToolbox.Child = SetlistToolboxContent(() => _ = RunAsync(StartMovingAsync), () => _ = RunAsync(StartRemovingAsync));
			setlistToolbox.Bind(Border.BackgroundProperty, setlistToolbox.GetResourceObservable(LyriousTheme.DrawerBrush));
			// A click on the tools' background (not on a tool) closes only the tools: the drawer stays open
			// (as while moving songs, see pressWhileMoving). A press that moves (a swipe) isn't a click.
			Point? toolsBackgroundPress = null;
			setlistToolbox.AddHandler(PointerPressedEvent, (_, e) =>
			{
				var onTool = e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) != null;
				toolsBackgroundPress = onTool ? null : e.GetPosition(setlistToolbox);
				if (toolsBackgroundPress != null)
				{
					pressWhileMoving = true;
				}
			}, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			setlistToolbox.AddHandler(PointerReleasedEvent, (_, e) =>
			{
				if (toolsBackgroundPress is { } start && Math.Abs(e.GetPosition(setlistToolbox).X - start.X) < SwipeLockDistance && Math.Abs(e.GetPosition(setlistToolbox).Y - start.Y) < SwipeLockDistance)
				{
					e.Handled = true;
					ShowSetlistToolbox(false);
				}

				toolsBackgroundPress = null;
			}, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			setlistToolbox.BoxShadow = SlideShadow;
			setlistToolbox.RenderTransform = setlistToolboxShift;
			setlistToolboxShift.Transitions =
			[
				new Avalonia.Animation.DoubleTransition { Property = TranslateTransform.XProperty, Duration = ToolboxSlide, Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
			];
			// The tools slide in over the drawer, within it (not over the page).
			return new Grid { ClipToBounds = true, Children = { setlistDrawerContent, setlistToolbox } };
		}

		private static readonly TimeSpan ToolboxSlide = TimeSpan.FromMilliseconds(180);

		/// <summary>
		/// The setlist's tools, over the right side of the right drawer, as icons (each one's name is its
		/// tooltip): choose another of the band's setlists (a dropdown), move its songs, remove songs, and add
		/// songs to it (the ways of the setlist page's "+"). A › at the top closes them; so does choosing one,
		/// except moving and removing songs: they stay open beside the songs then, and the same tool
		/// again ends that (the other one switches to it).
		/// </summary>
		/// <param name="startMoving">Moves the setlist's songs in the drawer.</param>
		/// <param name="startRemoving">Removes songs from the setlist in the drawer, by swiping them away.</param>
		private Control SetlistToolboxContent(Action startMoving, Action startRemoving)
		{
			Button Tool(string icon, string text, Action run)
			{
				var button = RoundedHighlight(IconButton(icon, text));
				button.HorizontalAlignment = HorizontalAlignment.Center;
				button.Click += (_, _) => run();
				button.Bind(IsEnabledProperty, setlistToolsButton.GetObservable(IsEnabledProperty));
				return button;
			}

			// Escape closes them first (before the drawer).
			var close = EscapeKey.MarkAsClose(IconButton(AppIcons.Chevron, L.T("Close the tools")), before: true);
			close.HorizontalAlignment = HorizontalAlignment.Center;
			close.Click += (_, _) => ShowSetlistToolbox(false);

			// Another of the band's setlists in the drawer: a dropdown of them, the current one checked.
			var choose = Tool(AppIcons.Setlist, L.T("Choose setlist…"), () => { });
			choose.Click += (_, _) => _ = RunAsync(async () =>
			{
				if (currentGroup is not { } group)
				{
					return;
				}

				var menu = new MenuFlyout { Placement = PlacementMode.LeftEdgeAlignedTop };
				var setlists = (await service.GetSetlistsAsync(group.Id)).Where(setlist => !IsSongbookSetlist(setlist)).ToList();
				if (setlists.Count == 0)
				{
					menu.Items.Add(new MenuItem { Header = L.T("The group has no setlists yet."), IsEnabled = false });
				}

				foreach (var setlist in setlists)
				{
					var item = new MenuItem { Header = setlist.Name, ToggleType = MenuItemToggleType.Radio, IsChecked = setlist.Id == currentSetlist?.Id };
					item.Click += (_, _) =>
					{
						ShowSetlistToolbox(false);
						endDrawerMove?.Invoke(false);
						if (setlist.Id != currentSetlist?.Id)
						{
							_ = RunAsync(() => ChooseSetlistAsync(group, setlist));
						}
					};
					menu.Items.Add(item);
				}

				menu.ShowAt(choose);
			});

			moveTool = Tool(MoveIcon, L.T("Move songs"), startMoving);
			removeTool = Tool(AppIcons.Trash, L.T("Remove songs"), startRemoving);
			var tools = new StackPanel { Spacing = 4, Children = { close, choose, moveTool, removeTool } };
			var icons = new[] { AppIcons.Songbook, AddIcon, ImportIcon, AppIcons.FindOnline };
			var ways = AddSongWays(fromDrawer: true);
			for (var i = 0; i < ways.Count; i++)
			{
				var (header, add) = ways[i];
				tools.Children.Add(Tool(icons[i], header, () =>
				{
					if (currentGroup is { } group && currentSetlist is { } setlist)
					{
						ShowSetlistToolbox(false);
						endDrawerMove?.Invoke(false);
						CloseUnlessPinned(setlistDrawer);
						_ = add(group, setlist);
					}
				}));
			}

			return new ScrollViewer { Content = tools, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
		}

		/// <summary>Highlights the tool whose mode shows in the right drawer (Move songs or Remove songs), and only it.</summary>
		private void ShowDrawerModeTool()
		{
			var both = drawerMode == DrawerMode.MoveAndRemove;
			foreach (var (tool, on) in new[] { (moveTool, drawerMode == DrawerMode.Move || both), (removeTool, drawerMode == DrawerMode.Remove || both) })
			{
				if (on)
				{
					tool?.Classes.Add("accent");
				}
				else
				{
					tool?.Classes.Remove("accent");
				}
			}
		}

		/// <summary>
		/// Makes the setlist the current one, from the right drawer's tools: the drawer shows its songs
		/// (the current song stays current when it's among them), and with band sync on the band follows.
		/// </summary>
		private async Task ChooseSetlistAsync(GroupSummary group, SetlistSummary setlist)
		{
			var entries = await service.GetEntriesAsync(setlist.Id);
			if (groupSync)
			{
				await service.SelectSetlistAsync(group.Id, setlist.Id);
			}

			SetCurrentSetlist(setlist);
			playbackEntries = entries;
			currentEntryId = currentSongId is { } songId && entries.FirstOrDefault(entry => entry.Song.Id == songId) is { } current ? current.Id : null;
			_ = UpdatePlaybackNavigationAsync();
			RefreshSetlistDrawer(reload: true);
			_ = LoadSetlistDrawerAsync(centerSong: true);
		}

		/// <summary>
		/// Slides the setlist's tools in over the right drawer, or away (the drawer stays as it is; moving or
		/// removing its songs is cancelled). While
		/// they show, choosing a song doesn't close the drawer; a tap or a swipe out beside it closes both.
		/// </summary>
		/// <param name="at">False: at once, without sliding (e.g. when the drawer has closed).</param>
		private void ShowSetlistToolbox(bool open, bool at = true)
		{
			if (open && (!setlistDrawer.IsPaneOpen || !setlistToolsButton.IsEnabled))
			{
				return;
			}

			// Closing the tools while moving or removing songs cancels that: the songs stay as they were.
			if (!open)
			{
				endDrawerMove?.Invoke(false);
			}

			setlistToolboxOpen = open;
			FitSetlistDrawerContent();
			var hidden = ToolboxWidth + 24; // With its shadow.
			if (open)
			{
				setlistToolbox.IsVisible = true;
			}

			if (!at)
			{
				var transitions = setlistToolboxShift.Transitions;
				setlistToolboxShift.Transitions = null;
				setlistToolboxShift.X = open ? 0 : hidden;
				setlistToolboxShift.Transitions = transitions;
				setlistToolbox.IsVisible = open;
				return;
			}

			setlistToolboxShift.X = open ? 0 : hidden;
			if (!open)
			{
				// Out of reach (of the keyboard too) once it has slid away, unless it was opened again.
				DispatcherTimer.RunOnce(() => setlistToolbox.IsVisible = setlistToolboxOpen, ToolboxSlide);
			}
		}

		/// <summary>
		/// Fills the right drawer with the current setlist's songs, loaded fresh. While reloading the
		/// setlist it already shows, the old list stays up (no progress bar), so it doesn't flicker;
		/// the scroll position is kept too. A load that a newer one has overtaken is dropped.
		/// </summary>
		/// <param name="centerSong">Scrolls the list so the current song is in the middle once it's loaded (when the drawer opens).</param>
		private async Task LoadSetlistDrawerAsync(bool centerSong = false)
		{
			// Moving its songs: they stay as they're being moved (shown afresh when it's done).
			if (endDrawerMove != null)
			{
				return;
			}

			var load = ++drawerLoad;
			if (currentGroup is not { } group || currentSetlist is not { } setlist)
			{
				drawerSetlistId = null;
				drawerRows.Clear();
				setlistTitle.Text = L.T("Setlist");
				setlistDrawerBody.Content = DrawerMessage(L.T("No setlist is selected yet. Choose one from the list of setlists."));
				return;
			}

			var sameSetlist = drawerSetlistId == setlist.Id;
			if (!sameSetlist)
			{
				setlistTitle.Text = setlist.Name;
				setlistDrawerBody.Content = new ProgressBar { IsIndeterminate = true, Margin = new Thickness(0, 8) };
			}

			try
			{
				var entries = await EntriesAsync(setlist);
				if (load != drawerLoad)
				{
					return;
				}

				setlistTitle.Text = setlist.Name;
				drawerSetlistId = setlist.Id;
				drawerRows.Clear();
				if (entries.Count == 0)
				{
					setlistDrawerBody.Content = DrawerMessage(L.T("There are no songs in this setlist yet."));
					return;
				}

				var list = new StackPanel { Spacing = DrawerSongSpacing };
				foreach (var entry in entries)
				{
					var row = RoundedHighlight(SongRow(group, setlist, entry));
					row.Tag = entry.Song; // For the search (name and tags).
					drawerRows[entry.Id] = row;
					list.Children.Add(row);
				}

				ShowDrawerTags(entries.Select(entry => entry.Song));
				FilterDrawerSongs();

				ShowDrawerList(list);

				if (drawerShowsEnd)
				{
					// Songs just added, at the end: in sight (once the list is laid out).
					drawerShowsEnd = false;
					Dispatcher.UIThread.Post(() => (setlistDrawerBody.Content as ScrollViewer)?.ScrollToEnd(), DispatcherPriority.Background);
				}
				else if (centerSong)
				{
					CenterDrawerSong();
				}
			}
			catch (Exception ex)
			{
				if (load == drawerLoad)
				{
					drawerSetlistId = null;
					drawerRows.Clear();
					setlistDrawerBody.Content = DrawerMessage(L.T("Couldn't load the songs. {0}", ex.Message));
				}
			}
		}

		/// <summary>Highlights the current song's row (and only it) without rebuilding the list.</summary>
		/// <summary>
		/// Scrolls the setlist drawer's list so the current song's row is in the middle (as near as the
		/// list's ends allow). Done after layout, when the rows have their places. Nothing if no song
		/// in the drawer's setlist is current.
		/// </summary>
		private void CenterDrawerSong() => Dispatcher.UIThread.Post(() =>
		{
			if (currentEntryId is not { } entryId
			    || !drawerRows.TryGetValue(entryId, out var row)
			    || setlistDrawerBody.Content is not ScrollViewer { Content: Control list } scroller
			    || row.TranslatePoint(new Point(0, row.Bounds.Height / 2), list) is not { } middle)
			{
				return;
			}

			var max = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
			scroller.Offset = new Vector(scroller.Offset.X, Math.Clamp(middle.Y - scroller.Viewport.Height / 2, 0, max));
		}, DispatcherPriority.Background);

		private void HighlightDrawerSong()
		{
			foreach (var (entryId, row) in drawerRows)
			{
				if (entryId == currentEntryId)
				{
					row.Classes.Add("accent");
				}
				else
				{
					row.Classes.Remove("accent");
				}
			}
		}

		/// <summary>Lists only the songs with the search text in their name (every song when there's none).</summary>
		private void FilterDrawerSongs()
		{
			var text = setlistSearchBox.Text?.Trim() ?? string.Empty;
			foreach (var row in drawerRows.Values)
			{
				row.IsVisible = row.Tag is not SongDetails song
					|| ((text.Length == 0 || DrawerSongMatches(song, text)) && drawerChosenTags.All(tag => SongTags.Has(song, tag)) && !drawerWithoutTags.Any(tag => SongTags.Has(song, tag)));
			}
		}

		/// <summary>
		/// The tags of the setlist's songs as small buttons under the drawer's search box (shown
		/// while searching), to narrow the list to the songs with (or without) them; see ShowDrawerTagButtons.
		/// Tags chosen before that the songs still have stay chosen.
		/// </summary>
		private void ShowDrawerTags(IEnumerable<SongDetails> songs)
		{
			drawerTags = SongTags.AllOf(songs);
			drawerChosenTags.IntersectWith(drawerTags);
			drawerWithoutTags.IntersectWith(drawerTags);
			ShowDrawerTagButtons();
		}

		// The tags of the right drawer's songs, for its tag buttons.
		private IReadOnlyList<string> drawerTags = [];

		/// <summary>
		/// The drawer's tag buttons (see <see cref="TagFilterButton"/>): clicked, a tag lists only the
		/// songs with it; longclicked, only those without it.
		/// </summary>
		private void ShowDrawerTagButtons()
		{
			drawerTagFilter.Children.Clear();
			foreach (var tag in drawerTags)
			{
				var state = drawerWithoutTags.Contains(tag) ? TagFilterState.Without : drawerChosenTags.Contains(tag) ? TagFilterState.With : TagFilterState.Off;
				drawerTagFilter.Children.Add(TagFilterButton.Create(tag, state, 12, new Thickness(8, 1), next =>
				{
					drawerChosenTags.Remove(tag);
					drawerWithoutTags.Remove(tag);
					if (next == TagFilterState.With)
					{
						drawerChosenTags.Add(tag);
					}
					else if (next == TagFilterState.Without)
					{
						drawerWithoutTags.Add(tag);
					}

					FilterDrawerSongs();
				}));
			}

			drawerTagFilter.IsVisible = setlistSearchBox.IsVisible && drawerTags.Count > 0;
		}

		private static Control TopDocked(Control control)
		{
			DockPanel.SetDock(control, Dock.Top);
			return control;
		}

		/// <summary>
		/// Whether the right drawer's search (and a setlist page's) finds the song: the text in its name,
		/// or in one of its tags ("#" in front of the text is left out, as tags are written without one).
		/// </summary>
		internal static bool DrawerSongMatches(SongDetails song, string text)
		{
			if (song.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
			{
				return true;
			}

			var tag = text.TrimStart('#').Trim();
			return tag.Length > 0 && SongTags.Parse(song.Tags).Any(t => t.Contains(tag, StringComparison.CurrentCultureIgnoreCase));
		}

		/// <summary>The first song listed in the right drawer (the first found, while searching).</summary>
		private Button? FirstDrawerSongShown()
			=> setlistDrawerBody.Content is ScrollViewer { Content: Decorator { Child: Panel list } } ? list.Children.OfType<Button>().FirstOrDefault(row => row.IsVisible) : null;

		/// <summary>
		/// Keeps the setlist drawer in step with the page. When only the song changed within the
		/// setlist it shows, just the highlight moves; otherwise an open drawer reloads its songs
		/// (<paramref name="reload"/> forces that, e.g. after songs were added). Either way an open
		/// drawer scrolls the current song to its middle.
		/// </summary>
		private void RefreshSetlistDrawer(bool reload = false)
		{
			if (!reload && drawerSetlistId != null && drawerSetlistId == currentSetlist?.Id)
			{
				HighlightDrawerSong();
				// The current song may have changed: bring it to the middle of an open drawer (not when
				// it was clicked in the drawer: it's in sight there already).
				if (setlistDrawer.IsPaneOpen && !chosenInDrawer)
				{
					CenterDrawerSong();
				}

				return;
			}

			if (setlistDrawer.IsPaneOpen)
			{
				_ = LoadSetlistDrawerAsync(centerSong: true);
			}
			else
			{
				// Shown afresh the next time the drawer opens.
				drawerSetlistId = null;
				drawerRows.Clear();
			}
		}

		/// <summary>One song in the right drawer: its name, then its tags (at the left) and tempo, beat and key (at the right); the current song is highlighted.</summary>
		private Button SongRow(GroupSummary group, SetlistSummary setlist, SetlistEntry entry)
		{
			var row = DrawerSongButton(entry);
			// Held for 2 seconds without moving: the songs can be moved and removed (the drag goes on from there).
			SetlistMoveList.OnLongClick(row, held => startDrawerMoveAndRemove?.Invoke(entry, held), DrawerHoldToChange);

			row.Click += (_, _) =>
			{
				if (RefuseWhilePlaying())
				{
					return;
				}

				// The song is chosen at once; the drawer stays a moment, showing it, and then slides away.
				// The list stays where it is (the song was clicked where it is), not centred on it.
				CloseSetlistDrawerSlowly();
				currentEntryId = entry.Id;
				HighlightDrawerSong();
				chosenInDrawer = true;
				try
				{
					SelectSong(group, setlist, entry);
				}
				finally
				{
					chosenInDrawer = false;
				}
			};
			return row;
		}

		/// <summary>
		/// A song as the right drawer shows it: its card in a list button, highlighted when it's the current
		/// song. With an <paramref name="icon"/> (moving or removing songs) the icon is in front of it and
		/// the button isn't pressable (the list handles the drag or swipe).
		/// </summary>
		/// <param name="trailing">Another icon, at the right end.</param>
		private Button DrawerSongButton(SetlistEntry entry, Control? icon = null, Control? trailing = null)
		{
			// The card alone, or with the icons around it (a control can be in one place only).
			Control content = PageLayout.SongCard(entry.Song, 18, 13, 11);
			if (icon != null || trailing != null)
			{
				var withIcons = new DockPanel();
				if (trailing != null)
				{
					DockPanel.SetDock(trailing, Dock.Right);
					withIcons.Children.Add(trailing);
				}

				if (icon != null)
				{
					withIcons.Children.Add(icon);
				}

				withIcons.Children.Add(content);
				content = withIcons;
			}

			var row = new Button
			{
				Content = content,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
				Padding = new Thickness(10, 5),
				IsHitTestVisible = icon == null,
			};
			if (entry.Id == currentEntryId)
			{
				row.Classes.Add("accent");
			}

			return row;
		}

		/// <summary>How long the right drawer stays after a song is chosen in it, and how long it then takes to slide away.</summary>
		private static readonly TimeSpan DrawerStay = TimeSpan.FromSeconds(1);
		private static readonly TimeSpan DrawerSlide = TimeSpan.FromSeconds(1);
		private readonly DispatcherTimer drawerStayTimer = new() { Interval = DrawerStay };
		private Panel? slowPaneRoot;

		/// <summary>
		/// Closes the right drawer (unless pinned, or while its tools show) after a moment, sliding slowly.
		/// Another song chosen meanwhile starts the wait again; a drawer closed some other way meanwhile
		/// is simply closed.
		/// </summary>
		private void CloseSetlistDrawerSlowly()
		{
			drawerStayTimer.Stop();
			if (!IsPinned(setlistDrawer) && !setlistToolboxOpen)
			{
				drawerStayTimer.Start();
			}
		}

		private void SlideSetlistDrawerAway()
		{
			drawerStayTimer.Stop();
			if (IsPinned(setlistDrawer) || !setlistDrawer.IsPaneOpen || setlistToolboxOpen)
			{
				return;
			}

			// The drawer's own closing is quick (the theme's); this one time it takes longer.
			slowPaneRoot = setlistDrawer.GetVisualDescendants().OfType<Panel>().FirstOrDefault(panel => panel.Name == "PART_PaneRoot");
			if (slowPaneRoot != null)
			{
				slowPaneRoot.Transitions =
				[
					new Avalonia.Animation.DoubleTransition { Property = WidthProperty, Duration = DrawerSlide, Easing = new Avalonia.Animation.Easings.CubicEaseInOut() },
				];
				// Back to the theme's speed once it's away (or when it's opened again before that).
				var slide = ++drawerSlide;
				DispatcherTimer.RunOnce(() =>
				{
					if (slide == drawerSlide)
					{
						EndSlowDrawerSlide();
					}
				}, DrawerSlide + TimeSpan.FromMilliseconds(100));
				// It's going away: clicks go through it to what's underneath, e.g. the play button
				// (at the far right, the last to come out), instead of being lost on the drawer.
				slowPaneRoot.IsHitTestVisible = false;
			}

			setlistDrawer.IsPaneOpen = false;
		}

		// Counts the slow slides (and slides back), so a timer of an earlier one leaves a later one alone.
		private int drawerSlide;

		// While the drawer slides back in (see SlideSetlistDrawerBack): its opening keeps that slide.
		private bool drawerSlidingBack;

		// While a song clicked in the right drawer is shown: the drawer isn't centred on it.
		private bool chosenInDrawer;

		// The drawer slid back in after a press during its slide away: once open, it isn't centred.
		private bool keepDrawerScroll;

		/// <summary>
		/// A press on the drawer while it slides away: it stops, and comes back quickly (from where it
		/// got to). The press is used up, so it doesn't reach the page underneath.
		/// </summary>
		private void SlideSetlistDrawerBack()
		{
			if (slowPaneRoot is not { } pane)
			{
				return;
			}

			var slide = ++drawerSlide;
			pane.Transitions =
			[
				new Avalonia.Animation.DoubleTransition { Property = WidthProperty, Duration = TimeSpan.FromMilliseconds(250), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
			];
			pane.ClearValue(IsHitTestVisibleProperty);
			keepDrawerScroll = true;
			drawerSlidingBack = true;
			try
			{
				setlistDrawer.IsPaneOpen = true;
			}
			finally
			{
				drawerSlidingBack = false;
			}

			// Back to the theme's speed once it's in.
			DispatcherTimer.RunOnce(() =>
			{
				if (slide == drawerSlide)
				{
					EndSlowDrawerSlide();
				}
			}, TimeSpan.FromMilliseconds(350));
		}

		/// <summary>Whether the press is on what's still showing of the drawer sliding away.</summary>
		private bool PressOnSlidingDrawer(Avalonia.Input.PointerPressedEventArgs e)
		{
			if (slowPaneRoot is not { } pane || setlistDrawer.IsPaneOpen || pane.Bounds.Width < 1)
			{
				return false;
			}

			var point = e.GetPosition(pane);
			return point.X >= 0 && point.Y >= 0 && point.X <= pane.Bounds.Width && point.Y <= pane.Bounds.Height;
		}

		private void EndSlowDrawerSlide()
		{
			slowPaneRoot?.ClearValue(TransitionsProperty);
			slowPaneRoot?.ClearValue(IsHitTestVisibleProperty);
			slowPaneRoot = null;
		}

		/// <summary>
		/// A press outside the setlist drawer while it lingers after a song was picked sends it away
		/// at once. Otherwise the drawer would close only when the press is let go, and swallow it
		/// doing so (as a drawer that slides over the page does), so a button pressed then (play,
		/// say) would need pressing again.
		/// </summary>
		private void OnPressWhileDrawerLingers(object? sender, Avalonia.Input.PointerPressedEventArgs e)
		{
			// Sliding away already: a press on the drawer brings it back (one beside it goes through).
			if (PressOnSlidingDrawer(e))
			{
				e.Handled = true;
				SlideSetlistDrawerBack();
				return;
			}

			if (!drawerStayTimer.IsEnabled || setlistDrawer.Pane is not Visual pane
			    || (e.Source is Visual pressed && (pressed == pane || pane.IsVisualAncestorOf(pressed))))
			{
				return;
			}

			SlideSetlistDrawerAway();
		}

		/// <summary>How far one step of the mouse wheel scrolls, as a scroll view does it.</summary>
		private const double WheelStep = 50;

		/// <summary>
		/// An open drawer that slides over the page (not pinned) covers the page with a layer that
		/// closes it when tapped, which also takes the mouse wheel. So scrolling beside such a drawer
		/// scrolls the page's scroll view under the pointer instead (the lyrics, say), and the drawer
		/// stays open. Ctrl/⌘ + wheel (zoom) is left alone.
		/// </summary>
		private void OnWheelBesideOpenDrawer(object? sender, Avalonia.Input.PointerWheelEventArgs e)
		{
			var overlaid = (menuDrawer.IsPaneOpen && !IsPinned(menuDrawer)) || (setlistDrawer.IsPaneOpen && !IsPinned(setlistDrawer));
			if (!overlaid || e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) || e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta)
			    || e.Source is not Visual source || InPane(menuDrawer) || InPane(setlistDrawer))
			{
				return;
			}

			// The innermost scroll view on the page under the pointer that can scroll.
			ScrollViewer? target = null;
			foreach (var viewer in page.GetVisualDescendants().OfType<ScrollViewer>())
			{
				if (viewer.IsEffectivelyVisible && viewer.Extent.Height > viewer.Viewport.Height
				    && e.GetPosition(viewer) is var point && point.X >= 0 && point.Y >= 0 && point.X < viewer.Bounds.Width && point.Y < viewer.Bounds.Height)
				{
					target = viewer;
				}
			}

			if (target == null)
			{
				return;
			}

			var maxOffset = Math.Max(0, target.Extent.Height - target.Viewport.Height);
			target.Offset = new Vector(target.Offset.X, Math.Clamp(target.Offset.Y - e.Delta.Y * WheelStep, 0, maxOffset));
			e.Handled = true;

			bool InPane(SplitView drawer) => drawer.IsPaneOpen && drawer.Pane is Visual pane && (pane == source || pane.IsVisualAncestorOf(source));
		}

		private static TextBlock DrawerMessage(string text) => new() { Text = text, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };

		/// <summary>Where the menu's Feedback sends your ideas, questions and problems.</summary>
		private const string FeedbackAddress = "feedback@lyrious.se";

		private static Button DrawerItem(string text)
		{
			return RoundedHighlight(new Button
			{
				Content = text,
				FontSize = 17,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Left,
				Padding = new Thickness(10, 7),
			});
		}

		/// <summary>
		/// Rounds a drawer button's highlights (the left drawer's items, the right one's songs): its background (seen when pointing at or pressing
		/// it) and the outline it gets with the keyboard focus (e.g. moving with the arrow keys),
		/// which is square otherwise.
		/// </summary>
		private static Button RoundedHighlight(Button button)
		{
			var radius = new CornerRadius(8);
			button.CornerRadius = radius;
			button.FocusAdorner = new Avalonia.Controls.Templates.FuncTemplate<Control>(() =>
			{
				var outline = new Border { BorderThickness = new Thickness(2), CornerRadius = radius };
				outline.Bind(Border.BorderBrushProperty, outline.GetResourceObservable(LyriousTheme.SelectionBrush));
				return outline;
			});
			// Darker than the drawer behind it (not the highlighted one: it keeps the highlight colour;
			// pointed at or pressed, the theme's colours as usual).
			button.Classes.Add(DrawerItemClass);
			button.Styles.Add(DrawerItemStyle());
			return button;
		}

		// Marks a drawer's items and songs (see RoundedHighlight).
		private const string DrawerItemClass = "drawer-item";

		// A drawer item's background when it isn't highlighted: the theme's (lighter in the light theme, darker in the dark one).
		private static Avalonia.Styling.Style DrawerItemStyle() => new(x =>
			Avalonia.Styling.Selectors.Not(
				Avalonia.Styling.Selectors.Class(Avalonia.Styling.Selectors.OfType<Button>(x), DrawerItemClass),
				y => Avalonia.Styling.Selectors.Class(y, "accent")))
		{
			Setters = { new Avalonia.Styling.Setter(BackgroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(LyriousTheme.DrawerItemBrush)) },
		};

		/// <summary>
		/// A button showing a stroked icon. Icons are drawn as shapes because the browser has no system
		/// fonts to supply symbol glyphs such as ☰ or ✕.
		/// </summary>
		internal static Button IconButton(string pathData, string description)
		{
			var icon = new Path
			{
				Data = Geometry.Parse(pathData),
				StrokeThickness = 2,
				StrokeLineCap = PenLineCap.Round,
				StrokeJoin = PenLineJoin.Round,
				Width = 24,
				Height = 24,
				RenderTransformOrigin = RelativePoint.Center,
			};
			// In the button's text colour, as the theme gives it: also when highlighted (accent), hovered or pressed.
			icon.Bind(Shape.StrokeProperty, icon.GetObservable(Avalonia.Controls.Documents.TextElement.ForegroundProperty));

			var button = new Button { Content = icon, Padding = new Thickness(8), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
			ToolTip.SetTip(button, description);
			Avalonia.Automation.AutomationProperties.SetName(button, description);
			return button;
		}

		/// <summary>After login: the start page, with the screen of what's new since the last visit over it.</summary>
		private Task StartAsync()
		{
			// The singer while the bands are fetched (the first sync after login), until the start page.
			page.Content = new SplashView(L.T("Getting your songs and setlists…"));
			return RunAsync(async () =>
			{
				await OpenStartPageAsync();
				OnGuestDataMoved();
				if (openSettings)
				{
					ShowSettings(); // Back where it was made anew from (its ✕ goes to the start page).
				}

				if (!skipOnboarding)
				{
					await ShowOnboardingAsync();
				}
			});
		}

		/// <summary>
		/// What was made on this device without an account has moved into the member's account: they're
		/// told so (once, also when it happened before this view was there, e.g. while saving the password).
		/// </summary>
		private void OnGuestDataMoved() => Dispatcher.UIThread.Post(() =>
		{
			if (service.TakeGuestDataMoved() is { } moved)
			{
				ShowNotice(L.T("Your songs and setlists from this device are now in your account ({0}, {1}).",
					L.Plural(moved.Songs, "{0} song", "{0} songs"), L.Plural(moved.Setlists, "{0} setlist", "{0} setlists")));
			}
		});

		// Made anew (e.g. in another language): no screen of what's new.
		private readonly bool skipOnboarding;

		// Made anew from Settings: Settings again after the start page.
		private readonly bool openSettings;

		/// <summary>Whether the settings page is showing (so it can be shown again when the view is made anew).</summary>
		public bool IsShowingSettings => page.Content is SettingsView;

		/// <summary>Whether the lyrics are playing now (so the screens aren't made anew under them).</summary>
		public bool IsPlayingLyrics => IsPlaying;

		/// <summary>
		/// Shows what changed since the member's last visit on this device, and the release notes since
		/// then; the first time, an introduction to the app. Not shown when nothing is new. Continue (or ✕)
		/// goes back to the start page.
		/// </summary>
		private async Task ShowOnboardingAsync()
		{
			var key = SettingKeys.LastVisit(user.UserName);
			DateTime? lastVisit = DateTime.TryParse(App.Settings.Get(key), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var saved) ? saved : null;
			IReadOnlyList<Change>? changes = null;
			if (lastVisit is { } since)
			{
				try
				{
					changes = await service.GetChangesSinceAsync(since);
				}
				catch (Exception ex)
				{
					// Shown anyway, with the release notes; it says the changes couldn't be found out.
					System.Diagnostics.Debug.WriteLine($"Couldn't get the changes since the last visit: {ex.Message}");
				}
			}

			// Bands the member is invited to (not accepted yet): shown first, with Accept.
			var invitations = new List<OnboardingView.Invitation>();
			try
			{
				var groups = await service.GetGroupsAsync();
				var members = await service.GetGroupMembersAsync();
				foreach (var group in groups.Where(g => !g.IsPrivate))
				{
					if (members.TryGetValue(group.Id, out var list) && list.FirstOrDefault(m => m.IsMe) is { Approved: false })
					{
						invitations.Add(new OnboardingView.Invitation(group, list.Where(m => m.Approved && !m.IsMe).Select(m => m.Name).ToList(), list.First(m => m.IsMe).Name));
					}
				}
			}
			catch (Exception ex)
			{
				// Without them (e.g. offline): the bands page still shows them, with Accept and join.
				System.Diagnostics.Debug.WriteLine($"Couldn't get the invitations: {ex.Message}");
			}

			// Shown the first time, and later only when something is new: an invitation, changes, or release notes.
			var anythingNew = lastVisit == null || invitations.Count > 0 || changes is { Count: > 0 } || ReleaseNotes.Since(lastVisit).Count > 0;
			if (anythingNew)
			{
				var view = new OnboardingView(user.DisplayName, lastVisit, changes, invitations, async group =>
				{
					// Joining accepts the invitation; the band becomes the current one (the menu follows).
					await JoinGroupAsync(group, showPage: false);
				});
				view.Continued += GoBack;
				page.Content = view;
			}

			// Seen: next time, what changed from now on (changes made here meanwhile are left out).
			App.Settings.Set(key, DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
			service.ForgetLocalChanges();
		}

		/// <summary>
		/// Opens the start page of the member's current group (after login, and after adding a band).
		/// With <paramref name="showPage"/> false only the drawer follows the group (band, setlist and song);
		/// the page stays as it is (choosing another band in the band list).
		/// </summary>
		private async Task OpenStartPageAsync(bool showPage = true)
		{
			// A band's start page begins a new history: ✕ never leads back into another band's pages.
			history.Clear();
			var start = await StartPage.DetermineAsync(service);
			groupName.Text = start.Group?.Name ?? L.T("Choose a group");
			// The private band's name in italics (it's not a band as such); a band's in bold.
			var isPrivate = start.Group?.IsPrivate == true;
			groupName.FontWeight = isPrivate ? FontWeight.Normal : FontWeight.SemiBold;
			groupName.FontStyle = isPrivate ? FontStyle.Italic : FontStyle.Normal;
			// Another band: the recording so far is kept as the last band's session, and a new one begins for this band.
			var groupChanged = currentGroup is { } before && before.Id != start.Group?.Id;
			currentGroup = start.Group;
			if (groupChanged)
			{
				_ = RestartRecordingAsync();
			}

			LyricsHeader.Current = start.Group?.LyricsHeader;
			_ = ShowPresentMembersAsync();
			currentSetlist = null;
			SetCurrentSong(null, null);
			ShowSetlistName(null);
			setlistToolsButton.IsEnabled = false;
			chooseSetlistButton.IsEnabled = start.Group != null;
			chooseSongButton.IsEnabled = start.Group != null;
			if (chooseSongButton.Tag is Control songbookChevron)
			{
				songbookChevron.IsVisible = start.Group is { IsPrivate: false };
			}

			findSongButton.IsEnabled = start.Group != null;
			playlogButton.IsEnabled = start.Group != null;

			if (!showPage)
			{
				if (start.Setlist is { } setlist)
				{
					SetCurrentSetlist(setlist);
				}

				if (start.Kind == StartPageKind.Lyrics)
				{
					SetCurrentSong(start.Entry!.Song, start.Entry.Id);
				}
				else if (start.Kind == StartPageKind.Song)
				{
					SetCurrentSong(start.Song!, null);
				}
			}
			else switch (start.Kind)
			{
				case StartPageKind.Lyrics:
					ShowLyrics(start.Group!, start.Setlist!, start.Entry!);
					break;
				case StartPageKind.Song:
					// The band's song from outside its setlist (the songbook, a search), with the band's
					// setlist in the right drawer. Opened as the band's, so it isn't sent back to the band.
					if (start.Setlist is { } songSetlist)
					{
						SetCurrentSetlist(songSetlist);
					}

					openingGroupSong = true;
					try
					{
						ShowSongbookLyrics(start.Group!, start.Song!);
					}
					finally
					{
						openingGroupSong = false;
					}

					break;
				case StartPageKind.Setlist:
					// No song yet: the band's setlist is the current one (in the right drawer), and
					// the page says a song is still to be chosen.
					SetCurrentSetlist(start.Setlist!);
					ShowNoSong();
					break;
				case StartPageKind.Setlists:
					ShowNoSong();
					break;
				default:
					// Offline with no copy on this device yet, nothing can be shown: say why.
					ShowMessage(service.Status is { Online: false, LastSynced: null }
						? L.T("You're offline, and this device has no copy of your groups yet. Connect to the server once to sync, then the app works offline too.")
						: L.T("You're not a member of a group yet. Ask a group admin to invite you."));
					break;
			}

			RefreshSetlistDrawer(reload: true);
		}

		/// <summary>The member's bands with their members, to choose the one to work with, and manage it.</summary>
		/// <param name="selectedGroupId">The band to show selected (e.g. the one just managed); else the joined one.</param>
		private async Task ShowGroupsAsync() => await ShowGroupsAsync(null);

		/// <param name="replace">Updates the band page in place (✕ doesn't go back to the old one).</param>
		/// <param name="singleGroup">Only the selected band (e.g. from the Site manager page): no list of bands above it.</param>
		private async Task ShowGroupsAsync(Guid? selectedGroupId, bool replace = false, bool singleGroup = false)
		{
			var groups = await service.GetGroupsAsync();
			var members = await service.GetGroupMembersAsync();
			var single = singleGroup && selectedGroupId != null;
			var view = GroupsPage(groups, members, selectedGroupId, single, embedded: false, id => ShowGroupsAsync(id, replace: true, singleGroup: single && id != null), RunAsync);
			ShowPage(view, replace);
		}

		/// <summary>
		/// The band's members (their rows, roles and inviting) inside <paramref name="host"/>, e.g. a band
		/// on the Site manager page; changes there show in it again (and errors as a notice).
		/// </summary>
		private async Task ShowGroupMembersInlineAsync(Guid groupId, ContentControl host)
		{
			var groups = await service.GetGroupsAsync();
			if (groups.All(group => group.Id != groupId))
			{
				host.Content = new TextBlock { Text = L.T("The group is gone."), Opacity = 0.7 };
				return;
			}

			var members = await service.GetGroupMembersAsync();
			async Task RunInline(Func<Task> action)
			{
				try
				{
					await action();
				}
				catch (Exception ex)
				{
					ShowNotice(L.T("Something went wrong. {0}", ex.Message));
				}
			}

			host.Content = GroupsPage(groups, members, groupId, singleGroup: true, embedded: true, _ => ShowGroupMembersInlineAsync(groupId, host), RunInline);
		}

		/// <summary>The band page (or, <paramref name="embedded"/>, a band's members alone), its changes made through the service.</summary>
		/// <param name="refresh">Shows it again after a change, with that band (none: the band was deleted).</param>
		/// <param name="run">Runs a change (with its progress and errors shown as the place it's in wants).</param>
		private GroupsView GroupsPage(IReadOnlyList<GroupSummary> groups, IReadOnlyDictionary<Guid, IReadOnlyList<GroupMember>> members, Guid? selectedGroupId, bool singleGroup, bool embedded, Func<Guid?, Task> refresh, Func<Func<Task>, Task> run)
		{
			var view = new GroupsView(groups, members, currentGroup?.Id, selectedGroupId, singleGroup, embedded);
			// Choosing a band changes the current one but stays in the band list, now with that band highlighted.
			view.GroupSelected += group => _ = run(async () =>
			{
				await JoinGroupAsync(group, showPage: false);
				await refresh(group.Id);
			});
			view.MemberRoleChangeRequested += (group, member, role) => _ = run(async () =>
			{
				await service.SetMemberRoleAsync(group.Id, member.MemberId, role);
				await refresh(group.Id);
			});
			view.MemberRenameRequested += (group, member, name) => _ = run(async () =>
			{
				await service.RenameMemberAsync(member.MemberId, name);
				await refresh(group.Id);
				_ = ShowPresentMembersAsync();
			});
			// Renamed: the page (and, for the joined band, the menu) show the new name.
			view.GroupRenameRequested += (group, name) => _ = run(async () =>
			{
				await service.RenameGroupAsync(group.Id, name);
				if (group.Id == currentGroup?.Id)
				{
					currentGroup = currentGroup with { Name = name };
					groupName.Text = name;
				}

				await refresh(group.Id);
			});
			view.MemberRemoveRequested += (group, member) => _ = run(async () =>
			{
				await service.RemoveMemberAsync(group.Id, member.MemberId);
				await refresh(group.Id);
			});
			view.GroupDeleteRequested += group => _ = run(async () =>
			{
				await service.DeleteGroupAsync(group.Id);
				if (group.Id == currentGroup?.Id)
				{
					// The joined band is gone: the start page picks another (or offers to add one).
					await OpenStartPageAsync(showPage: false);
				}

				await refresh(null);
			});
			view.InviteRequested = async (group, query) =>
			{
				try
				{
					if (await service.FindMemberAsync(query) is not { } found)
					{
						// Someone without an account can't be in the band yet, but can be asked by
						// email to create one.
						if (!query.Contains('@'))
						{
							return L.T("No member has the username, email or phone \"{0}\". To invite someone who has no account yet, enter their email address.", query);
						}

						await service.InviteByEmailAsync(group.Id, query);
						ShowNotice(L.T("{0} has no account yet: sent them an email invitation", query));
						await refresh(group.Id);
						return null;
					}

					await service.InviteMemberAsync(group.Id, found.Id);
					ShowNotice(L.T("Invited {0} to {1}", found.Name, group.Name));
					await refresh(group.Id);
					return null;
				}
				catch (Exception ex)
				{
					return ex.Message;
				}
			};
			// A new account for someone new, then invited as any member; they're sent how to start (email or SMS).
			view.CreateMemberRequested = async (group, userName, name, email, language) =>
			{
				try
				{
					var created = await service.CreateMemberAsync(group.Id, userName, name, email, language);
					await service.InviteMemberAsync(group.Id, created.Id);
					ShowNotice(L.T("Made an account for {0} and invited them to {1}: they've been sent how to set their password", created.Name, group.Name));
					await refresh(group.Id);
					return null;
				}
				catch (Exception ex)
				{
					return ex.Message;
				}
			};
			// A new band becomes the current one straight away.
			view.GroupCreateRequested += name => _ = run(async () =>
			{
				var group = await service.CreateGroupAsync(name);
				await JoinGroupAsync(group);
			});
			return view;
		}

		/// <param name="replace">The page shown now isn't kept to go back to (e.g. going back to this one).</param>
		/// <param name="selectedSetlistId">The setlist to show; else the current one.</param>
		private void ShowSetlists(GroupSummary group, IReadOnlyList<SetlistSummary> setlists, bool replace = false, Guid? selectedSetlistId = null)
		{
			SetlistsView? view = null;
			view = new SetlistsView(group, setlists, currentSetlist?.Id, setlist => service.GetEntriesAsync(setlist.Id), selectedSetlistId, currentEntryId,
				SongToolActions(group, async () => ShowSetlists(group, await service.GetSetlistsAsync(group.Id), replace: true, selectedSetlistId: view?.SelectedSetlistId)));
			// A song picked in a setlist opens it (and makes that setlist the current one).
			view.SongSelected += (setlist, entry) => SelectSong(group, setlist, entry);
			view.SongsMoved += (setlist, order) => MoveSongs(setlist, order);
			view.SongRemoved += (setlist, entry) => RemoveSong(setlist, entry);
			// "+" on the shown setlist: the ways to add a song (as in the right drawer's tools), for that setlist.
			view.AddSongsRequested += (setlist, button) => AddSongsMenu(() => (group, setlist)).ShowAt(button);
			// Made the current one: the page shows it so, and the drawer and the band follow.
			view.SetlistMadeCurrent += setlist => _ = RunAsync(async () =>
			{
				await PlaySetlistAsync(group, setlist);
				ShowSetlists(group, setlists, replace: true, selectedSetlistId: setlist.Id);
			});
			// Renamed: the page (and, for the current setlist, the drawers) show the new name.
			view.SetlistRenameRequested += (setlist, name) => _ = RunAsync(async () =>
			{
				await service.RenameSetlistAsync(setlist.Id, name);
				if (setlist.Id == currentSetlist?.Id)
				{
					SetCurrentSetlist(setlist with { Name = name });
					RefreshSetlistDrawer(reload: false);
				}

				ShowSetlists(group, await service.GetSetlistsAsync(group.Id), replace: true, selectedSetlistId: setlist.Id);
			});
			view.SetlistDeleteRequested += setlist => _ = RunAsync(async () =>
			{
				await service.DeleteSetlistAsync(setlist.Id);
				if (setlist.Id == currentSetlist?.Id)
				{
					// Nothing is current any more; the start page picks another setlist next time.
					currentSetlist = null;
					ShowSetlistName(null);
					setlistToolsButton.IsEnabled = false;
					SetCurrentSong(null, null);
					playbackEntries = [];
					RefreshSetlistDrawer(reload: true);
				}

				ShowSetlists(group, await service.GetSetlistsAsync(group.Id), replace: true);
			});
			// A new setlist is shown straight away, to add songs to.
			view.SetlistCreateRequested += name => _ = RunAsync(async () =>
			{
				var created = await service.CreateSetlistAsync(group.Id, name);
				ShowSetlists(group, await service.GetSetlistsAsync(group.Id), replace: true, selectedSetlistId: created.Id);
			});
			// Sound files dropped on it: linked to the shown setlist's songs (see LinkDroppedSounds).
			LinkDroppedSounds(
				view,
				async () => view.SelectedSetlistId is { } shownId && setlists.FirstOrDefault(s => s.Id == shownId) is { } shown
					? (await service.GetEntriesAsync(shown.Id)).Select(entry => entry.Song).ToList()
					: [],
				() => setlists.FirstOrDefault(s => s.Id == view.SelectedSetlistId)?.Name ?? "",
				async () =>
				{
					ForgetBackTo<SetlistsView>();
					ShowSetlists(group, await service.GetSetlistsAsync(group.Id), replace: true, selectedSetlistId: view.SelectedSetlistId);
				});
			// A Spotify song's link dropped on a song: added to its media links.
			view.SpotifyLinkDropped += (song, link) => _ = RunAsync(() => AddSongLinkAsync(song, link, async () =>
			{
				ForgetBackTo<SetlistsView>();
				ShowSetlists(group, await service.GetSetlistsAsync(group.Id), replace: true, selectedSetlistId: view.SelectedSetlistId);
			}));
			// A Spotify playlist or album link dropped on it: a new setlist of its songs (see ImportSpotifyAsync).
			view.AddHandler(Avalonia.Input.DragDrop.DragOverEvent, (_, e) =>
			{
				if (MediaLinks.SpotifyCollection(Avalonia.Input.DataTransferExtensions.TryGetText(e.DataTransfer)) != null)
				{
					e.DragEffects = Avalonia.Input.DragDropEffects.Copy;
					e.Handled = true;
				}
			}, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
			view.AddHandler(Avalonia.Input.DragDrop.DropEvent, (_, e) =>
			{
				if (MediaLinks.SpotifyCollection(Avalonia.Input.DataTransferExtensions.TryGetText(e.DataTransfer)) is { } collection)
				{
					e.Handled = true;
					_ = RunAsync(() => ImportSpotifyAsync(group, collection.Kind, collection.Id));
				}
			}, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
			Avalonia.Input.DragDrop.SetAllowDrop(view, true);
			ShowPage(view, replace);
		}

		/// <summary>
		/// The songs of a setlist. It's just shown: it becomes the current one only with
		/// <paramref name="makeCurrent"/> (the band's setlist, the start page's), or when a song in it
		/// is picked. The page stays on this setlist when the current one changes meanwhile.
		/// </summary>
		private async Task ShowSetlistAsync(GroupSummary group, SetlistSummary setlist, bool makeCurrent = false)
		{
			var entries = await EntriesAsync(setlist);
			if (makeCurrent)
			{
				SetCurrentSetlist(setlist);
			}

			// The current setlist's songs may have changed (songs added): the drawer and next song follow.
			var isCurrent = setlist.Id == currentSetlist?.Id;
			if (isCurrent)
			{
				playbackEntries = entries;
			}

			// The current song is highlighted in the current setlist only.
			var view = new SetlistView(setlist, entries, isCurrent ? currentEntryId : null, SongToolActions(group, () => ShowSetlistAsync(group, setlist)));
			view.SongSelected += entry => SelectSong(group, setlist, entry);
			view.SongsMoved += order => MoveSongs(setlist, order);
			view.SongRemoved += entry => RemoveSong(setlist, entry);
			view.AddSongsRequested += () => _ = RunAsync(async () =>
				ShowAddSongs(group, setlist, await service.GetSongbookSongsAsync(group.Id), entries.Select(entry => entry.Song.Id).ToHashSet()));
			view.SpotifyLinkDropped += (song, link) => _ = RunAsync(() => AddSongLinkAsync(song, link, async () =>
			{
				ForgetBackTo<SetlistView>();
				await ShowSetlistAsync(group, setlist);
			}));
			// Sound files dropped on it: linked to its songs (see LinkDroppedSounds).
			LinkDroppedSounds(
				view,
				async () => (await service.GetEntriesAsync(setlist.Id)).Select(entry => entry.Song).ToList(),
				() => setlist.Name,
				async () =>
				{
					ForgetBackTo<SetlistView>();
					await ShowSetlistAsync(group, setlist);
				});
			page.Content = view;
			if (isCurrent)
			{
				RefreshSetlistDrawer(reload: true);
			}
		}

		/// <summary>
		/// What a song's toolbar on a setlist page does, as in the songbook: edit, delete, add to a
		/// setlist; <paramref name="refresh"/> shows the page again after a song is deleted.
		/// </summary>
		private SongsView.SongToolActions SongToolActions(GroupSummary group, Func<Task> refresh) => new(
			song => ShowSongEditor(group, song),
			song => _ = RunAsync(async () =>
			{
				await service.DeleteSongAsync(song.Id);
				if (song.Id == currentSongId)
				{
					SetCurrentSong(null, null);
				}

				// The setlist lost the song too.
				playbackEntries = [];
				RefreshSetlistDrawer(reload: true);
				await refresh();
			}),
			() => service.GetSetlistsAsync(group.Id),
			(song, setlist) => _ = AddSongToSetlistAsync(song, setlist),
			ShowNotice);

		/// <summary>Saves the setlist's songs in their new order (moved on a setlist page); the right drawer follows when it shows that setlist.</summary>
		/// <summary>Takes a song swiped out on a setlist page out of the setlist (the drawer and the next song follow).</summary>
		private void RemoveSong(SetlistSummary setlist, SetlistEntry entry) => _ = RunAsync(async () =>
		{
			await service.RemoveEntryAsync(entry.Id);
			if (setlist.Id == currentSetlist?.Id || setlist.Id == drawerSetlistId)
			{
				RefreshSetlistDrawer(reload: true);
			}

			if (setlist.Id == currentSetlist?.Id)
			{
				await UpdatePlaybackNavigationAsync();
			}
		});

		private void MoveSongs(SetlistSummary setlist, IReadOnlyList<SetlistEntry> order) => _ = RunAsync(async () =>
		{
			await service.MoveSongsAsync(setlist.Id, order.Select(entry => entry.Id).ToList());
			if (setlist.Id == currentSetlist?.Id || setlist.Id == drawerSetlistId)
			{
				RefreshSetlistDrawer(reload: true);
			}
		});

		/// <summary>
		/// The member's own settings on a song's swipe preview (see LyricScrollView.ShowAsPreview); read
		/// from the offline cache, so normally before the preview is first drawn.
		/// </summary>
		private async Task ShowPreviewSettingAsync(LyricScrollView view, Guid songId)
		{
			try
			{
				view.ShowAsPreview(await service.GetMySongSettingAsync(songId));
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't read the member's own song settings: {ex.Message}");
			}
		}

		/// <summary>Opens the right drawer again, showing the setlist's songs afresh (e.g. after Add songs, opened from its tools).</summary>
		/// <param name="showAdded">Songs were just added (at the end): the list is scrolled to them.</param>
		private void ReopenSetlistDrawer(bool showAdded = false)
		{
			if (showAdded)
			{
				drawerShowsEnd = true;
				// Not the current song in the middle as it opens (see PaneOpened): the new songs at the end.
				keepDrawerScroll = !setlistDrawer.IsPaneOpen;
			}

			setlistDrawer.IsPaneOpen = true;
			RefreshSetlistDrawer(reload: true);
		}

		// The next time the right drawer's songs are shown, they're scrolled to the end, where songs just
		// added are (see ReopenSetlistDrawer), instead of to the current song.
		private bool drawerShowsEnd;

		/// <summary>The songbook, to pick songs to add to the setlist; the setlist is shown again after adding.</summary>
		/// <param name="fromDrawer">Opened from the right drawer's tools: once the songs are added, back to the page before, with the drawer open showing them.</param>
		private void ShowAddSongs(GroupSummary group, SetlistSummary setlist, IReadOnlyList<SongDetails> songbook, IReadOnlySet<Guid> songsInSetlist, bool fromDrawer = false)
		{
			var view = new AddSongsView(setlist, songbook, songsInSetlist);
			view.SongsAdded += songs => _ = RunAsync(async () =>
			{
				await service.AddSongsAsync(setlist.Id, songs.Select(song => song.Id).ToArray());
				if (fromDrawer)
				{
					GoBack();
					ReopenSetlistDrawer(showAdded: true);
					_ = UpdatePlaybackNavigationAsync();
					return;
				}

				await ShowSetlistAsync(group, setlist);
			});
			// Closed without adding (its ✕ or Escape) when opened from the drawer: back with the drawer open too.
			if (fromDrawer)
			{
				view.AddHandler(PageLayout.CloseRequestedEvent, (_, _) => Dispatcher.UIThread.Post(() => ReopenSetlistDrawer()));
			}
			view.InternetSearchRequested += typed => ShowInternetSearch(group, songbook, setlist, searchFor: typed);
			page.Content = view;
		}

		private void ShowLyrics(GroupSummary group, SetlistSummary setlist, SetlistEntry entry)
		{
			// A song from a setlist that wasn't the current one (one only being looked at) makes it current.
			var setlistChanged = setlist.Id != currentSetlist?.Id;
			SetCurrentSetlist(setlist);
			SetCurrentSong(entry.Song, entry.Id);
			if (setlistChanged)
			{
				playbackEntries = [];
			}

			// The song still playing, left for another page: its lyrics again, playing on.
			if (ShowPlayingAway(entry.Song.Id))
			{
				RefreshSetlistDrawer(reload: setlistChanged);
				return;
			}

			var view = new LyricScrollView(entry.Song, edited => service.UpdateSongAsync(edited));
			UseMySetting(view, group.Id, entry.Song.Id);
			ShowMidiProblems(view, group.Id);
			ShowLyricsPage(view, group.Id);
			// The song's MIDI tags set the instruments, effects and lights for it.
			SendSongSelectMidi(group.Id, entry.Song.Id, entry.Song.Lyrics);
			RefreshSetlistDrawer(reload: setlistChanged);
		}

		/// <summary>
		/// The songbooks to choose between on the songbook page: the private band's and the joined
		/// band's. None (nothing to choose) when the joined band is the private one.
		/// </summary>
		private async Task<IReadOnlyList<GroupSummary>> SongbookChoicesAsync()
		{
			if (currentGroup is not { IsPrivate: false } joined)
			{
				return [];
			}

			var own = (await service.GetGroupsAsync()).FirstOrDefault(group => group.IsPrivate);
			return own == null ? [] : [own, joined];
		}

		/// <summary>
		/// The setlists used in each session: those its songs were played from, in the order first
		/// played from (a play keeps its setlist). For older plays, which don't, worked out from their
		/// songs: the band's setlists (not its songbook) that cover most of them, best first, each covering
		/// at least two songs not yet covered (or the only song); "Songbook" when none of them does. None
		/// if it can't be read.
		/// </summary>
		private async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>?> SetlistsUsedAsync(Guid groupId, IReadOnlyList<PlaylogSummary> playlogs)
		{
			try
			{
				var setlists = new List<(Guid Id, string Name, HashSet<Guid> Songs)>();
				foreach (var setlist in await service.GetSetlistsAsync(groupId))
				{
					if (setlist.Id == groupId)
					{
						continue; // The songbook: every song's in it.
					}

					var entries = await service.GetEntriesAsync(setlist.Id);
					setlists.Add((setlist.Id, setlist.Name, entries.Select(entry => entry.Song.Id).ToHashSet()));
				}

				var used = new Dictionary<Guid, IReadOnlyList<string>>();
				foreach (var playlog in playlogs)
				{
					// The setlists the plays say they were played from (one deleted since can't be named).
					var names = playlog.Plays
						.Select(play => play.SetlistId)
						.OfType<Guid>()
						.Distinct()
						.Select(id => setlists.FirstOrDefault(setlist => setlist.Id == id).Name)
						.OfType<string>()
						.ToList();

					// The songs of older plays, which don't say: guessed from the setlists they're in.
					var left = playlog.Plays.Where(play => play.SetlistId == null).Select(play => play.SongId).ToHashSet();
					var least = left.Count == 1 ? 1 : 2;
					var candidates = setlists.Where(setlist => !names.Contains(setlist.Name)).ToList();
					while (left.Count > 0 && candidates.Count > 0)
					{
						// The setlist with the most of the songs not yet covered (the smaller one if tied: closer to what was played).
						var best = candidates
							.Select(setlist => (Setlist: setlist, Covered: setlist.Songs.Count(left.Contains)))
							.OrderByDescending(c => c.Covered)
							.ThenBy(c => c.Setlist.Songs.Count)
							.First();
						if (best.Covered < least)
						{
							break;
						}

						names.Add(best.Setlist.Name);
						left.ExceptWith(best.Setlist.Songs);
						candidates.Remove(best.Setlist);
					}

					// Songs played, but in none of the band's setlists (now): played from the songbook.
					if (names.Count == 0 && playlog.Plays.Count > 0)
					{
						names.Add(L.T("Songbook"));
					}

					used[playlog.Id] = names;
				}

				return used;
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't work out the setlists used: {ex.Message}");
				return null;
			}
		}

		/// <summary>
		/// A band's songbook (the joined band's, or the private one), to choose a song. A song that is
		/// in the current setlist opens from there (and becomes the group's current song); any other
		/// song just shows its lyrics.
		/// </summary>
		/// <param name="replace">Takes the current songbook page's place (after a change to it), so ✕ doesn't go back to the old one.</param>
		private async Task ShowSongsAsync(GroupSummary group, bool replace = false)
		{
			var songs = await service.GetSongbookSongsAsync(group.Id);
			var view = new SongsView(group, songs, currentSongId, await SongbookChoicesAsync(), PlayingSongbookId);
			// Importing a SongbookPro backup into it (on a page of its own), and clearing it: then the
			// songbook again, updated, with what happened as a notice.
			view.ImportRequested += () => page.Content = new ImportView(group.Name, async (anchor, options) =>
			{
				var done = await ImportSongbookProAsync(anchor, group, options);
				if (done != null)
				{
					ShowNotice(done);
					// In the import page's place, and instead of the songbook it came from (now out of date).
					ForgetBackTo<SongsView>();
					await ShowSongsAsync(group, replace: true);
				}

				return done;
			});
			view.ClearSongbook = async () =>
			{
				var done = await ClearSongbookAsync(group);
				ShowNotice(done);
				await ShowSongsAsync(group, replace: true);
				return done;
			};
			view.RemoveDuplicates = async () =>
			{
				var done = await RemoveDuplicateSongsAsync(group);
				ShowNotice(done);
				await ShowSongsAsync(group, replace: true);
				return done;
			};
			// Another songbook chosen: shown in this page's place.
			view.SongbookChosen += chosen => _ = RunAsync(() => ShowSongsAsync(chosen, replace: true));
			// A new setlist of the band's with the songs, in order; the songbook stays on the page.
			view.SaveAsSetlistRequested += (name, chosen) => _ = RunAsync(async () =>
			{
				var setlist = await service.CreateSetlistAsync(group.Id, name);
				await service.AddSongsAsync(setlist.Id, chosen.Select(song => song.Id).ToList());
				ShowNotice(L.Plural(chosen.Count, "Saved the setlist {1} ({0} song)", "Saved the setlist {1} ({0} songs)", name));
			});
			view.ShowAsSetlistRequested += shown => _ = RunAsync(async () =>
			{
				await ShowSongbookAsSetlistAsync(group, shown);
				// Again in its place, now with the note on this songbook's button (the search and tags stay).
				await ShowSongsAsync(group, replace: true);
			});
			view.SongSelected += song => _ = RunAsync(async () =>
			{
				if (currentSetlist is { } setlist
				    && (await EntriesAsync(setlist)).FirstOrDefault(entry => entry.Song.Id == song.Id) is { } entry)
				{
					SelectSong(group, setlist, entry);
				}
				else
				{
					ShowSongbookLyrics(group, song);
				}
			});
			view.EmptySongRequested += name => _ = RunAsync(async () =>
				ShowSongbookLyrics(group, await service.CreateSongAsync(group.Id, name, "", TimeSpan.Zero), startEditing: true));
			view.SongImported += (name, lyrics) => _ = RunAsync(async () =>
				ShowSongbookLyrics(group, await service.CreateSongAsync(group.Id, name, lyrics, TimeSpan.Zero)));
			view.InternetSearchRequested += () => _ = RunAsync(async () => ShowInternetSearch(group, await service.GetSongbookSongsAsync(group.Id)));
			view.SongEditRequested += song => ShowSongEditor(group, song);
			view.LoadSetlists = () => service.GetSetlistsAsync(group.Id);
			view.SongAddToSetlistRequested += (song, setlist) => _ = AddSongToSetlistAsync(song, setlist);
			view.SongDeleteRequested += song => _ = RunAsync(async () =>
			{
				await service.DeleteSongAsync(song.Id);
				if (song.Id == currentSongId)
				{
					SetCurrentSong(null, null);
				}

				// The setlist may have lost a song too.
				playbackEntries = [];
				RefreshSetlistDrawer(reload: true);
				await ShowSongsAsync(group, replace: true);
			});
			// Several songs at once (the checked ones, from the setlist tool), as one above.
			view.SongsDeleteRequested += songs => _ = RunAsync(async () =>
			{
				foreach (var song in songs)
				{
					await service.DeleteSongAsync(song.Id);
				}

				if (songs.Any(song => song.Id == currentSongId))
				{
					SetCurrentSong(null, null);
				}

				playbackEntries = [];
				RefreshSetlistDrawer(reload: true);
				ShowNotice(L.Plural(songs.Count, "Deleted {0} song", "Deleted {0} songs"));
				await ShowSongsAsync(group, replace: true);
			});
			view.SpotifyLinkDropped += (song, link) => _ = RunAsync(() => AddSongLinkAsync(song, link, async () =>
			{
				ForgetBackTo<SongsView>();
				await ShowSongsAsync(group, replace: true);
			}));
			// Sound files dropped on it: linked to its songs (see LinkDroppedSounds).
			LinkDroppedSounds(
				view,
				async () => await service.GetSongbookSongsAsync(group.Id),
				() => group.Name,
				async () =>
				{
					ForgetBackTo<SongsView>();
					await ShowSongsAsync(group, replace: true);
				});
			ShowPage(view, replace);
		}

		/// <summary>
		/// Adds a song from the songbook to the end of a setlist. The songbook stays up; a notice says
		/// how it went.
		/// </summary>
		private async Task AddSongToSetlistAsync(SongDetails song, SetlistSummary setlist)
		{
			try
			{
				await service.AddSongsAsync(setlist.Id, [song.Id]);
			}
			catch (Exception ex)
			{
				ShowNotice(L.T("Couldn't add \"{0}\" to {1}. {2}", song.Name, setlist.Name, ex.Message));
				return;
			}

			if (setlist.Id == currentSetlist?.Id)
			{
				// The current setlist is longer now: the drawer and the next/previous song follow.
				playbackEntries = [];
				RefreshSetlistDrawer(reload: true);
			}

			ShowNotice(L.T("Added \"{0}\" to {1}.", song.Name, setlist.Name));
		}

		/// <summary>A song was edited: its name, key, tempo and beat show in the menu and the setlists too.</summary>
		private void SongEdited(SongDetails saved)
		{
			if (saved.Id == currentSongId)
			{
				SetCurrentSong(saved, currentEntryId);
			}

			playbackEntries = [];
			RefreshSetlistDrawer(reload: true);
		}

		/// <summary>Edits a song's name, key, tempo, beat and lyrics; back to the songbook afterwards.</summary>
		private void ShowSongEditor(GroupSummary group, SongDetails song)
		{
			// The same editor as the pencil on a song's lyrics.
			var view = new LyricScrollView(song, edited => service.UpdateSongAsync(edited), startEditing: true) { EditorOnly = true };
			UseMySetting(view, group.Id, song.Id);
			ShowMidiProblems(view, group.Id);
			// Back to the songbook it was opened from (nothing changed), which ✕ then leaves as usual.
			view.EditCancelled += GoBack;
			view.SettingsRequested += ShowCapoSettings;
			view.SongSaved += saved => _ = RunAsync(async () =>
			{
				SongEdited(saved);
				// The songbook again, updated, in the old one's place: neither the editor nor the old
				// songbook is left to go back to.
				ForgetBackTo<SongsView>();
				await ShowSongsAsync(group, replace: true);
			});
			page.Content = view;
		}

		private void OpenInternetSearch()
		{
			if (currentGroup is { } group)
			{
				KeepPlayingDuringFindOnline();
				OpenFromDrawer();
				_ = RunAsync(async () => ShowInternetSearch(group, await service.GetSongbookSongsAsync(group.Id)));
			}
		}

		/// <summary>
		/// Before Find online opens over the lyrics of a song playing: its play goes on meanwhile (its clock,
		/// its sound file, the recording and the band's play), and the lyrics go on from where the song is
		/// when they show again; it stops when another page than those lyrics is gone to (see playingAway).
		/// </summary>
		private void KeepPlayingDuringFindOnline()
		{
			// Playing, or only its sound file playing (e.g. from the song's editor, where the lyrics don't scroll).
			if (page.Content is LyricScrollView lyrics && (lyrics.IsAutoScrolling || lyrics.IsSoundPlaying))
			{
				lyrics.KeepPlaying = true;
				playingAway = lyrics;
			}
		}

		/// <summary>Searches for a song online; one that's added goes into the songbook and its lyrics are shown.</summary>
		/// <param name="addToSetlist">
		/// When searching from a setlist's "Add songs": the song found also goes at the end of this
		/// setlist, which is shown afterwards. Otherwise the new song's lyrics are shown.
		/// </param>
		/// <param name="fromDrawer">
		/// Opened from the right drawer's tools: when a song has been added to the setlist, or the search is
		/// closed without adding (its ✕ or Escape), back to the page before with the drawer open.
		/// </param>
		private void ShowInternetSearch(GroupSummary group, IReadOnlyList<SongDetails> songbook, SetlistSummary? addToSetlist = null, bool fromDrawer = false, string? searchFor = null)
		{
			var names = songbook.Select(song => song.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
			var addText = addToSetlist == null ? L.T("Add to songbook") : L.T("Add to {0}", addToSetlist.Name);
			var view = new InternetSongView(query => service.SearchInternetAsync(query), names, addText,
				query => service.SearchUltimateGuitarAsync(query),
				link => service.GetUltimateGuitarTabAsync(link),
				query => service.SearchLyricsComAsync(query),
				link => service.GetLyricsComLyricsAsync(link));
			view.AddRequested += found => _ = RunAsync(async () =>
			{
				var song = await service.CreateSongAsync(group.Id, found.Title, found.Lyrics, found.Duration);
				// The artist, and the key: the first chord's in its lyrics (else the one it came with), as the
				// original key and the playing key alike.
				var artist = found.Artist.Trim();
				var key = (ChordPro.FirstChordKey(found.Lyrics) ?? found.Key).Trim();
				if (artist.Length > 0 || key.Length > 0)
				{
					song = await service.UpdateSongAsync(song with
					{
						Artist = artist.Length > 0 ? artist : song.Artist,
						PlayingKey = key.Length > 0 ? key : song.PlayingKey,
						OriginalKey = key.Length > 0 ? key : song.OriginalKey,
					});
				}

				if (addToSetlist == null)
				{
					ShowSongbookLyrics(group, song);
					return;
				}

				if (fromDrawer)
				{
					await service.AddSongsAsync(addToSetlist.Id, [song.Id]);
					GoBack();
					ReopenSetlistDrawer(showAdded: true);
					_ = UpdatePlaybackNavigationAsync();
					return;
				}

				await AddToSetlistAndShowAsync(group, addToSetlist, song);
			});
			if (fromDrawer)
			{
				view.AddHandler(PageLayout.CloseRequestedEvent, (_, _) => Dispatcher.UIThread.Post(() => ReopenSetlistDrawer()));
			}

			page.Content = view;
			// Searched straight away for what was typed where it was opened (e.g. Add songs' search box).
			if (!string.IsNullOrWhiteSpace(searchFor))
			{
				view.SearchFor(searchFor);
			}
		}

		/// <summary>The lyrics of a song that isn't in the current setlist; back goes to the songbook.</summary>
		/// <param name="startEditing">Opens the editor straight away (for a new empty song).</param>
		private void ShowSongbookLyrics(GroupSummary group, SongDetails song, bool startEditing = false)
		{
			// With band sync, it's the band's current song (from outside its setlist), as a setlist's song is
			// when opened: told first, so it goes out before the lyrics are laid out here.
			if (!startEditing)
			{
				_ = SaveOutsideSongSelectionAsync(group, song.Id);
			}

			SetCurrentSong(song, null);

			// The song still playing, left for another page: its lyrics again, playing on.
			if (!startEditing && ShowPlayingAway(song.Id))
			{
				return;
			}

			var view = new LyricScrollView(song, edited => service.UpdateSongAsync(edited), startEditing);
			UseMySetting(view, group.Id, song.Id);
			ShowMidiProblems(view, group.Id);
			ShowLyricsPage(view, group.Id);
			if (!startEditing)
			{
				SendSongSelectMidi(group.Id, song.Id, song.Lyrics);
			}
			RefreshSetlistDrawer();
		}

		/// <summary>Gives the lyrics view the band's MIDI expressions, so its editor points out what in the MIDI tags can't be sent.</summary>
		private async void ShowMidiProblems(LyricScrollView view, Guid groupId)
		{
			// The tags used in the band's songbook, offered while the song's tags are typed.
			view.LoadUsedTags = async () => SongTags.AllOf(await service.GetSongbookSongsAsync(groupId));
			try
			{
				var group = (await service.GetGroupsAsync()).FirstOrDefault(g => g.Id == groupId);
				view.MidiExpressions = MidiSettings.Expressions(group?.MidiExpressions);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't read the band's MIDI expressions: {ex.Message}");
			}
		}

		// MIDI goes out in the order it's asked for (e.g. a song's stop before the next song's select),
		// though the band's MIDI settings are read before each send.
		private Task midiSends = Task.CompletedTask;

		/// <summary>
		/// A song is selected: sends the band's commands for that, then the MIDI tags at the start of
		/// the song's lyrics, then the sound the member chose for it on their keyboard (see MidiSoundsView).
		/// </summary>
		private void SendSongSelectMidi(Guid groupId, Guid songId, string lyrics)
			=> SendMidi(groupId, (expressions, commands) => Midi.Parse(commands.Select, expressions).Concat(Midi.SongStart(lyrics, expressions)).ToList(), soundOf: songId);

		/// <summary>
		/// Queues MIDI to send: <paramref name="build"/> makes it from the band's MIDI expressions and
		/// commands as they are now (read from the band, so a change shows at once).
		/// </summary>
		/// <param name="soundOf">A song whose sound (the member's own choice for it) goes last.</param>
		private void SendMidi(Guid groupId, Func<IReadOnlyList<MidiExpression>, MidiSongCommands, IReadOnlyList<byte[]>> build, Guid? soundOf = null)
		{
			if (MidiModule.Output != null)
			{
				midiSends = SendMidiAfterAsync(midiSends, groupId, build, soundOf);
			}
		}

		private async Task SendMidiAfterAsync(Task before, Guid groupId, Func<IReadOnlyList<MidiExpression>, MidiSongCommands, IReadOnlyList<byte[]>> build, Guid? soundOf)
		{
			await before;
			IReadOnlyList<MidiExpression> expressions = [];
			var commands = MidiSongCommands.None;
			try
			{
				var group = (await service.GetGroupsAsync()).FirstOrDefault(g => g.Id == groupId);
				expressions = MidiSettings.Expressions(group?.MidiExpressions);
				commands = MidiSettings.Commands(group?.MidiCommands);
			}
			catch (Exception ex)
			{
				// Without the band's settings, a song's plain commands are still sent.
				System.Diagnostics.Debug.WriteLine($"Couldn't read the band's MIDI settings: {ex.Message}");
			}

			// The member's own sound for the song (kept in their settings for it), after the band's MIDI.
			IReadOnlyList<byte[]> sound = [];
			if (soundOf is { } songId)
			{
				try
				{
					sound = MidiSound.Parse((await service.GetMySongSettingAsync(songId)).MidiSound)?.Messages() ?? [];
				}
				catch (Exception ex)
				{
					System.Diagnostics.Debug.WriteLine($"Couldn't read the song's sound: {ex.Message}");
				}
			}

			try
			{
				if (build(expressions, commands).Concat(sound).ToList() is { Count: > 0 } messages)
				{
					MidiModule.Output?.Send(messages);
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't send MIDI: {ex.Message}");
			}
		}

		/// <param name="groupId">The band the song is shown from (its MIDI commands are sent when it starts and stops).</param>
		/// <summary>Shows the lyrics of the song when they're playing on while another page was shown; false when they aren't.</summary>
		private bool ShowPlayingAway(Guid songId)
		{
			if (playingAway is not { IsAutoScrolling: true } away || away.SongId != songId || ReferenceEquals(page.Content, away))
			{
				return false;
			}

			page.Content = away;
			_ = UpdatePlaybackNavigationAsync();
			return true;
		}

		private void ShowLyricsPage(LyricScrollView view, Guid groupId)
		{
			// No lyrics yet: the globe finds them online, and the ones picked go into its editor.
			view.FindOnlineRequested += () => _ = RunAsync(() => FindLyricsOnlineAsync(view, groupId));
			// From the transpose dialog (capo or transpose is chosen there); its ✕ comes back to the song.
			view.SettingsRequested += ShowCapoSettings;
			// A tap on the lyrics shows the toolbars when they're hidden; it hides them only while the
			// lyrics scroll by themselves (when stopped, they stay, as a tap is then likely a mistake).
			view.FocusModeToggled += () =>
			{
				if (focusMode)
				{
					SetFocusMode(false);
				}
				else if (view.IsAutoScrolling)
				{
					SetFocusMode(true);
				}
			};
			view.SetFocusMode(focusMode);
			// A line clicked to go there: with band sync, the band goes there too (those following the place in the song).
			view.PlayPositionChosen += () =>
			{
				if (page.Content == view)
				{
					_ = SendPlaybackPositionAsync();
				}
			};
			// The song's media file playing or stopping starts or stops the scrolling too, as play/pause
			// does (band sync, the playlog and the band's MIDI included).
			// The media player on or off (or another sound picked): the toolbar shows its progress or not.
			view.MediaChanged += () =>
			{
				if (page.Content == view)
				{
					playbackBar.SetMediaOn(view.ActiveSound != null);
				}
			};
			playbackBar.SetMediaOn(view.ActiveSound != null);
			view.MediaPlayingChanged += playing =>
			{
				if (page.Content == view && !view.IsEditing && playing != view.IsAutoScrolling)
				{
					PlayPause(goOnAtEnd: false);
				}
			};
			view.SongSaved += saved =>
			{
				SongEdited(saved);
				// The next song's name in the toolbar may be the one just renamed.
				_ = UpdatePlaybackNavigationAsync();
				// Saved while the song plays on (e.g. lyrics found online): the band gets the new lyrics and
				// goes on in step by the song's time; where this member is is sent too, once the lyrics have
				// gone on here and again a little later, to set any member that's off right.
				if (view.IsAutoScrolling)
				{
					foreach (var delay in new[] { 2, 6 })
					{
						DispatcherTimer.RunOnce(() =>
						{
							if (page.Content == view && view.IsAutoScrolling)
							{
								_ = SendPlaybackPositionAsync();
							}
						}, TimeSpan.FromSeconds(delay));
					}
				}
			};
			// Playing turns focus mode on, stopping (pause, or editing) turns it off.
			// A page that's been replaced (e.g. by the next song) no longer counts.
			view.AutoScrollChanged += () =>
			{
				var started = view.IsAutoScrolling;
				// This song starts (pressed here or followed with band sync) while another plays on behind: that one
				// ends first (its MIDI stop before this one's start), as with its stop; one song plays at a time.
				if (started && playingAway is { } earlier && !ReferenceEquals(earlier, view))
				{
					playingAway = null;
					earlier.StopPlayingAway();
				}

				// The band's MIDI commands for starting and stopping a song; also when it stops by being left.
				SendMidi(groupId, (expressions, commands) => Midi.Parse(started ? commands.Start : commands.Stop, expressions));

				// A song of the band plays here, this member's own or followed with band sync: this device's
				// recording is the session's (see PlayRecorder).
				if (started && PlaybackSettings.RecordPlays)
				{
					Recorder.SongPlaying(groupId, view.SongId);
				}

				// Stopped (also by leaving the page): the time played goes into the playlog.
				if (!view.IsAutoScrolling && timedPlay is { } timed && timed.View == view)
				{
					timedPlay = null;
					_ = AddPlayTimeAsync(timed.Play, DateTime.Now - timed.Started);
					_ = Recorder.StopAsync();
				}
				else if (!started)
				{
					// A followed song stopped: the recording is kept with the session as it is now.
					_ = playRecorder?.SongStoppedAsync();
				}

				if (page.Content == view)
				{
					playbackBar.SetPlaying(view.IsAutoScrolling);
					playbackBar.SetNextAllowed(!view.IsAutoScrolling);
					// Playing goes to focus mode, but not with the media player on: its progress, speed
					// and pitch stay in reach on the playback toolbar.
					SetFocusMode(view.IsAutoScrolling && view.ActiveSound == null);

					// The band changed song while this was playing: follow now that it has stopped.
					if (!view.IsAutoScrolling && pendingFollow is { } follow)
					{
						pendingFollow = null;
						var catchUp = pendingCatchUp;
						pendingCatchUp = false;
						_ = FollowGroupAsync(follow, catchUp);
					}
				}
			};
			playbackBar.SetPlaying(false);
			playbackBar.SetNextAllowed(true);
			page.Content = view;
			_ = UpdatePlaybackNavigationAsync();
		}

		/// <summary>
		/// Loads the current setlist's songs, to show the next song's name in the playback toolbar
		/// where there's one after the current song. A song shown from the songbook (not from a
		/// setlist) has none.
		/// </summary>
		private async Task UpdatePlaybackNavigationAsync()
		{
			var setlist = currentSetlist;
			var entryId = currentEntryId;
			if (setlist == null || entryId == null)
			{
				playbackEntries = [];
				playbackBar.SetNextSong(null);
				return;
			}

			try
			{
				var entries = playbackEntries.Count > 0 && playbackEntries[0].SetlistId == setlist.Id
					? playbackEntries
					: await EntriesAsync(setlist);
				if (currentEntryId != entryId)
				{
					return; // Another song was chosen meanwhile.
				}

				playbackEntries = entries;
				var index = IndexOfEntry(entries, entryId.Value);
				var nextSong = index >= 0 && index < entries.Count - 1 ? entries[index + 1].Song : null;
				var isLast = index >= 0 && index == entries.Count - 1;
				playbackBar.SetNextSong(nextSong, lastInSetlist: isLast);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't load the setlist for the next song: {ex.Message}");
				playbackBar.SetNextSong(null);
			}
		}

		private static int IndexOfEntry(IReadOnlyList<SetlistEntry> entries, Guid entryId)
		{
			for (var i = 0; i < entries.Count; i++)
			{
				if (entries[i].Id == entryId)
				{
					return i;
				}
			}

			return -1;
		}

		/// <summary>Shows the next song in the current setlist.</summary>
		private void NextSong() => StepSong(1);

		// The buttons that open the drawers (the menu at the left, the setlist at the right).
		private (Button Menu, Button Setlist) drawerButtons;

		/// <summary>The width of the columns at the left and right edges where a swipe opens a drawer: the drawer buttons' (40) and their margin.</summary>
		private const double SwipeEdge = 44;

		/// <summary>How far sideways a swipe goes before it counts (and more sideways than up or down).</summary>
		private const double SwipeDistance = 60;

		/// <summary>How far a press moves before it's locked to scrolling (more up or down) or to swiping (more sideways), until it's released.</summary>
		private const double SwipeLockDistance = 5;

		/// <summary>
		/// From an edge, how much more up or down than sideways a press may start and still be a swipe
		/// that opens a drawer (1.7: up to about 60° from level, where elsewhere it's 45°).
		/// </summary>
		private const double EdgeSwipeSlant = 1.7;

		/// <summary>How fast (px/ms) a swipe let go short of the way still goes on to the other song.</summary>
		private const double SwipeFlingSpeed = 0.4;

		/// <summary>How long (ms) a song takes to slide the rest of the way in or away (or back).</summary>
		private const double SlideDuration = 200;

		/// <summary>A swipe going on: its pointer, where it started (in the drawer buttons' row), from which edge (-1 left, 1 right, 0 neither), whether it's locked sideways, and how far and fast it went.</summary>
		private sealed class SwipeState(Avalonia.Input.IPointer pointer, Point start, int edge, ulong time, int close = 0)
		{
			public Avalonia.Input.IPointer Pointer { get; } = pointer;
			public Point Start { get; } = start;
			public int Edge { get; } = edge;
			// An open drawer this swipe may close: -1 the menu (by a swipe to the left), 1 the setlist (to the right), 0 none.
			public int Close { get; } = close;
			// A drawer this swipe opened or closed already, still held: -1 the menu, 1 the setlist, 0 none. Back
			// the other way far enough, it closes (or opens) it again, as often as the finger goes to and fro.
			public int Toggle { get; init; }
			// The setlist's tools this swipe opened or closed, still held: back the other way far enough,
			// they close (or open) again.
			public bool ToolboxToggle { get; init; }
			// Whether it started on the open drawer itself (not on the page beside it): only then it opens
			// or closes the setlist's tools.
			public bool OnDrawer { get; init; }
			public bool Sideways { get; set; }
			public double Dx { get; set; }
			public ulong Time { get; set; } = time;
			public double Speed { get; set; }
		}

		private SwipeState? swipe;

		// The pointer of a swipe that opened a drawer from the edge (or swipes on an open one), and that drawer, until it's let go.
		private (Avalonia.Input.IPointer Pointer, SplitView Drawer)? drawerSwipe;

		/// <summary>
		/// A drawer opened by a swipe from the edge, or swiped in while open, stays open when the swipe
		/// is let go. The release may be outside the drawer (on the page), and a drawer that slides over
		/// the page closes on a release beside it, as for a tap there.
		/// </summary>
		private void KeepSwipedDrawerOpen(SplitView drawer, Avalonia.Interactivity.CancelRoutedEventArgs e)
		{
			if (drawerSwipe is var (_, swiped) && swiped == drawer)
			{
				e.Cancel = true;
			}
		}

		// The page in a frame (opaque and shadowed while it slides away) in a clipped grid, with the
		// song sliding in over it or lying under it (see StartSlide).
		private readonly Border pageFrame = new();
		// Transparent, so a press in the side margins of a page (where its drawer swipes start) counts too.
		private readonly Grid pageHost = new() { ClipToBounds = true, Background = Brushes.Transparent };
		private Control? slidePreview;
		private int slideStep;
		private IDisposable? pageFrameBackground;
		private DispatcherTimer? slideTimer;

		private static readonly BoxShadows SlideShadow = BoxShadows.Parse("0 0 18 0 #70000000");

		/// <summary>A press on the page: perhaps a swipe (from an edge on any page, for a drawer; elsewhere on the lyrics, not while editing, for another song).</summary>
		// The press that switched drawers (see OnDrawerSwitchPressed): not a swipe, and its release is swallowed.
		private Avalonia.Input.IPointer? drawerSwitch;

		/// <summary>
		/// A press on one drawer's button while the other drawer slides over the page (open, not pinned): the
		/// open one closes and the pressed one opens, as its button does, all in this press.
		/// </summary>
		private void OnDrawerSwitchPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
		{
			drawerSwitch = null;
			if (e.Pointer.Type == Avalonia.Input.PointerType.Mouse && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
			{
				return;
			}

			// In focus mode the drawer buttons are hidden, so a press there isn't one on them.
			if (focusMode)
			{
				return;
			}

			var (menuButton, setlistButton) = drawerButtons;
			foreach (var (open, button) in new[] { (menuDrawer, setlistButton), (setlistDrawer, menuButton) })
			{
				if (!open.IsPaneOpen || IsPinned(open) || !button.IsEffectivelyVisible)
				{
					continue;
				}

				// By where it was pressed: the open drawer covers the button (it would get the press).
				var at = e.GetPosition(button);
				if (at.X < 0 || at.Y < 0 || at.X > button.Bounds.Width || at.Y > button.Bounds.Height)
				{
					continue;
				}

				e.Handled = true;
				drawerSwitch = e.Pointer;
				open.IsPaneOpen = false;
				button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
				return;
			}
		}

		private void OnSwipePressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
		{
			// The press that switched drawers isn't a swipe.
			if (drawerSwitch == e.Pointer)
			{
				return;
			}

			swipe = null;
			drawerSwipe = null;
			if (slideTimer == null)
			{
				EndSlide();
			}

			if (e.Pointer.Type == Avalonia.Input.PointerType.Mouse && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
			{
				return;
			}

			var start = e.GetPosition(topRow);
			// The drawers are swiped with a finger, a pen or a mouse, and on a touchpad with two fingers (see
			// OnSwipeWheel), not one: a drag with one finger there reaches the app as a mouse's, but the
			// host can tell (see App.IsTouchpadInput).
			var byTouchpad = e.Pointer.Type == Avalonia.Input.PointerType.Mouse && App.IsTouchpadInput?.Invoke() == true;

			// From the edge of a closed drawer while the other one slides over the page: a swipe in opens
			// it, and the open one closes at once (as a press on its button does, see OnDrawerSwitchPressed).
			if (!byTouchpad && SwitchEdge(start) is var switchEdge and not 0)
			{
				swipe = new SwipeState(e.Pointer, start, switchEdge, e.Timestamp);
				return;
			}

			// An open drawer: a swipe towards its side closes it, from the drawer itself, or from anywhere
			// while it slides over the page.
			if (!byTouchpad && ClosableBy(e, menuDrawer))
			{
				swipe = new SwipeState(e.Pointer, start, 0, e.Timestamp, close: -1);
				return;
			}

			// Removing songs: a swipe on the drawer takes a song out, it doesn't close the drawer or open its tools.
			if (drawerMode is DrawerMode.Remove or DrawerMode.MoveAndRemove && OnPane(e, setlistDrawer))
			{
				return;
			}

			if (!byTouchpad && ClosableBy(e, setlistDrawer))
			{
				swipe = new SwipeState(e.Pointer, start, 0, e.Timestamp, close: 1) { OnDrawer = OnPane(e, setlistDrawer) };
				return;
			}

			if (menuDrawer.IsPaneOpen && !IsPinned(menuDrawer) || setlistDrawer.IsPaneOpen && !IsPinned(setlistDrawer))
			{
				return;
			}

			var width = topRow.Bounds.Width;
			// Only on the page itself (not a pinned drawer beside it).
			if (start.X < -topRow.Margin.Left || start.X > width + topRow.Margin.Right || e.GetPosition(page) is var onPage && (onPage.Y < 0 || onPage.Y > page.Bounds.Height + page.Margin.Bottom))
			{
				return;
			}

			// From the edges, the drawers (on every page); elsewhere another song (only on the lyrics page).
			var edge = byTouchpad ? 0 : start.X <= SwipeEdge - topRow.Margin.Left ? -1 : start.X >= width - (SwipeEdge - topRow.Margin.Right) ? 1 : 0;
			if (edge == 0 && page.Content is not LyricScrollView { IsEditing: false })
			{
				return;
			}

			swipe = new SwipeState(e.Pointer, start, edge, e.Timestamp);
		}

		/// <summary>
		/// The edge (-1 left, 1 right) of a closed drawer the press is at while the other drawer slides over
		/// the page (open, not pinned), so a swipe from there switches drawers; 0 when it isn't so.
		/// </summary>
		private int SwitchEdge(Point start)
		{
			var width = topRow.Bounds.Width;
			var edge = start.X <= SwipeEdge - topRow.Margin.Left ? -1 : start.X >= width - (SwipeEdge - topRow.Margin.Right) ? 1 : 0;
			if (edge == 0)
			{
				return 0;
			}

			var (drawer, other) = edge < 0 ? (menuDrawer, setlistDrawer) : (setlistDrawer, menuDrawer);
			return !drawer.IsPaneOpen && other.IsPaneOpen && !IsPinned(other) ? edge : 0;
		}

		/// <summary>The drawer on the other side of <paramref name="edge"/> (-1 left, 1 right) closes, if it slides over the page: the one at this edge opens.</summary>
		private void CloseOtherDrawer(int edge)
		{
			var other = edge < 0 ? setlistDrawer : menuDrawer;
			if (other.IsPaneOpen && !IsPinned(other))
			{
				other.IsPaneOpen = false;
			}
		}

		/// <summary>Whether a press may swipe the drawer closed: it's open (and showing), and the press is on it or it slides over the page.</summary>
		private static bool ClosableBy(Avalonia.Input.PointerEventArgs e, SplitView drawer)
		{
			if (!drawer.IsPaneOpen || drawer.Pane is not Control { IsEffectivelyVisible: true } pane)
			{
				return false;
			}

			return !IsPinned(drawer) || OnPane(e, drawer);
		}

		/// <summary>Whether the pointer is on the drawer's pane (its content), not beside it.</summary>
		private static bool OnPane(Avalonia.Input.PointerEventArgs e, SplitView drawer)
		{
			if (drawer.Pane is not Control pane)
			{
				return false;
			}

			var at = e.GetPosition(pane);
			return at.X >= 0 && at.Y >= 0 && at.X <= pane.Bounds.Width && at.Y <= pane.Bounds.Height;
		}

		/// <summary>
		/// A press moving on the lyrics page. Its first few pixels lock it, until it's released: more up or
		/// down, it only scrolls the lyrics; more sideways, it only swipes (the lyrics don't scroll). A
		/// swipe from the left edge to the right opens the menu drawer, from the right edge to the left the
		/// setlist drawer (once it's gone far enough); anywhere else, the next song slides in over this one
		/// (to the left) or this one slides away from the one before (to the right), following the finger
		/// (not while the lyrics scroll by themselves).
		/// </summary>
		private void OnSwipeMoved(object? sender, Avalonia.Input.PointerEventArgs e)
		{
			if (swipe is not { } current || current.Pointer != e.Pointer)
			{
				return;
			}

			// A mouse moving without its button: the release was missed (e.g. let go outside the window),
			// so the swipe is over.
			if (e.Pointer.Type == Avalonia.Input.PointerType.Mouse && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
			{
				drawerSwipe = null;
				EndSwipe(e.Pointer);
				return;
			}

			var now = e.GetPosition(topRow);
			var dx = now.X - current.Start.X;
			var dy = now.Y - current.Start.Y;
			if (!current.Sideways)
			{
				if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < SwipeLockDistance)
				{
					return;
				}

				// From an edge a swipe often starts on a slant (a thumb sweeping in), and up and down
				// is rarely meant there: it counts as a swipe unless it's clearly more up or down.
				var slant = current.Edge != 0 ? EdgeSwipeSlant : 1;
				if (Math.Abs(dy) >= Math.Abs(dx) * slant)
				{
					swipe = null; // A scroll, until released.
					return;
				}

				// A swipe, until released: the lyrics no longer get the moves (so they don't scroll).
				current.Sideways = true;
				e.Pointer.Capture(this);
				// A swipe on an open drawer only closes it by going out (towards its side): its release
				// beside a drawer that slides over the page would close it too (see KeepSwipedDrawerOpen).
				if (current.Close != 0)
				{
					drawerSwipe = (current.Pointer, current.Close < 0 ? menuDrawer : setlistDrawer);
				}
			}

			e.Handled = true;
			if (e.Timestamp > current.Time)
			{
				current.Speed = (dx - current.Dx) / (e.Timestamp - current.Time);
				current.Time = e.Timestamp;
			}

			current.Dx = dx;
			if (current.Toggle != 0)
			{
				// The drawer this swipe opened or closed: back the other way, it closes or opens again.
				var drawer = current.Toggle < 0 ? menuDrawer : setlistDrawer;
				// Further the way it went (in while it's open, out while it's closed): the way back counts from here.
				if (dx != 0 && Math.Sign(dx) == (drawer.IsPaneOpen ? -current.Toggle : current.Toggle))
				{
					KeepToggling(current, now, e.Timestamp);
					return;
				}

				if (Math.Abs(dx) < SwipeDistance)
				{
					return;
				}

				if (drawer.IsPaneOpen && Math.Sign(dx) == current.Toggle)
				{
					// (No longer kept open for this swipe, see KeepSwipedDrawerOpen.)
					drawerSwipe = null;
					drawer.IsPaneOpen = false;
					KeepToggling(current, now, e.Timestamp);
				}
				else if (!drawer.IsPaneOpen && Math.Sign(dx) == -current.Toggle)
				{
					Swiped(current.Toggle, dx);
					drawerSwipe = (current.Pointer, drawer);
					KeepToggling(current, now, e.Timestamp);
				}

				return;
			}

			if (current.ToolboxToggle)
			{
				// Further the way it went (in while they're open, out while they're closed): the way back counts from here.
				if (dx != 0 && Math.Sign(dx) == (setlistToolboxOpen ? -1 : 1))
				{
					KeepTogglingToolbox(current, now, e.Timestamp);
				}
				else if (Math.Abs(dx) >= SwipeDistance)
				{
					ShowSetlistToolbox(!setlistToolboxOpen);
					KeepTogglingToolbox(current, now, e.Timestamp);
				}

				return;
			}

			if (current.Close != 0)
			{
				if (Math.Abs(dx) < SwipeDistance)
				{
					return;
				}

				// On the setlist drawer, in (to the left) its tools slide in over it; out while they show,
				// only they close (the drawer stays). Beside it, out closes both.
				if (current.Close > 0 && current.OnDrawer && dx < 0 != setlistToolboxOpen)
				{
					var open = !setlistToolboxOpen;
					ShowSetlistToolbox(open);
					if (setlistToolboxOpen == open)
					{
						KeepTogglingToolbox(current, now, e.Timestamp);
					}

					return;
				}

				// Far enough towards the drawer's side: it closes (and opens again if the swipe comes back).
				if (Math.Sign(dx) == current.Close)
				{
					drawerSwipe = null; // No longer kept open for this swipe.
					(current.Close < 0 ? menuDrawer : setlistDrawer).IsPaneOpen = false;
					KeepToggling(current, now, e.Timestamp, current.Close);
				}

				return;
			}

			if (current.Edge != 0)
			{
				if (Math.Abs(dx) >= SwipeDistance && Math.Sign(dx) == -current.Edge)
				{
					CloseOtherDrawer(current.Edge);
					Swiped(current.Edge, dx);
					// The drawer is opened while the finger is still down; see OnSwipeReleased. Swiped back
					// before it's let go, it closes again (see KeepToggling).
					drawerSwipe = (current.Pointer, current.Edge < 0 ? menuDrawer : setlistDrawer);
					KeepToggling(current, now, e.Timestamp, current.Edge);
				}

				return;
			}

			if (slideTimer != null)
			{
				return;
			}

			var step = dx < 0 ? 1 : -1;
			if (dx != 0 && StartSlide(step))
			{
				SetSlide(dx);
			}
			else
			{
				EndSlide(); // No song that way (or back where it started).
			}
		}

		/// <summary>The swipe of this pointer is over (let go): forgotten, and the pointer no longer held for it.</summary>
		private void EndSwipe(Avalonia.Input.IPointer pointer)
		{
			if (swipe?.Pointer == pointer)
			{
				swipe = null;
			}

			if (pointer.Captured == this)
			{
				pointer.Capture(null);
			}
		}

		/// <summary>
		/// A swipe that opened or closed a drawer goes on while it's held: from here, back the other way far
		/// enough, it closes or opens the drawer again (<paramref name="side"/>: -1 the menu, 1 the setlist;
		/// 0 the same drawer as before).
		/// </summary>
		private void KeepToggling(SwipeState current, Point from, ulong time, int side = 0)
		{
			swipe = new SwipeState(current.Pointer, from, 0, time)
			{
				Sideways = true,
				Toggle = side != 0 ? side : current.Toggle,
			};
		}

		/// <summary>A swipe that opened or closed the setlist's tools goes on while it's held: from here, back the other way far enough, it closes or opens them again.</summary>
		private void KeepTogglingToolbox(SwipeState current, Point from, ulong time)
		{
			swipe = new SwipeState(current.Pointer, from, 0, time) { Sideways = true, ToolboxToggle = true };
		}

		/// <summary>The swipe let go: far or fast enough, the song slides the rest of the way and is shown; else it slides back.</summary>
		private void OnSwipeReleased(object? sender, Avalonia.Input.PointerReleasedEventArgs e)
		{
			// The swipe that opened a drawer is let go: the drawer has seen the release already (it
			// listens on the whole window) and was kept open (see KeepSwipedDrawerOpen). The swipe ends
			// here: a mouse is the same pointer on its next press, and moves without its button between.
			if (drawerSwipe is var (pointer, _) && pointer == e.Pointer)
			{
				drawerSwipe = null;
				EndSwipe(e.Pointer);
				e.Handled = true;
				return;
			}

			if (swipe is not { } current || current.Pointer != e.Pointer)
			{
				return;
			}

			EndSwipe(e.Pointer);
			if (slidePreview == null || slideTimer != null)
			{
				return;
			}

			var dx = current.Dx;
			var far = Math.Abs(dx) >= Math.Max(SwipeDistance, pageHost.Bounds.Width / 4);
			var fast = Math.Abs(current.Speed) >= SwipeFlingSpeed && Math.Sign(current.Speed) == Math.Sign(dx);
			FinishSlide(dx, go: Math.Sign(dx) == -slideStep && (far || fast));
		}

		/// <summary>A swipe sideways (dx: its direction, as the fingers moved), from an edge (-1 left, 1 right) or not (0).</summary>
		private void Swiped(int edge, double dx)
		{
			switch (edge)
			{
				case -1 when dx > 0:
					drawerButtons.Menu.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
					break;
				case 1 when dx < 0:
					drawerButtons.Setlist.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
					break;
				case 0 when page.Content is LyricScrollView { IsAutoScrolling: false, IsEditing: false }:
					var step = dx < 0 ? 1 : -1;
					if (slideTimer == null && StartSlide(step))
					{
						FinishSlide(0, go: true);
					}
					else if (slideTimer == null)
					{
						StepSong(step); // (Says why not, e.g. while playing.)
					}

					break;
			}
		}

		/// <summary>
		/// The song before (-1) or after (+1) the current one, made ready to slide: the next one at the
		/// right, to slide in over this one; the one before under this one, to show as this one slides
		/// away. False when there's none that way (or the song can't change now).
		/// </summary>
		private bool StartSlide(int step)
		{
			if (slidePreview != null && slideStep == step)
			{
				return true;
			}

			EndSlide();
			if (IsPlaying || page.Content is not LyricScrollView { IsAutoScrolling: false, IsEditing: false } || currentEntryId is not { } entryId)
			{
				return false;
			}

			var current = IndexOfEntry(playbackEntries, entryId);
			var target = current + step;
			if (current < 0 || target < 0 || target >= playbackEntries.Count)
			{
				return false;
			}

			// The song as it will show, with the member's own settings (the transpose button too), so it
			// doesn't change when it's opened.
			var view = new LyricScrollView(playbackEntries[target].Song, Task.FromResult);
			view.SetFocusMode(focusMode);
			_ = ShowPreviewSettingAsync(view, playbackEntries[target].Song.Id);
			var preview = new Border { Child = view, IsHitTestVisible = false, Margin = page.Margin };
			preview.Bind(Border.BackgroundProperty, preview.GetResourceObservable(SlideBackground));
			slidePreview = preview;
			slideStep = step;
			if (step > 0)
			{
				preview.BoxShadow = SlideShadow;
				preview.RenderTransform = new TranslateTransform(pageHost.Bounds.Width, 0);
				pageHost.Children.Add(preview);
			}
			else
			{
				pageFrameBackground = pageFrame.Bind(Border.BackgroundProperty, pageFrame.GetResourceObservable(SlideBackground));
				pageFrame.BoxShadow = SlideShadow;
				pageHost.Children.Insert(0, preview);
			}

			return true;
		}

		/// <summary>The window's background, behind the songs as they slide.</summary>
		private const string SlideBackground = "SystemControlBackgroundAltHighBrush";

		/// <summary>The slide, dx (as the finger moved) from where it started: the next song in from the right, or this one away to the right.</summary>
		private void SetSlide(double dx)
		{
			var width = pageHost.Bounds.Width;
			if (slideStep > 0 && slidePreview != null)
			{
				slidePreview.RenderTransform = new TranslateTransform(Math.Clamp(width + dx, 0, width), 0);
			}
			else if (slideStep < 0)
			{
				pageFrame.RenderTransform = new TranslateTransform(Math.Clamp(dx, 0, width), 0);
			}
		}

		/// <summary>The slide goes the rest of the way from dx: with <paramref name="go"/>, then the song is shown; else back, as it was.</summary>
		private void FinishSlide(double dx, bool go)
		{
			var step = slideStep;
			var width = pageHost.Bounds.Width;
			var from = Math.Clamp(dx, -width, width);
			var to = go ? -step * width : 0;
			var started = DateTime.UtcNow;
			var duration = SlideDuration * Math.Max(0.3, Math.Abs(to - from) / Math.Max(1, width));
			slideTimer?.Stop();
			slideTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) =>
			{
				var t = Math.Min(1, (DateTime.UtcNow - started).TotalMilliseconds / duration);
				var eased = 1 - Math.Pow(1 - t, 3);
				SetSlide(from + (to - from) * eased);
				if (t < 1)
				{
					return;
				}

				slideTimer?.Stop();
				if (!go)
				{
					slideTimer = null;
					EndSlide();
					return;
				}

				StepSong(step);
				// The slid song stays a moment, until the one shown in its place is laid out.
				slideTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background, (_, _) =>
				{
					slideTimer?.Stop();
					slideTimer = null;
					EndSlide();
				});
				slideTimer.Start();
			});
			slideTimer.Start();
		}

		/// <summary>No slide: the song that slid (or would have) gone, the page where it belongs.</summary>
		private void EndSlide()
		{
			if (slidePreview != null)
			{
				pageHost.Children.Remove(slidePreview);
				slidePreview = null;
			}

			slideStep = 0;
			pageFrame.RenderTransform = null;
			pageFrame.BoxShadow = default;
			pageFrameBackground?.Dispose();
			pageFrameBackground = null;
			pageFrame.Background = null;
		}

		/// <summary>How far sideways (in wheel steps) two fingers on a touchpad go before it counts as a swipe.</summary>
		private const double WheelSwipeDistance = 6;

		/// <summary>The longest pause (ms) between the wheel steps of one touchpad gesture (with its glide).</summary>
		private const ulong WheelSwipeGap = 400;

		/// <summary>How long (ms) after a touchpad swipe no other one counts (from the swipe, not made longer by its glide).</summary>
		private const long WheelSwipeRest = 200;

		// The touchpad gesture going on: how far it went each way, when its last step came, from which
		// edge it started, and whether it already swiped (once per gesture, its glide included).
		private double wheelSwipeX;
		private double wheelSwipeY;
		private ulong wheelSwipeLast;
		private int wheelSwipeEdge;
		private int wheelSwipeClose;
		// Whether the gesture began at a closed drawer's edge while the other one slid over the page (it switches drawers).
		private bool wheelSwipeSwitch;
		// Whether the gesture began on the open setlist drawer itself (see SwipeState.OnDrawer).
		private bool wheelSwipeOnDrawer;
		private bool wheelSwiped;

		// Until when (Environment.TickCount64) the touchpad can't swipe again.
		private long wheelSwipeBlockedUntil;

		// After a swipe, its glide: the biggest sideways step since the swipe, whether the steps have
		// been slowing down (a glide, not the fingers still moving), and the smallest step since then.
		private double wheelGlidePeak;
		private bool wheelGliding;
		private double wheelGlideLow;

		/// <summary>
		/// Two fingers on a touchpad on the lyrics page: sideways wheel steps, added up over the gesture.
		/// Once they've gone far enough sideways (and more sideways than up or down), a swipe as with a
		/// finger (see <see cref="Swiped"/>), with the edges where the pointer was when the gesture began.
		/// Once per gesture: its glide (the steps slowing down after the fingers let go) doesn't swipe
		/// again, but a new swipe during it does: the steps getting faster again, or going the other way.
		/// Not with Ctrl/⌘ (that zooms).
		/// </summary>
		private void OnSwipeWheel(object? sender, Avalonia.Input.PointerWheelEventArgs e)
		{
			var step = Math.Abs(e.Delta.X);
			var newGesture = e.Timestamp - wheelSwipeLast > WheelSwipeGap;
			if (!newGesture && wheelSwiped && step > 0)
			{
				if (wheelGliding)
				{
					// In the glide: faster again (or the other way) is the fingers swiping anew.
					newGesture = Math.Sign(e.Delta.X) != Math.Sign(wheelSwipeX) || step > Math.Max(2 * wheelGlideLow, 0.1) && step > wheelGlideLow + 0.05;
					wheelGlideLow = Math.Min(wheelGlideLow, step);
				}
				else if (step < wheelGlidePeak / 2)
				{
					wheelGliding = true; // Slowing down: the fingers let go.
					wheelGlideLow = step;
				}
				else
				{
					wheelGlidePeak = Math.Max(wheelGlidePeak, step);
				}
			}

			// A new gesture: counted from nothing again.
			if (newGesture)
			{
				wheelSwipeX = 0;
				wheelSwipeY = 0;
				wheelSwiped = false;
				var at = e.GetPosition(topRow);
				var width = topRow.Bounds.Width;
				wheelSwipeEdge = at.X <= SwipeEdge - topRow.Margin.Left ? -1 : at.X >= width - (SwipeEdge - topRow.Margin.Right) ? 1 : 0;
				// At the edge of a closed drawer while the other slides over the page: this gesture switches
				// drawers. Else an open drawer under the pointer (or sliding over the page): it may close it.
				wheelSwipeSwitch = SwitchEdge(at) != 0;
				wheelSwipeClose = wheelSwipeSwitch ? 0 : ClosableBy(e, menuDrawer) ? -1 : ClosableBy(e, setlistDrawer) ? 1 : 0;
				wheelSwipeOnDrawer = wheelSwipeClose > 0 && OnPane(e, setlistDrawer);
			}

			wheelSwipeLast = e.Timestamp;
			if (wheelSwiped || Environment.TickCount64 < wheelSwipeBlockedUntil || slideTimer != null
			    || e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) || e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta)
			    || wheelSwipeClose == 0 && !wheelSwipeSwitch && (menuDrawer.IsPaneOpen && !IsPinned(menuDrawer) || setlistDrawer.IsPaneOpen && !IsPinned(setlistDrawer)))
			{
				return;
			}

			wheelSwipeX += e.Delta.X;
			wheelSwipeY += e.Delta.Y;
			if (Math.Abs(wheelSwipeX) >= WheelSwipeDistance && Math.Abs(wheelSwipeX) > 2 * Math.Abs(wheelSwipeY))
			{
				wheelSwiped = true;
				wheelSwipeBlockedUntil = Environment.TickCount64 + WheelSwipeRest;
				wheelGlidePeak = step;
				wheelGliding = false;
				// The wheel's sideways delta goes the way the fingers moved (as with natural scrolling).
				if (wheelSwipeClose != 0)
				{
					// On the setlist drawer, in (to the left) its tools slide in over it; out while they
					// show, only they close (the drawer stays). Beside it, out closes both. As with a
					// finger (see OnSwipeMoved).
					if (wheelSwipeClose > 0 && wheelSwipeOnDrawer && wheelSwipeX < 0 != setlistToolboxOpen)
					{
						ShowSetlistToolbox(!setlistToolboxOpen);
					}
					// Towards the open drawer's side: it closes.
					else if (Math.Sign(wheelSwipeX) == wheelSwipeClose)
					{
						(wheelSwipeClose < 0 ? menuDrawer : setlistDrawer).IsPaneOpen = false;
					}
				}
				else
				{
					// Into the page from the edge: switching drawers, the open one closes first.
					if (wheelSwipeSwitch && Math.Sign(wheelSwipeX) == -wheelSwipeEdge)
					{
						CloseOtherDrawer(wheelSwipeEdge);
					}

					Swiped(wheelSwipeEdge, wheelSwipeX);
				}
			}
		}

		/// <summary>Goes to the song before (-1) or after (+1) the current one in the setlist, if any (not while playing).</summary>
		private void StepSong(int step)
		{
			if (currentGroup is not { } group || currentSetlist is not { } setlist || currentEntryId is not { } entryId)
			{
				return;
			}

			var current = IndexOfEntry(playbackEntries, entryId);
			var target = current + step;
			if (current >= 0 && target >= 0 && target < playbackEntries.Count && !RefuseWhilePlaying())
			{
				SelectSong(group, setlist, playbackEntries[target]);
			}
		}

		/// <summary>
		/// Focus mode on (also while playing): hides the drawers (keeping them pinned if they were)
		/// and the buttons that open them, and leaves only the song's name, details and lyrics on
		/// the page, which also get the room of a pinned right drawer. Off: brings
		/// them back, reopening the drawers that were open.
		/// </summary>
		private void SetFocusMode(bool on)
		{
			if (on == focusMode)
			{
				return;
			}

			focusMode = on;
			if (on)
			{
				menuHiding = HideDrawer(menuDrawer);
				// The right drawer gives its room to the lyrics, also when pinned.
				setlistHiding = HideDrawer(setlistDrawer, keepRoom: false);
				Focus(); // So Escape reaches this view.
			}
			else
			{
				ShowDrawer(menuDrawer, menuHiding);
				ShowDrawer(setlistDrawer, setlistHiding);
			}

			// The drawer buttons are only faded out and not taken away, so the corners keep their
			// size for the swipes from the edges (see OnSwipePressed).
			topRow.Opacity = on ? 0 : 1;
			topRow.IsHitTestVisible = !on;

			if (page.Content is LyricScrollView lyrics)
			{
				lyrics.SetFocusMode(on);
			}
		}

		/// <summary>
		/// Hides a drawer for focus mode. A drawer sliding over the page is closed. A pinned, open
		/// drawer stays open but is made invisible, so the page doesn't move (closing it would widen
		/// the page and make the lyrics move and rewrap); unless <paramref name="keepRoom"/> is false:
		/// then it's closed too (still pinned, for when it's shown again) and the page gets its room.
		/// </summary>
		private static DrawerHiding HideDrawer(SplitView drawer, bool keepRoom = true)
		{
			if (!drawer.IsPaneOpen)
			{
				return DrawerHiding.None;
			}

			if (!IsPinned(drawer) || !keepRoom)
			{
				drawer.IsPaneOpen = false;
				return DrawerHiding.Closed;
			}

			if (drawer.Pane is Control pane)
			{
				pane.IsVisible = false;
			}

			drawer.PaneBackground = Brushes.Transparent;
			return DrawerHiding.Invisible;
		}

		private static void ShowDrawer(SplitView drawer, DrawerHiding hiding)
		{
			switch (hiding)
			{
				case DrawerHiding.Closed:
					drawer.IsPaneOpen = true;
					break;
				case DrawerHiding.Invisible:
					if (drawer.Pane is Control pane)
					{
						pane.IsVisible = true;
					}

					drawer.Bind(SplitView.PaneBackgroundProperty, drawer.GetResourceObservable(LyriousTheme.DrawerBrush));
					break;
			}
		}

		/// <summary>The settings page, with the band's settings when there's a band; its ✕ goes back to the page before.</summary>
		/// <param name="toCapo">Scrolled to the capo settings (from the transpose dialog).</param>
		/// <param name="section">The section to open (see <see cref="SettingsView.SectionNames"/>); null for none.</param>
		private void ShowSettings(bool toCapo, string? section = null)
		{
			if (section != null)
			{
				// Its settings may be among those filtered out.
				SettingsView.ShowAllScopes();
			}

			SettingsView view;
			if (currentGroup is not { } group)
			{
				view = new SettingsView(memberName: memberName.Text);
			}
			else
			{
				// The band settings are made once the band (and the member's role in it) is read: an empty
				// place for them until then.
				var groupSettings = new ContentControl();
				view = new SettingsView(group.Name, groupSettings, group.MidiExpressions, group.MidiCommands, memberName.Text);
				_ = ShowGroupSettingsAsync(group.Id, groupSettings);
			}

			if (toCapo)
			{
				view.ScrollToCapo();
			}
			else if (section != null)
			{
				view.OpenSection(section);
			}

			page.Content = view;
		}

		/// <summary>The settings page; its ✕ goes back to the page before.</summary>
		private void ShowSettings() => ShowSettings(toCapo: false);

		/// <summary>The settings page at its capo settings (the transpose dialog's link); its ✕ goes back to the song.</summary>
		private void ShowCapoSettings() => ShowSettings(toCapo: true);

		/// <summary>
		/// The band's settings (its MIDI for every song), saved with the band so they're the same for all
		/// its members; its admins change them, the others see them.
		/// </summary>
		private async Task ShowGroupSettingsAsync(Guid groupId, ContentControl place)
		{
			try
			{
				var group = (await service.GetGroupsAsync()).FirstOrDefault(g => g.Id == groupId);
				var members = await service.GetGroupMembersAsync();
				var me = members.TryGetValue(groupId, out var list) ? list.FirstOrDefault(member => member.IsMe) : null;
				var canEdit = me?.Role == GroupRole.Admin || (App.AuthService.IsSiteManager && group is { IsPrivate: false });

				// Stopping at the end of the lyrics goes on to the next song: on unless the band turned it off.
				var nextOnStop = new ToggleSwitch
				{
					IsChecked = group?.NextSongOnStopAtEnd != false,
					OnContent = L.T("On"),
					OffContent = L.T("Off"),
					IsEnabled = canEdit,
				};
				nextOnStop.IsCheckedChanged += async (_, _) =>
				{
					// On is kept as unset (the default).
					bool? goOn = nextOnStop.IsChecked == true ? null : false;
					try
					{
						await service.SetNextSongOnStopAtEndAsync(groupId, goOn);
						if (currentGroup?.Id == groupId)
						{
							currentGroup = currentGroup with { NextSongOnStopAtEnd = goOn };
						}
					}
					catch (Exception ex)
					{
						ShowNotice(L.T("Couldn't save the group settings. {0}", ex.Message));
					}
				};

				place.Content = new StackPanel
				{
					Spacing = 24,
					Children =
					{
						SettingsView.Setting(
							L.T("Next song when stopping at the end"),
							L.T("When the lyrics have scrolled all the way to the bottom, pressing stop also goes on to the next song in the setlist.")
							+ (canEdit ? "" : L.T(" Only the group's admins change it.")),
							nextOnStop),
						new LyricsHeaderSection(group?.LyricsHeader, canEdit, async header =>
						{
							await service.SetLyricsHeaderAsync(groupId, header);
							// Shown at once on this device (the other members get it with the band).
							if (currentGroup?.Id == groupId)
							{
								currentGroup = currentGroup with { LyricsHeader = header };
								LyricsHeader.Current = header;
							}
						}),
					},
				};
			}
			catch (Exception ex)
			{
				place.Content = new TextBlock { Text = L.T("Couldn't read the group settings. {0}", ex.Message), TextWrapping = TextWrapping.Wrap };
			}
		}

		/// <summary>
		/// Merges the band's duplicate songs: those whose names have the same letters (see
		/// <see cref="SongbookProImport.NameKey"/>). The one with the most lyrics is kept; it takes the
		/// others' places in the band's setlists (once per setlist), and the others are deleted. Returns what happened.
		/// </summary>
		private async Task<string> RemoveDuplicateSongsAsync(GroupSummary group)
		{
			var songs = await service.GetSongbookSongsAsync(group.Id);
			// Each removed song's id, and the kept one that takes its place.
			var keptFor = new Dictionary<Guid, Guid>();
			foreach (var same in songs.GroupBy(song => SongbookProImport.NameKey(song.Name)).Where(same => same.Count() > 1))
			{
				var keep = same.OrderByDescending(song => song.Lyrics.Length).First();
				foreach (var other in same.Where(song => song.Id != keep.Id))
				{
					keptFor[other.Id] = keep.Id;
				}
			}

			if (keptFor.Count == 0)
			{
				return L.T("{0}'s songbook has no duplicate songs.", group.Name);
			}

			// The setlists with a removed song: the kept one in its place (not twice in the same setlist).
			foreach (var setlist in await service.GetSetlistsAsync(group.Id))
			{
				var entries = await service.GetEntriesAsync(setlist.Id);
				if (!entries.Any(entry => keptFor.ContainsKey(entry.Song.Id)))
				{
					continue;
				}

				var songIds = entries
					.OrderBy(entry => entry.Position)
					.Select(entry => keptFor.GetValueOrDefault(entry.Song.Id, entry.Song.Id))
					.Distinct()
					.ToList();
				await service.ReplaceSongsAsync(setlist.Id, songIds);
			}

			foreach (var removed in keptFor.Keys)
			{
				await service.DeleteSongAsync(removed);
			}

			// The current song may have been one of them.
			if (currentSongId is { } current && keptFor.ContainsKey(current))
			{
				SetCurrentSong(null, null);
			}

			playbackEntries = [];
			RefreshSetlistDrawer(reload: true);
			return L.Plural(keptFor.Count, "Removed {0} duplicate song from {1}'s songbook.", "Removed {0} duplicate songs from {1}'s songbook.", group.Name);
		}

		/// <summary>Deletes every song in the band's songbook (they leave its setlists too); returns how many.</summary>
		private async Task<string> ClearSongbookAsync(GroupSummary group)
		{
			var songs = await service.GetSongbookSongsAsync(group.Id);
			foreach (var song in songs)
			{
				await service.DeleteSongAsync(song.Id);
			}

			// No song is current any more, and the setlists lost their songs.
			if (songs.Any(song => song.Id == currentSongId))
			{
				SetCurrentSong(null, null);
			}

			playbackEntries = [];
			RefreshSetlistDrawer(reload: true);
			return songs.Count == 0
				? L.T("{0}'s songbook was already empty.", group.Name)
				: L.Plural(songs.Count, "Deleted {0} song from {1}'s songbook.", "Deleted {0} songs from {1}'s songbook.", group.Name);
		}

		/// <summary>
		/// Picks a SongbookPro backup and imports its songs and sets into the band; returns what was
		/// imported and what was left out (null when no file was picked). SongbookPro's own database
		/// (songs.db) can be picked too: its own songs and sets go into the member's private songbook,
		/// and each of its bands' into the band of that name (made when the member is in none).
		/// </summary>
		private async Task<string?> ImportSongbookProAsync(Control anchor, GroupSummary group, SongbookProImportOptions options)
		{
			if (TopLevel.GetTopLevel(anchor)?.StorageProvider is not { CanOpen: true } storage)
			{
				throw new InvalidOperationException(L.T("Opening files isn't possible here."));
			}

			var files = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
			{
				Title = L.T("Import a SongbookPro backup"),
				AllowMultiple = false,
				FileTypeFilter =
				[
					new Avalonia.Platform.Storage.FilePickerFileType(L.T("SongbookPro backup or database")) { Patterns = ["*.zip", "*.sbpbackup", "*.db"] },
					Avalonia.Platform.Storage.FilePickerFileTypes.All,
				],
			});
			if (files.Count == 0)
			{
				return null;
			}

			// Read into memory first: a zip needs to move about in its file, which a browser's file can't.
			using var data = new MemoryStream();
			try
			{
				await using var stream = await files[0].OpenReadAsync();
				await stream.CopyToAsync(data);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				throw new InvalidOperationException(L.T("Couldn't read the file. {0}", ex.Message), ex);
			}

			// SongbookPro's database (songs.db): the member's own songs and its bands' (see SongbookProImport.ReadDatabase).
			if (SongbookProImport.IsDatabase(data.ToArray()))
			{
				var database = SongbookProImport.ReadDatabase(data.ToArray(), options);
				var imported = await SongbookProImport.ImportDatabaseAsync(service, database, options);
				RefreshSetlistDrawer(reload: true);
				var lines = new List<string> { ImportResultText(imported.Private, L.T("your private songbook")) };
				foreach (var (importedGroup, created, groupResult) in imported.Groups)
				{
					lines.Add((created ? L.T("New group {0}: ", importedGroup) : "") + ImportResultText(groupResult, importedGroup));
				}

				return string.Join("\n", lines);
			}

			data.Position = 0;
			var backup = SongbookProImport.Read(data, options);
			var result = await SongbookProImport.ImportAsync(service, group.Id, backup, options);

			// The drawer's setlists and songs may include the new ones.
			RefreshSetlistDrawer(reload: true);
			return ImportResultText(result, group.Name);
		}

		/// <summary>What an import added to a songbook (named <paramref name="into"/>), and what it left out.</summary>
		private static string ImportResultText(SongbookProImportResult result, string into)
		{
			var text = L.Plural(result.Songs, "Imported {0} song", "Imported {0} songs") + " " + L.Plural(result.Setlists, "and {0} setlist into {1}.", "and {0} setlists into {1}.", into);
			if (result.Replaced > 0)
			{
				text += L.T(" {0} of the songs overwrote one of the same name.", result.Replaced);
			}

			if (result.Kept > 0)
			{
				text += L.Plural(result.Kept, " {0} song of the same name was kept as it was.", " {0} songs of the same name were kept as they were.");
			}

			if (result.ReplacedSetlists > 0)
			{
				text += L.T(" {0} of the setlists replaced the songs of one of the same name.", result.ReplacedSetlists);
			}

			if (result.Skipped.Count > 0)
			{
				text += $" Left out {result.Skipped.Count}: {string.Join(", ", result.Skipped)}.";
			}

			return text;
		}

		private void ShowProfile()
		{
			var view = new ProfileView(user with { DisplayName = memberName.Text ?? user.DisplayName }, service, App.AuthService, offerForgetSavedPassword);
			view.Renamed += name => memberName.Text = name;
			view.PasswordChanged += password => PasswordChanged?.Invoke(password);
			view.ForgetSavedPasswordRequested += () =>
			{
				offerForgetSavedPassword = false;
				ForgetSavedPasswordRequested?.Invoke();
			};
			view.LogOutRequested += LogOut;
			page.Content = view;
		}

		// The drawer's Site manager item with its sub items (shown only while logged in elevated).
		private Control? siteManagerItem;

		/// <summary>
		/// Logged in elevated (or no longer): the Site manager item shows (or hides), and a sync fetches
		/// what the member may see now (every band, or only their own again); elevating ends on the start page.
		/// </summary>
		private void OnSiteManagerChanged() => Dispatcher.UIThread.Post(() =>
		{
			var on = App.AuthService.IsSiteManager;
			if (siteManagerItem != null)
			{
				siteManagerItem.IsVisible = on;
			}

			// Elevated (from the Profile page), or no longer while on the Site manager page: a sync (every
			// band now, or only their own again), then back to the start page (the song's lyrics).
			if (on || page.Content is SiteManagerView or ExportView)
			{
				// (After Ctrl/⌘+M, to the Site manager page instead.)
				var toSiteManager = on && openSiteManagerWhenElevated;
				openSiteManagerWhenElevated = false;
				_ = RunAsync(async () =>
				{
					await service.SyncNowAsync();
					if (toSiteManager)
					{
						OpenSiteManager();
					}
					else
					{
						await OpenStartPageAsync();
					}
				});
				return;
			}

			// No longer elevated elsewhere (a login made again in the background): a quiet sync, the page stays.
			_ = SyncQuietlyAsync();
		});

		private async Task SyncQuietlyAsync()
		{
			try
			{
				await service.SyncNowAsync();
			}
			catch (Exception)
			{
				// The next sync fetches it.
			}
		}

		/// <summary>What using the last member's data before logging in means, for the popup asking to log in.</summary>
		private static string NotLoggedInYet => L.T("You're using your songs and setlists kept on this device, but you're not logged in yet: changes wait here. Log in to sync them and to use the group live.");

		private static string GroupSyncNeedsLogin => L.T("Group sync lets the group follow your setlist, song and scrolling live. Log in to use it.");

		/// <summary>
		/// Something that needs an account, wanted without one: a popup at <paramref name="anchor"/>
		/// says what it's for, with a way to log in (the host shows the login page then).
		/// </summary>
		private void AskToLogIn(Control anchor, string text) => LoginPopup.Show(anchor, text, () =>
		{
			menuDrawer.IsPaneOpen = false;
			StopLiveUpdates();
			LogInRequested?.Invoke();
		});

		/// <summary>Logs out (the Profile page's tool): the drawer closes, live updates stop, and the host shows the login.</summary>
		private void LogOut()
		{
			menuDrawer.IsPaneOpen = false;
			StopLiveUpdates();
			LogOutRequested?.Invoke();
		}

		/// <summary>Shows a page; with <paramref name="replace"/>, the current one isn't kept to go back to.</summary>
		/// <summary>
		/// Find online for a song without lyrics, searching its name and artist: the result picked goes into
		/// the song's editor (back on its page), to save, instead of becoming a new song.
		/// </summary>
		private async Task FindLyricsOnlineAsync(LyricScrollView lyrics, Guid groupId)
		{
			// Playing: the play goes on meanwhile, also while the lyrics found are edited; once saved, the
			// lyrics go on from where the song is by then.
			KeepPlayingDuringFindOnline();

			var names = (await service.GetSongbookSongsAsync(groupId)).Select(song => song.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
			var view = new InternetSongView(query => service.SearchInternetAsync(query), names, L.T("Add to this song"),
				query => service.SearchUltimateGuitarAsync(query),
				link => service.GetUltimateGuitarTabAsync(link),
				query => service.SearchLyricsComAsync(query),
				link => service.GetLyricsComLyricsAsync(link));
			view.AddRequested += found =>
			{
				page.Content = lyrics;
				lyrics.EditWithLyrics(found.Lyrics);
			};
			page.Content = view;
			// "Song name - Artist" (only the name when there's no artist).
			view.SearchFor(string.IsNullOrWhiteSpace(lyrics.SongArtist) ? lyrics.SongName : $"{lyrics.SongName.Trim()} - {lyrics.SongArtist.Trim()}");
		}

		/// <summary>
		/// A new setlist of a Spotify playlist's or album's songs, in its order and named after it: each
		/// track found in the band's songbook by its title (the one by the same artist when there are more),
		/// else added to it (its title, artist, length and Spotify link); a song found gets the track's link
		/// after its other media links (unless it has it already). Then the setlist shows, with what was done as a notice. Not in a browser (it can't
		/// read Spotify's pages).
		/// </summary>
		// The longest a song's media link field can be (as the lyrics page keeps it).
		private const int MaxSongMediaLinkLength = 500;

		/// <summary>
		/// A link (a Spotify song's, dropped on its row) added to the song's media links, after the others;
		/// then the list shown again (<paramref name="refresh"/>), with what was done as a notice. Nothing when
		/// the song has it already, or there's no room for another link.
		/// </summary>
		private async Task AddSongLinkAsync(SongDetails song, string link, Func<Task> refresh)
		{
			if (MediaLinks.With(song.MediaLink, link, MaxSongMediaLinkLength, out var problem) is not { } field)
			{
				ShowNotice(L.T(problem!));
				return;
			}

			if (field == song.MediaLink)
			{
				ShowNotice(L.T("{0} has that link already", song.Name));
				return;
			}

			var saved = await service.UpdateSongAsync(song with { MediaLink = field });
			SongEdited(saved);
			ShowNotice(L.T("Added the Spotify link to {0}", song.Name));
			await refresh();
		}

		private async Task ImportSpotifyAsync(GroupSummary group, string kind, string id)
		{
			if (!service.CanReadSpotify)
			{
				ShowNotice(L.T("Spotify can't be read from a browser: drop the link in the Lyrious app on a computer, phone or tablet."));
				return;
			}

			var collection = await service.GetSpotifyCollectionAsync(kind, id);
			if (collection.Tracks.Count == 0)
			{
				ShowNotice(L.T("No songs were found in that Spotify link."));
				return;
			}

			var songbook = (await service.GetSongbookSongsAsync(group.Id)).ToList();
			var songIds = new List<Guid>();
			var added = 0;
			foreach (var track in collection.Tracks)
			{
				var song = SongTitles.Find(songbook, track.Title, track.Artist);
				if (song == null)
				{
					song = await service.CreateSongAsync(group.Id, SongTitles.Clean(track.Title), "", track.Duration);
					var artist = track.Artist.Length > 100 ? track.Artist[..100] : track.Artist;
					song = await service.UpdateSongAsync(song with { Artist = artist, MediaLink = track.Link });
					songbook.Add(song);
					added++;
				}
				else if (track.Link.Length > 0 && MediaLinks.With(song.MediaLink, track.Link, MaxSongMediaLinkLength, out _) is { } withLink && withLink != song.MediaLink)
				{
					// The track's link after the song's other media (a sound file, another link), unless it's there
					// already or there's no room left for it.
					song = await service.UpdateSongAsync(song with { MediaLink = withLink });
				}

				if (!songIds.Contains(song.Id))
				{
					songIds.Add(song.Id);
				}
			}

			var name = collection.Name.Length > 0 ? collection.Name : L.T("From Spotify");
			var setlist = await service.CreateSetlistAsync(group.Id, name);
			await service.AddSongsAsync(setlist.Id, songIds);
			ShowNotice(L.T("Made the setlist {0}: {1}, {2} of them new in the songbook", name, L.Plural(songIds.Count, "{0} song", "{0} songs"), added));
			ForgetBackTo<SetlistsView>();
			ShowSetlists(group, await service.GetSetlistsAsync(group.Id), replace: true, selectedSetlistId: setlist.Id);
		}

		/// <summary>
		/// Lets sound files be dropped on <paramref name="view"/> (a songbook or a setlist) to be linked to
		/// its songs: each file is matched by its name to one of them, and the proposals are shown on a
		/// page of their own to check and change before anything is kept (see <see cref="SoundLinkProposals"/>).
		/// Cancel (or ✕) goes back to the view; after linking, the view is shown again (<paramref name="refresh"/>),
		/// with what was linked as a notice. Songs that have media links keep them: the file is added after.
		/// </summary>
		/// <param name="songs">The songs the files can be linked to (read when the files are dropped).</param>
		/// <param name="name">The songbook's or setlist's name, for the page's text.</param>
		/// <param name="fallback">
		/// Only files no page took itself (the whole app, with the band's songbook): not when a page or the
		/// lyrics handled the drop, nor without a band.
		/// </param>
		private void LinkDroppedSounds(Control view, Func<Task<IReadOnlyList<SongDetails>>> songs, Func<string> name, Func<Task> refresh, bool fallback = false)
		{
			if (App.SoundStore is not { } sounds)
			{
				return; // No room for sound files here.
			}

			Avalonia.Input.DragDrop.SetAllowDrop(view, true);
			view.AddHandler(Avalonia.Input.DragDrop.DragOverEvent, (_, e) =>
			{
				if ((!fallback || currentGroup != null) && SoundLinkProposals.HasDroppedSounds(e))
				{
					e.DragEffects = Avalonia.Input.DragDropEffects.Copy;
					e.Handled = true;
				}
			}, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: !fallback);
			view.AddHandler(Avalonia.Input.DragDrop.DropEvent, (_, e) =>
			{
				if (!SoundLinkProposals.HasDroppedSounds(e) || fallback && currentGroup == null)
				{
					return;
				}

				e.Handled = true;
				// The proposals are a page: the drawers make way for it.
				menuDrawer.IsPaneOpen = false;
				setlistDrawer.IsPaneOpen = false;
				_ = RunAsync(async () =>
				{
					// Also those in dropped folders (read before the drop is over).
					// (With the LRC files among them; only those, nothing to link.)
					var files = await SoundLinkProposals.DroppedSoundsAsync(e);
					if (!files.Any(file => MediaLinks.IsSoundFile(file.Name)))
					{
						return;
					}

					var candidates = (await songs()).DistinctBy(song => song.Id).Select(song => new SoundLinkProposals.Candidate(song, song.Name)).ToList();
					var proposals = new SoundLinkProposals(
						sounds,
						service,
						files,
						candidates,
						L.T("Each file is matched by its name to a song in {0}. Change the song if it's wrong; files that aren't linked aren't kept. A song's other media links stay.", name()),
						L.T("No song in {0} fits the name", name()),
						pageTitle: L.T("Link sound files"),
						// "Add song": a new song in the band's songbook, named from the file.
						addSong: currentGroup is { } group ? (songName, artist) => AddSongForSoundAsync(group.Id, songName, artist) : null);
					proposals.Cancelled += GoBack;
					proposals.Linked += (linked, problems, replaced) => _ = RunAsync(async () =>
					{
						var done = L.Plural(linked, "Linked {0} sound file", "Linked {0} sound files");
						// "2 files were replaced": copies of the same sound, now one file.
						if (replaced > 0)
						{
							done += "\n" + SoundLinkProposals.ReplacedText(replaced);
						}

						ShowNotice(problems.Count == 0 ? done : done + "\n" + string.Join("\n", problems));
						await refresh();
					});
					page.Content = proposals;
				});
			}, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
		}

		/// <summary>A new song in the band's songbook for a sound file dropped: its name and artist (from the file's name), no lyrics yet.</summary>
		private async Task<SongDetails> AddSongForSoundAsync(Guid groupId, string songName, string artist)
		{
			var song = await service.CreateSongAsync(groupId, songName, "", TimeSpan.Zero);
			return artist.Length == 0 ? song : await service.UpdateSongAsync(song with { Artist = artist.Length > 100 ? artist[..100] : artist });
		}

		private void ShowPage(Control view, bool replace)
		{
			if (!replace)
			{
				page.Content = view;
				return;
			}

			goingBack = true;
			try
			{
				page.Content = view;
			}
			finally
			{
				goingBack = false;
			}
		}

		/// <summary>Forgets the pages to go back to after the last page of this kind, and that page too.</summary>
		private void ForgetBackTo<T>() where T : Control
		{
			var last = history.FindLastIndex(view => view is T);
			if (last >= 0)
			{
				history.RemoveRange(last, history.Count - last);
			}
		}

		/// <summary>
		/// Back to the page shown before the current one. Lyrics of a song that's no longer the current
		/// one aren't shown again: the current song's lyrics are opened instead. With nothing to go
		/// back to, the current song's lyrics (if any) are shown.
		/// </summary>
		private void GoBack()
		{
			while (history.Count > 0)
			{
				var previous = history[^1];
				history.RemoveAt(history.Count - 1);
				if (ReferenceEquals(previous, page.Content))
				{
					continue;
				}

				if (previous is LyricScrollView lyrics && lyrics.SongId != currentSongId)
				{
					break; // Out of date: open the current song instead (below).
				}

				// A list page as it was, with something else current then (another setlist, band or song
				// was chosen since): made anew, so what's current now is shown as current.
				if (previous is SetlistsView setlists && setlists.CurrentSetlistId != currentSetlist?.Id)
				{
					_ = RunAsync(async () => ShowSetlists(setlists.Group, await service.GetSetlistsAsync(setlists.Group.Id), replace: true));
					return;
				}

				if (previous is GroupsView groups && groups.CurrentGroupId != currentGroup?.Id)
				{
					_ = RunAsync(() => ShowGroupsAsync(groups.SelectedGroupId, replace: true));
					return;
				}

				if (previous is SongsView songbook && songbook.CurrentSongId != currentSongId)
				{
					_ = RunAsync(() => ShowSongsAsync(songbook.Group, replace: true));
					return;
				}

				goingBack = true;
				try
				{
					page.Content = previous;
				}
				finally
				{
					goingBack = false;
				}

				if (previous is LyricScrollView)
				{
					_ = UpdatePlaybackNavigationAsync();
				}

				return;
			}

			// The current song's lyrics still playing (left for Find online from the drawer): back to them, playing on.
			if (playingAway is { } away && away.SongId == currentSongId && !ReferenceEquals(page.Content, away))
			{
				goingBack = true;
				try
				{
					page.Content = away;
				}
				finally
				{
					goingBack = false;
				}

				history.Clear();
				_ = UpdatePlaybackNavigationAsync();
				return;
			}

			// The page left isn't one to go back to: it was the last one, and ✕ on the page shown now
			// would lead back to it, and ✕ there back here, round and round.
			_ = RunAsync(async () =>
			{
				await ReopenCurrentSongAsync();
				history.Clear();
			});
		}

		/// <summary>
		/// Opens the lyrics of the current song (from its setlist, or from the songbook); with no
		/// current song, the page that says none is chosen yet. Without a band, the start page.
		/// </summary>
		private async Task ReopenCurrentSongAsync()
		{
			if (currentGroup is not { } group)
			{
				await OpenStartPageAsync();
				return;
			}

			if (currentSetlist is { } setlist && currentEntryId is { } entryId && await EntryAsync(entryId) is { } entry)
			{
				ShowLyrics(group, setlist, entry);
				return;
			}

			if (currentSongId is { } songId && (await service.GetSongbookSongsAsync(group.Id)).FirstOrDefault(song => song.Id == songId) is { } song)
			{
				ShowSongbookLyrics(group, song);
				return;
			}

			ShowNoSong();
		}

		/// <summary>The page that says no song is chosen yet, with the ways to choose one.</summary>
		private void ShowNoSong()
		{
			if (currentGroup is not { } group)
			{
				return;
			}

			var view = new NoSongView(group.Name, currentSetlist?.Name);
			view.SongbookRequested += () => _ = RunAsync(() => ShowSongsAsync(group));
			view.SetlistsRequested += ChooseSetlistInMenu;
			view.CurrentSetlistRequested += () =>
			{
				setlistDrawer.IsPaneOpen = true;
				_ = LoadSetlistDrawerAsync(centerSong: true);
			};
			page.Content = view;
		}

		/// <summary>Whether the lyrics are playing (scrolling by themselves): the song can't be changed then.</summary>
		private bool IsPlaying => page.Content is LyricScrollView { IsAutoScrolling: true };

		/// <summary>While playing, refuses a change of song (and says why). True when refused.</summary>
		private bool RefuseWhilePlaying()
		{
			if (!IsPlaying)
			{
				return false;
			}

			ShowNotice(L.T("Stop playing to change song."));
			return true;
		}

		/// <summary>Shows a short message over the bottom of the page for a few seconds.</summary>
		private void ShowNotice(string text)
		{
			noticeText.Text = text;
			notice.IsVisible = true;
			var version = ++noticeVersion;
			DispatcherTimer.RunOnce(() =>
			{
				if (version == noticeVersion)
				{
					notice.IsVisible = false;
				}
			}, TimeSpan.FromSeconds(3));
		}

		/// <summary>
		/// Shows the song's lyrics straight away and saves it as the group's current song in the
		/// background, so the page doesn't flash a loading indicator between two songs. If saving
		/// fails the lyrics stay up; only the resume point for the next login is missed.
		/// </summary>
		private void SelectSong(GroupSummary group, SetlistSummary setlist, SetlistEntry entry)
		{
			if (RefuseWhilePlaying())
			{
				return;
			}

			// Tell the band first, so it goes out before the lyrics are laid out here.
			_ = SaveSongSelectionAsync(group, entry);
			ShowLyrics(group, setlist, entry);
		}

		/// <summary>
		/// With band sync on, a song opened from outside the band's setlist (the songbook, a search) becomes
		/// the band's current song; not when it's opened here because the band chose it (no echo back).
		/// </summary>
		private async Task SaveOutsideSongSelectionAsync(GroupSummary group, Guid songId)
		{
			if (!groupSync || openingGroupSong || currentGroup?.Id != group.Id)
			{
				return;
			}

			try
			{
				await service.SelectOutsideSongAsync(group.Id, currentSetlist?.Id ?? group.CurrentSetlistId, songId);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't save the current song: {ex.Message}");
			}
		}

		private async Task SaveSongSelectionAsync(GroupSummary group, SetlistEntry entry)
		{
			// Band sync off: the band's current song stays as it is.
			if (!groupSync)
			{
				return; // The band's current song stays as it is.
			}

			try
			{
				await service.SelectSongAsync(group.Id, entry);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't save the current song: {ex.Message}");
			}
		}

		/// <summary>How long an action may run before the loading indicator replaces the page.</summary>
		private static readonly TimeSpan LoadingDelay = TimeSpan.FromMilliseconds(300);

		/// <summary>
		/// Runs the action, with a loading indicator if it takes longer than <see cref="LoadingDelay"/>
		/// (so quick ones don't flash it), and shows the error (with a retry) if it fails.
		/// </summary>
		private async Task RunAsync(Func<Task> action)
		{
			var previous = page.Content;
			try
			{
				var task = action();
				// (The splash at start already says the app is busy.)
				if (await Task.WhenAny(task, Task.Delay(LoadingDelay)) != task && page.Content == previous && previous is not SplashView)
				{
					page.Content = new ProgressBar { IsIndeterminate = true, Width = 200, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
				}

				await task;
			}
			catch (Exception ex)
			{
				var retry = new Button { Content = L.T("Try again"), HorizontalAlignment = HorizontalAlignment.Center };
				retry.Click += (_, _) => _ = previous is null or SplashView ? StartAsync() : RunAsync(action);
				ShowMessage(L.T("Something went wrong. {0}", ex.Message), retry);
			}
		}

		private void ShowMessage(string message, Control? action = null)
		{
			var panel = new StackPanel { Spacing = 16, MaxWidth = 480, Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
			panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
			if (action != null)
			{
				panel.Children.Add(action);
			}

			page.Content = panel;
		}
	}
}
