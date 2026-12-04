namespace Lyrious.CoreLib.ApiModels;

/// <summary>A device a member has logged in on, as the app lists it (see <see cref="Models.Device"/>).</summary>
public class DeviceModel
{
	public Guid DeviceId { get; set; }
	public string? Name { get; set; }
	public string System { get; set; } = "";
	public string Version { get; set; } = "";
	public DateTime FirstLoginAt { get; set; }
	public DateTime LastLoginAt { get; set; }

	/// <summary>Whether it's the device asking.</summary>
	public bool IsThis { get; set; }
}
