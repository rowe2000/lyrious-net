using System.Collections.Concurrent;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Lyrious.UILib
{
	/// <summary>
	/// The app's icons: line drawings on a 24×24 grid, each an SVG file in Lyrious.UILib/Icons (built
	/// into the app), so they can be opened and changed in any SVG editor. The places' icons here are
	/// shared by the left drawer's items and the titles of the pages they open; the other views load
	/// theirs with <see cref="Load"/>.
	/// </summary>
	public static class AppIcons
	{
		private static readonly ConcurrentDictionary<string, string> loaded = new();

		// A path's drawing in an SVG file: its d attribute (a space before it, so not id="…").
		private static readonly Regex PathData = new(@"\sd\s*=\s*""([^""]*)""", RegexOptions.Compiled);

		/// <summary>
		/// The drawing of the icon in Icons/<paramref name="name"/>.svg (e.g. "close") as path data: its
		/// paths one after the other. How it's drawn (lines or filled, the line width) is up to the view,
		/// as the file shows it. Read once; an icon that isn't there draws nothing.
		/// </summary>
		public static string Load(string name) => loaded.GetOrAdd(name, static name =>
		{
			using var stream = typeof(AppIcons).Assembly.GetManifestResourceStream($"Lyrious.UILib.Icons.{name}.svg");
			if (stream == null)
			{
				System.Diagnostics.Debug.WriteLine($"No icon {name}.svg in Lyrious.UILib/Icons.");
				return "M0,0";
			}

			using var reader = new System.IO.StreamReader(stream);
			return string.Join(" ", PathData.Matches(reader.ReadToEnd()).Select(match => match.Groups[1].Value.Trim()));
		});

		public static string Group => Load("group");
		public static string Setlist => Load("setlist");
		public static string Songbook => Load("songbook");
		public static string FindOnline => Load("find-online");
		public static string Playlog => Load("playlog");
		public static string Settings => Load("settings");
		// A waveform: bars of different heights, as a sound looks.
		public static string SoundFiles => Load("sound-files");
		public static string Sync => Load("sync");
		public static string About => Load("about");
		// An envelope: sending feedback by email.
		public static string Feedback => Load("feedback");
		public static string Profile => Load("profile");
		/// <summary>A MIDI (DIN) socket: a circle with a notch at the top and five pins in an arc.</summary>
		public static string Midi => Load("midi");
		public static string Exit => Load("exit");
		// Logging out: an arrow out of a door (Exit's, the other way round).
		public static string LogOut => Load("log-out");
		// A shield with a tick: managing the whole site.
		public static string SiteManager => Load("site-manager");
		// A magnifying glass: search.
		public static string Search => Load("search");
		/// <summary>A phone or tablet: what's kept on this device.</summary>
		public static string Device => Load("device");
		/// <summary>A chevron pointing right: a folded section (turned down when it's open).</summary>
		public static string Chevron => Load("chevron");
		public static string Trash => Load("trash");

		/// <summary>
		/// The icon as a line drawing at the size given, in the colour of the text around it. The whole
		/// 24×24 grid is scaled (not just the drawing stretched to fit), so every icon keeps its size
		/// on the grid: a short list is as big as it was drawn, not blown up to fill the box.
		/// </summary>
		/// <param name="thickness">The line width on the 24×24 grid (scaled with it).</param>
		public static Avalonia.Controls.Control Create(string data, double size, double thickness = 2)
		{
			var path = new Path
			{
				Data = Geometry.Parse(data),
				StrokeThickness = thickness,
				StrokeLineCap = PenLineCap.Round,
				StrokeJoin = PenLineJoin.Round,
			};
			path.Bind(Shape.StrokeProperty, path.GetObservable(Avalonia.Controls.Documents.TextElement.ForegroundProperty));
			return new Avalonia.Controls.Viewbox
			{
				Width = size,
				Height = size,
				Stretch = Stretch.Uniform,
				VerticalAlignment = VerticalAlignment.Center,
				Child = new Avalonia.Controls.Canvas { Width = 24, Height = 24, Children = { path } },
			};
		}
	}
}
