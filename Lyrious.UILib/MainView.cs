using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Lyrious.UILib.Login;
using Lyrious.UILib.Setlists;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib
{
	/// <summary>
	/// The app's main content. Desktop shows it inside <see cref="MainWindow"/>; single-view hosts
	/// such as the browser, which have no windows, show it directly. Without a saved login it starts
	/// at the login form, whose ✕ goes on without an account (a guest's, on this device only).
	/// Logging out goes back to using it without one. Where the platform has a password store, it
	/// offers to save the password after login, logs in with the saved password when the app starts,
	/// and fills in the login form from it. Logged out on all devices by a site manager, it forgets
	/// the saved password and goes back to the login form.
	/// </summary>
	public class MainView : UserControl
	{
		// The credential last read from (or saved to) the password store, to avoid offering to save
		// what's already saved and to know when a saved password belongs to the logged-in member.
		private SavedCredential? savedCredential;

		public MainView()
		{
			// Another language: the screens are made anew in it.
			Localization.Language.Changed += Relocalize;
			App.AuthService.LoggedOutEverywhere += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = LoggedOutEverywhereAsync());
			_ = StartAsync();
		}

		// Who is logged in now (for making the screens anew in another language); null when no one is.
		private (AuthenticatedUser User, SavedCredential? Credential)? loggedIn;

		// Waits for the lyrics to stop playing before the screens are made anew.
		private Avalonia.Threading.DispatcherTimer? relocalizeTimer;

		/// <summary>
		/// The screens made anew in the language chosen now: the logged-in member's (from their start
		/// page, without the screen of what's new), else the login page. Not while the lyrics play:
		/// then once they've stopped.
		/// </summary>
		private void Relocalize()
		{
			if (Content is Setlists.HomeView { IsPlayingLyrics: true })
			{
				relocalizeTimer ??= new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
				relocalizeTimer.Tick -= OnRelocalizeTick;
				relocalizeTimer.Tick += OnRelocalizeTick;
				relocalizeTimer.Start();
				return;
			}

			relocalizeTimer?.Stop();
			if (Content is Setlists.HomeView home && loggedIn is { } session)
			{
				// From Settings (where the language is chosen): back in Settings, in the new language.
				var inSettings = home.IsShowingSettings;
				home.Close();
				if (session.User.IsGuest)
				{
					ShowGuest(skipOnboarding: true, openSettings: inSettings);
				}
				else if (session.User.NeedsLogin)
				{
					// The same session (the auth service's), made anew in the new language.
					ShowHome(session.User, null, skipOnboarding: true, openSettings: inSettings);
				}
				else
				{
					ShowHome(session.User, session.Credential, skipOnboarding: true, openSettings: inSettings);
				}
			}
			else if (loggedIn == null && Content is Login.RegisterView register)
			{
				// Its language chosen while creating an account: the same form, in it, with what was typed.
				ShowRegister(register.ViewModel);
			}
			else if (loggedIn == null)
			{
				ShowLogin();
			}
		}

		private void OnRelocalizeTick(object? sender, EventArgs e)
		{
			if (Content is not Setlists.HomeView { IsPlayingLyrics: true })
			{
				Relocalize();
			}
		}

		/// <summary>
		/// At app start, logs in with the saved password if there is one, so the login form is
		/// skipped. If that fails, the form is shown with the reason and the saved login filled in.
		/// Without a saved password, the login form (with the username last logged in with); its ✕
		/// goes on with that member's songs and setlists kept on this device, before they log in (else
		/// without an account).
		/// </summary>
		private async Task StartAsync()
		{
			Content = Splash(L.T("Logging in…"));

			SavedCredential? saved;
			try
			{
				saved = await App.CredentialStore.LoadAsync();
			}
			catch (Exception)
			{
				saved = null; // A password store problem must never stop anyone from logging in by hand.
			}

			if (saved == null)
			{
				ShowLogin();
				return;
			}

			savedCredential = saved;
			string error;
			try
			{
				var result = await App.AuthService.LoginAsync(saved.UserName, saved.Password, saved: true);
				if (result.User is { } user)
				{
					ShowHome(user, saved);
					return;
				}

				if (result.LoggedOutEverywhere)
				{
					await ForgetSavedPasswordAsync();
					ShowLogin(result.Error, saved.UserName);
					return;
				}

				error = result.Error ?? L.T("Login failed.");
			}
			catch (Exception ex)
			{
				error = L.T("Couldn't reach the server. {0}", ex.Message);
			}

			var login = ShowLogin(null, null, fillInSaved: false);
			login.UserName = saved.UserName;
			login.Password = saved.Password;
			login.ShowError(L.T("Couldn't log in with the saved password. {0}", error));
		}

		private static Control Splash(string text) => new SplashView(text);

		/// <summary>The app used without an account: this device's own songs and setlists, no server.</summary>
		private void ShowGuest(bool skipOnboarding = false, bool openSettings = false)
		{
			App.AuthService.StartGuestSession();
			ShowHome(AuthenticatedUser.Guest, null, skipOnboarding, openSettings);
		}

		/// <summary>
		/// The app before logging in: as the member last logged in on this device, with their songs and setlists
		/// kept here (changes wait until they log in); without an account when nobody has logged in here before.
		/// </summary>
		private void ShowLastMemberOrGuest(bool skipOnboarding = false, bool openSettings = false)
		{
			if (App.Settings.Get(SettingKeys.LastUserName) is { Length: > 0 } last
				&& App.AuthService.StartLastMemberSession(last) is { } user)
			{
				ShowHome(user, null, skipOnboarding, openSettings);
				return;
			}

			ShowGuest(skipOnboarding, openSettings);
		}

		private void ShowLogin() => ShowLogin(null, null);

		/// <param name="notice">A confirmation to show above the form, e.g. after a password reset.</param>
		/// <param name="userName">Prefills the username field (and then no saved password is filled in); else the one last logged in with.</param>
		/// <param name="fillInSaved">Whether to fill in the saved password (when no username is given).</param>
		private LoginViewModel ShowLogin(string? notice, string? userName, bool fillInSaved = true)
		{
			loggedIn = null; // The login page: no one's logged in.
			var login = new LoginViewModel(App.AuthService);
			login.LoggedIn += (user, credential) => _ = AfterLoginAsync(user, credential);
			if (notice != null)
			{
				login.ShowNotice(notice, userName);
			}

			if (userName == null && App.Settings.Get(SettingKeys.LastUserName) is { Length: > 0 } last)
			{
				login.UserName = last;
			}

			// Without logging in only once someone has logged in on this device.
			var view = new LoginView(login, App.AuthService.HasLoggedInHere);
			// ✕: on with the data kept here for the member last logged in (not logged in yet), else without an account.
			view.GuestRequested += () => ShowLastMemberOrGuest();
			view.RegisterRequested += () => ShowRegister();
			view.ForgotPasswordRequested += () => ShowForgotPassword(login.UserName);
			Content = view;

			// After a password reset the saved password is out of date, so it's not filled in then.
			if (userName == null && fillInSaved)
			{
				_ = FillInSavedPasswordAsync(login);
			}

			return login;
		}

		private async Task FillInSavedPasswordAsync(LoginViewModel login)
		{
			try
			{
				savedCredential = await App.CredentialStore.LoadAsync();
			}
			catch (Exception)
			{
				// A password store problem must never stop anyone from logging in by hand.
				savedCredential = null;
				return;
			}

			// Don't overwrite what the user started typing while the store was being read, nor the
			// username filled in (the last one logged in with) with another one's saved login.
			if (savedCredential != null && login.Password.Length == 0
				&& (login.UserName.Length == 0 || string.Equals(login.UserName, savedCredential.UserName, StringComparison.OrdinalIgnoreCase)))
			{
				login.UserName = savedCredential.UserName;
				login.Password = savedCredential.Password;
			}
		}

		/// <summary>Offers to save the password (unless it's saved already), then shows the app.</summary>
		private async Task AfterLoginAsync(AuthenticatedUser user, SavedCredential credential)
		{
			var store = App.CredentialStore;
			if (!store.IsSupported || credential == savedCredential)
			{
				ShowHome(user, credential);
				return;
			}

			if (store.AsksUserItself)
			{
				// E.g. the browser's password manager shows its own "Save password?" prompt.
				await SaveCredentialAsync(credential);
				ShowHome(user, credential);
				return;
			}

			var view = new SavePasswordView(credential.UserName);
			view.Answered += save => _ = AnsweredAsync(save);
			Content = view;

			async Task AnsweredAsync(bool save)
			{
				if (save)
				{
					await SaveCredentialAsync(credential);
				}

				ShowHome(user, credential);
			}
		}

		private async Task SaveCredentialAsync(SavedCredential credential)
		{
			try
			{
				await App.CredentialStore.SaveAsync(credential);
				savedCredential = credential;
			}
			catch (Exception)
			{
				// Not being able to save the password isn't worth interrupting the login for.
			}
		}

		private bool IsSavedFor(string userName)
			=> savedCredential != null && string.Equals(savedCredential.UserName, userName, StringComparison.OrdinalIgnoreCase);

		private void ShowForgotPassword(string userNameOrEmail)
		{
			var forgot = new ForgotPasswordViewModel(App.AuthService, userNameOrEmail);
			forgot.CodeSent += ShowResetPassword;
			var view = new ForgotPasswordView(forgot);
			view.LoginRequested += ShowLogin;
			Content = view;
		}

		private void ShowResetPassword(string userNameOrEmail)
		{
			var reset = new ResetPasswordViewModel(App.AuthService, userNameOrEmail);
			// Prefill the username only when the user typed one (not an email address).
			reset.PasswordReset += value => ShowLogin(
				L.T("Your password has been reset. Log in with your new password."),
				value.Contains('@') ? null : value);
			var view = new ResetPasswordView(reset);
			view.NewCodeRequested += () => ShowForgotPassword(userNameOrEmail);
			view.LoginRequested += ShowLogin;
			Content = view;
		}

		/// <param name="register">What was typed in already (the form shown anew in another language); else a new form.</param>
		private void ShowRegister(RegisterViewModel? register = null)
		{
			if (register == null)
			{
				register = new RegisterViewModel(App.AuthService);
				register.LoggedIn += (user, credential) => _ = AfterLoginAsync(user, credential);
			}

			var view = new RegisterView(register);
			view.LoginRequested += ShowLogin;
			Content = view;
		}

		/// <param name="credential">The login used; null when the app is used without an account.</param>
		private void ShowHome(AuthenticatedUser user, SavedCredential? credential, bool skipOnboarding = false, bool openSettings = false)
		{
			loggedIn = (user, credential);
			if (credential != null)
			{
				// Filled in on the login page next time, also after logging out.
				App.Settings.Set(SettingKeys.LastUserName, credential.UserName);
			}

			var store = App.CredentialStore;
			var home = new HomeView(user, App.SetlistService, offerForgetSavedPassword: credential != null && store.CanForget && IsSavedFor(credential.UserName), skipOnboarding, openSettings);
			// Keep a saved password working: replace it with the new one.
			home.PasswordChanged += newPassword =>
			{
				if (credential != null && IsSavedFor(credential.UserName))
				{
					_ = SaveCredentialAsync(new SavedCredential(savedCredential!.UserName, newPassword));
				}
			};
			home.ForgetSavedPasswordRequested += () => _ = ForgetSavedPasswordAsync();
			home.SyncRequested += () => ShowSync(home);
			// Logged out: the app goes on without an account, with this device's own songs (once someone has
			// logged in here; else the login form).
			home.LogOutRequested += () =>
			{
				loggedIn = null;
				App.AuthService.LogOut();
				if (App.AuthService.HasLoggedInHere)
				{
					ShowGuest();
				}
				else
				{
					ShowLogin();
				}
			};
			home.LogInRequested += () =>
			{
				home.Close();
				ShowLogin();
			};
			Content = home;
		}

		/// <summary>
		/// The member was logged out on all devices, or on this one: the saved password is forgotten (where
		/// the app can; a browser keeps it until the member removes it there) and the login form shown,
		/// with their username.
		/// </summary>
		private async Task LoggedOutEverywhereAsync()
		{
			if (loggedIn is not { User.IsGuest: false } session)
			{
				return;
			}

			loggedIn = null;
			if (Content is HomeView home)
			{
				home.Close();
			}

			// Only their saved password: the one saved here may be someone else's.
			var userName = session.Credential?.UserName ?? session.User.UserName;
			if (App.CredentialStore.CanForget)
			{
				try
				{
					savedCredential = await App.CredentialStore.LoadAsync();
				}
				catch (Exception)
				{
					savedCredential = null;
				}

				if (IsSavedFor(userName))
				{
					await ForgetSavedPasswordAsync();
				}
			}

			ShowLogin(L.T("You've been logged out on this device. Log in again with your password."), userName);
		}

		private async Task ForgetSavedPasswordAsync()
		{
			try
			{
				await App.CredentialStore.ForgetAsync();
			}
			catch (Exception)
			{
				// Nothing more the app can do; the item is gone from the menu either way.
			}

			savedCredential = null;
		}

		/// <summary>
		/// The Sync page: the server (host) the app talks to. A new host is remembered on this device
		/// and, since the login belongs to the old server, leads back to the login page.
		/// </summary>
		private void ShowSync(HomeView home)
		{
			var auth = App.AuthService;
			var current = auth.ServerAddress;
			// The current host needs no check; another is checked, and used even if it doesn't answer
			// (the Sync page warns first).
			var view = new SyncView(current, address => SameHost(address, current)
				? Task.FromResult(new ServerCheck(current, true, null))
				: auth.CheckServerAsync(address), App.SetlistService);
			// Shown as the other pages are (in the home view, between its drawers); leaving goes back.
			view.Cancelled += home.LeavePage;
			view.Saved += address =>
			{
				if (SameHost(address, current))
				{
					// Unchanged, but remembered: it may only have come from the page's address (Web's ?api=).
					App.Settings.Set(SettingKeys.Host, SettingKeys.HostToKeep(auth.ServerAddress));
					home.LeavePage();
					return;
				}

				auth.UseServer(Tidy(address));
				App.Settings.Set(SettingKeys.Host, SettingKeys.HostToKeep(auth.ServerAddress));
				home.Close();
				ShowLogin(L.T("Now syncing with {0}. Log in to continue.", auth.ServerAddress), null);
			};
			home.ShowDrawerPage(view);
		}

		private static bool SameHost(string address, string current)
			=> string.Equals(Tidy(address), current.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

		/// <summary>An address as the auth service keeps it: with a scheme ("http://" if none) and no trailing slash.</summary>
		private static string Tidy(string address)
		{
			var text = address.Trim().TrimEnd('/');
			return text.Contains("://") ? text : "http://" + text;
		}
	}
}
