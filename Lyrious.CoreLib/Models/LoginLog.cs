using System.ComponentModel.DataAnnotations;

namespace Lyrious.CoreLib.Models;

/// <summary>
/// One login to a member's account, for site managers: when, how (typed, the saved password, again
/// in the background, elevated), whether it worked, and from where. Kept on the server only, the
/// newest <see cref="KeptPerMember"/> per member.
/// </summary>
public sealed class LoginLog
{
	/// <summary>How many of a member's logins are kept; older ones are removed.</summary>
	public const int KeptPerMember = 200;

	/// <summary>How a login was made: typed into the login page.</summary>
	public const string Typed = "typed";

	/// <summary>How a login was made: by the app at start, with the password saved on the device.</summary>
	public const string Saved = "saved";

	/// <summary>How a login was made: by the app again in the background (the server back, or the session expired).</summary>
	public const string Renewed = "renewed";

	/// <summary>How a login was made: a site manager's elevated login.</summary>
	public const string Elevated = "elevated";

	/// <summary>The result: logged in.</summary>
	public const string Succeeded = "ok";

	/// <summary>The result: the password was wrong.</summary>
	public const string WrongPassword = "wrong-password";

	/// <summary>The result: refused, the account is disabled.</summary>
	public const string Disabled = "disabled";

	/// <summary>The result: refused, the member was logged out on all devices since (see <see cref="Member.SessionsEndedAt"/>).</summary>
	public const string LoggedOut = "logged-out";

	[Key] public Guid Id { get; set; } = Guid.NewGuid();

	public Guid MemberId { get; set; }

	/// <summary>When (UTC).</summary>
	public DateTime At { get; set; } = DateTime.UtcNow;

	/// <summary>How: <see cref="Typed"/>, <see cref="Saved"/>, <see cref="Renewed"/> or <see cref="Elevated"/>.</summary>
	[MaxLength(20)] public string How { get; set; } = Typed;

	/// <summary>The result: <see cref="Succeeded"/>, <see cref="WrongPassword"/>, <see cref="Disabled"/> or <see cref="LoggedOut"/>.</summary>
	[MaxLength(20)] public string Result { get; set; } = Succeeded;

	/// <summary>The address it came from (as the proxy in front of the server says), if known.</summary>
	[MaxLength(64)] public string? Address { get; set; }

	/// <summary>The app and system it came from (the app says, else the browser's user agent), if known.</summary>
	[MaxLength(200)] public string? Client { get; set; }
}
