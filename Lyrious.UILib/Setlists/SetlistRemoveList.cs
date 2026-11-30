using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// "Remove songs" mode of the right drawer: the setlist's songs as the drawer shows them, each one
	/// swiped sideways to take it out. As soon as a song is swiped it turns red and follows the finger
	/// (or mouse); swiped on past half its width, it slides away and is taken out of the setlist. Let go
	/// before that, it slides back and stays. A swipe up or down still scrolls the list. The songs
	/// swiped out are only taken out of the setlist when the drawer's ✓ is pressed (see HomeView).
	/// </summary>
	public sealed class SetlistRemoveList : UserControl
	{
		// How far a press moves before it counts as a swipe or a scroll (as the page's swipes, see HomeView).
		private const double LockDistance = 5;
		// How much of a song's width it's swiped before it's taken out.
		private const double RemoveShare = 0.5;
		private static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(160);
		// A clear red with white text, the same in both themes (as PageLayout.DangerButton's).
		private static readonly IBrush Red = new SolidColorBrush(Color.Parse("#E81123"));

		private readonly StackPanel rows;
		private readonly Func<SetlistEntry, Control, Button> face;

		/// <summary>How to remove the songs, for the drawer's header while removing.</summary>
		public string Hint { get; } = L.T("Swipe to remove");

		/// <summary>Raised with each song swiped out of the list, once it has slid away (not yet out of the setlist).</summary>
		public event Action<SetlistEntry>? Removed;

		/// <param name="face">A song as the drawer shows it, with the given icon in front of it (not pressable: the swipe is the row's).</param>
		/// <param name="spacing">The room between the songs, as in the drawer.</param>
		public SetlistRemoveList(IReadOnlyList<SetlistEntry> entries, Func<SetlistEntry, Control, Button> face, double spacing)
		{
			this.face = face;
			rows = new StackPanel { Spacing = spacing };
			foreach (var entry in entries)
			{
				rows.Children.Add(Row(entry));
			}

			// Not scrolling itself: it's put in the drawer's scrolling view, so changing to it keeps the scrolling.
			Content = rows;
		}

		/// <summary>One song, as the drawer shows it, that can be swiped out.</summary>
		private Control Row(SetlistEntry entry)
		{
			// The song as the drawer shows it, a trash can in front of it (in the row's text colour).
			// In the middle of its square box, where the move symbol is when moving (see SetlistMoveList.IconBox).
			var trash = SetlistMoveList.IconBox(AppIcons.Trash);
			trash.Margin = new Thickness(-6, -6, 10, -6);
			DockPanel.SetDock(trash, Dock.Left);
			var face = this.face(entry, trash);

			// The song in red, with white text, while it's swiped. The current song's highlight is taken off
			// meanwhile: the theme draws it over the button's own background, so the red wouldn't show.
			var current = face.Classes.Contains("accent");
			void ShowRed(bool red)
			{
				if (red)
				{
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

			var shift = new TranslateTransform();
			var slide = new Transitions { new DoubleTransition { Property = TranslateTransform.XProperty, Duration = Slide, Easing = new CubicEaseOut() } };
			shift.Transitions = slide;
			// Transparent, so a press anywhere on it counts.
			var row = new Panel { Background = Brushes.Transparent, RenderTransform = shift, Children = { face } };
			ToolTip.SetTip(row, L.T("Swipe sideways to remove {0}", entry.Song.Name));

			IPointer? pointer = null;
			Point start = default;
			// Null until the press has moved far enough: then true for a swipe, false for a scroll.
			bool? sideways = null;
			var removed = false;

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

			row.PointerPressed += (_, e) =>
			{
				if (removed || e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
				{
					return;
				}

				pointer = e.Pointer;
				start = e.GetPosition(this);
				sideways = null;
			};
			row.PointerMoved += (_, e) =>
			{
				if (removed || e.Pointer != pointer)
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
						// Swiped: red, and the row follows the pointer (no scrolling meanwhile).
						e.Pointer.Capture(row);
						shift.Transitions = null;
						ShowRed(true);
					}
				}

				if (sideways != true)
				{
					return;
				}

				e.Handled = true;
				shift.X = delta.X;
				if (Math.Abs(delta.X) >= row.Bounds.Width * RemoveShare)
				{
					// Swiped on far enough: it slides away the way it went, and out of the list.
					removed = true;
					pointer = null;
					e.Pointer.Capture(null);
					shift.Transitions = slide;
					shift.X = Math.Sign(delta.X) * (row.Bounds.Width + 24);
					DispatcherTimer.RunOnce(() =>
					{
						rows.Children.Remove(row);
						Removed?.Invoke(entry);
					}, Slide);
				}
			};
			row.PointerReleased += (_, e) =>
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
			row.PointerCaptureLost += (_, e) =>
			{
				if (e.Pointer == pointer && sideways == true)
				{
					Back();
				}
			};
			return row;
		}
	}
}
