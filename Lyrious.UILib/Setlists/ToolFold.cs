using System;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// A header's tools, folded into a "more" button (three dots) when they'd leave the title too little room
	/// (it would end in "…") and there's more than one of them: the button shows the tools themselves in a
	/// popup, working as they do in the header. They're back in the header once there's room again.
	/// </summary>
	public sealed class ToolFold : ContentControl
	{
		private readonly Control tools;
		private readonly Button more;
		private readonly Flyout popup = new() { Placement = PlacementMode.BottomEdgeAlignedRight };
		private bool folded;
		// The tools' width in the header, last seen there (while folded they aren't).
		private double toolsWidth;

		public ToolFold(Control tools)
		{
			this.tools = tools;
			VerticalAlignment = tools.VerticalAlignment;
			more = HomeView.IconButton(AppIcons.Load("more"), L.T("More tools"));
			more.VerticalAlignment = VerticalAlignment.Top;
			more.Flyout = popup;
			Content = tools;
		}

		/// <summary>
		/// Folds or unfolds the tools for the header row as it's laid out now: the room the title needs
		/// (its whole text; 0 when it isn't shown), the row's width, and the width of the row's tools
		/// (these and any others beside them, e.g. a ✕).
		/// </summary>
		public void Fit(double titleWidth, double rowWidth, double toolbarWidth)
		{
			if (!folded)
			{
				toolsWidth = tools.Bounds.Width;
			}

			// The row's tools as wide as they'd be unfolded.
			var unfolded = folded ? toolbarWidth - more.Bounds.Width + toolsWidth : toolbarWidth;
			var fold = titleWidth > 0 && rowWidth > 0 && Count(tools) > 1 && titleWidth + unfolded > rowWidth + 0.5;
			if (fold == folded)
			{
				return;
			}

			folded = fold;
			// After this layout pass (the tools change parents).
			Dispatcher.UIThread.Post(() =>
			{
				if (folded)
				{
					Content = null;
					popup.Content = tools;
					Content = more;
				}
				else
				{
					popup.Hide();
					popup.Content = null;
					Content = tools;
				}
			});
		}

		/// <summary>How many tools are shown: the buttons in the panels (and panels in them).</summary>
		private static int Count(Control control) => control switch
		{
			{ IsVisible: false } => 0,
			Panel panel => panel.Children.Where(child => child.IsVisible).Sum(Count),
			ContentControl { Content: Control inner } and not Button => Count(inner),
			_ => 1,
		};

		/// <summary>How wide a text block's whole text is, on one line (as it would be without "…").</summary>
		public static double NaturalWidth(TextBlock text)
			=> string.IsNullOrEmpty(text.Text)
				? 0
				: new FormattedText(text.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
					new Typeface(text.FontFamily, text.FontStyle, text.FontWeight), text.FontSize, null).Width
				  + text.Margin.Left + text.Margin.Right + text.Padding.Left + text.Padding.Right;
	}
}
