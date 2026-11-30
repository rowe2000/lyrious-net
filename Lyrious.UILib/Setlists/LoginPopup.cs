using System;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// The small popup shown when something needs an account while the app is used without one
	/// (band sync, bands, syncing, sound files on the server, the profile): what it's for, and a
	/// way to log in.
	/// </summary>
	public static class LoginPopup
	{
		/// <summary>
		/// Shows the popup at <paramref name="anchor"/>, saying <paramref name="text"/>;
		/// "Log in…" calls <paramref name="logIn"/>, "Not now" just closes it.
		/// </summary>
		public static void Show(Control anchor, string text, Action logIn)
		{
			var login = new Button { Content = L.T("Log in…") };
			login.Classes.Add("accent");
			var notNow = new Button { Content = L.T("Not now") };
			var flyout = new Flyout
			{
				Placement = PlacementMode.BottomEdgeAlignedLeft,
				Content = new StackPanel
				{
					Spacing = 12,
					MaxWidth = 300,
					Children =
					{
						new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
						new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { login, notNow } },
					},
				},
			};
			login.Click += (_, _) =>
			{
				flyout.Hide();
				logIn();
			};
			notNow.Click += (_, _) => flyout.Hide();
			flyout.ShowAt(anchor);
		}
	}
}
