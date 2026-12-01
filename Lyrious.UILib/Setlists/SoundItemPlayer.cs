using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// Plays a sound file from an item in a list (Sessions, Sound files) in the app: a play button that
	/// turns into a pause button while it plays (played again, it goes on from where it was paused), and
	/// a thin bar along the bottom of the item that shows how far it has played; dragging along the bar
	/// moves there. One sound plays at a time: starting another stops this one (forgetting where it was
	/// paused), and the bar shows at the other item instead. A file that isn't on this device yet (only
	/// on the server) shows a download button instead: pressed, it's downloaded and kept here, and then
	/// it's a play button. An item can be a part of a file (a song in a session's recording): it plays
	/// from where the part starts to where it stops, and the bar shows only that part.
	/// </summary>
	internal sealed class SoundItemPlayer
	{
		private static string PlayIcon => AppIcons.Load("sound-play");
		private static string PauseIcon => AppIcons.Load("sound-pause");
		private static string DownloadIcon => AppIcons.Load("sound-download");

		// The ids of the sound files on this device, listed once for all the items shown at a time (see NeedsDownloadAsync).
		private static (ISoundStore Sounds, DateTime At, Task<HashSet<string>> Ids)? here;

		// Whether it has to be downloaded before it plays (it isn't on this device).
		private bool needsDownload;

		/// <summary>Raised when it has been downloaded and kept on this device (see the download button).</summary>
		public event Action? Downloaded;

		// The sound paused (by its item's key, see key), where in the file, and how long the file is: one
		// at a time, as one plays at a time, and kept while the list is made anew (e.g. when a file reaches the server).
		private static (string Key, TimeSpan At, TimeSpan? Duration)? paused;

		// The item that started the sound playing now (its file and key, and whether it plays the whole
		// file): several items can play parts of the same file, and only the one started shows as playing;
		// while the whole file plays (a session), the part it's in shows as playing too, and while a part
		// plays, the item of the whole file (the session's) shows as playing, at that place in it.
		private static (string Id, string Key, bool Whole)? started;

		// Whether the button showed as playing when last shown, so a part shows as playing as the whole file reaches it.
		private bool shownPlaying;

		private readonly ISoundStore sounds;
		private readonly string id;
		// The part of the file it plays (seconds from the file's start; no stop: to the file's end).
		private readonly double start;
		private readonly double? stop;
		// The item among others playing the same file: the file and its part.
		private readonly string key;
		private readonly Func<Task<bool>> play;
		private readonly string playTip;
		private readonly Path icon;
		// The download button's line icon, if not the filled arrow; and the icon's fill while it's filled.
		private readonly string? downloadIcon;
		private IDisposable? fill;
		// How far it has played, while it plays (it's played on the sound store's own thread).
		private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
		// The room for dragging along the bar: taller than the bar, so a finger finds it.
		private readonly Border dragArea;
		private bool dragging;

		/// <summary>The play button (a pause button while this sound plays).</summary>
		public Button Button { get; }

		/// <summary>The bar along the bottom of the item: how far the sound has played; shown while it plays or is paused.</summary>
		public ProgressBar Progress { get; } = new()
		{
			Minimum = 0,
			Maximum = 1,
			Height = 3,
			MinHeight = 3,
			CornerRadius = new CornerRadius(0),
			VerticalAlignment = VerticalAlignment.Bottom,
			IsHitTestVisible = false,
		};

		/// <param name="sounds">The device's sound files, which play them.</param>
		/// <param name="id">The sound file's id.</param>
		/// <param name="playTip">The play button's tooltip, e.g. "Play the band's recording of it".</param>
		/// <param name="play">
		/// Starts it (e.g. fetching it from the server first when it isn't on this device); false when it
		/// can't be had. Null: the sound store plays it straight away.
		/// </param>
		/// <param name="needsDownload">
		/// Whether it isn't on this device, so it's downloaded first (with the download button); null: looked up
		/// on this device when it's shown; false: it's here.
		/// </param>
		/// <param name="start">Where in the file it starts playing (seconds; a song in a session's recording).</param>
		/// <param name="stop">Where in the file it stops playing (seconds); null: at the file's end.</param>
		/// <param name="downloadIcon">
		/// A line icon for the download button instead of the filled arrow (e.g. the sync arrows, as Sessions
		/// shows it); null for the arrow.
		/// </param>
		public SoundItemPlayer(ISoundStore sounds, string id, string playTip, Func<Task<bool>>? play = null, bool? needsDownload = false, double? start = null, double? stop = null, string? downloadIcon = null)
		{
			this.downloadIcon = downloadIcon;
			this.needsDownload = needsDownload == true;
			this.sounds = sounds;
			this.id = id;
			this.start = Math.Max(0, start ?? 0);
			this.stop = stop is { } end && end > this.start ? end : null;
			key = FormattableString.Invariant($"{id}#{this.start},{this.stop}");
			this.playTip = playTip;
			this.play = play ?? (() => sounds.PlayAsync(id));
			Button = HomeView.IconButton(PlayIcon, playTip);
			Button.VerticalAlignment = VerticalAlignment.Center;
			icon = (Path)Button.Content!;
			// Filled, as a player's play and pause buttons are (not a line icon for the download, see ShowPlaying).
			fill = icon.Bind(Shape.FillProperty, icon.GetObservable(Avalonia.Controls.Documents.TextElement.ForegroundProperty));
			icon.Width = icon.Height = 18;
			icon.Stretch = Stretch.Uniform;

			dragArea = new Border
			{
				Background = Brushes.Transparent,
				Height = 16,
				VerticalAlignment = VerticalAlignment.Bottom,
				Cursor = new Cursor(StandardCursorType.Hand),
				IsVisible = false,
				Child = Progress,
			};
			ToolTip.SetTip(dragArea, L.T("Drag to move in the sound"));
			dragArea.PointerPressed += (_, e) =>
			{
				dragging = true;
				e.Pointer.Capture(dragArea);
				e.Handled = true;
				DragTo(e);
			};
			dragArea.PointerMoved += (_, e) =>
			{
				if (dragging)
				{
					DragTo(e);
				}
			};
			dragArea.PointerReleased += (_, e) =>
			{
				if (!dragging)
				{
					return;
				}

				dragging = false;
				e.Pointer.Capture(null);
				e.Handled = true;
				MoveTo(DragTo(e));
			};
			dragArea.PointerCaptureLost += (_, _) => dragging = false;

			timer.Tick += (_, _) => ShowProgress();
			void OnPlayingChanged() => Dispatcher.UIThread.Post(ShowPlaying);
			Button.AttachedToVisualTree += (_, _) =>
			{
				sounds.PlayingChanged += OnPlayingChanged;
				ShowPlaying();
			};
			if (needsDownload == null)
			{
				_ = LookUpAsync();
			}
			Button.DetachedFromVisualTree += (_, _) =>
			{
				sounds.PlayingChanged -= OnPlayingChanged;
				timer.Stop();
			};
			Button.Click += async (_, _) => await ToggleAsync();
		}

		/// <summary>
		/// Whether this sound is the one playing in the app (started by this item, when another item of the
		/// same file could have started it).
		/// </summary>
		private bool IsPlaying => sounds.Playing == id
			&& (started is not { } s || s.Id != id || s.Key == key || IsWhole || s.Whole && InPart(sounds.Position));

		/// <summary>Whether it plays the whole file (not a part of it).</summary>
		private bool IsWhole => start <= 0 && stop == null;

		/// <summary>Whether the place in the file is in the part it plays.</summary>
		private bool InPart(TimeSpan? position)
			=> position is { } at && at.TotalSeconds >= start && (stop is not { } end || at.TotalSeconds < end);

		/// <summary>Where this sound was paused (and how long its file is); null when it isn't paused.</summary>
		private (TimeSpan At, TimeSpan? Duration)? Paused => paused is { } p && p.Key == key ? (p.At, p.Duration) : null;

		/// <summary>How long the part it plays is, in a file of the given length; null when that isn't known.</summary>
		private TimeSpan? PartLength(TimeSpan? duration)
			=> (stop is { } end ? TimeSpan.FromSeconds(end) : duration) is { } until && until.TotalSeconds > start ? until - TimeSpan.FromSeconds(start) : null;

		/// <summary>Whether it's on this device: the download button when it isn't.</summary>
		private async Task LookUpAsync()
		{
			try
			{
				needsDownload = !(await IdsHereAsync(sounds)).Contains(id);
			}
			catch (Exception ex)
			{
				// Then it's fetched when it's played, as before.
				System.Diagnostics.Debug.WriteLine($"Couldn't list the sound files: {ex.Message}");
			}

			ShowPlaying();
		}

		/// <summary>The ids of the sound files on this device: listed once for the items shown together (a second), not by each.</summary>
		private static Task<HashSet<string>> IdsHereAsync(ISoundStore sounds)
		{
			if (here is { } listed && listed.Sounds == sounds && DateTime.UtcNow - listed.At < TimeSpan.FromSeconds(1))
			{
				return listed.Ids;
			}

			var ids = ListIdsAsync(sounds);
			here = (sounds, DateTime.UtcNow, ids);
			return ids;
		}

		private static async Task<HashSet<string>> ListIdsAsync(ISoundStore sounds)
			=> (await sounds.ListAsync()).Select(sound => sound.Id).ToHashSet();

		/// <summary>Downloads it from the server and keeps it on this device; then it's a play button.</summary>
		private async Task DownloadAsync()
		{
			Button.IsEnabled = false;
			ToolTip.SetTip(Button, L.T("Downloading…"));
			dragArea.IsVisible = true;
			Progress.IsIndeterminate = true;
			try
			{
				if (await SoundSync.FetchAsync(id))
				{
					needsDownload = false;
					here = null; // Listed again next time, with this one.
					Downloaded?.Invoke();
				}
				else
				{
					Tell(L.T("The sound file isn't on the server (yet)."));
				}
			}
			catch (Exception ex)
			{
				Tell(L.T("Couldn't download it. {0}", ex.Message));
			}
			finally
			{
				Button.IsEnabled = true;
				Progress.IsIndeterminate = false;
				ShowPlaying();
			}
		}

		/// <summary>Pauses it while it plays; otherwise plays it (stopping any other), from where it was paused; downloads it first when it isn't here.</summary>
		private async Task ToggleAsync()
		{
			if (needsDownload && !IsPlaying)
			{
				await DownloadAsync();
				return;
			}

			if (IsPlaying)
			{
				// Kept before stopping: the stop shows the item as it is then.
				paused = (key, sounds.Position ?? TimeSpan.FromSeconds(start), sounds.Duration);
				sounds.Stop();
				return;
			}

			var from = Paused?.At;
			Button.IsEnabled = false;
			try
			{
				if (!await play())
				{
					Tell(L.T("The sound file isn't on this device or the server (yet)."));
				}
				else
				{
					started = (id, key, IsWhole);
					if (paused?.Key == key)
					{
						paused = null;
					}

					// From where it was paused, else where its part starts.
					if ((from ?? TimeSpan.FromSeconds(start)) is { } at && at > TimeSpan.Zero)
					{
						sounds.Seek(at);
					}
				}
			}
			catch (Exception ex)
			{
				Tell(L.T("Couldn't play it. {0}", ex.Message));
			}
			finally
			{
				Button.IsEnabled = true;
				ShowPlaying();
			}
		}

		/// <summary>The button and the bar as the sound is: pause and the bar while it plays, play with the bar while paused, play alone otherwise.</summary>
		private void ShowPlaying()
		{
			var playing = IsPlaying;
			// Another started: this one's pause is forgotten.
			if (sounds.Playing is { } other && (other != id || !playing) && paused?.Key == key)
			{
				paused = null;
			}

			var download = needsDownload && !playing;
			icon.Data = Geometry.Parse(playing ? PauseIcon : download ? downloadIcon ?? DownloadIcon : PlayIcon);
			// A line icon (the download's, when one is given) isn't filled; the play, pause and arrow are.
			var lines = download && downloadIcon != null;
			if (lines && fill != null)
			{
				fill.Dispose();
				fill = null;
				icon.Fill = null;
			}
			else if (!lines && fill == null)
			{
				fill = icon.Bind(Shape.FillProperty, icon.GetObservable(Avalonia.Controls.Documents.TextElement.ForegroundProperty));
			}
			var tip = playing ? L.T("Pause") : download ? L.T("Download it to this device, to play") : Paused != null ? L.T("Play on from where it was paused") : playTip;
			ToolTip.SetTip(Button, tip);
			Avalonia.Automation.AutomationProperties.SetName(Button, tip);
			dragArea.IsVisible = playing || Paused != null;
			shownPlaying = playing;
			// Also while another item plays the file: this part shows as playing when the sound reaches it.
			if (playing || sounds.Playing == id)
			{
				timer.Start();
			}
			else
			{
				timer.Stop();
			}

			ShowProgress();
		}

		/// <summary>How far it has played (or where it was paused); a moving bar while its length isn't known (yet).</summary>
		private void ShowProgress()
		{
			if (dragging)
			{
				return;
			}

			if (IsPlaying != shownPlaying || timer.IsEnabled && sounds.Playing != id)
			{
				ShowPlaying();
				return;
			}

			if (!shownPlaying && Paused == null)
			{
				return;
			}

			var (position, duration) = IsPlaying ? (sounds.Position, sounds.Duration) : Paused is { } p ? (p.At, p.Duration) : (null, null);
			// At the end of its part (a song in a session's recording), it stops there; not while the whole file plays.
			if (IsPlaying && started?.Key == key && stop is { } end && position is { } now && now.TotalSeconds >= end)
			{
				sounds.Stop();
				return;
			}

			if (position is { } at && PartLength(duration) is { TotalSeconds: > 0 } length)
			{
				Progress.IsIndeterminate = false;
				Progress.Value = Math.Clamp((at.TotalSeconds - start) / length.TotalSeconds, 0, 1);
			}
			else
			{
				Progress.IsIndeterminate = IsPlaying;
				Progress.Value = 0;
			}
		}

		/// <summary>The bar at where the pointer is along it; that place, from 0 (the start) to 1 (the end).</summary>
		private double DragTo(PointerEventArgs e)
		{
			var width = dragArea.Bounds.Width;
			var fraction = width > 0 ? Math.Clamp(e.GetPosition(dragArea).X / width, 0, 1) : 0;
			Progress.IsIndeterminate = false;
			Progress.Value = fraction;
			return fraction;
		}

		/// <summary>Moves the sound there (0 the start, 1 the end): at once while it plays, else where it goes on from.</summary>
		private void MoveTo(double fraction)
		{
			if (IsPlaying)
			{
				if (PartLength(sounds.Duration) is { } length)
				{
					sounds.Seek(TimeSpan.FromSeconds(start) + length * fraction);
				}
			}
			else if (Paused is { } p && PartLength(p.Duration) is { } length)
			{
				paused = (key, TimeSpan.FromSeconds(start) + length * fraction, p.Duration);
			}

			ShowProgress();
		}

		private void Tell(string message)
		{
			ToolTip.SetTip(Button, message);
			ToolTip.SetIsOpen(Button, true);
		}

		/// <summary>
		/// The item's card with the bar along its bottom edge, from side to side under its padding.
		/// </summary>
		public Border Card(Control content, Thickness padding)
		{
			// Over the content, out to the card's edges (the card's rounded corners clip it).
			dragArea.Margin = new Thickness(-padding.Left, 0, -padding.Right, -padding.Bottom);
			var panel = new Grid { Children = { content, dragArea } };
			return new Border { Padding = padding, Child = panel, ClipToBounds = true };
		}
	}
}
