using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// Lyrics from an LRC file (lyrics with the time of each line, "[01:23.45] words", as music players use
	/// them), as the app's lyrics: each line after its time tag (see <see cref="ChordPro"/>), so they scroll in
	/// time with the song. Found beside a sound file with the same name ("Song - Artist.m4a" and
	/// "Song - Artist.lrc").
	/// </summary>
	public static partial class LrcLyrics
	{
		/// <summary>Whether the file is an LRC file (by its name).</summary>
		public static bool IsLrcFile(string fileName) => fileName.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// The LRC text as lyrics: its lines in time order, each after its time ("[1:23.45] words"; a line with
		/// several times once at each); its information lines ([ar:], [ti:], [length:] …) left out, its [offset:]
		/// taken into the times, and the times of single words ("&lt;01:23.45&gt;") left out.
		/// </summary>
		public static string ToLyrics(string lrc)
		{
			var offset = 0.0;
			var lines = new List<(double Seconds, int Order, string Text)>();
			var last = 0.0;
			foreach (var raw in lrc.Replace("\r\n", "\n").Split('\n'))
			{
				var line = WordTime().Replace(raw, "").TrimEnd();
				if (LineTimes().Match(line) is { Success: true } timed)
				{
					var text = line[timed.Length..].Trim();
					foreach (Match time in Time().Matches(timed.Value))
					{
						last = Seconds(time);
						lines.Add((last, lines.Count, text));
					}
				}
				else if (Information().Match(line.Trim()) is { Success: true } information)
				{
					// [offset:+250]: the lines come that many milliseconds sooner.
					if (information.Groups["name"].Value.Equals("offset", StringComparison.OrdinalIgnoreCase)
					    && double.TryParse(information.Groups["value"].Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var milliseconds))
					{
						offset = milliseconds / 1000;
					}
				}
				else if (line.Trim().Length > 0)
				{
					// A line without a time: after the line before it.
					lines.Add((last, lines.Count, line.Trim()));
				}
			}

			return string.Join("\n", lines
				.OrderBy(line => line.Seconds)
				.ThenBy(line => line.Order)
				.Select(line => $"[{Format(Math.Max(0, line.Seconds - offset))}] {line.Text}".TrimEnd()));
		}

		/// <summary>
		/// The LRC file for a sound file: one of <paramref name="lrcFiles"/> with its name (but ".lrc"), else one
		/// beside it in its folder (where that can be looked in); null when there's none.
		/// </summary>
		public static async Task<IStorageFile?> FindAsync(IStorageFile sound, IEnumerable<IStorageFile> lrcFiles)
		{
			var name = Path.GetFileNameWithoutExtension(sound.Name);
			if (lrcFiles.FirstOrDefault(file => string.Equals(Path.GetFileNameWithoutExtension(file.Name), name, StringComparison.OrdinalIgnoreCase)) is { } given)
			{
				return given;
			}

			try
			{
				if (await sound.GetParentAsync() is { } folder)
				{
					return await folder.GetFileAsync(name + ".lrc") ?? await folder.GetFileAsync(name + ".LRC");
				}
			}
			catch (Exception ex)
			{
				// A folder that can't be looked in (a browser, a sandbox): no LRC file then.
				System.Diagnostics.Debug.WriteLine($"Couldn't look for lyrics beside {sound.Name}: {ex.Message}");
			}

			return null;
		}

		/// <summary>The lyrics in the LRC file for a sound file (see <see cref="FindAsync"/>); null when there's none (or it can't be read).</summary>
		public static async Task<string?> ReadForAsync(IStorageFile sound, IEnumerable<IStorageFile> lrcFiles)
		{
			try
			{
				if (await FindAsync(sound, lrcFiles) is not { } lrc)
				{
					return null;
				}

				await using var stream = await lrc.OpenReadAsync();
				using var reader = new StreamReader(stream);
				var lyrics = ToLyrics(await reader.ReadToEndAsync());
				return string.IsNullOrWhiteSpace(lyrics) ? null : lyrics;
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't read the lyrics for {sound.Name}: {ex.Message}");
				return null;
			}
		}

		private static double Seconds(Match time)
		{
			var minutes = int.Parse(time.Groups["m"].Value, CultureInfo.InvariantCulture);
			var seconds = int.Parse(time.Groups["s"].Value, CultureInfo.InvariantCulture);
			var fraction = time.Groups["f"].Success ? double.Parse("0." + time.Groups["f"].Value, CultureInfo.InvariantCulture) : 0;
			return minutes * 60 + seconds + fraction;
		}

		/// <summary>"1:23.45" (minutes, seconds and hundredths), as the app's time tags have it.</summary>
		private static string Format(double seconds)
		{
			var hundredths = (long)Math.Round(seconds * 100);
			return string.Create(CultureInfo.InvariantCulture, $"{hundredths / 6000}:{hundredths / 100 % 60:00}.{hundredths % 100:00}");
		}

		// The times in front of a line: "[01:23.45]", one or more.
		[GeneratedRegex(@"^\s*(\[\d+:\d+(?:[.:]\d+)?\])+")]
		private static partial Regex LineTimes();

		// One time: minutes, seconds and perhaps a fraction (after '.' or ':').
		[GeneratedRegex(@"\[(?<m>\d+):(?<s>\d+)(?:[.:](?<f>\d+))?\]")]
		private static partial Regex Time();

		// A word's time in enhanced LRC: "<01:23.45>".
		[GeneratedRegex(@"<\d+:\d+(?:[.:]\d+)?>")]
		private static partial Regex WordTime();

		// An information line: "[ar:Harry Styles]", "[length: 02:54]", "[offset:+250]".
		[GeneratedRegex(@"^\[(?<name>[A-Za-z#]+):(?<value>.*)\]$")]
		private static partial Regex Information();
	}
}
