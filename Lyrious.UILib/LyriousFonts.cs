using System;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace Lyrious.UILib
{
	/// <summary>
	/// The app's typeface: Barlow (as in RockmaCloud), built into the app (Assets/Fonts, SIL Open Font License),
	/// so every platform shows the same font: a browser can't use the computer's fonts, and a computer or phone
	/// may not have Barlow. Inter (also built in, WithInterFont) stands in for characters Barlow lacks.
	/// </summary>
	public static class LyriousFonts
	{
		/// <summary>The built-in Barlow's key.</summary>
		public const string BarlowCollection = "fonts:Barlow";

		/// <summary>The app's font: Barlow, then Inter.</summary>
		public const string AppFontFamily = BarlowCollection + "#Barlow, fonts:Inter#Inter";

		/// <summary>
		/// Adds Barlow and makes it the app's default font, with Inter for the characters it lacks. Called in
		/// every platform's app builder, after WithInterFont. Without it the default is the platform's own
		/// (e.g. Helvetica on macOS, Inter in a browser), so the app would look different on each.
		/// </summary>
		public static AppBuilder WithLyriousFonts(this AppBuilder builder)
			=> builder
				.ConfigureFonts(fonts => fonts.AddFontCollection(new EmbeddedFontCollection(
					new Uri(BarlowCollection, UriKind.Absolute),
					new Uri("avares://Lyrious.UILib/Assets/Fonts", UriKind.Absolute))))
				.With(new FontManagerOptions
				{
					DefaultFamilyName = BarlowCollection + "#Barlow",
					FontFallbacks = [new FontFallback { FontFamily = new FontFamily("fonts:Inter#Inter") }],
				});
	}
}
