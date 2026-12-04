using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Lyrious.CoreLib;
using Lyrious.CoreLib.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Lyrious.Api.Hubs;

/// <summary>
/// Pushes entity changes to clients. Changes are made through the REST API; after each successful write
/// <see cref="Services.ChangeNotifier"/> sends "Update{EntityType}" with the stored entities to the
/// SignalR group of the Lyrious group that owns them. Each connection joins the groups of its member's
/// memberships when it connects, and later ones through <see cref="SubscribeGroup"/>.
/// <para>
/// Each connection is also in the "joined" channel of its member's <see cref="Member.JoinedGroupId"/>:
/// the one group the member follows live (play/stop, see <see cref="SetPlayback"/>). It moves when
/// the member joins another group (see <see cref="Services.ChangeNotifier"/>).
/// </para>
/// </summary>
[Authorize]
public class LyriousHub(LyriousRepository repo, HubConnectionRegistry registry) : Hub
{
	public const string Path = "/hubs/lyrious";

	public static string UpdateMethodName<TEntity>() where TEntity : IEntity => $"Update{typeof(TEntity).Name}";

	public static string GroupName(Guid groupId) => groupId.ToString();

	/// <summary>The channel of the members that have joined (follow live) the group.</summary>
	public static string JoinedGroupName(Guid groupId) => $"joined:{groupId}";

	/// <summary>Sent to a joined group's channel when one of its members starts or stops playing: (groupId, playing).</summary>
	public const string PlaybackChangedMethod = "PlaybackChanged";

	/// <summary>Sent to a joined group's channel with where in the song a member is, before their play, stop or back to the start: (groupId, position).</summary>
	public const string PlaybackPositionChangedMethod = "PlaybackPositionChanged";

	/// <summary>Sent to a member's groups when they come online or go offline (their app connects or disconnects): (memberId, connected).</summary>
	public const string MemberConnectionChangedMethod = "MemberConnectionChanged";

	/// <summary>Sent to a group's members when one of them picks its current setlist and song: (groupId, setlistId, setlistItemId).</summary>
	public const string SongSelectedMethod = "SongSelected";

	/// <summary>The method clients get when a member plays a song from outside the band's current setlist (see <see cref="SelectOutsideSong"/>).</summary>
	public const string OutsideSongSelectedMethod = "OutsideSongSelected";

	/// <summary>Sent to a member's other connections when they change their own settings (see api/member/me/settings): (settings as a JSON object string).</summary>
	public const string SettingsChangedMethod = "SettingsChanged";

	/// <summary>The channel of a member's device (its connections), to log it out at once.</summary>
	public static string DeviceName(Guid memberId, Guid deviceId) => $"device:{memberId}:{deviceId}";

	/// <summary>Sent to a member's connections when they're logged out on all devices, or on that one: the app logs out and forgets the saved password.</summary>
	public const string LoggedOutEverywhereMethod = "LoggedOutEverywhere";

	public override async Task OnConnectedAsync()
	{
		var cameOnline = Context.UserIdentifier is { } userId && registry.Add(userId, Context.ConnectionId);

		repo.SetIdentity(Context.User?.Identity);
		// Opening the app (connected) counts as logging in, also with a saved login.
		repo.RecordLogin();
		if (repo.Me is { } member && LyriousRepository.DeviceIdOf(Context.User?.Identity) is { } deviceId)
		{
			await Groups.AddToGroupAsync(Context.ConnectionId, DeviceName(member.Id, deviceId));
		}

		var groupIds = repo.GetMyGroupIds();
		foreach (var groupId in groupIds)
		{
			await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(groupId));
		}

		// Bandmates see them as connected.
		if (cameOnline && repo.Me is { } me && groupIds.Length > 0)
		{
			await Clients.Groups(groupIds.Select(GroupName).ToArray()).SendAsync(MemberConnectionChangedMethod, me.Id, true);
		}

		if (repo.Me?.JoinedGroupId is { } joined && repo.IsMember(joined))
		{
			await Groups.AddToGroupAsync(Context.ConnectionId, JoinedGroupName(joined));
		}

		await base.OnConnectedAsync();
	}

	public override async Task OnDisconnectedAsync(Exception? exception)
	{
		if (Context.UserIdentifier is { } userId && registry.Remove(userId, Context.ConnectionId) && Guid.TryParse(userId, out var memberId))
		{
			// Their last connection: bandmates see them as no longer connected.
			repo.SetIdentity(Context.User?.Identity);
			var groupIds = repo.GetMyGroupIds();
			if (groupIds.Length > 0)
			{
				await Clients.Groups(groupIds.Select(GroupName).ToArray()).SendAsync(MemberConnectionChangedMethod, memberId, false);
			}
		}

		await base.OnDisconnectedAsync(exception);
	}

	/// <summary>The members of the caller's bands that are connected right now (the app open and online).</summary>
	public Guid[] GetConnectedMembers()
	{
		repo.SetIdentity(Context.User?.Identity);
		return repo.GetMyGroupmateIds().Where(id => registry.IsConnected(id.ToString())).ToArray();
	}

	/// <summary>
	/// Tells the other members that have joined the caller's joined group that playback started or
	/// stopped. Nothing is stored. Returns false when the caller hasn't joined a group they're a member of.
	/// </summary>
	public async Task<bool> SetPlayback(bool playing)
	{
		repo.SetIdentity(Context.User?.Identity);
		if (repo.Me?.JoinedGroupId is not { } joined || !repo.IsMember(joined))
		{
			return false;
		}

		await Clients.GroupExcept(JoinedGroupName(joined), [Context.ConnectionId]).SendAsync(PlaybackChangedMethod, joined, playing);
		return true;
	}

	/// <summary>
	/// Tells the other members that have joined the caller's joined group where in the song the
	/// caller is (sent with play, stop and back to the start, before them): for timed lyrics the time
	/// in the song in seconds, else how far down the lyrics (0 to 1). Nothing is stored. Returns false
	/// when the caller hasn't joined a group they're a member of.
	/// </summary>
	public async Task<bool> SetPlaybackPosition(double position)
	{
		repo.SetIdentity(Context.User?.Identity);
		if (repo.Me?.JoinedGroupId is not { } joined || !repo.IsMember(joined) || double.IsNaN(position) || double.IsInfinity(position))
		{
			return false;
		}

		await Clients.GroupExcept(JoinedGroupName(joined), [Context.ConnectionId]).SendAsync(PlaybackPositionChangedMethod, joined, position);
		return true;
	}

	/// <summary>
	/// Tells the group's other members at once that the caller picked its current setlist and song
	/// (null: no song), without waiting for the change to be stored. The client stores it through
	/// the API too, which sends the stored group ("UpdateGroup") as usual. Returns false when the
	/// caller isn't a member of the group.
	/// </summary>
	public async Task<bool> SelectSong(Guid groupId, Guid? setlistId, Guid? setlistItemId)
	{
		repo.SetIdentity(Context.User?.Identity);
		if (!repo.IsMember(groupId))
		{
			return false;
		}

		await Clients.GroupExcept(GroupName(groupId), [Context.ConnectionId]).SendAsync(SongSelectedMethod, groupId, setlistId, setlistItemId);
		return true;
	}

	/// <summary>
	/// Tells the group's other members at once that the caller plays a song from outside its current
	/// setlist (e.g. from the songbook), as the band's current song, without waiting for it to be stored
	/// (the client stores it through the API too: <c>Group.CurrentSongId</c>). Apps that don't know this
	/// message leave it. Returns false when the caller isn't a member of the group.
	/// </summary>
	public async Task<bool> SelectOutsideSong(Guid groupId, Guid? setlistId, Guid songId)
	{
		repo.SetIdentity(Context.User?.Identity);
		if (!repo.IsMember(groupId))
		{
			return false;
		}

		await Clients.GroupExcept(GroupName(groupId), [Context.ConnectionId]).SendAsync(OutsideSongSelectedMethod, groupId, setlistId, songId);
		return true;
	}

	/// <summary>
	/// Starts receiving changes for a group, e.g. after being invited while connected.
	/// Returns false when the caller isn't a member of the group.
	/// </summary>
	public async Task<bool> SubscribeGroup(Guid groupId)
	{
		repo.SetIdentity(Context.User?.Identity);
		if (!repo.IsMember(groupId))
		{
			return false;
		}

		await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(groupId));
		return true;
	}
}

/// <summary>Identifies hub users by member id (JWT "sub"), so notifications can target a member.</summary>
public sealed class MemberIdUserIdProvider : IUserIdProvider
{
	public string? GetUserId(HubConnectionContext connection)
	{
		return connection.User?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
		       ?? connection.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
	}
}
