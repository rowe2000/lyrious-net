using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// The group's songbook, to pick songs to add to a setlist: the songs look as in the songbook, each
	/// with a check box; check the songs (a click on a song checks it too), then Add, or double-click a song
	/// to add it and the other checked songs at once. Songs already in the setlist are marked, and can be
	/// added again. As in the songbook, a search box
	/// narrows the list to the songs with the text in their name, artist, tags or lyrics, and the songs'
	/// tags below it to those with (or, longclicked, without) them; selected songs stay selected while hidden.
	/// </summary>
	public sealed class AddSongsView : UserControl
	{
		/// <summary>Raised with the selected songs, in songbook order, when the user adds them.</summary>
		public event Action<IReadOnlyList<SongDetails>>? SongsAdded;


		/// <summary>Raised when the user wants to find a song on the internet for this setlist, with what's typed in the search box (searched for there).</summary>
		public event Action<string>? InternetSearchRequested;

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

			// The check boxes dim grey while none is checked, as in the songbook.
			var boxes = new List<CheckBox>();
			void ToggleAndDim(SongDetails song, bool on)
			{
				Toggle(song, on);
				SongsView.DimCheckBoxes(boxes, selected.Count > 0);
				checkAll?.Refresh();
			}

			// A double click on a song adds it (checked) and the other checked songs at once.
			void AddNow() => SongsAdded?.Invoke(songbook.Where(selected.Contains).ToArray());
			var rows = songbook.Select(song => SongRow(song, songsInSetlist.Contains(song.Id), boxes, ToggleAndDim, AddNow)).ToArray();
			SongsView.DimCheckBoxes(boxes, false);

			// At the top: find a song that isn't in the songbook yet.
			var internet = new Button { Content = L.T("Find online…"), Margin = new Thickness(0, 0, 0, 16) };
			internet.Click += (_, _) => InternetSearchRequested?.Invoke(searchBox?.Text?.Trim() ?? "");
			DockPanel.SetDock(internet, Dock.Top);

			var content = new DockPanel { Children = { internet } };
			if (rows.Length > 0)
			{
				content.Children.Add(add);
				AddSearch(content, songbook, rows);

				// Check all, or uncheck all, of the songs listed (those the search and filters show), just above
				// them as in the songbook. Only here: the songbook's own checks stay as they are.
				checkAll = new SongsView.CheckAllTool(
					() => boxes.Where((_, i) => rows[i].IsVisible),
					() => SongsView.DimCheckBoxes(boxes, selected.Count > 0),
					uncheckAll: () => { });
				checkAll.Button.Margin = new Thickness(0, 0, 0, 4);
				DockPanel.SetDock(checkAll.Button, Dock.Top);
				content.Children.Add(checkAll.Button);
			}

			content.Children.Add(SongList(rows));

			Content = PageLayout.Page(
				L.T("Add songs"),
				content,
				subtitle: L.T("To {0} · select songs from the songbook", setlist.Name),
				closable: true);
		}

		// The search box (none without songs in the songbook): what's typed in it goes along to Find online.
		private TextBox? searchBox;

		// Checks or unchecks all the songs listed; none without songs in the songbook.
		private SongsView.CheckAllTool? checkAll;

		/// <summary>
		/// The songbook's search box, tag buttons and media kinds (see <see cref="SongsView.TagFilter"/>) above
		/// the songs, hiding the rows of the songs that don't match; and a line saying so when none do.
		/// </summary>
		private void AddSearch(DockPanel content, IReadOnlyList<SongDetails> songbook, Control[] rows)
		{
			var search = PageLayout.WithClearButton(new TextBox { PlaceholderText = L.T("Search songs, artists, lyrics and tags"), Margin = new Thickness(0, 0, 0, 16) });
			searchBox = search;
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
			// The media kinds the songs have (after the tags, as in the songbook), and those chosen here.
			var allMedia = songbook.SelectMany(song => SongsView.MediaOf(song).Select(link => link.Site)).Distinct().OrderBy(site => site).ToList();
			var chosenMedia = new HashSet<MediaSite>();
			var withoutMedia = new HashSet<MediaSite>();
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
						&& chosenTags.All(tag => SongTags.Has(song, tag)) && !withoutTags.Any(tag => SongTags.Has(song, tag))
						&& SongsView.HasMedia(song, chosenMedia, withoutMedia);
					any |= rows[i].IsVisible;
				}

				var filter = string.Join(", ", chosenTags.Concat(withoutTags.Select(tag => $"not {tag}")));
				noMatch.Text = filter.Length == 0 && text.Length == 0
					? L.T("No songs have the chosen media.")
					: filter.Length == 0
					? L.T("No songs match \"{0}\".", text)
					: text.Length == 0
						? L.T("No songs fit these tags: {0}.", filter)
						: L.T("No songs with the tags {0} match \"{1}\".", filter, text);
				noMatch.IsVisible = !any;
				// The check-all tool counts the songs listed now.
				checkAll?.Refresh();
			}

			var tagFilter = SongsView.TagFilter(allTags, chosenTags, withoutTags, Filter, allMedia, chosenMedia, withoutMedia);
			search.TextChanged += (_, _) => Filter();
			// Insert them after "Find online…" (the first), before the list (the last).
			content.Children.Insert(1, search);
			content.Children.Insert(2, tagFilter);
			content.Children.Insert(3, noMatch);
			// The search box has the focus when the page shows, so typing searches at once.
			AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => search.Focus(), Avalonia.Threading.DispatcherPriority.Background);
		}

		/// <summary>The songs as close together as in the songbook (up and down go through them, see ListKeys).</summary>
		private static Control SongList(Control[] rows)
		{
			if (rows.Length == 0)
			{
				return new TextBlock { Text = L.T("There are no songs in the songbook yet."), Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
			}

			var list = ListKeys.Stepped(new StackPanel { Spacing = SongsView.SongListSpacing });
			list.Children.AddRange(rows);
			return new ScrollViewer { Content = list };
		}

		/// <summary>
		/// One songbook song, as the songbook shows it (name, then media icons, tags, "in setlist", key, tempo
		/// and beat), with a check box at its left as there; a click anywhere on the song checks or unchecks it,
		/// a double click checks it and adds the checked songs (<paramref name="addNow"/>).
		/// </summary>
		private static Control SongRow(SongDetails song, bool inSetlist, List<CheckBox> boxes, Action<SongDetails, bool> toggle, Action addNow)
		{
			// As the songbook's (see SongsView.CheckableRow), but only for this page: checking a song here
			// doesn't check it in the songbook.
			var box = new CheckBox
			{
				MinWidth = 0,
				Padding = new Thickness(0),
				Margin = new Thickness(-6, -6, 10, -6),
				VerticalAlignment = VerticalAlignment.Center,
			};
			ToolTip.SetTip(box, L.T("Choose {0} to add", song.Name));
			box.IsCheckedChanged += (_, _) => toggle(song, box.IsChecked == true);
			boxes.Add(box);
			DockPanel.SetDock(box, Dock.Left);

			var button = new Button
			{
				Content = new DockPanel { Children = { box, SongsView.SongRow(song, inSetlist ? L.T("in setlist") : null, false, SongsView.SongListExtraHeight) } },
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
				Padding = SongsView.SongListRowPadding,
			};
			button.Click += (_, e) =>
			{
				// (A click on the box itself checks it already.)
				if (e.Source is Visual source && (source == box || box.IsVisualAncestorOf(source)))
				{
					return;
				}

				box.IsChecked = box.IsChecked != true;
			};
			// The double click comes with its second press: the songs are added once that's let go (and its click
			// has toggled the box), so the release doesn't land on what shows next, e.g. close the right drawer
			// opened again. The song is checked again first: the clicks have toggled it. (The button handles the
			// pointer itself, so handled events are listened to too.)
			var adding = false;
			void Add()
			{
				if (!adding)
				{
					return;
				}

				adding = false;
				box.IsChecked = true;
				addNow();
			}

			button.AddHandler(DoubleTappedEvent, (_, e) =>
			{
				e.Handled = true;
				adding = true;
				// Should the release never come here (e.g. the pointer was taken away), it's added all the same.
				Avalonia.Threading.DispatcherTimer.RunOnce(Add, TimeSpan.FromSeconds(1));
			}, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
			button.AddHandler(PointerReleasedEvent, (_, _) =>
			{
				if (adding)
				{
					// After the button's click (which comes with the release).
					Avalonia.Threading.Dispatcher.UIThread.Post(Add, Avalonia.Threading.DispatcherPriority.Background);
				}
			}, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
			// Held: the same, once it's let go.
			HoldToOpen.Add(button, () =>
			{
				box.IsChecked = true;
				addNow();
			}, whenReleased: true);
			// The songbook's outline room around each song (see SelectableList), so the songs line up the same.
			return new Border { BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent, CornerRadius = new CornerRadius(6), Child = button };
		}
	}
}
