using System;
using System.Collections.Generic;
using System.Linq;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib
{
	/// <summary>What a release brought: when, its version, and its notes (one line each).</summary>
	public sealed record ReleaseNote(DateTime Date, string Version, IReadOnlyList<string> Notes);

	/// <summary>
	/// The app's release notes, newest first: shown on the About page, and after login ("What's new
	/// in Lyrious") for the releases since the member's last visit. Add a new entry at the top for
	/// each release.
	/// </summary>
	public static class ReleaseNotes
	{
		public static IReadOnlyList<ReleaseNote> All { get; } =
		[
			new(new DateTime(2026, 11, 18), "0.9",
			[
				L.T("Your private group: every member has one, to keep songs and setlists of their own without joining a group."),
				L.T("Group and Setlist pages show your groups and setlists as buttons to pick from; click a name to rename it."),
				L.T("The songbook lets you switch between your private songbook and your group's."),
				L.T("A '|' in the lyrics marks a new bar, like [+1], so the lyrics scroll in time."),
				L.T("Chord grid: chords in bar columns over the words; turn it on with the grid button on the lyrics page."),
				L.T("Spotify and YouTube songs play inside the app, in a small player under the media button, and stop at the song's end."),
				L.T("Delete buttons turn red, and the lyrics use the whole width of the window."),
				L.T("After login you see what's new since your last visit; Exit and About are at the bottom of the menu."),
			]),
		];

		/// <summary>The releases after <paramref name="since"/> (all of them when null), newest first.</summary>
		public static IReadOnlyList<ReleaseNote> Since(DateTime? since)
			=> since is { } time ? All.Where(note => note.Date > time.Date).ToList() : All;

		/// <summary>The app's version, as shown on the About page (e.g. "1.0.0"), from the app's build.</summary>
		public static string AppVersion
		{
			get
			{
				var assembly = System.Reflection.Assembly.GetEntryAssembly() ?? typeof(ReleaseNotes).Assembly;
				var informational = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
					.OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
				// Without the build's source revision ("1.0.0+abc123").
				return informational?.Split('+')[0] ?? assembly.GetName().Version?.ToString() ?? "";
			}
		}

		/// <summary>The git branch the app was built from (e.g. "main"), or null when the build didn't record it.</summary>
		public static string? AppBranch
			=> (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(ReleaseNotes).Assembly)
				.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
				.OfType<System.Reflection.AssemblyMetadataAttribute>()
				.FirstOrDefault(attribute => attribute.Key == "Branch")?.Value;

		/// <summary>
		/// The git commit the app was built from (e.g. "d75f24d"), from the informational version
		/// ("0.1.0.7+main.d75f24d"), or null when the build didn't record it.
		/// </summary>
		public static string? AppCommit
		{
			get
			{
				var assembly = System.Reflection.Assembly.GetEntryAssembly() ?? typeof(ReleaseNotes).Assembly;
				var informational = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
					.OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
				var plus = informational?.IndexOf('+') ?? -1;
				if (plus < 0)
				{
					return null;
				}
				var revision = informational![(plus + 1)..];
				var commit = revision[(revision.LastIndexOf('.') + 1)..];
				return commit.Length > 0 ? commit : null;
			}
		}
	}
}
