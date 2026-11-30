using Avalonia;
using Lyrious.UILib.Login;
using Lyrious.UILib.Setlists;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace Lyrious.UILib
{
	public class App : Application
	{
		/// <summary>
		/// How the login page checks credentials. Hosts set this before starting the app;
		/// until then login explains that no server is configured.
		/// </summary>
		public static IAuthService AuthService { get; set; } = new UnconfiguredAuthService();

		/// <summary>
		/// Where the setlist and lyrics pages get their data. Hosts set this before starting the app;
		/// until then those pages explain that no server is configured.
		/// </summary>
		public static ISetlistService SetlistService { get; set; } = new UnconfiguredSetlistService();

		/// <summary>
		/// Where a password can be saved after login (and filled in from next time). Hosts set this
		/// before starting the app; by default nothing is offered.
		/// </summary>
		public static ICredentialStore CredentialStore { get; set; } = new NoCredentialStore();

		/// <summary>
		/// The platform's own login form over the login page's fields (the web app's real web fields, for
		/// the browser's password manager); none by default (the page's own fields).
		/// </summary>
		public static ILoginForm? LoginForm { get; set; }

		/// <summary>
		/// Settings kept on this device (e.g. the API host). Hosts set this before starting the app;
		/// by default settings last only while the app runs.
		/// </summary>
		public static ISettingsStore Settings { get; set; } = new MemorySettingsStore();

		/// <summary>
		/// Sharing on the local network (the Sync page). Hosts that can listen on the
		/// network set this before starting the app; by default it isn't offered.
		/// </summary>
		public static ILanSharing? LanSharing { get; set; }

		/// <summary>
		/// Where sound files for songs' media links are kept on this device. Hosts set this before
		/// starting the app; by default sound files aren't offered.
		/// </summary>
		public static ISoundStore? SoundStore { get; set; }

		/// <summary>
		/// Records from the device's sound input, for recording the band as it plays (a device setting).
		/// Hosts that can record set this before starting the app; by default recording isn't offered.
		/// </summary>
		public static IAudioRecorder? AudioRecorder { get; set; }

		/// <summary>
		/// Whether the pointer input being handled now comes from a touchpad (which reaches the app as a
		/// mouse): hosts that can tell set it (Windows). Null where it can't be told: a mouse it is.
		/// </summary>
		public static System.Func<bool>? IsTouchpadInput { get; set; }

		/// <summary>
		/// Whether the app runs on an iPhone (the iOS app, or a browser on one; not an iPad), where the
		/// screen is narrow upright. Hosts set it before starting the app; false by default.
		/// </summary>
		public static bool IsIPhone { get; set; }

		/// <summary>
		/// Sends the MIDI tags in songs' lyrics (see <see cref="Midi"/>) on every MIDI output of this
		/// device. Hosts set this before starting the app; by default no MIDI is sent.
		/// </summary>
		public static IMidiOutput? Midi { get; set; }

		public override void Initialize()
		{
			// Dark unless the user chose light or the computer's (see ThemeSettings, applied below).
			RequestedThemeVariant = ThemeVariant.Dark;
			Styles.Add(new FluentTheme());
			LyriousTheme.AddTo(Resources);
			// The app's font everywhere (see LyriousFonts): on the window (the browser's root on the web), and
			// for the theme's controls that take their font from the theme rather than from around them.
			var font = Avalonia.Media.FontFamily.Parse(LyriousFonts.AppFontFamily);
			Resources["ContentControlThemeFontFamily"] = font;
			Styles.Add(new Avalonia.Styling.Style(x => x.Is<Avalonia.Controls.TopLevel>())
			{
				Setters = { new Avalonia.Styling.Setter(Avalonia.Controls.Primitives.TemplatedControl.FontFamilyProperty, font) },
			});
		}

		public override void OnFrameworkInitializationCompleted()
		{
			// The language (chosen in Settings, else the device's), before anything is shown.
			Localization.Language.Apply();
			// The theme the user chose (dark unless light or the computer's).
			ThemeSettings.Apply();
			// The user's own colours (Settings → Colors), over the theme's.
			ColorSettings.Apply();
			EscapeKey.Register();
			TextBoxFocus.Register();
			FullScreen.Register();
			UiScale.RegisterPopups();
			PassClicksThroughPopups();
			StartMainView();
		}

		// Whether pop-ups already pass their closing click through (see PassClicksThroughPopups): a property's
		// default can be set only once, and a host may start the app's framework more than once.
		private static bool clicksPassThroughPopups;

		/// <summary>
		/// A click that closes a pop-up or menu (outside it) also does what it was on (e.g. opens a drawer),
		/// instead of only closing it.
		/// </summary>
		private static void PassClicksThroughPopups()
		{
			if (clicksPassThroughPopups)
			{
				return;
			}

			clicksPassThroughPopups = true;
			Avalonia.Controls.Primitives.PopupFlyoutBase.OverlayDismissEventPassThroughProperty.OverrideDefaultValue<Avalonia.Controls.Flyout>(true);
			Avalonia.Controls.Primitives.PopupFlyoutBase.OverlayDismissEventPassThroughProperty.OverrideDefaultValue<Avalonia.Controls.MenuFlyout>(true);
			// A pop-up's own default can't be changed (it's the property's owner): set as it opens, unless set for it.
			Avalonia.Controls.Primitives.Popup.IsOpenProperty.Changed.AddClassHandler<Avalonia.Controls.Primitives.Popup>((popup, e) =>
			{
				if (e.NewValue is true && !popup.IsSet(Avalonia.Controls.Primitives.Popup.OverlayDismissEventPassThroughProperty))
				{
					popup.SetCurrentValue(Avalonia.Controls.Primitives.Popup.OverlayDismissEventPassThroughProperty, true);
				}
			});
		}

		private void StartMainView()
		{
			if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
			{
				desktop.MainWindow = new MainWindow();
			}
			else if (ApplicationLifetime is IActivityApplicationLifetime activity)
			{
				// Hosts that create their view on demand (Avalonia 12 browser/mobile).
				activity.MainViewFactory = () => UiScale.Wrap(new MainView());
			}
			else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
			{
				// Window-less hosts such as the browser.
				singleView.MainView = UiScale.Wrap(new MainView());
			}

			base.OnFrameworkInitializationCompleted();
		}
	}
}
