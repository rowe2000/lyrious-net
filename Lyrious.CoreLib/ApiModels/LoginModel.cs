namespace Lyrious.CoreLib.ApiModels;

public class LoginModel
{
	public required string Username { get; set; }
	public required string Password { get; set; }

	/// <summary>
	/// How the app logs in (see <see cref="Models.LoginLog"/>): "typed" (or none, from older apps),
	/// "saved" (the password saved on the device, at start) or "renewed" (again in the background).
	/// </summary>
	public string? How { get; set; }

	/// <summary>For a saved or renewed login: when the device's session began (<see cref="TokenModel.SessionStart"/> of its typed login).</summary>
	public DateTime? Since { get; set; }

	/// <summary>The app and system logging in, e.g. "Lyrious 0.2.21, macOS 26.2", for the login log.</summary>
	public string? Client { get; set; }

	public static LoginModel Create(string user, string password)
	{
		return new LoginModel
		{
			Username = user,
			Password = password,
		};
	}
}