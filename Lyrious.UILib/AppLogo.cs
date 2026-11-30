using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Lyrious.UILib
{
	/// <summary>
	/// The app's logo, the singer (branding/lyrious-logo.svg, built into the app as the icon "logo":
	/// one grey path), drawn as a shape, so it scales sharply to any size without an SVG library. The
	/// shape is stretched to fit, so where it sits on the SVG's page doesn't matter.
	/// </summary>
	public static class AppLogo
	{
		private static Geometry? geometry;

		/// <summary>The singer, <paramref name="width"/> wide (the height follows), in the logo's grey.</summary>
		public static Path Create(double width) => new()
		{
			Data = geometry ??= Geometry.Parse(AppIcons.Load("logo")),
			Fill = new SolidColorBrush(Color.Parse("#7f7f7f")),
			Stretch = Stretch.Uniform,
			Width = width,
			HorizontalAlignment = HorizontalAlignment.Center,
		};
	}
}
