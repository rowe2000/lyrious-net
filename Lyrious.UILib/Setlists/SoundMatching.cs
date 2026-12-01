using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// Finds the songs sound files are recordings of, by their names: "03 - Abba - Dancing Queen.mp3"
	/// is the song "Dancing Queen" (better still by Abba). Each song goes to one file at most.
	/// </summary>
	public static partial class SoundMatching
	{
		/// <summary>
		/// For each file name, the best song for it among <paramref name="songs"/> (null if none fits),
		/// a song given to the file it fits best.
		/// </summary>
		public static IReadOnlyList<SongDetails?> Match(IReadOnlyList<string> fileNames, IReadOnlyList<SongDetails> songs)
		{
			var scores = new List<(int File, SongDetails Song, int Score)>();
			for (var i = 0; i < fileNames.Count; i++)
			{
				foreach (var song in songs)
				{
					var score = Score(fileNames[i], song);
					if (score > 0)
					{
						scores.Add((i, song, score));
					}
				}
			}

			var matched = new SongDetails?[fileNames.Count];
			var taken = new HashSet<Guid>();
			foreach (var (file, song, _) in scores.OrderByDescending(s => s.Score))
			{
				if (matched[file] == null && taken.Add(song.Id))
				{
					matched[file] = song;
				}
			}

			return matched;
		}

		/// <summary>
		/// A song's name and artist from a sound file's name, for a song made for it: "Title - Artist"
		/// (as "Don't Dream It's Over - Crowded House.m4a"), without a track number in front ("03 - ",
		/// "1. ", "07 "; a single number and a space stays: "9 to 5"); the artist empty when there's none.
		/// </summary>
		public static (string Name, string Artist) NameAndArtist(string fileName)
		{
			var title = NewSongTrackNumber().Replace(Path.GetFileNameWithoutExtension(fileName), "").Trim();
			var parts = title.Split(" - ", 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			var name = parts.Length > 0 ? SongTitles.Clean(parts[0]) : title;
			return (name.Length > 0 ? name : title, parts.Length > 1 ? parts[1] : "");
		}

		// A track number in front of a file name, for a new song's name: two or three digits and a space,
		// or a number and a separator.
		[GeneratedRegex(@"^\s*(\d{1,3}\s*[-._)]+\s*|\d{2,3}\s+)")]
		private static partial Regex NewSongTrackNumber();

		/// <summary>
		/// How well a file name fits a song: 0 not at all; more is better. A number in front ("03 - …") is
		/// taken for a track number, unless the name fits better with it ("9 to 5 - Dolly Parton").
		/// </summary>
		public static int Score(string fileName, SongDetails song)
		{
			var whole = Path.GetFileNameWithoutExtension(fileName);
			var withoutNumber = TrackNumber().Replace(whole, "");
			return Math.Max(TitleScore(withoutNumber, song), withoutNumber == whole ? 0 : TitleScore(whole, song));
		}

		/// <summary>How well a file's title (its name without the extension) fits a song: 0 not at all; more is better.</summary>
		private static int TitleScore(string title, SongDetails song)
		{
			var name = Normal(song.Name);
			if (name.Length == 0)
			{
				return 0;
			}

			var whole = Normal(title);
			if (whole.Length == 0)
			{
				return 0;
			}

			// "Artist - Title" (or "Title - Artist"): a part that is the song's name fits best after the whole name.
			var parts = title.Split(" - ", StringSplitOptions.RemoveEmptyEntries).Select(Normal).ToArray();
			int score;
			if (whole == name)
			{
				score = 1000;
			}
			else if (parts.Contains(name))
			{
				score = 900;
			}
			else if ($" {whole} ".Contains($" {name} ") && name.Length >= 3)
			{
				// The name among other words, the longer the surer.
				score = 100 + name.Length;
			}
			else if ($" {name} ".Contains($" {whole} ") && whole.Length >= 4)
			{
				score = 50 + whole.Length;
			}
			else
			{
				return 0;
			}

			var artist = Normal(song.Artist);
			if (artist.Length > 0 && $" {whole} ".Contains($" {artist} "))
			{
				score += 20;
			}

			return score;
		}

		/// <summary>Lower case letters and digits, one space between words, apostrophes left out, accents kept (å, ä, ö are letters of their own).</summary>
		private static string Normal(string? text)
		{
			var builder = new StringBuilder();
			// Composed first: the Mac names files with "a" and a separate accent mark for "ä", which
			// would otherwise count as a letter and a space, and never be the song's "ä".
			foreach (var c in (text ?? "").Normalize(NormalizationForm.FormC).ToLowerInvariant())
			{
				// An apostrophe joins its word ("don't" is "dont", as names are often written without it).
				if (c is '\'' or '\u2019' or '\u2018' or '\u00B4' or '`')
				{
					continue;
				}

				builder.Append(char.IsLetterOrDigit(c) ? c : ' ');
			}

			return Spaces().Replace(builder.ToString(), " ").Trim();
		}

		// "01 ", "1. ", "03 - ", "12_" in front of the title.
		[GeneratedRegex(@"^\s*\d{1,3}\s*[-._)]*\s+|^\s*\d{1,3}[-._)]+\s*")]
		private static partial Regex TrackNumber();

		[GeneratedRegex(@"\s+")]
		private static partial Regex Spaces();
	}
}
