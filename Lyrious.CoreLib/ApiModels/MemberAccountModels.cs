namespace Lyrious.CoreLib.ApiModels;

/// <summary>A member's account details, as a site manager sees them (api/auth/members/{id}/account).</summary>
public class MemberAccountModel
{
	public string? Email { get; set; }
	public bool EmailConfirmed { get; set; }
	public string? PhoneNumber { get; set; }
	public bool PhoneNumberConfirmed { get; set; }

	/// <summary>Whether they have a password (an account an admin made has none until its owner sets one).</summary>
	public bool HasPassword { get; set; }

	/// <summary>When a site manager last logged them out on all devices (UTC); null if never.</summary>
	public DateTime? SessionsEndedAt { get; set; }
}

/// <summary>One value a site manager sets for a member (an email address, a phone number, a password); none or empty to remove it.</summary>
public class ValueModel
{
	public string? Value { get; set; }
}

/// <summary>One login to a member's account, as a site manager reads it (see <see cref="Models.LoginLog"/>).</summary>
public class LoginLogModel
{
	public DateTime At { get; set; }
	public string How { get; set; } = "";
	public string Result { get; set; } = "";
	public string? Address { get; set; }
	public string? Client { get; set; }
}
