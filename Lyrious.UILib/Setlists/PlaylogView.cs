using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Layout;
using Avalonia.Media;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// The band's sessions (playlogs): at the top the latest one with the songs played in it (time,
	/// song, tempo, key, length and conductor's initials); below, all sessions, newest first, each by
	/// its date, its number of songs and the setlists used. Tapping one there shows it at the top instead;
	/// the one shown is highlighted. A session can have recordings from several members' devices: they're
	/// listed with the session (each to play), and a song is found in them by its time (the play's start
	/// and length against when a recording started), so it plays from whichever recording has it. The
	/// session's recordings can be exported (OGG files), and so can each song (its part, as a file of its own).
	/// </summary>
	public sealed class PlaylogView : UserControl
	{
		private readonly IReadOnlyList<PlaylogSummary> playlogs;
		private readonly StackPanel shown = new() { Spacing = 8 };
		private readonly TextBlock shownTitle = new() { FontSize = 20, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 10, 0) };
		// The date and time after the title: smaller and dimmed, on the title's baseline (the
		// smaller text sits a little less deep below it).
		private readonly TextBlock shownDate = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) };
		private readonly List<(PlaylogSummary Playlog, Button Row)> rows = [];
		// Exports the shown session's recording; shown when it has one.
		private readonly Button exportSession = HomeView.IconButton(ExportIcon, L.T("Export the session's recording…"));
		// How an export went.
		private readonly TextBlock notice = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap, IsVisible = false };
		private PlaylogSummary? shownPlaylog;

		// An arrow down onto a line: saving to the device.
		private static string ExportIcon => AppIcons.Load("export");

		/// <param name="setlistsUsed">The setlists used in each session (by its id), as far as is known.</param>
		public PlaylogView(GroupSummary group, IReadOnlyList<PlaylogSummary> playlogs, IReadOnlyDictionary<Guid, IReadOnlyList<string>>? setlistsUsed = null)
		{
			this.playlogs = playlogs;

			Control body;
			if (playlogs.Count == 0)
			{
				body = new TextBlock { Text = L.T("Nothing has been played yet."), Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
			}
			else
			{
				var list = new StackPanel { Spacing = 8 };
				foreach (var playlog in playlogs)
				{
					// The date (compact, no time), and the number of songs with the setlists used.
					var detail = Count(playlog);
					if (setlistsUsed?.GetValueOrDefault(playlog.Id) is { Count: > 0 } setlists)
					{
						detail += " · " + string.Join(", ", setlists);
					}

					var row = PageLayout.ListRow(CompactDate(playlog.CreatedAt), null, () => Show(playlog));
					row.Content = SessionRowContent(CompactDate(playlog.CreatedAt), detail);
					AddSessionPlayer(row, playlog);
					rows.Add((playlog, row));
					list.Children.Add(row);
				}

				body = new ScrollViewer
				{
					Content = new StackPanel
					{
						Spacing = 8,
						Children =
						{
							new WrapPanel { Orientation = Orientation.Horizontal, Children = { shownTitle, shownDate, exportSession } },
							notice,
							shown,
							Section(L.T("All sessions")),
							list,
						},
					},
				};
				exportSession.VerticalAlignment = VerticalAlignment.Bottom;
				exportSession.Click += (_, _) =>
				{
					if (shownPlaylog is { } session)
					{
						_ = ExportSessionAsync(session);
					}
				};
				Show(playlogs[0]);
			}

			Content = PageLayout.Page(L.T("Sessions"), body, closable: true, icon: AppIcons.Playlog);
		}

		/// <summary>Shows the playlog's songs at the top, and highlights its row in the list.</summary>
		private void Show(PlaylogSummary playlog)
		{
			shownPlaylog = playlog;
			notice.IsVisible = false;
			exportSession.IsVisible = Recordings(playlog).Count > 0;
			shownTitle.Text = ReferenceEquals(playlog, playlogs[0]) ? L.T("Last session") : L.T("Session");
			shownDate.Text = Date(playlog.CreatedAt);
			shown.Children.Clear();
			if (playlog.Plays.Count == 0)
			{
				shown.Children.Add(new TextBlock { Text = L.T("No songs in this session."), Opacity = 0.7 });
			}

			// Up and down go through the songs played (see ListKeys).
			if (ListKeys.GetStepper(shown) == null)
			{
				ListKeys.Stepped(shown);
			}

			foreach (var play in playlog.Plays)
			{
				shown.Children.Add(PlayRow(playlog, play));
			}

			// Every member's and device's recording of the session, each to play as a whole.
			if (playlog.AllRecordings.Count > 0 && App.SoundStore is { } sounds)
			{
				shown.Children.Add(new TextBlock { Text = L.T("Recordings"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
				foreach (var recording in playlog.AllRecordings)
				{
					if (FileOf(recording) is { } file)
					{
						shown.Children.Add(RecordingRow(sounds, recording, file));
					}
				}
			}

			foreach (var (rowPlaylog, row) in rows)
			{
				if (ReferenceEquals(rowPlaylog, playlog))
				{
					row.Classes.Add("accent");
				}
				else
				{
					row.Classes.Remove("accent");
				}
			}
		}

		/// <summary>
		/// A play button at the right of a recorded session's row: it plays the whole session's recording
		/// (its first file, when it was recorded in several), with how far it has played along the bottom;
		/// meanwhile the song it's at shows as playing among the session's songs, when they're shown.
		/// </summary>
		private static void AddSessionPlayer(Button row, PlaylogSummary playlog)
		{
			if (Recordings(playlog) is not [var recording, ..] || App.SoundStore is not { } sounds || row.Content is not Control content)
			{
				return;
			}

			var player = new SoundItemPlayer(sounds, recording.Id, L.T("Play the whole session"),
				async () => (await SoundSync.HasAsync(sounds, recording) || await SoundSync.FetchAsync(recording.Id)) && await sounds.PlayAsync(recording.Id),
				needsDownload: null);
			player.Button.Margin = new Thickness(8, 0, 0, 0);
			DockPanel.SetDock(player.Button, Dock.Right);
			// Out of the row first: a control can be in one place only.
			row.Content = null;
			var line = new DockPanel { Children = { player.Button, content } };
			// Less room above and below, so the row is as high as without the button; the button at the edge.
			var padding = new Thickness(16, 4, 0, 4);
			row.Padding = padding;
			var card = player.Card(line, padding);
			// The row's own padding is the room around it: the bar reaches out to the row's edges.
			card.Padding = new Thickness(0);
			card.ClipToBounds = false;
			row.Content = card;

			// Where each song starts in the recording: a thin line up from the bottom edge (a fifth of the
			// row's height), along the same width as the bar, by its time in the recording's length.
			var starts = playlog.Plays
				.Select(play => PartOf(playlog, play, recording.Id))
				.Where(part => part?.Start != null)
				.Select(part => part!.Start!.Value)
				.ToList();
			if (starts.Count == 0 || card.Child is not Panel inCard)
			{
				return;
			}

			var marks = new Canvas { IsHitTestVisible = false, Margin = new Thickness(-padding.Left, 0, -padding.Right, -padding.Bottom) };
			inCard.Children.Insert(0, marks);
			// Until the file's own length is read here: as long as it was kept with the session (or where its last song stops).
			var length = recording.Stop ?? starts.DefaultIfEmpty(0).Max();
			void Place()
			{
				marks.Children.Clear();
				var width = marks.Bounds.Width;
				var height = Math.Round(row.Bounds.Height * 0.2);
				if (width <= 0 || height <= 0 || length is not > 0)
				{
					return;
				}

				foreach (var start in starts)
				{
					var line = new Avalonia.Controls.Shapes.Rectangle { Width = 1.5, Height = height, Opacity = 0.6 };
					line.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, row.GetObservable(Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty));
					Canvas.SetLeft(line, Math.Clamp(start / length, 0, 1) * width - 0.75);
					Canvas.SetTop(line, marks.Bounds.Height - height);
					marks.Children.Add(line);
				}
			}

			marks.SizeChanged += (_, _) => Place();
			_ = ReadLengthAsync();
			async Task ReadLengthAsync()
			{
				try
				{
					if (await SoundSync.OggSecondsAsync(sounds, recording.Id) is { } seconds && seconds > 0)
					{
						length = seconds;
						Place();
					}
				}
				catch (Exception ex)
				{
					System.Diagnostics.Debug.WriteLine($"Couldn't read the session recording's length: {ex.Message}");
				}
			}
		}

		/// <summary>
		/// A session's row in the list: its date always in full at the left, and the number of songs
		/// with the setlists used at the right, cut short with "…" when they don't fit.
		/// </summary>
		private static Control SessionRowContent(string date, string detail)
		{
			var dateText = new TextBlock { Text = date, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
			DockPanel.SetDock(dateText, Dock.Left);
			var detailText = new TextBlock
			{
				Text = detail,
				Opacity = 0.7,
				Margin = new Thickness(12, 0, 0, 0),
				TextTrimming = TextTrimming.CharacterEllipsis,
				TextAlignment = TextAlignment.Right,
				VerticalAlignment = VerticalAlignment.Center,
			};
			// The whole list of setlists, for when it's cut short.
			ToolTip.SetTip(detailText, detail);
			return new DockPanel { Children = { dateText, detailText } };
		}

		/// <summary>One song played: the song, then tempo · key · length · conductor's initials.</summary>
		private Control PlayRow(PlaylogSummary playlog, PlayEntry play)
		{
			var content = PageLayout.RowContent(play.SongName, Details(play));
			// As high as a row with the play button (its 18 px icon and 8 px around it), with or without one.
			var row = new DockPanel { MinHeight = 34 };
			// The band's recording of the play (when a device recorded it): its part of the session's
			// recording, played here from where the song starts until it stops, fetched from the server first
			// when it isn't on this device (or the copy here ends before the song), with how far it has played
			// along the bottom.
			SoundItemPlayer? player = null;
			if (PartOf(playlog, play) is { } recording && App.SoundStore is { } sounds)
			{
				// (Not on this device: a download button first; the play still fetches it if it's gone meanwhile.)
				player = new SoundItemPlayer(sounds, recording.Id, L.T("Play the band's recording of it"),
					async () => (await SoundSync.HasAsync(sounds, recording) || await SoundSync.FetchAsync(recording.Id)) && await sounds.PlayAsync(recording.Id),
					needsDownload: null, start: recording.Start, stop: recording.Stop);
				DockPanel.SetDock(player.Button, Dock.Right);
				row.Children.Add(player.Button);

				// Its part of the recording as a file of its own.
				var export = HomeView.IconButton(ExportIcon, L.T("Export the song's recording…"));
				export.VerticalAlignment = VerticalAlignment.Center;
				export.Click += (_, _) => _ = ExportSongAsync(play, recording);
				DockPanel.SetDock(export, Dock.Right);
				row.Children.Add(export);
			}

			row.Children.Add(content);
			// Room at the left, so the song name isn't against the edge, and at the right for the conductor's
			// initials (the play button, when there is one, is at the edge): the list stays compact.
			var padding = new Thickness(16, 0, player == null ? 16 : 0, 0);
			var card = player?.Card(row, padding) ?? new Border { Padding = padding, Child = row };
			card.CornerRadius = new CornerRadius(6);
			ListKeys.SetIsItem(card, true);
			card.Bind(Border.BackgroundProperty, card.GetResourceObservable(LyriousTheme.CardBrush));
			return card;
		}

		/// <summary>
		/// The session's recordings (sound files), each once: those kept with the session, earliest first (each
		/// as long as it was kept), then any only a play names (from older versions of the app), with where its
		/// last song stops.
		/// </summary>
		private static List<SoundFile> Recordings(PlaylogSummary playlog)
		{
			var files = playlog.AllRecordings.Select(FileOf).OfType<SoundFile>().ToList();
			foreach (var play in playlog.Plays)
			{
				if (MediaLinks.SoundOf(play.Recording) is not { } sound)
				{
					continue;
				}

				var at = files.FindIndex(file => file.Id == sound.Id);
				if (at < 0)
				{
					files.Add(sound with { Start = null });
				}
				else if (sound.Stop is { } stop && files[at].Stop is { } before && stop > before)
				{
					files[at] = files[at] with { Stop = stop };
				}
			}

			return files;
		}

		/// <summary>A session recording's sound file, as long as it was kept (its stop); null when its link isn't a sound file's.</summary>
		private static SoundFile? FileOf(SessionRecordingEntry recording)
			=> MediaLinks.SoundOf(recording.Sound) is { } sound
				? sound with { Start = null, Stop = recording.Duration > TimeSpan.Zero ? recording.Duration.TotalSeconds : null }
				: null;

		/// <summary>
		/// Where a song played in the session is in one of its recordings: the first (earliest) that has it, by
		/// the play's start against the recording's (and its length, else up to the next song), or only in the
		/// one given (<paramref name="inFile"/>, its sound file's id). Else the recording its play names (older
		/// versions of the app). Null when no recording has it.
		/// </summary>
		private static SoundFile? PartOf(PlaylogSummary playlog, PlayEntry play, string? inFile = null)
		{
			var next = playlog.Plays.Where(other => other.PlayedAt > play.PlayedAt).Select(other => (DateTime?)other.PlayedAt).Min();
			foreach (var recording in playlog.AllRecordings)
			{
				if (FileOf(recording) is not { } file || inFile != null && file.Id != inFile)
				{
					continue;
				}

				var start = (play.PlayedAt.ToUniversalTime() - recording.StartedAt.ToUniversalTime()).TotalSeconds;
				var length = play.Duration > TimeSpan.Zero ? play.Duration.TotalSeconds
					: next is { } then ? (then.ToUniversalTime() - play.PlayedAt.ToUniversalTime()).TotalSeconds
					: (double?)null;
				// Started (give or take a clock's second) before the song, and long enough to have reached it.
				if (start >= -2 && recording.Duration.TotalSeconds > Math.Max(0, start))
				{
					var from = Math.Max(0, start);
					var until = length is { } seconds ? Math.Min(start + seconds, recording.Duration.TotalSeconds) : (double?)null;
					return file with { Start = from, Stop = until is { } end && end > from ? end : null };
				}
			}

			return MediaLinks.SoundOf(play.Recording) is { } named && (inFile == null || named.Id == inFile) ? named : null;
		}

		/// <summary>
		/// A recording of the session in its list: who recorded it, when it started and how long it is, with a
		/// play button (and how far it has played along the bottom).
		/// </summary>
		private static Control RecordingRow(ISoundStore sounds, SessionRecordingEntry recording, SoundFile file)
		{
			var who = string.IsNullOrWhiteSpace(recording.Member) ? L.T("A member") : recording.Member;
			var length = recording.Duration.ToString(recording.Duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
			var content = PageLayout.RowContent(who, $"{recording.StartedAt.ToLocalTime():t} · {length}");
			var player = new SoundItemPlayer(sounds, file.Id, L.T("Play {0}'s recording", who),
				async () => (await SoundSync.HasAsync(sounds, file) || await SoundSync.FetchAsync(file.Id)) && await sounds.PlayAsync(file.Id),
				needsDownload: null);
			DockPanel.SetDock(player.Button, Dock.Right);
			var row = new DockPanel { MinHeight = 34, Children = { player.Button, content } };
			var card = player.Card(row, new Thickness(16, 0, 0, 0));
			card.CornerRadius = new CornerRadius(6);
			card.Bind(Border.BackgroundProperty, card.GetResourceObservable(LyriousTheme.CardBrush));
			return card;
		}

		/// <summary>The sound file's content, fetched from the server first when it isn't on this device (or ends too soon); null when it can't be had.</summary>
		private static async Task<Stream?> OpenRecordingAsync(ISoundStore sounds, SoundFile sound)
		{
			if (!await SoundSync.HasAsync(sounds, sound))
			{
				await SoundSync.FetchAsync(sound.Id);
			}

			return await sounds.OpenAsync(sound.Id);
		}

		/// <summary>Saves the session's recording where the user picks: its OGG file, or its files together in a zip file when it has several.</summary>
		private async Task ExportSessionAsync(PlaylogSummary playlog)
		{
			var files = Recordings(playlog);
			if (files.Count == 0 || App.SoundStore is not { } sounds)
			{
				return;
			}

			var single = files.Count == 1;
			var suggested = single ? FileName(files[0].Name, ".ogg") : FileName(L.T("Session {0}", playlog.CreatedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ".zip");
			await SaveAsync(suggested, async content =>
			{
				if (single)
				{
					await using var sound = await OpenRecordingAsync(sounds, files[0]) ?? throw new FileNotFoundException(L.T("The sound file isn't on this device or the server (yet)."));
					await sound.CopyToAsync(content);
					return;
				}

				using var zip = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true);
				var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				foreach (var file in files)
				{
					await using var sound = await OpenRecordingAsync(sounds, file) ?? throw new FileNotFoundException(L.T("The sound file isn't on this device or the server (yet)."));
					var name = FileName(file.Name, ".ogg");
					for (var n = 2; !names.Add(name); n++)
					{
						name = $"{Path.GetFileNameWithoutExtension(FileName(file.Name, ".ogg"))} ({n}).ogg";
					}

					// Sound files are compressed already: stored as they are.
					await using var into = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
					await sound.CopyToAsync(into);
				}
			});
		}

		/// <summary>Saves the song's part of the session's recording where the user picks, as an OGG file of its own (named after the song and when it was played).</summary>
		private async Task ExportSongAsync(PlayEntry play, SoundFile recording)
		{
			if (App.SoundStore is not { } sounds)
			{
				return;
			}

			var name = FileName($"{play.SongName} {play.PlayedAt.ToString("yyyy-MM-dd HH.mm", CultureInfo.InvariantCulture)}", Path.GetExtension(recording.Id));
			await SaveAsync(name, async content =>
			{
				await using var sound = await OpenRecordingAsync(sounds, recording) ?? throw new FileNotFoundException(L.T("The sound file isn't on this device or the server (yet)."));
				if (recording.Start == null && recording.Stop == null || !recording.Id.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
				{
					// The whole file is the song's (a recording of the play alone).
					await sound.CopyToAsync(content);
					return;
				}

				// Read off the sound thread: a long session's file takes a moment.
				var part = await Task.Run(() => OggOpusCut.Cut(sound, recording.Start ?? 0, recording.Stop, play.SongName));
				await content.WriteAsync(part);
			});
		}

		/// <summary>Asks where to save a file (suggesting the name), makes it, and writes it there; says how it went under the title.</summary>
		private async Task SaveAsync(string suggested, Func<Stream, Task> make)
		{
			notice.IsVisible = false;
			if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
			{
				ShowNotice(L.T("Saving files isn't possible here."));
				return;
			}

			var extension = Path.GetExtension(suggested);
			var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
			{
				Title = L.T("Export"),
				SuggestedFileName = suggested,
				DefaultExtension = extension.TrimStart('.'),
				FileTypeChoices =
				[
					extension == ".zip"
						? new FilePickerFileType(L.T("Zip file")) { Patterns = ["*.zip"] }
						: new FilePickerFileType(L.T("Sound file")) { Patterns = ["*" + extension] },
				],
			});
			if (file == null)
			{
				return;
			}

			ShowNotice(L.T("Exporting…"));
			try
			{
				// Made here first, then written at once: the browser's files are only written to as a whole.
				using var content = new MemoryStream();
				await make(content);
				await using (var output = await file.OpenWriteAsync())
				{
					content.Position = 0;
					await content.CopyToAsync(output);
				}

				ShowNotice(L.T("Exported to {0}.", file.Name));
			}
			catch (Exception ex)
			{
				ShowNotice(L.T("Couldn't export. {0}", ex.Message));
			}
		}

		private void ShowNotice(string text)
		{
			notice.Text = text;
			notice.IsVisible = true;
		}

		/// <summary>A name to save a file under: without what a file name can't have, with the extension.</summary>
		private static string FileName(string name, string extension)
		{
			var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
			var clean = new string(name.Trim().Select(c => invalid.Contains(c) ? '-' : c).ToArray());
			if (clean.Length == 0)
			{
				clean = "recording";
			}

			return clean.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? clean : clean + extension;
		}

		private static string Details(PlayEntry play)
		{
			// Tempo before key, as song details go everywhere.
			var parts = new List<string>();
			if (play.Tempo > 0)
			{
				parts.Add($"{play.Tempo.ToString("0.#", CultureInfo.InvariantCulture)} bpm");
			}

			if (!string.IsNullOrWhiteSpace(play.Key))
			{
				parts.Add(play.Key);
			}

			if (play.Duration > TimeSpan.Zero)
			{
				parts.Add(play.Duration.ToString(play.Duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture));
			}

			if (!string.IsNullOrWhiteSpace(play.Conductor))
			{
				parts.Add(Initials(play.Conductor));
			}

			return string.Join(" · ", parts);
		}

		/// <summary>A name's initials, e.g. "Robert Westman" → "RW".</summary>
		private static string Initials(string name) =>
			string.Concat(name.Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries).Select(part => char.ToUpper(part[0], CultureInfo.CurrentCulture)));

		private static string Date(DateTime when) => $"{when:D} {when:t}";

		/// <summary>A date in short: "20 Nov" this year, else "20 Nov 2025" (no time).</summary>
		private static string CompactDate(DateTime when)
			=> when.ToString(when.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture);

		private static string Count(PlaylogSummary playlog) => playlog.Plays.Count == 1 ? L.T("1 song") : L.T("{0} songs", playlog.Plays.Count);

		private static TextBlock Section(string title) => new()
		{
			Text = title,
			FontSize = 20,
			FontWeight = FontWeight.SemiBold,
			Margin = new Thickness(0, 16, 0, 0),
		};
	}
}
