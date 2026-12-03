using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// "Move songs" mode of a setlist: its songs look as they do in the setlist, with a move symbol (↕)
	/// in place of the check box, and are dragged where they should go (with the mouse anywhere on a
	/// song, by touch by the move symbol, so a finger elsewhere still scrolls); the others make room as
	/// it goes, and the list scrolls when it's dragged near its top or bottom. When songs are checked
	/// (see <see cref="SongsView.CheckableRow"/>), only they can be dragged, and dragging one moves all
	/// of them together, in their order, to where it's dropped; the others show no move symbol. A ✓ in the setlist's
	/// header (see <see cref="DoneButton"/>, in place of its other tools) ends it. Opened by a longclick
	/// on a song in the setlist (see <see cref="OnLongClick"/>). Each move is saved at once; the song
	/// moved last is outlined. With removing too, a song swiped sideways leaves the list (see the constructor).
	/// </summary>
	public sealed class SetlistMoveList : UserControl
	{
		// ↕: a line with an arrow head at each end.
		private static string GripIcon => AppIcons.Load("move");
		// ↕ with a small trash can beside it: moving and removing (a song is dragged, or swiped out).
		private static string MoveRemoveIcon => AppIcons.Load("move-remove");
		// As in the setlist (see SongsView.SongListSpacing), or as given.
		private readonly double Spacing;
		// A song as the list where it's moved shows it (see the constructor's face), or null for the setlist's.
		private readonly Func<SetlistEntry, Control, Button>? face;
		// How near the top or bottom of the view a dragged song makes the list scroll, and how far per tick.
		private const double ScrollEdge = 48;
		private const double ScrollStep = 14;

		private readonly List<SetlistEntry> order;
		private readonly Guid? currentEntryId;
		private readonly StackPanel rows;
		private Guid? movedId;

		// The drag going on: the song's row and where it was, where it would go now, where in the row it
		// was taken, the rows' tops and heights when it started, and where the pointer is now.
		private Control? dragged;
		private int dragFrom;
		// The songs dragged (the one taken and the checked ones, by their places, in order), and how
		// many of the others they'd go after.
		private int[] group = [];
		private int dropAfter;
		// Whether the pointer moved the songs at all (a press and let go without moving changes nothing).
		private bool dragMoved;
		private double grabOffset;
		private double[] tops = [];
		private double[] heights = [];
		private Point? pointerInView;
		private ScrollViewer? scrollView;
		private readonly DispatcherTimer edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(30) };

		/// <summary>How to move the songs, e.g. "Drag to move", for the setlist's line under its name while they're moved.</summary>
		public string Hint { get; }

		/// <summary>Raised with the setlist's songs in their new order after each move.</summary>
		public event Action<IReadOnlyList<SetlistEntry>>? Moved;

		/// <summary>With removing too (see the constructor): raised with each song swiped out of the list, once it has slid away.</summary>
		public event Action<SetlistEntry>? Removed;

		// Whether a song can also be swiped sideways out of the list (see Row).
		private readonly bool removable;
		// How far a press moves before it counts as a drag, a swipe or a scroll; how much of a song's width
		// it's swiped before it's taken out; how long it takes to slide away or back.
		private const double LockDistance = 5;
		private const double RemoveShare = 0.5;
		private static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(160);
		// A clear red with white text for a song being swiped out, the same in both themes (as SetlistRemoveList's).
		private static readonly IBrush Red = new SolidColorBrush(Color.Parse("#E81123"));

		/// <param name="pressed">The song that was longclicked: outlined and in view to start with.</param>
		/// <param name="currentEntryId">The band's current song, highlighted as in the setlist.</param>
		/// <param name="face">A song as the list where it's moved shows it (e.g. the right drawer), with the move symbol in front of it; not pressable. Null: as the setlist page shows it.</param>
		/// <param name="spacing">The room between the songs, with <paramref name="face"/>.</param>
		/// <param name="scrolls">False: the list doesn't scroll itself, it's put in a scrolling view (e.g. the right drawer's, so changing to it keeps the scrolling).</param>
		/// <param name="removable">
		/// Songs can also be removed: a press that goes sideways swipes the song (red) and, swiped on past half
		/// its width, out of the list (see <see cref="Removed"/>); one that goes up or down drags it (with the
		/// mouse; a finger drags by the move symbol and scrolls elsewhere, as without).
		/// </param>
		public SetlistMoveList(IReadOnlyList<SetlistEntry> entries, Guid? pressed, Guid? currentEntryId = null, Func<SetlistEntry, Control, Button>? face = null, double spacing = SongsView.SongListSpacing, bool scrolls = true, bool removable = false)
		{
			this.face = face;
			this.removable = removable;
			Spacing = face == null ? SongsView.SongListSpacing : spacing;
			rows = new StackPanel { Spacing = Spacing };
			order = entries.ToList();
			this.currentEntryId = currentEntryId;
			movedId = pressed;

			// With songs checked, they go together (their rows are marked, see Row).
			var checkedCount = order.Count(entry => SongsView.IsEntryChecked(entry.Id));
			Hint = checkedCount > 0
				? L.Plural(checkedCount, "Drag the checked song where you want it.", "Drag all {0} checked songs together")
				: removable ? L.T("Drag to move, swipe to remove") : L.T("Drag to move");

			Content = scrolls ? new ScrollViewer { Content = rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } : rows;
			edgeScroll.Tick += (_, _) => ScrollAtEdge();
			DetachedFromVisualTree += (_, _) => edgeScroll.Stop();
			ShowRows();

			// The longclicked song in view to start with.
			if (rows.Children.FirstOrDefault(row => row.Tag is Guid id && id == pressed) is { } start)
			{
				Dispatcher.UIThread.Post(() => start.BringIntoView(), DispatcherPriority.Background);
			}
		}

		/// <summary>
		/// "Cancel", for beside the ✓ (see <see cref="DoneButton"/>, which makes it): ends moving and removing
		/// songs without keeping the changes, as Escape does (also without a keyboard, e.g. on a phone).
		/// </summary>
		public Button? CancelButton { get; private set; }

		/// <summary>
		/// The ✓ that ends moving (and removing) songs, keeping the changes, for the setlist's header:
		/// <paramref name="end"/> with true. <see cref="CancelButton"/> or Escape cancels instead (false: the
		/// songs as they were), and so does the list going away first (the page left or closed). It's ended
		/// once either way.
		/// </summary>
		public Button DoneButton(Action<bool> end)
		{
			var finished = false;
			void Finish(bool keep)
			{
				if (!finished)
				{
					finished = true;
					end(keep);
				}
			}

			var button = PageLayout.OkButton(removable ? L.T("Done changing songs") : L.T("Done moving songs"));
			button.VerticalAlignment = VerticalAlignment.Center;
			button.Click += (_, _) => Finish(true);
			CancelButton = new Button { Content = L.T("Cancel"), VerticalAlignment = VerticalAlignment.Center };
			ToolTip.SetTip(CancelButton, L.T("Put the songs back as they were (Escape)"));
			CancelButton.Click += (_, _) => Finish(false);
			EscapeKey.OnEscape(this, () => Finish(false));
			DetachedFromVisualTree += (_, _) => Finish(false);
			return button;
		}

		/// <summary>
		/// Pulses the border (e.g. the setlist's) in the accent colour, to show songs are being moved,
		/// until the returned handle is disposed; the border is as it was then.
		/// </summary>
		public static IDisposable FlashBorder(Border border)
		{
			var accent = border.TryFindResource("AccentButtonBackground", border.ActualThemeVariant, out var found) && found is ISolidColorBrush accentBrush
				? accentBrush.Color
				: Colors.DodgerBlue;
			// Over the border's own colour (as an animation would be), so it's back as it was when this stops.
			var pulsing = new SolidColorBrush(accent);
			var pulse = new BrushPulse(pulsing);
			var binding = border.Bind(Border.BorderBrushProperty, pulse, Avalonia.Data.BindingPriority.Animation);
			var started = DateTime.UtcNow;
			var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
			timer.Tick += (_, _) =>
			{
				// Between full and faint, once every 1.4 seconds.
				var phase = (DateTime.UtcNow - started).TotalSeconds / 1.4 * 2 * Math.PI;
				pulsing.Opacity = 0.15 + 0.85 * (0.5 + 0.5 * Math.Cos(phase));
			};
			timer.Start();
			return new Stopper(() =>
			{
				timer.Stop();
				binding.Dispose();
			});
		}

		/// <summary>The pulsing brush as a value to bind to (it's the same brush throughout; its opacity changes).</summary>
		private sealed class BrushPulse(IBrush brush) : IObservable<object?>
		{
			public IDisposable Subscribe(IObserver<object?> observer)
			{
				observer.OnNext(brush);
				return new Stopper(() => { });
			}
		}

		/// <summary>Does the action when disposed, once.</summary>
		private sealed class Stopper(Action stop) : IDisposable
		{
			private Action? stop = stop;

			public void Dispose()
			{
				stop?.Invoke();
				stop = null;
			}
		}

		/// <summary>How long a song is held, without moving, to move and remove the songs (the right drawer and the setlist pages).</summary>
		public static readonly TimeSpan HoldToChange = TimeSpan.FromSeconds(2);

		/// <summary>The finger (or mouse button) still held down after a longclick, and where it is in the window.</summary>
		public sealed record HeldPointer(IPointer Pointer, Point InWindow);

		/// <summary>
		/// Calls <paramref name="longClick"/> when the control is pressed and held for a second (mouse or
		/// touch; moving more than a little first doesn't count, that's scrolling), with the pointer still
		/// held (so a drag can go on from there, see <see cref="ContinueDrag"/>), or right-clicked (no
		/// pointer held). On a list row's content it's the row's button that's listened to (once it's in
		/// the list): the button takes the whole row's presses, also where the content has nothing to
		/// hit, and every release.
		/// </summary>
		/// <param name="duration">How long it's held; a second (a longclick) when not given.</param>
		public static void OnLongClick(Control control, Action<HeldPointer?> longClick, TimeSpan? duration = null)
		{
			var hooked = false;
			control.AttachedToVisualTree += (_, _) =>
			{
				if (!hooked)
				{
					hooked = true;
					ListenForLongClick(control.FindAncestorOfType<Button>() ?? control, longClick, duration ?? LongClickToggleButton.Duration);
				}
			};
		}

		private static void ListenForLongClick(Control control, Action<HeldPointer?> longClick, TimeSpan duration)
		{
			var timer = new DispatcherTimer { Interval = duration };
			Point start = default;
			IPointer? pointer = null;
			Point inWindow = default;
			// A finger wobbles a little while held still: more room for it than for a mouse.
			double slack = 5;
			timer.Tick += (_, _) =>
			{
				timer.Stop();
				// Not when the list took the finger over to scroll: a short swipe isn't a hold.
				if (pointer != null && LongClickToggleButton.IsHeldOn(control, pointer))
				{
					longClick(new HeldPointer(pointer, inWindow));
				}
			};
			control.AddHandler(PointerPressedEvent, (_, e) =>
			{
				var point = e.GetCurrentPoint(control);
				if (point.Properties.IsRightButtonPressed)
				{
					e.Handled = true;
					longClick(null);
				}
				else if (point.Properties.IsLeftButtonPressed)
				{
					start = point.Position;
					pointer = e.Pointer;
					slack = e.Pointer.Type == PointerType.Touch ? 10 : 5;
					inWindow = TopLevel.GetTopLevel(control) is { } window ? e.GetPosition(window) : default;
					// From the start, also when an earlier press's time still runs.
					timer.Stop();
					timer.Start();
				}
			}, RoutingStrategies.Tunnel, handledEventsToo: true);
			control.AddHandler(PointerMovedEvent, (_, e) =>
			{
				if (timer.IsEnabled)
				{
					var at = e.GetPosition(control);
					if (Math.Abs(at.X - start.X) > slack || Math.Abs(at.Y - start.Y) > slack)
					{
						timer.Stop();
					}
					else if (TopLevel.GetTopLevel(control) is { } window)
					{
						inWindow = e.GetPosition(window);
					}
				}
			}, RoutingStrategies.Tunnel, handledEventsToo: true);
			control.AddHandler(PointerReleasedEvent, (_, _) => timer.Stop(), RoutingStrategies.Tunnel, handledEventsToo: true);
			control.AddHandler(PointerCaptureLostEvent, (_, _) => timer.Stop(), RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
			control.DetachedFromVisualTree += (_, _) => timer.Stop();
		}

		/// <summary>
		/// Goes on with the longclick that opened move mode as a drag of that song, while the finger (or
		/// mouse button) is still held: lift it to drop the song. Called once the list is shown in its
		/// place (it's laid out here). Nothing when the song can't be moved (others are checked).
		/// </summary>
		public void ContinueDrag(HeldPointer held, Guid entryId)
		{
			UpdateLayout();
			if (TopLevel.GetTopLevel(this) is not { } window
			    || rows.Children.FirstOrDefault(row => row.Tag is Guid id && id == entryId) is not Control card
			    || order.FirstOrDefault(entry => entry.Id == entryId) is not { } entry
			    || (order.Any(other => SongsView.IsEntryChecked(other.Id)) && !SongsView.IsEntryChecked(entry.Id))
			    || window.TranslatePoint(held.InWindow, rows) is not { } inRows)
			{
				return;
			}

			held.Pointer.Capture(card);
			StartDrag(card, inRows.Y);
			if (scrollView != null && window.TranslatePoint(held.InWindow, scrollView) is { } inView)
			{
				UpdatePointer(inView);
			}
		}

		private void ShowRows()
		{
			rows.Children.Clear();
			foreach (var entry in order)
			{
				rows.Children.Add(Row(entry));
			}
		}

		/// <summary>One song: its row as in the setlist, with the move symbol in place of the check box.</summary>
		private Control Row(SetlistEntry entry)
		{
			// In the middle of a box the size of the check box, in the row's text colour (see IconBox). With
			// removing too, one icon for both (↕ and a trash can).
			var grip = IconBox(removable ? MoveRemoveIcon : GripIcon);
			var gripIcon = grip.Child!;
			// Where the check box is in the setlist (see SongsView.CheckableRow): a little into the row's left padding.
			grip.Margin = new Thickness(-6, -6, 10, -6);
			ToolTip.SetTip(grip, removable ? L.T("Drag to move {0}, swipe sideways to remove it", entry.Song.Name) : L.T("Drag to move {0}", entry.Song.Name));
			DockPanel.SetDock(grip, Dock.Left);
			// With songs checked, only they move: the others show no move symbol (its place kept, so
			// the names line up) and can't be taken. The move symbol is only that: it never checks or
			// unchecks a song.
			var movable = !order.Any(other => SongsView.IsEntryChecked(other.Id)) || SongsView.IsEntryChecked(entry.Id);
			if (!movable)
			{
				gripIcon.Opacity = 0;
				ToolTip.SetTip(grip, null);
			}

			// The row as the setlist shows it: a list button (not pressable here; the drag is the card's).
			var face = this.face?.Invoke(entry, grip) ?? new Button
			{
				Content = new DockPanel { Children = { grip, SongsView.SongRow(entry.Song, null, entry.Id == currentEntryId, SongsView.SongListExtraHeight) } },
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
				Padding = SongsView.SongListRowPadding,
				IsHitTestVisible = false,
			};
			if (this.face == null && entry.Id == currentEntryId)
			{
				face.Classes.Add("accent");
			}

			// Its outline, as the setlist's selection outline: the song moved last, or a checked one.
			var card = new Border
			{
				Tag = entry.Id,
				CornerRadius = new CornerRadius(6),
				BorderThickness = new Thickness(2),
				BorderBrush = Brushes.Transparent,
				Background = Brushes.Transparent,
				Cursor = movable ? new Cursor(StandardCursorType.SizeNorthSouth) : Cursor.Default,
				RenderTransform = new TranslateTransform(),
				Child = face,
			};
			if (this.face != null)
			{
				// The outline around the song as it's given, so it takes no more room than there.
				card.Margin = new Thickness(-2);
				card.CornerRadius = new CornerRadius(face.CornerRadius.TopLeft + 2);
			}
			if (entry.Id == movedId)
			{
				card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("AccentButtonBackground"));
			}
			else if (SongsView.IsEntryChecked(entry.Id))
			{
				// Checked: it goes with whichever song is dragged.
				card.Bind(Border.BorderBrushProperty, card.GetResourceObservable(LyriousTheme.SelectionBrush));
			}

			if (removable)
			{
				Swipeable(card, face, entry, movable, grip);
			}

			card.PointerPressed += (_, e) =>
			{
				// A finger only by the grip, so it can scroll the list elsewhere; the mouse anywhere.
				var point = e.GetCurrentPoint(card);
				var byTouch = e.Pointer.Type == PointerType.Touch;
				// The move symbol isn't hit itself (the row's face isn't), so it's found by where the finger is,
				// with a little room around it for a finger.
				var onGrip = OnGrip(e, grip);
				// With removing, a press elsewhere waits to see which way it goes (see Swipeable).
				if (!movable || !point.Properties.IsLeftButtonPressed || (byTouch && !onGrip) || (removable && !onGrip))
				{
					return;
				}

				e.Handled = true;
				e.PreventGestureRecognition();
				e.Pointer.Capture(card);
				StartDrag(card, e.GetPosition(rows).Y);
			};
			card.PointerMoved += (_, e) =>
			{
				if (dragged == card)
				{
					e.PreventGestureRecognition();
					UpdatePointer(e.GetPosition(scrollView ?? (Visual)rows));
					DragTo(e.GetPosition(rows).Y);
				}
			};
			card.PointerReleased += (_, _) => EndDrag(card);
			card.PointerCaptureLost += (_, _) => EndDrag(card);
			return card;
		}

		/// <summary>The size of the square box a move or trash icon sits in: the check box's, whose place the move symbol takes.</summary>
		internal const double IconBoxSize = 20;

		/// <summary>
		/// An icon (e.g. the move symbol or a trash can) in the middle of a square box the size of the check
		/// box, both ways: drawn on its whole 24×24 grid (see AppIcons.Create), so a narrow icon such as the
		/// move symbol stays in the middle instead of being stretched to the box's left. In the row's text colour.
		/// </summary>
		internal static Border IconBox(string data)
		{
			var icon = AppIcons.Create(data, IconBoxSize);
			icon.HorizontalAlignment = HorizontalAlignment.Center;
			icon.VerticalAlignment = VerticalAlignment.Center;
			return new Border
			{
				Width = IconBoxSize,
				Height = IconBoxSize,
				Child = icon,
				VerticalAlignment = VerticalAlignment.Center,
			};
		}

		/// <summary>Whether the press is on the move symbol, with a little room around it for a finger (it isn't hit itself: the row's face isn't).</summary>
		private static bool OnGrip(PointerEventArgs e, Control grip)
			=> e.GetPosition(grip) is var at && at.X >= -12 && at.X <= grip.Bounds.Width + 12 && at.Y >= -12 && at.Y <= grip.Bounds.Height + 12;

		/// <summary>
		/// With removing: a press on the song (not on its move symbol) is a swipe or a drag by which way it
		/// first goes. Sideways, the song turns red and follows the pointer; past half its width it slides away
		/// and leaves the list (see <see cref="Removed"/>); let go before that, it slides back. Up or down, the
		/// mouse drags it to move it (a finger scrolls the list instead).
		/// </summary>
		private void Swipeable(Border card, Button face, SetlistEntry entry, bool movable, Control grip)
		{
			var shift = new TranslateTransform();
			var slide = new Transitions { new DoubleTransition { Property = TranslateTransform.XProperty, Duration = Slide, Easing = new CubicEaseOut() } };
			// The card's own shift is the drag's (up and down); the swipe moves the face inside it.
			face.RenderTransform = shift;
			shift.Transitions = slide;
			var current = face.Classes.Contains("accent");
			IPointer? pointer = null;
			Point start = default;
			Point startInRows = default;
			bool? sideways = null;
			var removed = false;

			void ShowRed(bool red)
			{
				if (red)
				{
					// The current song's highlight is drawn over the button's own background: off meanwhile.
					face.Classes.Remove("accent");
					face.Background = Red;
					face.Foreground = Brushes.White;
				}
				else
				{
					face.ClearValue(BackgroundProperty);
					face.ClearValue(ForegroundProperty);
					if (current)
					{
						face.Classes.Add("accent");
					}
				}
			}

			void Back()
			{
				pointer = null;
				sideways = null;
				if (!removed)
				{
					shift.Transitions = slide;
					shift.X = 0;
					ShowRed(false);
				}
			}

			card.PointerPressed += (_, e) =>
			{
				if (removed || dragged != null || OnGrip(e, grip) || !e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
				{
					return;
				}

				pointer = e.Pointer;
				start = e.GetPosition(this);
				startInRows = e.GetPosition(rows);
				sideways = null;
			};
			card.PointerMoved += (_, e) =>
			{
				if (removed || e.Pointer != pointer || dragged != null)
				{
					return;
				}

				var delta = e.GetPosition(this) - start;
				if (sideways == null)
				{
					if (Math.Abs(delta.X) < LockDistance && Math.Abs(delta.Y) < LockDistance)
					{
						return;
					}

					sideways = Math.Abs(delta.X) > Math.Abs(delta.Y);
					if (sideways == true)
					{
						e.Pointer.Capture(card);
						shift.Transitions = null;
						ShowRed(true);
					}
					else
					{
						pointer = null;
						// Up or down: the mouse moves the song (a finger scrolls).
						if (movable && e.Pointer.Type != PointerType.Touch)
						{
							e.Handled = true;
							e.Pointer.Capture(card);
							StartDrag(card, startInRows.Y);
							UpdatePointer(e.GetPosition(scrollView ?? (Visual)rows));
							DragTo(e.GetPosition(rows).Y);
						}

						return;
					}
				}

				e.Handled = true;
				shift.X = delta.X;
				if (Math.Abs(delta.X) >= card.Bounds.Width * RemoveShare)
				{
					// Swiped on far enough: it slides away the way it went, and out of the list.
					removed = true;
					pointer = null;
					e.Pointer.Capture(null);
					shift.Transitions = slide;
					shift.X = Math.Sign(delta.X) * (card.Bounds.Width + 24);
					DispatcherTimer.RunOnce(() =>
					{
						order.Remove(entry);
						ShowRows();
						Removed?.Invoke(entry);
					}, Slide);
				}
			};
			card.PointerReleased += (_, e) =>
			{
				if (e.Pointer == pointer)
				{
					if (sideways == true)
					{
						e.Handled = true;
					}

					Back();
				}
			};
			card.PointerCaptureLost += (_, e) =>
			{
				if (e.Pointer == pointer && sideways == true)
				{
					Back();
				}
			};
		}

		private void StartDrag(Control row, double y)
		{
			dragFrom = rows.Children.IndexOf(row);
			if (dragFrom < 0)
			{
				return;
			}

			dragged = row;
			// The rows' places in the list (an outline drawn into the room around a song takes none).
			heights = rows.Children.Select(child => child.Bounds.Height + child.Margin.Top + child.Margin.Bottom).ToArray();
			tops = new double[heights.Length];
			for (var i = 1; i < tops.Length; i++)
			{
				tops[i] = tops[i - 1] + heights[i - 1] + Spacing;
			}

			grabOffset = y - tops[dragFrom];
			dragMoved = false;
			group = Enumerable.Range(0, order.Count).Where(i => i == dragFrom || SongsView.IsEntryChecked(order[i].Id)).ToArray();
			dropAfter = Enumerable.Range(0, dragFrom).Count(i => !group.Contains(i));
			// The dragged songs above the others while they go (solid, so a song they pass over doesn't show through).
			foreach (var i in group)
			{
				var dragging = (Border)rows.Children[i];
				dragging.ZIndex = 1;
				// The list button is see-through in the theme: a solid card under it while it goes.
				dragging.Bind(Border.BackgroundProperty, dragging.GetResourceObservable(LyriousTheme.CardBrush));
			}

			scrollView = ScrollingAncestor();
			edgeScroll.Start();
		}

		/// <summary>
		/// The dragged songs follow the pointer together, one under the other (the taken one where the
		/// pointer has it); the other songs close up and make room for them where they'd go.
		/// </summary>
		private void DragTo(double y)
		{
			if (dragged == null)
			{
				return;
			}

			dragMoved = true;
			// The block of dragged songs: how high it is, and where the taken one is in it.
			var blockHeight = group.Sum(i => heights[i]) + Spacing * (group.Length - 1);
			var takenAt = group.TakeWhile(i => i != dragFrom).Sum(i => heights[i] + Spacing);
			var last = tops.Length - 1;
			// It can go half past the first and last songs, so its middle gets above the first song's (it
			// goes in first) or below the last one's, however tall the block or those songs are.
			var listHeight = tops[last] + heights[last];
			var blockTop = Math.Clamp(y - grabOffset - takenAt, -blockHeight / 2, Math.Max(-blockHeight / 2, listHeight - blockHeight / 2));

			// Where it goes: after every other song whose middle is above the block's middle.
			var middle = blockTop + blockHeight / 2;
			var others = Enumerable.Range(0, order.Count).Where(i => !group.Contains(i)).ToList();
			dropAfter = others.Count(i => tops[i] + heights[i] / 2 < middle);

			// The others, in order, with room for the block after the first dropAfter of them.
			var at = 0.0;
			for (var k = 0; k < others.Count; k++)
			{
				if (k == dropAfter)
				{
					at += blockHeight + Spacing;
				}

				var i = others[k];
				((TranslateTransform)rows.Children[i].RenderTransform!).Y = at - tops[i];
				at += heights[i] + Spacing;
			}

			// The block itself under the pointer.
			var inBlock = 0.0;
			foreach (var i in group)
			{
				((TranslateTransform)rows.Children[i].RenderTransform!).Y = blockTop + inBlock - tops[i];
				inBlock += heights[i] + Spacing;
			}
		}

		/// <summary>Let go: the song goes to its new place (saved), or back where it was.</summary>
		private void EndDrag(Control row)
		{
			if (dragged != row)
			{
				return;
			}

			dragged = null;
			pointerInView = null;
			edgeScroll.Stop();
			if (!dragMoved)
			{
				ShowRows();
				return;
			}

			var entry = order[dragFrom];
			// The dragged songs (in their order) go in after the first dropAfter of the others.
			var moving = group.Select(i => order[i]).ToList();
			var rest = order.Where((_, i) => !group.Contains(i)).ToList();
			rest.InsertRange(Math.Clamp(dropAfter, 0, rest.Count), moving);
			if (rest.SequenceEqual(order))
			{
				// Back where it was: nothing to save.
				ShowRows();
				return;
			}

			order.Clear();
			order.AddRange(rest);
			movedId = entry.Id;
			ShowRows();
			Moved?.Invoke(order.ToList());
		}

		private void UpdatePointer(Point inView) => pointerInView = inView;

		/// <summary>While a song is dragged near the top or bottom of the view, the list scrolls that way (and the song with it).</summary>
		private void ScrollAtEdge()
		{
			if (dragged == null || scrollView == null || pointerInView is not { } at)
			{
				return;
			}

			var step = at.Y < ScrollEdge ? -ScrollStep : at.Y > scrollView.Bounds.Height - ScrollEdge ? ScrollStep : 0;
			var max = Math.Max(0, scrollView.Extent.Height - scrollView.Viewport.Height);
			var offset = Math.Clamp(scrollView.Offset.Y + step, 0, max);
			if (step == 0 || Math.Abs(offset - scrollView.Offset.Y) < 0.5)
			{
				return;
			}

			scrollView.Offset = scrollView.Offset.WithY(offset);
			scrollView.UpdateLayout();
			if (scrollView.TranslatePoint(at, rows) is { } inRows)
			{
				DragTo(inRows.Y);
			}
		}

		/// <summary>The view the list scrolls in: its own, or the page's when the list is in that (and isn't scrolled itself).</summary>
		private ScrollViewer? ScrollingAncestor()
		{
			foreach (var view in rows.GetVisualAncestors().OfType<ScrollViewer>())
			{
				if (view.Extent.Height > view.Viewport.Height + 0.5)
				{
					return view;
				}
			}

			return rows.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
		}
	}
}
