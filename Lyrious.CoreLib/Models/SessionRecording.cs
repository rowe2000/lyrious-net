using System.ComponentModel.DataAnnotations;
using System.Runtime.Serialization;

namespace Lyrious.CoreLib.Models;

/// <summary>
/// A recording of a band's session (playlog), made by one member's device: its sound file, when it
/// started (the time of its first sound) and how long it is so far. A session can have several, from
/// different members and devices; a song played in the session is found in each by its time (the
/// play's start and length), so any of them can play it. Only the member who made it changes it.
/// </summary>
public sealed class SessionRecording : Entity
{
	[DataMember] public Guid PlaylogId { get; set; }

	/// <summary>The member whose device recorded it.</summary>
	[DataMember] public Guid MemberId { get; set; }

	/// <summary>The sound file's media link ("sound:&lt;id&gt;/&lt;name&gt;"), kept on the server for the band's devices.</summary>
	[MaxLength(MaxSoundLength)]
	[DataMember] public string Sound { get; set; } = "";

	/// <summary>When its first sound was recorded (the device's clock, UTC).</summary>
	[DataMember] public DateTime StartedAt { get; set; }

	/// <summary>How long it is so far.</summary>
	[DataMember] public int DurationMilliSeconds { get; set; }

	/// <summary>The longest <see cref="Sound"/> link.</summary>
	public const int MaxSoundLength = 300;
}
