using System;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Login
{
	/// <summary>The first page of onboarding: sign in, or go on to create an account.</summary>
	public sealed class LoginView : FormPage
	{
		/// <summary>Raised when the user wants to create an account instead.</summary>
		public event Action? RegisterRequested;

		/// <summary>
		/// Raised when the user would rather use the app without logging in (also by the page's ✕): offered
		/// only once someone has logged in on this device.
		/// </summary>
		public event Action? GuestRequested;

		/// <summary>Raised when the user has forgotten their password.</summary>
		public event Action? ForgotPasswordRequested;

		/// <param name="offline">
		/// Whether the app can be used here without logging in (someone has logged in on this device before):
		/// else the first login is needed, and the form says so.
		/// </param>
		public LoginView(LoginViewModel viewModel, bool offline = true)
			: base(viewModel, "Lyrious", L.T("Songs, setlists and lyrics for your group, in sync."), L.T("Log in"), viewModel.LogInAsync)
		{
			var userName = AddField(L.T("Username, email or phone"), () => viewModel.UserName, value => viewModel.UserName = value);
			var password = AddField(L.T("Password"), () => viewModel.Password, value => viewModel.Password = value, isPassword: true);
			// In a browser: real web fields over these, so its password manager offers to save the login
			// and fills it in (see ILoginForm).
			App.LoginForm?.Attach(
				this,
				userName,
				password,
				SubmitButton,
				() => (viewModel.UserName, viewModel.Password),
				(typedUserName, typedPassword) =>
				{
					viewModel.UserName = typedUserName;
					viewModel.Password = typedPassword;
				},
				() =>
				{
					if (viewModel.CanSubmit)
					{
						_ = viewModel.LogInAsync();
					}
				});
			AddLink(L.T("Forgot my password?"), () => ForgotPasswordRequested?.Invoke());
			AddLink(L.T("Create an account"), () => RegisterRequested?.Invoke());
			if (offline)
			{
				AddLink(L.T("Use without an account"), () => GuestRequested?.Invoke());
				AddCloseButton(() => GuestRequested?.Invoke());
			}
			else
			{
				// Nothing kept here yet: the app works offline only after a first login on this device.
				AddControl(new Avalonia.Controls.TextBlock
				{
					Text = L.T("Log in once on this device to be able to use the app offline."),
					Opacity = 0.7,
					TextWrapping = Avalonia.Media.TextWrapping.Wrap,
				});
			}
		}
	}
}
