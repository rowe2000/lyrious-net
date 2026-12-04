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

	/// <summary>The device's id, made by the app and the same at every login there (see <see cref="Models.Device"/>); none from older apps.</summary>
	public Guid? DeviceId { get; set; }

	/// <summary>The device's system, e.g. "macOS 26.2"; none from a browser, whose request says it.</summary>
	public string? System { get; set; }

	/// <summary>The app's version on the device.</summary>
	public string? Version { get; set; }

	public static LoginModel Create(string user, string password)
	{
		return new LoginModel
		{
			Username = user,
			Password = password,
		};
	}
}