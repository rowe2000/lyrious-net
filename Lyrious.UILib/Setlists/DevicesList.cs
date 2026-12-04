using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// The devices a member is logged in on, the last used first: each with its name (click to change
	/// it), app version and last login, and a button to log it out. On the member's own Profile page,
	/// and for site managers with each member.
	/// </summary>
	public sealed class DevicesList : UserControl
	{
		private readonly ISetlistService service;
		private readonly Guid? memberId;
		private readonly StackPanel rows = new() { Spacing = 4 };
		private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };

		/// <param name="memberId">Whose devices; null for the logged-in member's own.</param>
		public DevicesList(ISetlistService service, Guid? memberId = null)
		{
			this.service = service;
			this.memberId = memberId;
			Content = new StackPanel { Spacing = 4, Children = { rows, message } };
			_ = LoadAsync();
		}

		/// <summary>Reads the devices from the server and shows them; says why when it can't.</summary>
		private async Task LoadAsync()
		{
			rows.Children.Clear();
			rows.Children.Add(new TextBlock { Text = L.T("Reading…"), Opacity = 0.7 });
			try
			{
				var devices = await service.GetDevicesAsync(memberId);
				rows.Children.Clear();
				foreach (var device in devices)
				{
					rows.Children.Add(Row(device));
				}

				ShowIfNone();
			}
			catch (Exception ex)
			{
				rows.Children.Clear();
				SiteManagerView.Show(message, L.T("Couldn't read the devices. {0}", ex.Message), error: true);
			}
		}

		private void ShowIfNone()
		{
			if (rows.Children.Count == 0)
			{
				rows.Children.Add(new TextBlock { Text = L.T("No devices yet. A device is listed once it has logged in with this version of Lyrious or later."), Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
			}
		}

		/// <summary>A device: its name with Log out at the right (not for the one in use), and what's known about it below.</summary>
		private Control Row(MemberDevice device)
		{
			var system = string.IsNullOrEmpty(device.System) ? L.T("Unknown device") : device.System;
			var name = SiteManagerView.EditableName(device.Name ?? system, L.T("Click to rename"), message, newName => service.RenameDeviceAsync(device.Id, newName, memberId));

			var details = new List<string>();
			if (device.IsThis)
			{
				details.Add(L.T("This device"));
			}

			// The system, when the name says something else.
			if (device.Name != null && device.Name != system)
			{
				details.Add(system);
			}

			if (!string.IsNullOrEmpty(device.Version))
			{
				details.Add(L.T("Version {0}", device.Version));
			}

			details.Add(L.T("Last login {0:g}", device.LastLogin.ToLocalTime()));
			var about = new TextBlock { Text = string.Join(" · ", details), Opacity = 0.7, FontSize = 13, TextWrapping = TextWrapping.Wrap };
			ToolTip.SetTip(about, L.T("First login {0:g}", device.FirstLogin.ToLocalTime()));

			var line = new DockPanel();
			var row = new StackPanel { Children = { line, about } };
			if (!device.IsThis)
			{
				var logOut = LogOutButton(device, row);
				DockPanel.SetDock(logOut, Dock.Right);
				line.Children.Add(logOut);
			}

			line.Children.Add(name);
			return row;
		}

		/// <summary>Logs the device out, once confirmed, and takes it off the list.</summary>
		private Button LogOutButton(MemberDevice device, Control row)
		{
			var logOut = new Button { Content = L.T("Log out…"), VerticalAlignment = VerticalAlignment.Center };
			ToolTip.SetTip(logOut, L.T("Logs the device out and takes it off the list: at once if it's online, else when it next reaches the server"));
			var confirm = PageLayout.DangerButton(L.T("Log out"));
			var cancel = new Button { Content = L.T("Cancel") };
			var flyout = new Flyout
			{
				Content = new StackPanel
				{
					Spacing = 12,
					MaxWidth = 300,
					Children =
					{
						new TextBlock { Text = L.T("Log out on this device? The password has to be typed to log in on it again."), TextWrapping = TextWrapping.Wrap },
						new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { confirm, cancel } },
					},
				},
			};
			cancel.Click += (_, _) => flyout.Hide();
			logOut.Click += (_, _) => flyout.ShowAt(logOut);
			confirm.Click += async (_, _) =>
			{
				flyout.Hide();
				logOut.IsEnabled = false;
				try
				{
					await service.LogOutDeviceAsync(device.Id, memberId);
					rows.Children.Remove(row);
					ShowIfNone();
					SiteManagerView.Show(message, L.T("The device has been logged out."), error: false);
				}
				catch (Exception ex)
				{
					SiteManagerView.Show(message, L.T("Couldn't log the device out. {0}", ex.Message), error: true);
					logOut.IsEnabled = true;
				}
			};
			return logOut;
		}
	}
}
