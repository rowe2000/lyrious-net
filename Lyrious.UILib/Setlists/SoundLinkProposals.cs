using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// Sound files dropped (or picked) to be linked to songs, before anything is kept: each file with the
	/// song its name fits best (see <see cref="SoundMatching"/>), to change or leave unlinked, and Link and
	/// Cancel. Link keeps the chosen files on this device, adds each to its song's media links (after
	/// the song's other links) and sends it to the server for the band; files not linked aren't kept.
	/// Used by the Sound files page, and for files dropped on a songbook or a setlist.
	/// </summary>
	public sealed class SoundLinkProposals : UserControl
	{
		/// <summary>A song a file can be linked to, and how it's shown in the list (e.g. with its band).</summary>
		public sealed record Candidate(SongDetails Song, string Shown);

		/// <summary>The longest a song's media link field can be (as the lyrics page keeps it).</summary>
		private const int MaxMediaLinkLength = 500;

		private readonly ISoundStore sounds;
		private readonly IReadOnlyList<IStorageFile> lrcFiles;
		private readonly ISetlistService service;

		/// <summary>
		/// Raised when the chosen files were linked: how many, what went wrong with the others (empty when
		/// nothing did), and how many files with the same sound were replaced by them (see <see cref="SoundKeeping"/>).
		/// </summary>
		public event Action<int, IReadOnlyList<string>, int>? Linked;

		/// <summary>How many files were replaced by the ones linked, said after it (e.g. "2 files were replaced"); empty when none.</summary>
		public static string ReplacedText(int replaced)
			=> replaced == 0 ? "" : L.Plural(replaced, "{0} file was replaced", "{0} files were replaced");

		/// <summary>One of a file's choices: its text, and its icon (none for a song).</summary>
		private sealed record Choice(string Text, string? Icon)
		{
			// Its text, also for typing to find a choice in the list.
			public override string ToString() => Text;
		}

		/// <summary>A choice as it's shown, in the list and when chosen: its icon (or room for one), then its text.</summary>
		private static readonly Avalonia.Controls.Templates.FuncDataTemplate<Choice> ChoiceTemplate = new((choice, _) =>
		{
			Control icon = choice?.Icon is { } data ? AppIcons.Create(data, 16) : new Border { Width = 16, Height = 16 };
			icon.VerticalAlignment = VerticalAlignment.Center;
			return new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Spacing = 8,
				Children =
				{
					icon,
					new TextBlock { Text = choice?.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
				},
			};
		});

		/// <summary>Raised when Cancel (or the page's ✕) is pressed: nothing is kept.</summary>
		public event Action? Cancelled;

		/// <param name="files">The sound files, in the order they're listed.</param>
		/// <param name="candidates">The songs to link them to, as listed in each file's choice.</param>
		/// <param name="intro">What the files are matched against, said under the heading.</param>
		/// <param name="noMatch">Said under a file whose name fits no song.</param>
		/// <param name="pageTitle">Shown as a page of its own with this title (and a ✕); else only the list, inside another page.</param>
		/// <param name="addSong">
		/// Makes a song (its name and artist, from the file's name) to link a file to: offered as "Add song" in
		/// each file's choice; null offers none.
		/// </param>
		public SoundLinkProposals(ISoundStore sounds, ISetlistService service, IReadOnlyList<IStorageFile> files, IReadOnlyList<Candidate> candidates,
			string intro, string noMatch, string? pageTitle = null, Func<string, string, Task<SongDetails>>? addSong = null)
		{
			this.sounds = sounds;
			this.service = service;
			// LRC files dropped with the sound files: lyrics for the songs of those with the same names (see LinkAsync).
			lrcFiles = files.Where(file => LrcLyrics.IsLrcFile(file.Name)).ToList();
			files = files.Where(file => MediaLinks.IsSoundFile(file.Name)).ToList();
			var ordered = candidates.OrderBy(c => c.Shown, StringComparer.CurrentCultureIgnoreCase).ToList();
			var matches = SoundMatching.Match(files.Select(file => file.Name).ToList(), ordered.Select(c => c.Song).ToList());
			var dontLink = L.T("Don't link");
			// "Add song" right after "Don't link" (when songs can be made here); the songs after them.
			var firstSong = addSong == null ? 1 : 2;
			var choices = new ComboBox[files.Count];
			var rows = new StackPanel { Spacing = 6 };
			// The files that fit no song first (to pick a song for, or add one), then those that fit one.
			foreach (var i in Enumerable.Range(0, files.Count).OrderBy(i => matches[i] != null))
			{
				// "Don't link" with a ✕, "Add song" with a +; the songs after them, their names in line with those.
				var items = new List<Choice> { new(dontLink, AppIcons.Load("close")) };
				if (addSong != null)
				{
					items.Add(new Choice(L.T("Add song"), PageLayout.AddIcon));
				}

				items.AddRange(ordered.Select(c => new Choice(c.Shown, null)));
				var match = matches[i];
				var choice = new ComboBox
				{
					ItemsSource = items,
					ItemTemplate = ChoiceTemplate,
					SelectedIndex = match == null ? 0 : ordered.FindIndex(c => c.Song.Id == match.Id) + firstSong,
					HorizontalAlignment = HorizontalAlignment.Stretch,
					MaxDropDownHeight = 320,
				};
				choices[i] = choice;
				var fits = match == null ? noMatch : L.T("Fits {0}", match.Name);
				var found = new TextBlock
				{
					Text = fits,
					FontSize = 12,
					Opacity = 0.7,
				};
				// "Add song": which song it makes (its name and artist from the file's name).
				var file = files[i];
				choice.SelectionChanged += (_, _) =>
				{
					if (addSong != null && choice.SelectedIndex == 1)
					{
						var (name, artist) = SoundMatching.NameAndArtist(file.Name);
						found.Text = artist.Length > 0 ? L.T("Adds the song {0} by {1}", name, artist) : L.T("Adds the song {0}", name);
					}
					else
					{
						found.Text = fits;
					}
				};
				var card = new Border
				{
					Padding = new Thickness(12, 8),
					CornerRadius = new CornerRadius(8),
					Child = new StackPanel
					{
						Spacing = 4,
						Children =
						{
							new TextBlock { Text = files[i].Name, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis },
							found,
							choice,
						},
					},
				};
				card.Bind(Border.BackgroundProperty, card.GetResourceObservable(LyriousTheme.CardBrush));
				rows.Children.Add(card);
			}

			var link = PageLayout.OkButton(L.T("Link"));
			// An ✕ only (its tooltip says Cancel).
			var cancel = PageLayout.CancelButton(L.T("Cancel"));
			var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };

			void ShowCount()
			{
				var n = choices.Count(c => c.SelectedIndex > 0);
				count.Text = L.Plural(n, "{0} file to link", "{0} files to link");
				link.IsEnabled = n > 0;
			}

			foreach (var choice in choices)
			{
				choice.SelectionChanged += (_, _) => ShowCount();
			}

			ShowCount();
			cancel.Click += (_, _) => Cancelled?.Invoke();
			link.Click += async (_, _) =>
			{
				link.IsEnabled = false;
				cancel.IsEnabled = false;
				var chosen = new List<(IStorageFile File, SongDetails Song)>();
				var problems = new List<string>();
				for (var i = 0; i < files.Count; i++)
				{
					var index = choices[i].SelectedIndex;
					if (index >= firstSong)
					{
						chosen.Add((files[i], ordered[index - firstSong].Song));
					}
					else if (index == 1 && addSong != null)
					{
						// A song made for it first, named from the file.
						var (name, artist) = SoundMatching.NameAndArtist(files[i].Name);
						try
						{
							chosen.Add((files[i], await addSong(name, artist)));
						}
						catch (Exception ex)
						{
							problems.Add(L.T("Couldn't add the song {0}. {1}", name, ex.Message));
						}
					}
				}

				var (linkProblems, replaced) = await LinkAsync(chosen);
				problems.AddRange(linkProblems);
				if (replaced > 0)
				{
					count.Text += " · " + ReplacedText(replaced);
				}

				Linked?.Invoke(chosen.Count - linkProblems.Count, problems, replaced);
			};

			var list = new DockPanel
			{
				Children =
				{
					new StackPanel
					{
						Spacing = 8,
						Margin = new Thickness(0, 0, 0, 8),
						Children =
						{
							new TextBlock { Text = L.T("Link the dropped sound files"), FontSize = 18, FontWeight = FontWeight.SemiBold, IsVisible = pageTitle == null },
							new TextBlock { Text = intro, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
							new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { link, cancel, count } },
						},
					}.Docked(Dock.Top),
					new ScrollViewer { Content = rows },
				},
			};

			if (pageTitle == null)
			{
				Content = list;
			}
			else
			{
				Content = PageLayout.Page(pageTitle, list, closable: true, icon: AppIcons.SoundFiles);
				// Its ✕ is a cancel too (not only going back): whoever showed it decides where to go.
				AddHandler(PageLayout.CloseRequestedEvent, (_, e) =>
				{
					e.Handled = true;
					Cancelled?.Invoke();
				});
			}
		}

		/// <summary>The sound files among what's dragged (not those in folders: see <see cref="DroppedSoundsAsync"/>).</summary>
		public static IReadOnlyList<IStorageFile> DroppedSounds(DragEventArgs e)
			=> e.DataTransfer.TryGetFiles()?.OfType<IStorageFile>().Where(file => MediaLinks.IsSoundFile(file.Name)).ToList() ?? [];

		/// <summary>Whether what's dragged has sound files, or folders that may have them (looked into when dropped).</summary>
		public static bool HasDroppedSounds(DragEventArgs e)
			=> e.DataTransfer.TryGetFiles()?.Any(item => item is IStorageFolder || item is IStorageFile file && MediaLinks.IsSoundFile(file.Name)) == true;

		// The most sound files taken from dropped folders, so a whole music library dropped by mistake isn't read.
		private const int MaxDroppedSounds = 500;

		/// <summary>
		/// The sound files dropped: those dropped themselves, and those in dropped folders and their
		/// folders, by name within each folder. Empty when there are none.
		/// </summary>
		public static async Task<IReadOnlyList<IStorageFile>> DroppedSoundsAsync(DragEventArgs e)
		{
			var found = new List<IStorageFile>();
			foreach (var item in e.DataTransfer.TryGetFiles() ?? [])
			{
				await AddSoundsAsync(item, found, depth: 0);
			}

			return found;
		}

		private static async Task AddSoundsAsync(IStorageItem item, List<IStorageFile> found, int depth)
		{
			if (found.Count >= MaxDroppedSounds)
			{
				return;
			}

			if (item is IStorageFile file)
			{
				// LRC files too: the lyrics of the sound files with the same names (see LrcLyrics).
				if (MediaLinks.IsSoundFile(file.Name) || LrcLyrics.IsLrcFile(file.Name))
				{
					found.Add(file);
				}

				return;
			}

			// A few folders deep (an artist's folder with its albums' folders).
			if (item is not IStorageFolder folder || depth > 4)
			{
				return;
			}

			var items = new List<IStorageItem>();
			try
			{
				await foreach (var inside in folder.GetItemsAsync())
				{
					items.Add(inside);
				}
			}
			catch (Exception ex)
			{
				// A folder that can't be read is left out.
				System.Diagnostics.Debug.WriteLine($"Couldn't read the folder {folder.Name}: {ex.Message}");
				return;
			}

			foreach (var inside in items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
			{
				await AddSoundsAsync(inside, found, depth + 1);
			}
		}

		/// <summary>
		/// Keeps each file on this device, adds it to its song's media links and sends it to the server for
		/// the band; what went wrong, one line per file it went wrong for, and how many files with the same
		/// sound were replaced.
		/// </summary>
		private async Task<(IReadOnlyList<string> Problems, int Replaced)> LinkAsync(IReadOnlyList<(IStorageFile File, SongDetails Song)> chosen)
		{
			var problems = new List<string>();
			var replaced = 0;
			// The songs as saved here so far: two files for the same song both stay linked.
			var saved = new Dictionary<Guid, SongDetails>();
			foreach (var (file, chosenSong) in chosen)
			{
				var song = saved.GetValueOrDefault(chosenSong.Id, chosenSong);
				try
				{
					// The same sound as a file already here (whatever its name): that one, not a copy (see SoundKeeping).
					var kept = await SoundKeeping.KeepAsync(sounds, file);
					if (kept.TooBig || kept.Sound is not { } sound)
					{
						problems.Add(L.T("{0} is too big: a sound file can be at most {1} MB.", file.Name, MediaLinks.MaxSoundSize / (1024 * 1024)));
						continue;
					}

					// Linked once: other links to the same sound go (the first stays, with its start and stop).
					if (SoundKeeping.Linked(song.MediaLink, sound, kept.SameIds, MaxMediaLinkLength, out var noRoom) is not { } field)
					{
						problems.Add(L.T("{0}: {1}", song.Name, L.T(noRoom!)));
						continue;
					}

					// A song without lyrics gets those of an LRC file with the sound file's name (dropped with it, or beside it).
					var lyrics = string.IsNullOrWhiteSpace(song.Lyrics) ? await LrcLyrics.ReadForAsync(file, lrcFiles) : null;
					if (field == song.MediaLink && lyrics == null)
					{
						problems.Add(L.T("{0} is linked to {1} already.", file.Name, song.Name));
					}
					else
					{
						var updated = await service.UpdateSongAsync(song with { MediaLink = field, Lyrics = lyrics ?? song.Lyrics });
						saved[updated.Id] = updated;
						SoundSync.Upload(updated.Id, sound.Id);
					}

					// The other copies of the sound: the band's songs link the kept one instead, and they're deleted.
					replaced += await SoundKeeping.ReplaceSameAsync(sounds, kept, song.Id, MaxMediaLinkLength);
				}
				catch (Exception ex)
				{
					problems.Add(L.T("Couldn't keep {0}. {1}", file.Name, ex.Message));
				}
			}

			return (problems, replaced);
		}
	}
}
