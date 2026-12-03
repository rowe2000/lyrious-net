using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// A longclick on a list's row that does what a double-click on it does (e.g. opens the song, joins the
	/// band), instead of the row's ordinary click: easier than a double-click on a touch screen.
	/// </summary>
	internal static class HoldToOpen
	{
		/// <param name="row">The row's button.</param>
		/// <param name="open">What a double-click on the row does.</param>
		/// <param name="whenReleased">
		/// Opens once the row is let go, not while it's still held: where holding on does something else (moves
		/// the songs), or where letting go would land on what opens.
		/// </param>
		public static void Add(Button row, Action open, bool whenReleased = false)
		{
			if (!whenReleased)
			{
				SetlistMoveList.OnLongClick(row, held =>
				{
					// The button no longer has the press, so letting go isn't a click.
					held?.Pointer.Capture(null);
					open();
				});
				return;
			}

			var ready = false;
			SetlistMoveList.OnLongClick(row, held => ready = held != null);
			row.AddHandler(InputElement.PointerPressedEvent, (_, _) => ready = false, RoutingStrategies.Tunnel, handledEventsToo: true);
			row.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
			{
				if (!ready)
				{
					return;
				}

				ready = false;
				if (new Rect(row.Bounds.Size).Contains(e.GetPosition(row)))
				{
					e.Pointer.Capture(null);
					Dispatcher.UIThread.Post(open, DispatcherPriority.Background);
				}
			}, RoutingStrategies.Tunnel, handledEventsToo: true);
			// Taken away: the list scrolls, or its songs are being moved.
			row.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => ready = false, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
			row.DetachedFromVisualTree += (_, _) => ready = false;
		}
	}
}
