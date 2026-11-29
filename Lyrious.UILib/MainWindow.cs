using System;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib
{
	/// <summary>
	/// The app's window (desktop). It opens where it was when the app last closed: the same part of
	/// the same screen, and maximized or not (see <see cref="SettingKeys.WindowPlacement"/>); on the
	/// main screen when that screen is gone (e.g. unplugged).
	/// It's the desktop's way of showing the app full screen (see <see cref="FullScreen"/>).
	/// </summary>
	public class MainWindow : Window, IFullScreenHost
	{
		// The window's place and size while it was last neither maximized nor minimized, kept when it's
		// maximized, so it goes back to it.
		private PixelPoint normalPosition;
		private Size normalSize;

		// Maximized or not before full screen, to go back to; and whether a change of state is ours.
		private WindowState beforeFullScreen = WindowState.Normal;
		private bool settingState;

		public MainWindow()
		{
			Title = L.T("Lyrious");
			Content = UiScale.Wrap(new MainView());
			RestorePlacement();
			PositionChanged += (_, _) => RememberNormal();
			Resized += (_, _) => RememberNormal();
			Closing += (_, _) => SavePlacement();
			// Shown (and placed): full screen if the member wants it.
			Opened += (_, _) => FullScreen.Host = this;
		}

		public bool IsSupported => true;

		public event Action? Exited;

		public void Set(bool on)
		{
			if (on == (WindowState == WindowState.FullScreen))
			{
				return;
			}

			settingState = true;
			try
			{
				if (on)
				{
					beforeFullScreen = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
					WindowState = WindowState.FullScreen;
				}
				else
				{
					WindowState = beforeFullScreen;
				}
			}
			finally
			{
				settingState = false;
			}
		}

		protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
		{
			base.OnPropertyChanged(change);
			// Out of full screen otherwise than by Set (e.g. by the system): the setting follows.
			if (change.Property == WindowStateProperty && !settingState
			    && change.OldValue is WindowState.FullScreen && change.NewValue is not WindowState.FullScreen)
			{
				Exited?.Invoke();
			}
		}

		private void RememberNormal()
		{
			if (WindowState == WindowState.Normal)
			{
				normalPosition = Position;
				normalSize = ClientSize;
			}
		}

		/// <summary>
		/// Opens the window where it was when the app last closed, in the same part of the same screen
		/// (by its name), or of the main screen when that one is gone. The place and size are kept as
		/// parts of the screen, so they fit also when the screen's resolution or scaling has changed.
		/// </summary>
		private void RestorePlacement()
		{
			// "x,y,width,height[,max]|screen": parts of the screen's working area, 0 to 1.
			var setting = App.Settings.Get(SettingKeys.WindowPlacement);
			var bar = setting?.IndexOf('|') ?? -1;
			var parts = (bar < 0 ? setting : setting![..bar])?.Split(',');
			var screenName = bar < 0 ? null : setting![(bar + 1)..];
			// (A placement saved in pixels, by an older version, has sizes above 1: then where the system puts it.)
			if (parts is not { Length: >= 4 }
			    || !TryFraction(parts[0], out var x) || !TryFraction(parts[1], out var y)
			    || !TryFraction(parts[2], out var width) || !TryFraction(parts[3], out var height)
			    || (Screens.All.FirstOrDefault(screen => screen.DisplayName == screenName) ?? Screens.Primary ?? Screens.All.FirstOrDefault()) is not { } screen)
			{
				return;
			}

			var area = screen.WorkingArea;
			// Screen sizes are in the screen's units; the window's size in its own (scaled) units.
			normalSize = new Size(Math.Max(200, width * area.Width / screen.Scaling), Math.Max(200, height * area.Height / screen.Scaling));
			// All on the screen: a window off every screen would be shrunk to nothing by the system.
			normalPosition = new PixelPoint(
				area.X + (int)Math.Round(Math.Min(x, 1 - width) * area.Width),
				area.Y + (int)Math.Round(Math.Min(y, 1 - height) * area.Height));
			WindowStartupLocation = WindowStartupLocation.Manual;
			Position = normalPosition;
			Width = normalSize.Width;
			Height = normalSize.Height;

			// Once shown: maximized again if it was.
			var maximized = parts.Length > 4 && parts[4] == "max";
			Opened += (_, _) =>
			{
				if (maximized)
				{
					WindowState = WindowState.Maximized;
				}
			};
		}

		private static bool TryFraction(string text, out double value)
			=> double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value is >= 0 and <= 1;

		/// <summary>
		/// Keeps where the window is and how big (as it was before it was maximized), as parts of the
		/// screen it's on, and that screen's name, for the next time the app opens.
		/// </summary>
		private void SavePlacement()
		{
			RememberNormal();
			if (normalSize.Width < 200 || normalSize.Height < 200
			    || (Screens.ScreenFromPoint(normalPosition) ?? Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen)
			{
				return;
			}

			var area = screen.WorkingArea;
			if (area.Width <= 0 || area.Height <= 0)
			{
				return;
			}

			string Part(double value) => Math.Clamp(value, 0, 1).ToString("0.####", CultureInfo.InvariantCulture);
			var placement = string.Join(",",
				Part((double)(normalPosition.X - area.X) / area.Width),
				Part((double)(normalPosition.Y - area.Y) / area.Height),
				Part(normalSize.Width * screen.Scaling / area.Width),
				Part(normalSize.Height * screen.Scaling / area.Height));
			// Full screen comes from its own setting; the placement keeps what it was before it.
			if (WindowState == WindowState.Maximized || (WindowState == WindowState.FullScreen && beforeFullScreen == WindowState.Maximized))
			{
				placement += ",max";
			}

			App.Settings.Set(SettingKeys.WindowPlacement, placement + "|" + screen.DisplayName);
		}
	}
}
