using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Lyrious.CoreLib.Models;

/// <summary>
/// A device (an installed app, or a browser) a member has logged in on: what it is, the app's version
/// there, and when they last logged in on it. Kept on the server only. A device used by several
/// members is one for each of them.
/// </summary>
[PrimaryKey(nameof(MemberId), nameof(DeviceId))]
public sealed class Device
{
	/// <summary>The claim a login's token carries: the device it was made for, so logging that device out ends it.</summary>
	public const string Claim = "lyrious:device";

	/// <summary>The longest name a member can give a device.</summary>
	public const int MaxNameLength = 100;

	public Guid MemberId { get; set; }

	/// <summary>The id the app made for itself on the device, the same at every login.</summary>
	public Guid DeviceId { get; set; }

	/// <summary>The name the member has given it; null until they have (it's called by its system then).</summary>
	[MaxLength(MaxNameLength)] public string? Name { get; set; }

	/// <summary>What it is, e.g. "macOS 26.2" or "Chrome, Android"; empty if not known.</summary>
	[MaxLength(100)] public string System { get; set; } = "";

	/// <summary>The app's version at the last login, e.g. "0.2.43.0"; empty if not known.</summary>
	[MaxLength(50)] public string Version { get; set; } = "";

	/// <summary>When they first logged in on it (UTC).</summary>
	public DateTime FirstLoginAt { get; set; } = DateTime.UtcNow;

	/// <summary>When they last logged in on it, or opened the app there (UTC).</summary>
	public DateTime LastLoginAt { get; set; } = DateTime.UtcNow;

	/// <summary>
	/// When it was last logged out from the list of devices (UTC); null if never. It's no longer listed
	/// then, until they log in on it again by typing their password.
	/// </summary>
	public DateTime? EndedAt { get; set; }
}
