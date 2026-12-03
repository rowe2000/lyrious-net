using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// The playback toolbar under the lyrics. At the left, the next song in the setlist, shown by
	/// name under a "Next" caption (tap to go to it); at the right, back to the start of the song, and play/pause for
	/// scrolling the lyrics by themselves, and before them the band icon that turns band sync on and off. It stays visible in focus mode. Icons are drawn as shapes, since the browser has
	/// no symbol fonts. While a media file plays in the app (see <see cref="ISoundStore"/>), a bar above
	/// shows where it is, with the time played and its length; dragging it (or clicking on it) moves
	/// the sound there.
	/// </summary>
	public sealed class PlaybackBar : UserControl
	{
		// A bar with a triangle pointing at it: back to the start.
		private static string RestartIcon => AppIcons.Load("restart");
		private static string PlayIcon => AppIcons.Load("play");
		private static string PauseIcon => AppIcons.Load("pause");
		// Slower and faster (the media file's speed): a turtle and a rabbit, side on.
		private static string TurtleIcon => AppIcons.Load("turtle");
		private static string RabbitIcon => AppIcons.Load("rabbit");

		private readonly Button restart = HomeView.IconButton(RestartIcon, L.T("Back to the start of the song"));

		// The bar and beat the song is at, e.g. "12.3" (see BarAndBeat): as wide for any bar, the digits
		// all the same width, so it doesn't jump as it counts.
		private readonly TextBlock barCounter = new()
		{
			Text = "–",
			FontSize = 20,
			FontWeight = FontWeight.SemiBold,
			FontFeatures = FontFeatureCollection.Parse("tnum"),
			MinWidth = 64,
			TextAlignment = TextAlignment.Center,
			// Only when turned on in Settings (see DisplaySettings.BarCounter).
			IsVisible = false,
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(4, 0),
		};
		// Looks at the bar and beat often enough to show each beat as it comes.
		private readonly Avalonia.Threading.DispatcherTimer barTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };

		/// <summary>
		/// Where the song is: its bar and the beat in it (both from 1), shown in the toolbar while it's on
		/// screen; null when it isn't known (e.g. stopped, for a song without time marks).
		/// </summary>
		public Func<(int Bar, int Beat)?>? BarAndBeat { get; set; }

		/// <summary>
		/// Where the song's media file would start and how long it is, while the media player is on but
		/// it doesn't play (where the lyrics are); null when that isn't known. Shown on the progress bar.
		/// </summary>
		public Func<(TimeSpan Position, TimeSpan Duration)?>? StoppedPlace { get; set; }
		private readonly Button playPause = HomeView.IconButton(PlayIcon, L.T("Scroll the lyrics"));
		// Where the next song would be, after the last song of a setlist.
		private readonly TextBlock noMoreSongs = new() { Text = L.T("No more songs"), FontSize = 14, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), IsVisible = false };
		// The next song as the right drawer shows it (see PageLayout.SongCard), smaller.
		// With the button's room above and below inside it, so the NEXT label beside it fills the button's height.
		private readonly ContentControl nextCard = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4) };
		private readonly Button next;
		// The next button's width, the same for every song (a long name is cut short with "…").
		private const double NextWidth = 232;
		// Whether there's a next song to show, and whether the button fits beside the tools at the right.
		private bool hasNext;
		private bool nextFits = true;
		// The room there is for the next button and the recording label.
		private double nextRoom = double.PositiveInfinity;

		// "REC" in white on a red circle, right of the next button, while this device records (only a sign,
		// nothing to press). As tall as the icon buttons (24-pixel icon plus 8 padding above and below).
		private const double RecordingSize = 40;
		private const double RecordingGap = 8;
		private readonly Border recordingLabel = new()
		{
			Width = RecordingSize,
			Height = RecordingSize,
			Margin = new Thickness(RecordingGap, 0, 0, 0),
			CornerRadius = new CornerRadius(RecordingSize / 2),
			Background = new SolidColorBrush(Color.Parse("#E81123")),
			VerticalAlignment = VerticalAlignment.Center,
			IsVisible = false,
			Child = new TextBlock
			{
				Text = L.T("REC"),
				FontSize = 13,
				FontWeight = FontWeight.Bold,
				Foreground = Brushes.White,
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center,
			},
		};
		private readonly LongClickToggleButton groupSync = new()
		{
			Content = new Path
			{
				// The band (as on the left drawer's Band item): band sync.
				Data = Geometry.Parse(AppIcons.Group),
				StrokeThickness = 2,
				StrokeLineCap = PenLineCap.Round,
				StrokeJoin = PenLineJoin.Round,
				Width = 24,
				Height = 24,
			},
			Background = Brushes.Transparent,
			BorderThickness = new Thickness(0),
			VerticalAlignment = VerticalAlignment.Center,
		};

		// The MIDI page: the keyboard's sounds, to choose the song's (see MidiSoundsView); only while MIDI is on (see MidiModule).
		private readonly Button midi = HomeView.IconButton(AppIcons.Midi, L.T("MIDI setup"));

		// The media file playing: where it is (drag to move it), the time played and its length.
		// A 4-pixel track filled up to where the sound is, without a handle; pressed or dragged anywhere
		// on it (a taller strip, so it's easy to hit), the sound goes there.
		private const double TrackHeight = 4;
		private readonly Border progressTrack = new() { Height = TrackHeight, CornerRadius = new CornerRadius(TrackHeight / 2), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.35 };
		private readonly Border progressFill = new() { Height = TrackHeight, CornerRadius = new CornerRadius(TrackHeight / 2), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
		private readonly Panel progress = new() { Height = 20, Background = Brushes.Transparent, Margin = new Thickness(8, 0), Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
		// The sound's length (seconds), and where the bar shows it is (0 to 1).
		private double progressSeconds;
		private double progressShare;
		private readonly TextBlock played = new() { FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, MinWidth = 40, TextAlignment = TextAlignment.Right };
		private readonly TextBlock total = new() { FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, MinWidth = 40 };
		private readonly DockPanel progressRow = new() { IsVisible = false, Margin = new Thickness(4, 0, 4, 0) };
		private readonly DispatcherTimer progressTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
		// The media file's speed and pitch, a step at a time: slower and faster (5 %), lower and higher
		// (a semitone); between each pair what it is now, which resets it (as recorded) when clicked.
		private const double SpeedStep = 0.05;
		private readonly Button slower = HomeView.IconButton(TurtleIcon, L.T("Slower"));
		private readonly Button faster = HomeView.IconButton(RabbitIcon, L.T("Faster"));
		private readonly Button lower = SignButton(AppIcons.Load("flat"), L.T("Lower"));
		private readonly Button higher = SignButton(AppIcons.Load("sharp"), L.T("Higher"));
		private readonly Button speedValue = ValueButton(44);
		private readonly Button pitchValue = ValueButton(30);

		// The media player is on for the song shown: its progress shows also while it doesn't play.
		private bool mediaOn;

		// Set while the bar is pressed (and dragged), or swiped with two fingers.
		private bool draggingProgress;

		// A two-finger swipe (touchpad) over the bar moves it like a drag; the sound goes there once the
		// swipe has settled. One wheel step is as far as dragging this many pixels.
		private const double SwipeStep = 50;
		private readonly DispatcherTimer swipeSettle = new() { Interval = TimeSpan.FromMilliseconds(250) };

		/// <summary>Raised when the user turns band sync on (true) or off (false).</summary>
		public event Action<bool>? GroupSyncToggled;

		/// <summary>
		/// Raised on a longclick of the band icon: band sync on, sending this member's setlist and song to
		/// the band (instead of taking the band's). The band icon isn't toggled; call <see cref="SetGroupSync"/>.
		/// </summary>
		public event Action? GroupSyncSendRequested;

		/// <summary>Raised when the user wants the lyrics back at the start of the song.</summary>
		public event Action? RestartRequested;

		/// <summary>Raised when the user wants the next song in the setlist.</summary>
		public event Action? NextRequested;

		/// <summary>Raised when the user presses play/pause.</summary>
		public event Action? PlayPauseRequested;

		/// <summary>Raised with the MIDI button when it's pressed: the MIDI setup is wanted (in a popup from it).</summary>
		public event Action<Control>? MidiRequested;

		public PlaybackBar()
		{
			// The size of the app's other icon buttons.
			ToolbarSize(restart);
			ToolbarSize(playPause);

			// As tall as the icon buttons (24-pixel icon plus 8 padding above and below).
			next = new Button
			{
				// "NEXT" standing up at the left in the highlight colour, then the next song as in the right
				// drawer (see SetNextSong), smaller.
				Content = NextContent(),
				MinHeight = 40,
				Width = NextWidth,
				// No room at the left: the NEXT label starts at the edge.
				Padding = new Thickness(0, 0, 8, 0),
				HorizontalAlignment = HorizontalAlignment.Left,
				// The song the button's whole width: tempo, beat, key and transpose at its right edge.
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
				VerticalContentAlignment = VerticalAlignment.Center,
				// A little darker than the toolbar (a shade of black over it, in both themes), so it
				// stands out as a button.
				Background = new SolidColorBrush(Color.FromArgb(0x28, 0, 0, 0)),
				BorderThickness = new Thickness(0),
			};
			// Pointed at (and pressed): black in the dark theme, white in the light one.
			foreach (var (theme, colour) in new[] { (Avalonia.Styling.ThemeVariant.Dark, Colors.Black), (Avalonia.Styling.ThemeVariant.Light, Colors.White) })
			{
				next.Resources.ThemeDictionaries[theme] = new ResourceDictionary
				{
					["ButtonBackgroundPointerOver"] = new SolidColorBrush(colour),
					["ButtonBackgroundPressed"] = new SolidColorBrush(colour),
				};
			}

			restart.Click += (_, _) => RestartRequested?.Invoke();
			next.Click += (_, _) => NextRequested?.Invoke();
			playPause.Click += (_, _) => PlayPauseRequested?.Invoke();
			SetNextSong(null);

			// Band sync: checked, it's filled with the highlight colour (the toggle's own checked look).
			ToolbarSize(groupSync);
			ShowGroupSync();
			groupSync.LongClick += () => GroupSyncSendRequested?.Invoke();
			groupSync.IsCheckedChanged += (_, _) =>
			{
				ShowGroupSync();
				if (!settingGroupSync)
				{
					GroupSyncToggled?.Invoke(groupSync.IsChecked == true);
				}
			};

			// Play at the far right with back-to-start just left of it; the next song fills the rest from the left.
			DockPanel.SetDock(playPause, Dock.Right);
			DockPanel.SetDock(restart, Dock.Right);
			// The bar counter between back to start and band sync (docked from the right edge in, as they are).
			DockPanel.SetDock(barCounter, Dock.Right);
			DockPanel.SetDock(groupSync, Dock.Right);
			// The MIDI setup, just left of the band icon (while MIDI is on, here or on another device).
			DockPanel.SetDock(midi, Dock.Right);
			midi.Margin = new Thickness(4, 0, 0, 0);
			midi.Click += (_, _) => MidiRequested?.Invoke(midi);
			void ShowMidi() => Dispatcher.UIThread.Post(() => midi.IsVisible = MidiModule.Enabled);
			ShowMidi();
			midi.AttachedToVisualTree += (_, _) =>
			{
				MidiModule.EnabledChanged += ShowMidi;
				UserSettings.Changed += ShowMidi;
				ShowMidi();
			};
			midi.DetachedFromVisualTree += (_, _) =>
			{
				MidiModule.EnabledChanged -= ShowMidi;
				UserSettings.Changed -= ShowMidi;
			};
			restart.Margin = new Thickness(4, 0);
			// The next button only where it fits whole (else it's left out: the tools come first).
			ToolTip.SetTip(recordingLabel, L.T("Recording now"));
			Avalonia.Automation.AutomationProperties.SetName(recordingLabel, L.T("Recording now"));
			var nextSlot = new Panel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { next, noMoreSongs, recordingLabel } } } };
			nextSlot.SizeChanged += (_, e) =>
			{
				nextRoom = e.NewSize.Width;
				nextFits = nextRoom >= NextWidth;
				ShowNext();
			};
			barTimer.Tick += (_, _) => ShowBarAndBeat();
			var row = new DockPanel { Children = { playPause, restart, barCounter, groupSync, midi, nextSlot } };

			// The media file's progress above the buttons, while one plays: slower and faster at the left,
			// lower and higher at the right, the time played and the length beside the bar.
			slower.Padding = faster.Padding = new Thickness(4);
			foreach (var control in new Control[] { slower, speedValue, faster, played })
			{
				DockPanel.SetDock(control, Dock.Left);
				progressRow.Children.Add(control);
			}

			// Docked from the right edge in: higher, the pitch, lower.
			foreach (var control in new Control[] { higher, pitchValue, lower })
			{
				DockPanel.SetDock(control, Dock.Right);
				progressRow.Children.Add(control);
			}

			DockPanel.SetDock(total, Dock.Right);
			progressRow.Children.Add(total);
			progressRow.Children.Add(progress);
			slower.Click += (_, _) => ChangeSpeed(-1);
			faster.Click += (_, _) => ChangeSpeed(1);
			lower.Click += (_, _) => ChangePitch(-1);
			higher.Click += (_, _) => ChangePitch(1);
			speedValue.Click += (_, _) => ResetSpeed();
			pitchValue.Click += (_, _) => ResetPitch();
			Avalonia.Automation.AutomationProperties.SetName(progress, L.T("Where the sound is"));
			progressTrack.Bind(Border.BackgroundProperty, progressTrack.GetResourceObservable(LyriousTheme.ForegroundBrush));
			progressFill.Bind(Border.BackgroundProperty, progressFill.GetResourceObservable("AccentButtonBackground"));
			progress.Children.Add(progressTrack);
			progress.Children.Add(progressFill);
			progress.SizeChanged += (_, _) => ShowShare();
			// While pressed and dragged, the bar and the time show where it would go; let go, it goes there.
			progress.PointerPressed += (_, e) =>
			{
				draggingProgress = true;
				e.Pointer.Capture(progress);
				DragTo(e);
				e.Handled = true;
			};
			progress.PointerMoved += (_, e) =>
			{
				if (draggingProgress)
				{
					DragTo(e);
				}
			};
			progress.PointerReleased += (_, e) =>
			{
				if (!draggingProgress)
				{
					return;
				}

				DragTo(e);
				draggingProgress = false;
				e.Pointer.Capture(null);
				Seek();
			};
			progress.PointerCaptureLost += (_, _) => draggingProgress = false;
			progress.PointerWheelChanged += (_, e) =>
			{
				// Sideways (two fingers left or right); an up or down swipe or wheel counts too.
				var delta = Math.Abs(e.Delta.X) >= Math.Abs(e.Delta.Y) ? e.Delta.X : -e.Delta.Y;
				var width = progress.Bounds.Width;
				if (delta == 0 || width <= 0 || progressSeconds <= 0)
				{
					return;
				}

				e.Handled = true;
				draggingProgress = true;
				progressShare = Math.Clamp(progressShare + delta * SwipeStep / width, 0, 1);
				ShowShare();
				played.Text = Time(TimeSpan.FromSeconds(progressShare * progressSeconds));
				swipeSettle.Stop();
				swipeSettle.Start();
			};
			swipeSettle.Tick += (_, _) =>
			{
				swipeSettle.Stop();
				draggingProgress = false;
				Seek();
			};
			progressTimer.Tick += (_, _) => ShowProgress();

			var bar = new Border { Padding = new Thickness(4), Child = new StackPanel { Children = { progressRow, row } } };
			bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable(LyriousTheme.CardBrush));
			Content = bar;
		}

		protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
		{
			base.OnAttachedToVisualTree(e);
			DisplaySettings.BarCounterChanged += OnBarCounterSetting;
			UserSettings.Changed += OnBarCounterSetting;
			PlayRecorder.RecordingChanged += OnRecordingChanged;
			ShowRecording();
			if (App.SoundStore is { } sounds)
			{
				sounds.PlayingChanged += OnSoundChanged;
			}

			ShowProgress();
			OnBarCounterSetting();
		}

		/// <summary>The bar counter shown or not, as the member's setting says (see <see cref="DisplaySettings.BarCounter"/>); counting only while shown.</summary>
		private void OnBarCounterSetting() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
		{
			barCounter.IsVisible = DisplaySettings.BarCounter;
			if (barCounter.IsVisible && VisualRoot != null)
			{
				ShowBarAndBeat();
				barTimer.Start();
			}
			else
			{
				barTimer.Stop();
			}
		});

		/// <summary>The bar and beat now (see <see cref="BarAndBeat"/>), as "bar.beat", or a dash when it isn't known.</summary>
		private void ShowBarAndBeat()
		{
			var now = BarAndBeat?.Invoke();
			var text = now is { } at ? $"{at.Bar}.{at.Beat}" : "–";
			if (barCounter.Text == text)
			{
				return;
			}

			barCounter.Text = text;
			barCounter.Opacity = now != null ? 1 : 0.5;
			ToolTip.SetTip(barCounter, now is { } shown ? L.T("Bar {0}, beat {1}", shown.Bar, shown.Beat) : L.T("Bar and beat: shown while the song plays"));
		}

		protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
		{
			base.OnDetachedFromVisualTree(e);
			DisplaySettings.BarCounterChanged -= OnBarCounterSetting;
			UserSettings.Changed -= OnBarCounterSetting;
			PlayRecorder.RecordingChanged -= OnRecordingChanged;
			barTimer.Stop();
			if (App.SoundStore is { } sounds)
			{
				sounds.PlayingChanged -= OnSoundChanged;
			}

			progressTimer.Stop();
			swipeSettle.Stop();
			draggingProgress = false;
		}

		// Raised on any thread.
		private void OnRecordingChanged() => Dispatcher.UIThread.Post(ShowRecording);

		/// <summary>Shows the red recording label while this device records.</summary>
		private void ShowRecording()
		{
			recordingLabel.IsVisible = PlayRecorder.IsRecordingNow;
			ShowNext();
		}

		// Raised on any thread.
		private void OnSoundChanged() => Dispatcher.UIThread.Post(ShowProgress);

		/// <summary>
		/// Shows the media file playing in the app, where it is and how long it is; hidden (and not
		/// followed) while none plays. Left alone while its thumb is dragged.
		/// </summary>
		private void ShowProgress()
		{
			var sounds = App.SoundStore;
			var playing = sounds?.Playing != null;
			var duration = playing ? sounds!.Duration : null;
			var position = playing ? sounds!.Position : null;
			// Followed while a sound plays (its length may only be known a moment after it starts), and
			// while the media player is on, as the lyrics are scrolled (where the sound would start).
			progressTimer.IsEnabled = (playing || mediaOn) && IsAttachedToVisualTree();
			var known = duration is { TotalSeconds: > 0 } && position != null;
			progressRow.IsVisible = known || mediaOn;
			if (!progressRow.IsVisible || draggingProgress)
			{
				return;
			}

			if (!known)
			{
				// On, but not playing (yet): where it would start (where the lyrics are), when that's
				// known, else at the start. It can be moved along only while it plays.
				ShowTuning();
				var place = StoppedPlace?.Invoke();
				progressSeconds = 0;
				progressShare = place is { } at && at.Duration.TotalSeconds > 0 ? Math.Clamp(at.Position / at.Duration, 0, 1) : 0;
				ShowShare();
				played.Text = Time(place?.Position ?? TimeSpan.Zero);
				total.Text = place is { } shown ? Time(shown.Duration) : "";
				return;
			}

			ShowTuning();
			progressSeconds = duration!.Value.TotalSeconds;
			progressShare = Math.Clamp(position!.Value.TotalSeconds / progressSeconds, 0, 1);
			ShowShare();
			played.Text = Time(position.Value);
			total.Text = Time(duration.Value);
		}

		private bool IsAttachedToVisualTree() => TopLevel.GetTopLevel(this) != null;

		/// <summary>Moves the media file playing to where the bar is.</summary>
		private void Seek()
		{
			App.SoundStore?.Seek(TimeSpan.FromSeconds(progressShare * progressSeconds));
			ShowProgress();
		}

		/// <summary>Shows the media player's progress, speed and pitch for the song (on), also while it doesn't play; or only while a sound plays (off).</summary>
		public void SetMediaOn(bool on)
		{
			mediaOn = on;
			ShowNext();
			ShowProgress();
		}

		/// <summary>
		/// A button with a sign on it, as big as the icon buttons: the sharp (higher) or the flat (lower), as
		/// they're drawn in the capo icon (same size and lines).
		/// </summary>
		private static Button SignButton(string icon, string description)
		{
			var button = HomeView.IconButton(icon, description);
			button.Width = 32;
			button.Height = 32;
			button.Padding = new Thickness(4);
			button.HorizontalContentAlignment = HorizontalAlignment.Center;
			button.VerticalContentAlignment = VerticalAlignment.Center;
			button.VerticalAlignment = VerticalAlignment.Center;
			return button;
		}

		/// <summary>The speed or pitch now, between its buttons; clicked, it's set back to as recorded.</summary>
		private static Button ValueButton(double minWidth) => new()
		{
			Content = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
			MinWidth = minWidth,
			Height = 32,
			Padding = new Thickness(2, 0),
			HorizontalContentAlignment = HorizontalAlignment.Center,
			VerticalContentAlignment = VerticalAlignment.Center,
			Background = Brushes.Transparent,
			BorderThickness = new Thickness(0),
			VerticalAlignment = VerticalAlignment.Center,
		};

		private void ResetSpeed()
		{
			if (App.SoundStore is { CanChangeSpeed: true } sounds)
			{
				sounds.Speed = 1;
				MediaState.SaveTuning(sounds);
				ShowTuning();
			}
		}

		private void ResetPitch()
		{
			if (App.SoundStore is { CanChangePitch: true } sounds)
			{
				sounds.Pitch = 0;
				MediaState.SaveTuning(sounds);
				ShowTuning();
			}
		}

		/// <summary>A step slower (-1) or faster (1), within what the sound files can do.</summary>
		private void ChangeSpeed(int direction)
		{
			if (App.SoundStore is { CanChangeSpeed: true } sounds)
			{
				sounds.Speed = Math.Clamp(Math.Round(sounds.Speed / SpeedStep + direction) * SpeedStep, SoundTuning.MinSpeed, SoundTuning.MaxSpeed);
				MediaState.SaveTuning(sounds);
				ShowTuning();
			}
		}

		/// <summary>A semitone lower (-1) or higher (1), within what the sound files can do.</summary>
		private void ChangePitch(int direction)
		{
			if (App.SoundStore is { CanChangePitch: true } sounds)
			{
				sounds.Pitch = Math.Clamp(Math.Round(sounds.Pitch) + direction, SoundTuning.MinPitch, SoundTuning.MaxPitch);
				MediaState.SaveTuning(sounds);
				ShowTuning();
			}
		}

		/// <summary>The speed and pitch buttons (those the sound files can change), what they are now, and how far they can go.</summary>
		private void ShowTuning()
		{
			var sounds = App.SoundStore;
			var speed = sounds?.Speed ?? 1;
			var pitch = Math.Round(sounds?.Pitch ?? 0);
			slower.IsVisible = faster.IsVisible = speedValue.IsVisible = sounds?.CanChangeSpeed == true;
			lower.IsVisible = higher.IsVisible = pitchValue.IsVisible = sounds?.CanChangePitch == true;
			slower.IsEnabled = speed > SoundTuning.MinSpeed + 0.001;
			faster.IsEnabled = speed < SoundTuning.MaxSpeed - 0.001;
			lower.IsEnabled = pitch > SoundTuning.MinPitch;
			higher.IsEnabled = pitch < SoundTuning.MaxPitch;
			// As recorded: dimmer, and nothing to reset.
			var speedChanged = Math.Abs(speed - 1) > 0.001;
			((TextBlock)speedValue.Content!).Text = SoundTuning.DescribeSpeed(speed);
			((TextBlock)pitchValue.Content!).Text = pitch == 0 ? "0" : pitch.ToString("+0;-0");
			speedValue.Opacity = speedChanged ? 1 : 0.6;
			pitchValue.Opacity = pitch != 0 ? 1 : 0.6;
			Describe(speedValue, speedChanged ? L.T("Speed {0}: click for as recorded", SoundTuning.DescribeSpeed(speed)) : L.T("Speed as recorded"));
			Describe(pitchValue, pitch != 0 ? L.T("Pitch {0}: click for as recorded", SoundTuning.DescribePitch(pitch).ToLowerInvariant()) : L.T("Pitch as recorded"));
			Describe(slower, L.T("Slower (now {0})", SoundTuning.DescribeSpeed(speed)));
			Describe(faster, L.T("Faster (now {0})", SoundTuning.DescribeSpeed(speed)));
			Describe(lower, L.T("A semitone lower (now {0})", SoundTuning.DescribePitch(pitch).ToLowerInvariant()));
			Describe(higher, L.T("A semitone higher (now {0})", SoundTuning.DescribePitch(pitch).ToLowerInvariant()));

			static void Describe(Control control, string text)
			{
				ToolTip.SetTip(control, text);
				Avalonia.Automation.AutomationProperties.SetName(control, text);
			}
		}

		/// <summary>Fills the track up to <see cref="progressShare"/>.</summary>
		private void ShowShare() => progressFill.Width = Math.Max(0, progress.Bounds.Width * progressShare);

		/// <summary>The bar and the time show where the pointer is on it (while it's pressed).</summary>
		private void DragTo(Avalonia.Input.PointerEventArgs e)
		{
			var width = progress.Bounds.Width;
			if (width <= 0 || progressSeconds <= 0)
			{
				return;
			}

			progressShare = Math.Clamp(e.GetPosition(progress).X / width, 0, 1);
			ShowShare();
			played.Text = Time(TimeSpan.FromSeconds(progressShare * progressSeconds));
		}

		/// <summary>"1:05", or "1:02:05" from an hour.</summary>
		private static string Time(TimeSpan time)
			=> time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{(int)time.TotalMinutes}:{time.Seconds:00}";

		/// <summary>
		/// Sizes a toolbar icon button: the icon in a 24-pixel box (so every icon keeps its proportions
		/// and line width), with 8 padding, like the app's other icon buttons.
		/// </summary>
		private static void ToolbarSize(Button button)
		{
			button.Padding = new Thickness(8);
			if (button.Content is Path icon)
			{
				// Detach the icon from the button first: a control can only have one parent.
				button.Content = null;
				button.Content = new Viewbox { Width = 24, Height = 24, Child = icon };
			}
		}

		/// <summary>The band sync button, e.g. for a popup about it.</summary>
		public Control GroupSyncButton => groupSync;

		/// <summary>Shows whether band sync is on, without raising <see cref="GroupSyncToggled"/>.</summary>
		public void SetGroupSync(bool on)
		{
			if ((groupSync.IsChecked == true) == on)
			{
				return;
			}

			settingGroupSync = true;
			groupSync.IsChecked = on;
			settingGroupSync = false;
		}

		// Set while SetGroupSync changes the toggle, so it isn't reported as the user's change.
		private bool settingGroupSync;

		/// <summary>The band icon's colour (readable on the highlight when on) and its description.</summary>
		private void ShowGroupSync()
		{
			var on = groupSync.IsChecked == true;
			var icon = groupSync.Content is Viewbox { Child: Path inBox } ? inBox : (Path)groupSync.Content!;
			icon.Bind(Shape.StrokeProperty, icon.GetResourceObservable(on ? "ToggleButtonForegroundChecked" : LyriousTheme.ForegroundBrush));
			var description = on
				? L.T("Group sync is on: following and sending the group's song, setlist and play/stop. Tap to turn off; hold to send your setlist and song to the group.")
				: L.T("Group sync is off: not following or sending the group's song, setlist and play/stop. Tap to turn on and take the group's; hold to turn on and send yours.");
			ToolTip.SetTip(groupSync, description);
			Avalonia.Automation.AutomationProperties.SetName(groupSync, on ? L.T("Group sync on") : L.T("Group sync off"));
		}

		/// <summary>Shows play or pause, for whether the lyrics are scrolling.</summary>
		public void SetPlaying(bool playing)
		{
			var icon = playPause.Content is Viewbox { Child: Path inBox } ? inBox : (Path)playPause.Content!;
			icon.Data = Geometry.Parse(playing ? PauseIcon : PlayIcon);
			var description = playing ? L.T("Stop scrolling") : L.T("Scroll the lyrics");
			ToolTip.SetTip(playPause, description);
			Avalonia.Automation.AutomationProperties.SetName(playPause, description);
		}

		/// <summary>The next button's content: the NEXT label, the button's whole height, and the next song beside it.</summary>
		private Control NextContent()
		{
			return new DockPanel { Children = { NextLabel(nextCard), nextCard } };
		}

		/// <summary>
		/// "NEXT", read from the bottom up, bold in the colour for text on the highlight (white on the
		/// purple) on the highlight colour: what the button is; clear while the button can be used, dimmed
		/// when it can't. The button's whole height: the song's two lines with the
		/// room above and below them (<paramref name="song"/>'s margin), the text scaled to fill it.
		/// </summary>
		private static Control NextLabel(Control song)
		{
			var text = new TextBlock
			{
				Text = L.T("Next").ToUpper(System.Globalization.CultureInfo.CurrentCulture),
				FontWeight = FontWeight.Bold,
			};
			// As the highlighted buttons' text (see ColorSettings): black or white, whichever reads better on it.
			text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("AccentButtonForeground"));
			text.PropertyChanged += (_, e) =>
			{
				if (e.Property == IsEffectivelyEnabledProperty)
				{
					text.Opacity = text.IsEffectivelyEnabled ? 1 : 0.4;
				}
			};
			var label = new Border
			{
				Padding = new Thickness(2, 3),
				CornerRadius = new CornerRadius(3),
				Child = new Viewbox
				{
					Stretch = Stretch.Uniform,
					Child = new LayoutTransformControl { LayoutTransform = new RotateTransform(-90), Child = text },
				},
				VerticalAlignment = VerticalAlignment.Center,
				Margin = new Thickness(0, 0, 6, 0),
			};
			label.Bind(Border.BackgroundProperty, label.GetResourceObservable("AccentButtonBackground"));
			// From the song (not the button, which grows with the label): a set height, so the text is scaled up to it.
			song.SizeChanged += (_, e) =>
			{
				if (e.HeightChanged && e.NewSize.Height > 0)
				{
					label.Height = e.NewSize.Height + song.Margin.Top + song.Margin.Bottom;
				}
			};
			DockPanel.SetDock(label, Dock.Left);
			return label;
		}

		// Whether "No more songs" is due in the next button's place (after a setlist's last song).
		private bool lastInSetlist;

		/// <summary>
		/// The next button shows when there's a next song and it fits whole, but not while the media player
		/// is on (its progress has the room then); "No more songs" likewise.
		/// </summary>
		private void ShowNext()
		{
			next.IsVisible = hasNext && nextFits && !mediaOn;
			// A little narrower when the recording label needs some of its room.
			next.Width = recordingLabel.IsVisible && nextFits ? Math.Min(NextWidth, nextRoom - RecordingSize - RecordingGap) : NextWidth;
			noMoreSongs.IsVisible = !hasNext && lastInSetlist && !mediaOn;
		}

		/// <summary>Greys out the next song while playing: the song can't be changed then.</summary>
		public void SetNextAllowed(bool allowed)
		{
			next.IsEnabled = allowed;
		}

		/// <summary>
		/// Shows the next song as the right drawer does: its name, and under it its tags and its tempo,
		/// beat and key (the key moved by the member's own transpose, with its value beside it). After the last song of a setlist
		/// "No more songs" is shown there instead; for a song shown from the songbook, nothing.
		/// </summary>
		/// <param name="nextSong">The next song; none, nothing (or "No more songs").</param>
		/// <param name="lastInSetlist">The current song is the setlist's last: "No more songs" is shown instead.</param>
		public void SetNextSong(SongDetails? nextSong, bool lastInSetlist = false)
		{
			var nextSongName = nextSong?.Name;
			hasNext = nextSong != null;
			this.lastInSetlist = lastInSetlist;
			ShowNext();
			nextCard.Content = nextSong == null ? null : PageLayout.SongCard(nextSong, 14, 11, 9, tagsOnOneLine: true);
			// No tooltip (the button shows it all); its name for screen readers.
			var description = nextSongName == null ? L.T("Next song") : L.T("Next song: {0}", nextSongName);
			Avalonia.Automation.AutomationProperties.SetName(next, description);
		}
	}
}
