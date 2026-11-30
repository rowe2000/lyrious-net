using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// The group's songbook, to pick songs to add to a setlist: tap songs to select them, then Add.
	/// Songs already in the setlist are marked, and can be added again. As in the songbook, a search box
	/// narrows the list to the songs with the text in their name, artist, tags or lyrics, and the songs'
	/// tags below it to those with (or, longclicked, without) them; selected songs stay selected while hidden.
	/// </summary>
	public sealed class AddSongsView : UserControl
	{
		/// <summary>Raised with the selected songs, in songbook order, when the user adds them.</summary>
		public event Action<IReadOnlyList<SongDetails>>? SongsAdded;


		/// <summary>Raised when the user wants to find a song on the internet for this setlist.</summary>
		public event Action? InternetSearchRequested;

		/// <param name="songsInSetlist">Ids of the songs the setlist already has.</param>
		public AddSongsView(SetlistSummary setlist, IReadOnlyList<SongDetails> songbook, IReadOnlySet<Guid> songsInSetlist)
		{
			var selected = new List<SongDetails>();
			var add = new Button { Content = L.T("Add songs"), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(16, 12), Margin = new Thickness(0, 16, 0, 0) };
			add.Classes.Add("accent");
			add.Click += (_, _) => SongsAdded?.Invoke(songbook.Where(selected.Contains).ToArray());
			DockPanel.SetDock(add, Dock.Bottom);

			void Toggle(SongDetails song, bool on)
			{
				selected.Remove(song);
				if (on)
				{
					selected.Add(song);
				}

				add.IsEnabled = selected.Count > 0;
				add.Content = selected.Count switch { 0 => L.T("Add songs"), 1 => L.T("Add 1 song"), _ => L.T("Add {0} songs", selected.Count) };
			}

			var rows = songbook.Select(song => (Control)SongRow(song, songsInSetlist.Contains(song.Id), Toggle)).ToArray();

			// At the top: find a song that isn't in the songbook yet.
			var internet = new Button { Content = L.T("Find online…"), Margin = new Thickness(0, 0, 0, 16) };
			internet.Click += (_, _) => InternetSearchRequested?.Invoke();
			DockPanel.SetDock(internet, Dock.Top);

			var content = new DockPanel { Children = { internet } };
			if (rows.Length > 0)
			{
				content.Children.Add(add);
				AddSearch(content, songbook, rows);
			}

			content.Children.Add(PageLayout.List(rows, L.T("There are no songs in the songbook yet.")));

			Content = PageLayout.Page(
				L.T("Add songs"),
				content,
				subtitle: L.T("To {0} · select songs from the songbook", setlist.Name),
				closable: true);
		}

		/// <summary>
		/// The songbook's search box and tag buttons (see <see cref="SongsView.TagFilter"/>, without the media
		/// kinds) above the songs, hiding the rows of the songs that don't match; and a line saying so when none do.
		/// </summary>
		private void AddSearch(DockPanel content, IReadOnlyList<SongDetails> songbook, Control[] rows)
		{
			var search = PageLayout.WithClearButton(new TextBox { PlaceholderText = L.T("Search songs, artists, lyrics and tags"), Margin = new Thickness(0, 0, 0, 16) });
			DockPanel.SetDock(search, Dock.Top);
			// A magnifying glass at the left in the box, dimmed like its placeholder (as in the songbook).
			var searchIcon = SongsView.LineIcon(SongsView.SearchIcon, 16);
			searchIcon.Margin = new Thickness(10, 0, 0, 0);
			searchIcon.Opacity = 0.6;
			searchIcon.IsHitTestVisible = false;
			search.InnerLeftContent = searchIcon;

			var allTags = SongTags.AllOf(songbook);
			var chosenTags = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
			var withoutTags = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
			var noMatch = new TextBlock { Opacity = 0.7, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 0, 0, 8) };
			DockPanel.SetDock(noMatch, Dock.Top);

			void Filter()
			{
				var text = search.Text?.Trim() ?? "";
				var any = false;
				for (var i = 0; i < rows.Length; i++)
				{
					var song = songbook[i];
					rows[i].IsVisible = (text.Length == 0 || SongsView.Matches(song, text))
						&& chosenTags.All(tag => SongTags.Has(song, tag)) && !withoutTags.Any(tag => SongTags.Has(song, tag));
					any |= rows[i].IsVisible;
				}

				var filter = string.Join(", ", chosenTags.Concat(withoutTags.Select(tag => $"not {tag}")));
				noMatch.Text = filter.Length == 0
					? L.T("No songs match \"{0}\".", text)
					: text.Length == 0
						? L.T("No songs fit these tags: {0}.", filter)
						: L.T("No songs with the tags {0} match \"{1}\".", filter, text);
				noMatch.IsVisible = !any;
			}

			var tagFilter = SongsView.TagFilter(allTags, chosenTags, withoutTags, Filter, [], [], []);
			search.TextChanged += (_, _) => Filter();
			// Insert them after "Find online…" (the first), before the list (the last).
			content.Children.Insert(1, search);
			content.Children.Insert(2, tagFilter);
			content.Children.Insert(3, noMatch);
			// The search box has the focus when the page shows, so typing searches at once.
			AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => search.Focus(), Avalonia.Threading.DispatcherPriority.Background);
		}

		/// <summary>
		/// One songbook song, as the songbook shows it (name and tags, then "in setlist", key, tempo
		/// and beat); stays highlighted while selected.
		/// </summary>
		private static ToggleButton SongRow(SongDetails song, bool inSetlist, Action<SongDetails, bool> toggle)
		{
			var button = new ToggleButton
			{
				Content = SongsView.SongRow(song, inSetlist ? L.T("in setlist") : null),
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
				Padding = new Thickness(16, 12),
			};
			button.IsCheckedChanged += (_, _) => toggle(song, button.IsChecked == true);
			return button;
		}
	}
}
