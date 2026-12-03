using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// The site manager's page (left drawer → Site manager, for a member the server names as one, see
	/// <see cref="Login.IAuthService.IsSiteManager"/>): every band and every member.
	/// <list type="bullet">
	/// <item>A band: its name (changed here), its members (the band page for that band alone, as its
	/// admin), and its band settings, here.</item>
	/// <item>A member: their name (changed here), username, bands and last login, and their own settings
	/// (e.g. the colours), changed here as JSON.</item>
	/// </list>
	/// Other members' private bands aren't shown: no one else sees those.
	/// </summary>
	public sealed class SiteManagerView : UserControl
	{
		private readonly ISetlistService service;
		private readonly Func<Guid, ContentControl, Task> showGroupMembers;
		private readonly Func<Guid, ContentControl, Task> showGroupSettings;
		private readonly StackPanel groups = new() { Spacing = 6 };
		private readonly StackPanel members = new() { Spacing = 6 };
		// The tabs' headers, with the number of bands and members the search shows.
		private readonly TextBlock groupsTitle = new() { FontSize = 16 };
		private readonly TextBlock membersTitle = new() { FontSize = 16 };
		private readonly TextBox filter = new() { PlaceholderText = L.T("Search groups and members"), MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 240 };
		private IReadOnlyList<GroupSummary> allGroups = [];
		private IReadOnlyDictionary<Guid, IReadOnlyList<GroupMember>> groupMembers = new Dictionary<Guid, IReadOnlyList<GroupMember>>();
		private IReadOnlyList<SiteMember> allMembers = [];
		// The members a site manager has disabled (they can't log in), and the site manager's own username.
		private HashSet<Guid> disabledMembers = [];
		private readonly string? myUserName;
		// Each band's songs, setlists and sessions (and the last session's date), for its details.
		private Dictionary<Guid, GroupContent> groupContent = [];

		// Closes the band shown with its Members or Settings open: only one band at a time is.
		private Action? closeOpenGroup;

		// Puts each band and member shown back to its details (Members, Settings, User settings closed).
		private readonly List<Action> resetRows = [];

		private sealed record GroupContent(int Songs, int Setlists, int Sessions, DateTime? LastSession);

		/// <param name="showGroupMembers">Puts the band's members (their roles, inviting) in the place given.</param>
		/// <param name="showGroupSettings">Puts the band's settings in the place given.</param>
		/// <param name="myUserName">The site manager's own username: their own account can't be disabled here.</param>
		public SiteManagerView(ISetlistService service, Func<Guid, ContentControl, Task> showGroupMembers, Func<Guid, ContentControl, Task> showGroupSettings, string? myUserName = null)
		{
			this.service = service;
			this.showGroupMembers = showGroupMembers;
			this.showGroupSettings = showGroupSettings;
			this.myUserName = myUserName;

			filter.TextChanged += (_, _) => Show();
			// A magnifying glass at the left in the search box, dimmed like its placeholder.
			var searchIcon = SongsView.LineIcon(SongsView.SearchIcon, 16);
			searchIcon.Margin = new Thickness(10, 0, 0, 0);
			searchIcon.Opacity = 0.6;
			searchIcon.IsHitTestVisible = false;
			filter.InnerLeftContent = searchIcon;

			// The intro and the search above two tabs, Bands and Members (with how many the search
			// shows); each tab's list scrolls on its own.
			var top = new StackPanel
			{
				Spacing = 12,
				Children =
				{
					new TextBlock
					{
						Text = L.T("As site manager you can see and change every group and member: rename groups, change their members and settings, and change members' names, settings, email addresses, phone numbers and passwords, log them out on all devices and read their logins. Other members' private groups stay private."),
						TextWrapping = TextWrapping.Wrap,
						Opacity = 0.75,
					},
					ServerVersionLine(),
					ExportRow(),
					filter,
				},
			};
			DockPanel.SetDock(top, Dock.Top);
			static ScrollViewer Scrolling(Control list) => new()
			{
				Content = new Border { Child = list, Margin = new Thickness(0, 8, 0, 16) },
				HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
			};
			var tabs = new TabControl
			{
				// Another tab: its bands and members are shown with their details again.
				Margin = new Thickness(0, 8, 0, 0),
				ItemsSource = new[]
				{
					new TabItem { Header = groupsTitle, Content = Scrolling(groups) },
					new TabItem { Header = membersTitle, Content = Scrolling(members) },
				},
			};
			tabs.SelectionChanged += (_, e) =>
			{
				if (e.Source == tabs)
				{
					foreach (var reset in resetRows)
					{
						reset();
					}
				}
			};
			Content = PageLayout.Page(L.T("Site manager"), new DockPanel { Children = { top, tabs } }, closable: true, icon: AppIcons.SiteManager);
			_ = LoadAsync();
		}

		/// <summary>Shown: the cursor in the search box, to type straight away.</summary>
		protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
		{
			base.OnAttachedToVisualTree(e);
			Avalonia.Threading.Dispatcher.UIThread.Post(() => filter.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
		}

		private async Task LoadAsync()
		{
			try
			{
				allGroups = (await service.GetGroupsAsync()).OrderByDescending(group => group.IsPrivate).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
				groupMembers = await service.GetGroupMembersAsync();
				allMembers = await service.GetAllMembersAsync();
				// Who's disabled: needs the server; without it no one shows as disabled.
				try
				{
					disabledMembers = [.. await service.GetDisabledMembersAsync()];
				}
				catch (Exception ex)
				{
					System.Diagnostics.Debug.WriteLine($"Couldn't read which members are disabled: {ex.Message}");
					disabledMembers = [];
				}
				groupContent = [];
				foreach (var group in allGroups)
				{
					var songs = await service.GetSongbookSongsAsync(group.Id);
					var setlists = await service.GetSetlistsAsync(group.Id);
					var sessions = await service.GetPlaylogsAsync(group.Id);
					groupContent[group.Id] = new GroupContent(songs.Count, setlists.Count, sessions.Count, sessions.Count > 0 ? sessions.Max(session => session.CreatedAt) : null);
				}

				Show();
			}
			catch (Exception ex)
			{
				groups.Children.Clear();
				groups.Children.Add(Message(L.T("Couldn't read the groups and members. {0}", ex.Message), error: true));
			}
		}

		/// <summary>The bands and members that match the search (by name, username or a band's name).</summary>
		private void Show()
		{
			var text = filter.Text?.Trim() ?? "";
			bool Matches(string? value) => text.Length == 0 || (value?.Contains(text, StringComparison.CurrentCultureIgnoreCase) ?? false);

			// Each member's bands: the band, and their place in it (role, invited, joined, online).
			var groupsById = allGroups.ToDictionary(group => group.Id);
			var membershipsOf = groupMembers
				.SelectMany(entry => entry.Value.Select(member => (Group: groupsById.GetValueOrDefault(entry.Key), Member: member)))
				.Where(entry => entry.Group != null)
				.GroupBy(entry => entry.Member.MemberId)
				.ToDictionary(
					group => group.Key,
					group => (IReadOnlyList<Membership>)group
						.Select(entry => new Membership(entry.Group!, entry.Member))
						.OrderByDescending(membership => membership.Group.IsPrivate)
						.ThenBy(membership => membership.Group.Name, StringComparer.CurrentCultureIgnoreCase)
						.ToList());

			var shownGroups = allGroups.Where(group => Matches(group.Name)).ToList();
			groupsTitle.Text = L.T("Groups ({0})", shownGroups.Count);
			groups.Children.Clear();
			closeOpenGroup = null;
			resetRows.Clear();
			foreach (var group in shownGroups)
			{
				groups.Children.Add(GroupRow(group));
			}

			var shownMembers = allMembers
				.Where(member => Matches(member.Name) || Matches(member.UserName) || (membershipsOf.GetValueOrDefault(member.Id)?.Any(membership => Matches(membership.Group.Name)) ?? false))
				.ToList();
			membersTitle.Text = L.T("Members ({0})", shownMembers.Count);
			members.Children.Clear();
			foreach (var member in shownMembers)
			{
				members.Children.Add(MemberRow(member, membershipsOf.GetValueOrDefault(member.Id) ?? []));
			}
		}

		/// <summary>
		/// A band: its name (click to change) with Members and its settings at the right; below, how many
		/// members, or (Members) its members to manage in place of that, or its settings.
		/// </summary>
		private Control GroupRow(GroupSummary group)
		{
			var membersButton = new Button { Content = L.T("Members"), IsVisible = !group.IsPrivate, VerticalAlignment = VerticalAlignment.Center };
			var settingsButton = new Button { Content = L.T("Settings"), VerticalAlignment = VerticalAlignment.Center };
			ToolTip.SetTip(settingsButton, L.T("Group settings"));
			var settings = new ContentControl { IsVisible = false, Margin = new Thickness(0, 8, 0, 0) };
			var message = Message("", error: false);
			message.IsVisible = false;
			var below = new StackPanel { Spacing = 2, Children = { GroupDetails(group), message, settings } };
			// Members: the band's members in place of everything below the name, until pressed again.
			var membersView = new ContentControl { IsVisible = false, Margin = new Thickness(0, 4, 0, 8) };
			// The button of what's open (Members or Settings) highlighted, like a pressed toggle.
			static void Highlight(Button button, bool on)
			{
				if (on)
				{
					button.Classes.Add("accent");
				}
				else
				{
					button.Classes.Remove("accent");
				}
			}

			void ShowSettings(bool on)
			{
				settings.IsVisible = on;
				Highlight(settingsButton, on);
			}

			void ShowMembers(bool on)
			{
				membersView.IsVisible = on;
				below.IsVisible = !on;
				Highlight(membersButton, on);
				if (on)
				{
					ShowSettings(false);
				}
			}

			// Opening this band's Members or Settings closes the other band's that was open.
			void Close()
			{
				ShowMembers(false);
				ShowSettings(false);
			}

			// The whole band (its members or settings too) scrolled into view, once laid out.
			Control? card = null;
			void FitInView() => Avalonia.Threading.Dispatcher.UIThread.Post(() => card?.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);

			resetRows.Add(() =>
			{
				Close();
				Opened(false);
			});

			void Opened(bool on)
			{
				if (on)
				{
					FitInView();
					if (closeOpenGroup != Close)
					{
						closeOpenGroup?.Invoke();
					}

					closeOpenGroup = Close;
				}
				else if (closeOpenGroup == Close)
				{
					closeOpenGroup = null;
				}
			}

			membersButton.Click += async (_, _) =>
			{
				var on = !membersView.IsVisible;
				ShowMembers(on);
				Opened(on);
				if (on)
				{
					membersView.Content = new ProgressBar { IsIndeterminate = true, Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
					try
					{
						await showGroupMembers(group.Id, membersView);
						FitInView();
					}
					catch (Exception ex)
					{
						membersView.Content = Message(L.T("Couldn't read the members. {0}", ex.Message), error: true);
					}
				}
			};

			var loaded = false;
			settingsButton.Click += async (_, _) =>
			{
				ShowMembers(false);
				ShowSettings(!settings.IsVisible);
				Opened(settings.IsVisible);
				if (settings.IsVisible && !loaded)
				{
					loaded = true;
					await showGroupSettings(group.Id, settings);
					FitInView();
				}
			};

			// The private band keeps its name (in italics, not to be changed) and has no members to manage.
			Control name = group.IsPrivate
				? new TextBlock { Text = group.Name, FontStyle = FontStyle.Italic, TextWrapping = TextWrapping.Wrap, MinHeight = 40, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 10) }
				: EditableName(group.Name, L.T("Rename group"), message, async newName =>
				{
					await service.RenameGroupAsync(group.Id, newName);
					group = group with { Name = newName };
					allGroups = allGroups.Select(other => other.Id == group.Id ? group : other).ToList();
				});

			var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { membersButton, settingsButton } };
			DockPanel.SetDock(tools, Dock.Right);
			return card = Card(new StackPanel
			{
				Spacing = 2,
				Children =
				{
					new DockPanel { Children = { tools, name } },
					below,
					membersView,
				},
			});
		}

		/// <summary>A member: their name (changed here), username, bands and last login, and their own settings.</summary>
		/// <summary>A member's place in a band.</summary>
		private sealed record Membership(GroupSummary Group, GroupMember Member);

		private Control MemberRow(SiteMember member, IReadOnlyList<Membership> memberships)
		{
			var message = Message("", error: false);
			message.IsVisible = false;
			var name = EditableName(member.Name, L.T("Change name"), message, async newName =>
			{
				await service.RenameMemberAsync(member.Id, newName);
				member = member with { Name = newName };
			});

			var details = MemberDetails(member, memberships, disabledMembers.Contains(member.Id));

			// Disable (they can't log in or use their account) or enable again; not the site manager's own account.
			var disable = new Button { VerticalAlignment = VerticalAlignment.Center, IsVisible = member.UserName != myUserName };
			var disabled = disabledMembers.Contains(member.Id);

			void ShowDisabled()
			{
				disable.Content = disabled ? L.T("Enable") : L.T("Disable…");
				ToolTip.SetTip(disable, disabled
					? L.T("Lets them log in and use their account again.")
					: L.T("Stops them logging in and using their account (their groups and songs stay), until enabled again."));
			}

			async Task SetDisabledAsync(bool on)
			{
				disable.IsEnabled = false;
				try
				{
					await service.SetMemberDisabledAsync(member.Id, on);
					disabled = on;
					if (on)
					{
						disabledMembers.Add(member.Id);
					}
					else
					{
						disabledMembers.Remove(member.Id);
					}

					ShowDisabled();
					// Disabled in red (as a warning, though it went well); enabled again in green.
					Show(message, on ? L.T("{0} is disabled.", member.Name) : L.T("{0} is enabled again.", member.Name), error: on);
				}
				catch (Exception ex)
				{
					Show(message, L.T("Couldn't change it. {0}", ex.Message), error: true);
				}

				disable.IsEnabled = true;
			}

			// Disabling asks first; enabling doesn't.
			var confirmDisable = PageLayout.DangerButton(L.T("Disable"));
			var cancelDisable = new Button { Content = L.T("Cancel") };
			var disableFlyout = new Flyout
			{
				Content = new StackPanel
				{
					Spacing = 12,
					MaxWidth = 300,
					Children =
					{
						new TextBlock { Text = L.T("Disable {0}? They can't log in or use Lyrious until they're enabled again.", member.Name), TextWrapping = TextWrapping.Wrap },
						new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { confirmDisable, cancelDisable } },
					},
				},
			};
			confirmDisable.Click += (_, _) =>
			{
				disableFlyout.Hide();
				_ = SetDisabledAsync(true);
			};
			cancelDisable.Click += (_, _) => disableFlyout.Hide();
			disable.Click += (_, _) =>
			{
				if (disabled)
				{
					_ = SetDisabledAsync(false);
				}
				else
				{
					disableFlyout.ShowAt(disable);
				}
			};
			ShowDisabled();

			// Their own settings (the colours and the like), as JSON: read when opened, saved with Save.
			var settingsButton = new Button { Content = L.T("User settings"), VerticalAlignment = VerticalAlignment.Center };
			var settingsText = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, FontFamily = FontFamily.Parse("monospace"), PlaceholderText = "{ }" };
			var saveSettings = new Button { Content = L.T("Save settings") };
			var settingsPanel = new StackPanel
			{
				Spacing = 6,
				IsVisible = false,
				Children =
				{
					new TextBlock { Text = L.T("Their own settings, the same on all their devices (e.g. the colours), as a JSON object."), Opacity = 0.7, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
					settingsText,
					saveSettings,
				},
			};
			// One of User settings, Account and Logins open at a time, in place of the details.
			var panels = new List<(Button Button, Control Panel)>();
			resetRows.Add(() => OpenPanel(null));

			void OpenPanel(Control? open)
			{
				foreach (var (button, panel) in panels)
				{
					panel.IsVisible = panel == open;
					// Highlighted while open, like the bands' Members and Settings.
					if (panel == open)
					{
						button.Classes.Add("accent");
					}
					else
					{
						button.Classes.Remove("accent");
					}
				}

				details.IsVisible = open == null;
			}

			// Opens the panel (or closes it, when it's open); true when it was opened.
			bool TogglePanel(Control panel)
			{
				var opening = !panel.IsVisible;
				OpenPanel(opening ? panel : null);
				return opening;
			}

			panels.Add((settingsButton, settingsPanel));
			settingsButton.Click += async (_, _) =>
			{
				if (!TogglePanel(settingsPanel))
				{
					return;
				}

				try
				{
					var json = await service.GetMemberSettingsAsync(member.Id);
					settingsText.Text = json == null ? "" : JsonNode.Parse(json)?.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) ?? json;
				}
				catch (Exception ex)
				{
					Show(message, L.T("Couldn't read their settings. {0}", ex.Message), error: true);
				}
			};
			saveSettings.Click += async (_, _) =>
			{
				var text = string.IsNullOrWhiteSpace(settingsText.Text) ? "{}" : settingsText.Text;
				JsonObject? parsed;
				try
				{
					parsed = JsonNode.Parse(text) as JsonObject;
				}
				catch (System.Text.Json.JsonException)
				{
					parsed = null;
				}

				if (parsed == null)
				{
					Show(message, L.T("The settings must be a JSON object, e.g. { \"chord-color\": \"#FDBD00\" }."), error: true);
					return;
				}

				try
				{
					await service.SaveMemberSettingsAsync(member.Id, parsed.ToJsonString());
					Show(message, L.T("Their settings have been saved."), error: false);
				}
				catch (Exception ex)
				{
					Show(message, L.T("Couldn't save their settings. {0}", ex.Message), error: true);
				}
			};

			// Their email address, phone number and password, and logging them out on all devices.
			var accountButton = new Button { Content = L.T("Account"), VerticalAlignment = VerticalAlignment.Center };
			ToolTip.SetTip(accountButton, L.T("Their email address, phone number and password, and logging them out on all devices"));
			var accountPanel = new StackPanel { Spacing = 8, IsVisible = false };
			panels.Add((accountButton, accountPanel));
			accountButton.Click += async (_, _) =>
			{
				if (!TogglePanel(accountPanel))
				{
					return;
				}

				accountPanel.Children.Clear();
				accountPanel.Children.Add(new TextBlock { Text = L.T("Reading…"), Opacity = 0.7 });
				try
				{
					var account = await service.GetMemberAccountAsync(member.Id);
					accountPanel.Children.Clear();
					accountPanel.Children.Add(AccountTools(member, account, message));
				}
				catch (Exception ex)
				{
					accountPanel.Children.Clear();
					Show(message, L.T("Couldn't read their account. {0}", ex.Message), error: true);
				}
			};

			// The login log: when, how, whether it worked and from where.
			var loginsButton = new Button { Content = L.T("Logins"), VerticalAlignment = VerticalAlignment.Center };
			ToolTip.SetTip(loginsButton, L.T("When and from where they logged in, and the logins that were refused"));
			var loginsPanel = new StackPanel { Spacing = 2, IsVisible = false };
			panels.Add((loginsButton, loginsPanel));
			loginsButton.Click += async (_, _) =>
			{
				if (!TogglePanel(loginsPanel))
				{
					return;
				}

				loginsPanel.Children.Clear();
				loginsPanel.Children.Add(new TextBlock { Text = L.T("Reading…"), Opacity = 0.7 });
				try
				{
					var logins = await service.GetMemberLoginsAsync(member.Id);
					loginsPanel.Children.Clear();
					if (logins.Count == 0)
					{
						loginsPanel.Children.Add(new TextBlock { Text = L.T("No logins recorded yet."), Opacity = 0.7 });
					}

					foreach (var login in logins)
					{
						loginsPanel.Children.Add(LoginLine(login));
					}
				}
				catch (Exception ex)
				{
					loginsPanel.Children.Clear();
					Show(message, L.T("Couldn't read their logins. {0}", ex.Message), error: true);
				}
			};

			return Card(new StackPanel
			{
				Spacing = 2,
				Children =
				{
					// The name, with its actions at the right (they wrap on a narrow screen).
					new DockPanel
					{
						Children =
						{
							Docked(new WrapPanel { ItemSpacing = 4, LineSpacing = 4, HorizontalAlignment = HorizontalAlignment.Right, Children = { disable, accountButton, loginsButton, settingsButton } }, Dock.Right),
							name,
						},
					},
					details,
					message,
					settingsPanel,
					accountPanel,
					loginsPanel,
				},
			});
		}

		/// <summary>
		/// A member's account tools for a site manager: their email address and phone number to change
		/// (each saved with its button, shown once changed), a new password, and logging them out on all
		/// devices (asked first). How it went shows in <paramref name="message"/>.
		/// </summary>
		private Control AccountTools(SiteMember member, MemberAccount account, TextBlock message)
		{
			var panel = new StackPanel { Spacing = 8 };

			var email = AccountField(L.T("Email"), account.Email, L.T("Counted as theirs: codes for changing or resetting the password go to it. Empty removes it."), message, async value =>
			{
				await service.SetMemberEmailAsync(member.Id, value);
				Show(message, string.IsNullOrWhiteSpace(value) ? L.T("Their email address has been removed.") : L.T("Their email address is now {0}.", value.Trim()), error: false);
				return value?.Trim();
			});
			var phone = AccountField(L.T("Phone"), account.PhoneNumber, L.T("Counted as verified: codes may be texted to it. Empty removes it."), message, async value =>
			{
				var kept = await service.SetMemberPhoneAsync(member.Id, value);
				Show(message, kept == null ? L.T("Their phone number has been removed.") : L.T("Their phone number is now {0}.", kept), error: false);
				return kept;
			});

			// A new password: their devices' saved password stops working, so they log in with this one.
			var password = new TextBox { PlaceholderText = L.T("New password"), PasswordChar = '•', MinWidth = 200 };
			password.Classes.Add("revealPasswordButton");
			var setPassword = new Button { Content = L.T("Set password"), IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
			ToolTip.SetTip(setPassword, L.T("Gives them this password (without the old one or a code). Tell it to them; they can change it in their profile."));
			password.TextChanged += (_, _) => setPassword.IsEnabled = !string.IsNullOrEmpty(password.Text);
			setPassword.Click += async (_, _) =>
			{
				setPassword.IsEnabled = false;
				try
				{
					await service.SetMemberPasswordAsync(member.Id, password.Text ?? "");
					password.Text = "";
					Show(message, L.T("{0} has a new password. Tell it to them.", member.Name), error: false);
				}
				catch (Exception ex)
				{
					Show(message, L.T("Couldn't set the password. {0}", ex.Message), error: true);
					setPassword.IsEnabled = !string.IsNullOrEmpty(password.Text);
				}
			};

			// Logging out on all devices asks first.
			var logOut = PageLayout.DangerButton(L.T("Log out on all devices…"));
			ToolTip.SetTip(logOut, L.T("Their devices log out (the ones online now at once, the others when they next reach the server) and forget the saved password, so they log in again by typing it."));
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
						new TextBlock { Text = L.T("Log {0} out on all their devices? They'll have to type their password to log in again.", member.Name), TextWrapping = TextWrapping.Wrap },
						new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { confirm, cancel } },
					},
				},
			};
			var ended = new TextBlock { Opacity = 0.7, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

			void ShowEnded(DateTime? at)
			{
				ended.Text = at is { } time ? L.T("Last logged out on all devices {0:g}.", time.ToLocalTime()) : "";
				ended.IsVisible = at != null;
			}

			ShowEnded(account.SessionsEndedAt);
			cancel.Click += (_, _) => flyout.Hide();
			logOut.Click += (_, _) => flyout.ShowAt(logOut);
			confirm.Click += async (_, _) =>
			{
				flyout.Hide();
				logOut.IsEnabled = false;
				try
				{
					await service.LogMemberOutEverywhereAsync(member.Id);
					ShowEnded(DateTime.UtcNow);
					Show(message, L.T("{0} is logged out on all devices.", member.Name), error: false);
				}
				catch (Exception ex)
				{
					Show(message, L.T("Couldn't log them out. {0}", ex.Message), error: true);
				}

				logOut.IsEnabled = true;
			};

			panel.Children.Add(email);
			panel.Children.Add(phone);
			panel.Children.Add(new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { password, setPassword } });
			if (!account.HasPassword)
			{
				panel.Children.Add(new TextBlock { Text = L.T("They have no password yet (an admin made the account)."), Opacity = 0.7, FontSize = 13, TextWrapping = TextWrapping.Wrap });
			}

			panel.Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { logOut, ended } });
			return panel;
		}

		/// <summary>
		/// A labelled text box with a Save button (shown once the text differs from the value) that
		/// calls <paramref name="save"/>, which returns the value as kept (e.g. a tidied phone number).
		/// </summary>
		private static Control AccountField(string label, string? current, string tip, TextBlock message, Func<string?, Task<string?>> save)
		{
			var name = new TextBlock { Text = label, Width = 60, VerticalAlignment = VerticalAlignment.Center };
			ToolTip.SetTip(name, tip);
			var box = new TextBox { Text = current ?? "", MinWidth = 200 };
			var saveButton = new Button { Content = L.T("Save"), IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
			box.TextChanged += (_, _) => saveButton.IsVisible = (box.Text ?? "").Trim() != (current ?? "");
			saveButton.Click += async (_, _) =>
			{
				saveButton.IsEnabled = false;
				try
				{
					current = await save(box.Text);
					box.Text = current ?? "";
					saveButton.IsVisible = false;
				}
				catch (Exception ex)
				{
					Show(message, L.T("Couldn't save it. {0}", ex.Message), error: true);
				}

				saveButton.IsEnabled = true;
			};
			return new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Children = { name, box, saveButton } };
		}

		/// <summary>One login from the log on a line: when, how, the result (refused ones in red), from where and what.</summary>
		private static Control LoginLine(LoginEntry login)
		{
			var how = login.How switch
			{
				"saved" => L.T("saved password"),
				"renewed" => L.T("again in the background"),
				"elevated" => L.T("as site manager"),
				_ => L.T("typed"),
			};
			var result = login.Result switch
			{
				"ok" => L.T("logged in"),
				"wrong-password" => L.T("wrong password"),
				"disabled" => L.T("refused, disabled"),
				"logged-out" => L.T("refused, logged out on all devices"),
				_ => login.Result,
			};
			var parts = new List<string> { login.At.ToLocalTime().ToString("g"), result, how };
			if (!string.IsNullOrEmpty(login.Address))
			{
				parts.Add(login.Address);
			}

			if (!string.IsNullOrEmpty(login.Client))
			{
				parts.Add(login.Client);
			}

			var line = new TextBlock { Text = string.Join(" · ", parts), FontSize = 13, TextWrapping = TextWrapping.Wrap };
			if (login.Result != "ok")
			{
				line.Bind(TextBlock.ForegroundProperty, line.GetResourceObservable(LyriousTheme.ErrorBrush));
			}

			return line;
		}

		/// <summary>
		/// A name shown as a title; a click on it puts it in a text box to change, with a tick in it
		/// once the text differs. Enter or the tick saves it (<paramref name="save"/>); Escape, focus
		/// moving elsewhere, or leaving it unchanged puts the title back (unsaved text dropped). The row keeps its height either way; how it went shows in <paramref name="message"/>.
		/// </summary>
		private static Control EditableName(string current, string tip, TextBlock message, Func<string, Task> save)
		{
			var title = new TextBlock { Text = current, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
			var shown = new Button
			{
				Content = title,
				Background = Brushes.Transparent,
				BorderThickness = new Thickness(0),
				Padding = new Thickness(0),
				VerticalAlignment = VerticalAlignment.Center,
				Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
			};
			ToolTip.SetTip(shown, tip);
			var box = new TextBox { MinWidth = 200, MaxWidth = 300, VerticalAlignment = VerticalAlignment.Center };
			// The ✓ in the box, once the text differs from the name.
			var ok = PageLayout.OkButton(L.T("OK"));
			PageLayout.OkInBox(box, ok, () => (box.Text ?? "").Trim() is { Length: > 0 } text && text != current);
			var editor = new Panel { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Children = { box } };
			var saving = false;

			void Edit(bool on)
			{
				shown.IsVisible = !on;
				editor.IsVisible = on;
				if (on)
				{
					box.Text = current;
					ok.IsVisible = false;
					box.Focus();
				}
			}

			async Task CommitAsync()
			{
				var newName = (box.Text ?? "").Trim();
				if (newName.Length == 0 || newName == current)
				{
					Edit(false);
					return;
				}

				ok.IsEnabled = false;
				saving = true;
				try
				{
					await save(newName);
					current = newName;
					title.Text = newName;
					Edit(false);
					Show(message, L.T("The name has been changed."), error: false);
				}
				catch (Exception ex)
				{
					Show(message, L.T("Couldn't change the name. {0}", ex.Message), error: true);
					box.Focus();
				}

				saving = false;
				ok.IsEnabled = true;
			}

			// Focus elsewhere: back to the title, unless it went to the tick (or a press on it is under way).
			box.LostFocus += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
			{
				if (editor.IsVisible && !box.IsFocused && !ok.IsFocused && !ok.IsPointerOver && !saving)
				{
					Edit(false);
				}
			});
			ok.LostFocus += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
			{
				if (editor.IsVisible && !box.IsFocused && !ok.IsFocused && !saving)
				{
					Edit(false);
				}
			});
			shown.Click += (_, _) => Edit(true);
			ok.Click += (_, _) => _ = CommitAsync();
			box.KeyDown += (_, e) =>
			{
				if (e.Key == Avalonia.Input.Key.Enter)
				{
					e.Handled = true;
					_ = CommitAsync();
				}
				else if (e.Key == Avalonia.Input.Key.Escape)
				{
					e.Handled = true;
					Edit(false);
				}
			};

			return new Panel { MinHeight = 40, Children = { shown, editor } };
		}

		/// <summary>
		/// About a member, as labelled lines: their username, status (disabled, online now, and the band they've
		/// joined), last login, and their bands with their role in each (and whether invited only).
		/// </summary>
		private static Control MemberDetails(SiteMember member, IReadOnlyList<Membership> memberships, bool disabled = false)
		{
			var status = new List<string>
			{
				memberships.Any(membership => membership.Member.Connected) ? L.T("Online now") : L.T("Offline"),
			};
			if (disabled)
			{
				// First: it's what matters most about them now.
				status.Insert(0, L.T("Disabled"));
			}
			if (memberships.FirstOrDefault(membership => membership.Member.Joined) is { } joined)
			{
				status.Add(L.T("joined {0}", joined.Group.Name));
			}

			var groupLines = memberships.Count == 0
				? L.T("In no group")
				: string.Join("\n", memberships.Select(MembershipLine));
			var lines = new (string Label, string Value)[]
			{
				(L.T("Username"), "@" + member.UserName),
				(L.T("Status"), string.Join(" · ", status)),
				(L.T("Last login"), member.LastLogin is { } last ? last.ToLocalTime().ToString("g") : L.T("Never")),
				(L.T("Memberships"), groupLines),
			};

			return DetailsGrid(lines);
		}

		/// <summary>
		/// About a band, as labelled lines: its members (how many, and how many only invited), songs in
		/// its songbook, setlists, and sessions (with the last one's date).
		/// </summary>
		private Control GroupDetails(GroupSummary group)
		{
			var groupPeople = groupMembers.GetValueOrDefault(group.Id) ?? [];
			var invited = groupPeople.Count(member => !member.Approved);
			var people = group.IsPrivate
				? L.T("Only you (private)")
				: invited > 0 ? L.T("{0} ({1} invited)", groupPeople.Count, invited) : groupPeople.Count.ToString();
			var content = groupContent.GetValueOrDefault(group.Id);
			string Count(int? value) => value?.ToString() ?? "–";
			var sessions = content is { LastSession: { } last }
				? L.T("{0} · last {1:d}", content.Sessions, last.ToLocalTime())
				: Count(content?.Sessions);
			return DetailsGrid(
			[
				(L.T("Members"), people),
				(L.T("Songs in songbook"), Count(content?.Songs)),
				(L.T("Setlists"), Count(content?.Setlists)),
				(L.T("Sessions"), sessions),
			]);
		}

		/// <summary>Labelled lines: the labels in a dimmed column, the values beside them.</summary>
		private static Control DetailsGrid(IReadOnlyList<(string Label, string Value)> lines)
		{
			var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 2, 0, 6) };
			for (var row = 0; row < lines.Count; row++)
			{
				grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
				var label = new TextBlock { Text = lines[row].Label, Opacity = 0.6, Margin = new Thickness(0, 1, 16, 1) };
				var value = new TextBlock { Text = lines[row].Value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1) };
				Grid.SetRow(label, row);
				Grid.SetRow(value, row);
				Grid.SetColumn(value, 1);
				grid.Children.Add(label);
				grid.Children.Add(value);
			}

			return grid;
		}

		/// <summary>A band and the member's place in it, e.g. "The Band · admin · invited".</summary>
		private static string MembershipLine(Membership membership)
		{
			if (membership.Group.IsPrivate)
			{
				return L.T("{0} (private)", membership.Group.Name);
			}

			var parts = new List<string> { membership.Group.Name, RoleName(membership.Member.Role) };
			if (!membership.Member.Approved)
			{
				parts.Add(L.T("invited"));
			}

			return string.Join(" · ", parts);
		}

		private static string RoleName(GroupRole role) => role switch
		{
			GroupRole.Admin => L.T("admin"),
			GroupRole.Conductor => L.T("conductor"),
			_ => L.T("member"),
		};

		private static Control Docked(Control control, Dock dock)
		{
			DockPanel.SetDock(control, dock);
			return control;
		}

		private static Control Card(Control content)
		{
			var card = new Border { Padding = new Thickness(12, 4), CornerRadius = new CornerRadius(8), Child = content };
			card.Bind(Border.BackgroundProperty, card.GetResourceObservable(LyriousTheme.CardBrush));
			return card;
		}

		private static TextBlock Message(string text, bool error)
		{
			var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
			if (error)
			{
				message.Bind(TextBlock.ForegroundProperty, message.GetResourceObservable(LyriousTheme.ErrorBrush));
			}

			return message;
		}

		/// <summary>
		/// Which server the app is connected to and the version it runs ("Server www.lyrious.se: 0.1.14.0
		/// · main · 1ca7dc1"), read when the page opens; "an older version" when the server doesn't say.
		/// </summary>
		private Control ServerVersionLine()
		{
			var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = 13 };
			var address = App.AuthService.ServerAddress;
			var host = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host : address;
			line.Text = L.T("Server {0}: …", host);
			ToolTip.SetTip(line, L.T("The server this app is connected to, and the version, branch and commit it runs"));
			_ = ShowAsync();
			return line;

			async Task ShowAsync()
			{
				try
				{
					var version = await service.GetServerVersionAsync();
					line.Text = version == null
						? L.T("Server {0}: an older version (it doesn't say which)", host)
						: L.T("Server {0}: {1}", host, string.Join(" · ", new[] { version.Version, version.Branch, version.Commit }.Where(part => !string.IsNullOrEmpty(part))));
				}
				catch (Exception ex)
				{
					line.Text = L.T("Server {0}: couldn't ask its version. {1}", host, ex.Message);
				}
			}
		}

		/// <summary>
		/// "Export all data": all the server's data (members, bands, songbooks, setlists, songs, settings,
		/// sessions and release notes) as a JSON file or a SQLite database, saved where the site manager
		/// chooses; how it went shows beside the buttons.
		/// </summary>
		private Control ExportRow()
		{
			var json = new Button { Content = L.T("JSON…"), VerticalAlignment = VerticalAlignment.Center };
			var sqlite = new Button { Content = L.T("SQLite…"), VerticalAlignment = VerticalAlignment.Center };
			ToolTip.SetTip(json, L.T("All the data as one JSON file"));
			ToolTip.SetTip(sqlite, L.T("All the data as a SQLite database, a table for each kind"));
			var message = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };

			async Task ExportAsync(bool asSqlite)
			{
				if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
				{
					Show(message, L.T("Saving files isn't possible here."), error: true);
					return;
				}

				var stamp = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
				var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
				{
					Title = L.T("Export all data"),
					SuggestedFileName = asSqlite ? $"lyrious-export-{stamp}.db" : $"lyrious-export-{stamp}.json",
					FileTypeChoices =
					[
						asSqlite
							? new Avalonia.Platform.Storage.FilePickerFileType(L.T("SQLite database")) { Patterns = ["*.db"] }
							: new Avalonia.Platform.Storage.FilePickerFileType(L.T("JSON file")) { Patterns = ["*.json"] },
					],
				});
				if (file == null)
				{
					return;
				}

				json.IsEnabled = sqlite.IsEnabled = false;
				Show(message, L.T("Exporting…"), error: false);
				try
				{
					var data = await service.ExportAllDataAsync(asSqlite);
					await using var stream = await file.OpenWriteAsync();
					await stream.WriteAsync(data);
					Show(message, L.T("Exported to {0}.", file.Name), error: false);
				}
				catch (Exception ex)
				{
					Show(message, L.T("Couldn't export. {0}", ex.Message), error: true);
				}
				finally
				{
					json.IsEnabled = sqlite.IsEnabled = true;
				}
			}

			json.Click += (_, _) => _ = ExportAsync(false);
			sqlite.Click += (_, _) => _ = ExportAsync(true);
			var label = new TextBlock { Text = L.T("Export all data:"), VerticalAlignment = VerticalAlignment.Center };
			ToolTip.SetTip(label, L.T("Members (without their passwords), groups, memberships, songbooks, songs, setlists, song settings, sessions and release notes, removed ones too."));
			return new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, Children = { label, json, sqlite, message } };
		}

		private static void Show(TextBlock message, string text, bool error)
		{
			message.Text = text;
			message.IsVisible = true;
			if (error)
			{
				message.Bind(TextBlock.ForegroundProperty, message.GetResourceObservable(LyriousTheme.ErrorBrush));
			}
			else
			{
				message.Bind(TextBlock.ForegroundProperty, message.GetResourceObservable(LyriousTheme.SuccessBrush));
			}
		}
	}
}
