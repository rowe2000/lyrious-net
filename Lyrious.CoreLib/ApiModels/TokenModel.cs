using Lyrious.CoreLib.Models;

namespace Lyrious.CoreLib.ApiModels;

public class TokenModel
{
	public string Token { get; set; }
	public string Timeout { get; set; }
	public Member Member { get; set; }

	/// <summary>Whether the token is an elevated login: site-manager rights (admin of every band).</summary>
	public bool IsSiteManager { get; set; }

	/// <summary>Whether the member is listed as a site manager, so may log in elevated (api/auth/elevate).</summary>
	public bool CanElevate { get; set; }

	/// <summary>
	/// When this device's session began (UTC): the typed login's time, kept by later saved or renewed
	/// logins. The app sends it back with those (<see cref="LoginModel.Since"/>), so a logout on all
	/// devices since ends them too.
	/// </summary>
	public DateTime SessionStart { get; set; }
}