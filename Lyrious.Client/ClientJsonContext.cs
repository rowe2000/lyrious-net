using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lyrious.Client;

/// <param name="How">"typed", "saved" (the saved password, at start) or "renewed" (again in the background).</param>
/// <param name="Since">For a saved or renewed login: when this device's session began (the server's <see cref="LoginResponse.SessionStart"/>).</param>
/// <param name="Client">The app and system, for the login log.</param>
/// <param name="DeviceId">This device's id, for the member's list of devices.</param>
/// <param name="System">The device's system; null in a browser, which says it itself.</param>
/// <param name="Version">The app's version.</param>
internal sealed record LoginRequest(
    string Username, string Password, string? How = null, System.DateTime? Since = null, string? Client = null,
    System.Guid? DeviceId = null, string? System = null, string? Version = null);

/// <param name="SessionStart">When this device's session began (UTC), sent back with its later saved or renewed logins.</param>
internal sealed record LoginResponse(string? Token, MemberProfile? Member, bool IsSiteManager = false, bool CanElevate = false, System.DateTime? SessionStart = null);

/// <summary>A member's account details, as a site manager reads them (api/auth/members/{id}/account).</summary>
internal sealed record MemberAccountDto(string? Email, bool EmailConfirmed, string? PhoneNumber, bool PhoneNumberConfirmed, bool HasPassword, System.DateTime? SessionsEndedAt);

/// <summary>One value a site manager sets for a member.</summary>
internal sealed record ValueRequest(string? Value);

/// <summary>One login to a member's account, from the login log.</summary>
internal sealed record LoginLogDto(System.DateTime At, string? How, string? Result, string? Address, string? Client);

/// <summary>A device a member is logged in on.</summary>
internal sealed record DeviceDto(System.Guid DeviceId, string? Name, string? System, string? Version, System.DateTime FirstLoginAt, System.DateTime LastLoginAt, bool IsThis);

internal sealed record ElevateRequest(string Password);

internal sealed record MemberProfile(System.Guid Id, string? UserName, string? Name, System.Guid? JoinedGroupId, string? Email = null, string? PhoneNumber = null, bool PhoneNumberConfirmed = false);

internal sealed record RegisterRequest(string UserName, string Password, string Name, string? Email, string? PhoneNumber, string? Code, string? Language = null);

internal sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword, string? Code);

internal sealed record EmailCodeRequest(string Email, string? Language = null);

/// <summary>A release note as the API sends it (see Lyrious.CoreLib's ReleaseNote).</summary>
internal sealed record ReleaseNoteDto(System.Guid Id, string? Text, string? Branch, string? Version, bool Published, System.DateTime Created, bool Removed = false);

/// <summary>A release note as it's posted (all the fields the API stores, since a post replaces the whole record).</summary>
internal sealed record ReleaseNoteSaveDto(System.Guid Id, string Text, string Branch, string Version, bool Published, System.DateTime Created, System.DateTime CreatedAt, System.DateTime ChangedAt, bool Removed);

internal sealed record ChangeEmailRequest(string NewEmail, string Code);

internal sealed record ForgotPasswordRequest(string UserNameOrEmail);

internal sealed record ResetPasswordRequest(string UserNameOrEmail, string Code, string NewPassword);

internal sealed record EmailInvitationRequest(System.Guid GroupId, string Email);

internal sealed record CreateMemberRequest(System.Guid GroupId, string UserName, string Name, string? Email, string? PhoneNumber, string? Language);

internal sealed record PhoneCodeRequest(string PhoneNumber, string? Language = null);

internal sealed record ChangePhoneRequest(string? PhoneNumber, string? Code);

/// <summary>
/// A group as the API sends it. Every field the API stores is included, because updates post the
/// whole record back and the API overwrites all fields.
/// </summary>
internal sealed record GroupDto(
    System.Guid Id,
    string Name,
    System.Guid? CurrentSetlistId,
    System.Guid? CurrentPlayId,
    System.Guid? CurrentSetlistItemId,
    System.DateTime CreatedAt,
    System.DateTime ChangedAt,
    bool Removed,
    long Checksum,
    // The member's own band (only them in it), made by the server.
    bool IsPrivate = false,
    // The band's MIDI expressions, a JSON array (see Lyrious.UILib's Midi); null if none.
    string? MidiExpressions = null,
    // The band's MIDI commands for every song, a JSON object of select, start and stop; null if none.
    string? MidiCommands = null,
    // The header above every song's lyrics, in ChordPro with placeholders; null for the default, empty for none.
    string? LyricsHeader = null,
    // Whether stopping a song at the end of its lyrics goes on to the next song; null (unset) is yes.
    bool? NextSongOnStopAtEnd = null,
    // The band's current song when played from outside its current setlist (no setlist item then); null otherwise.
    System.Guid? CurrentSongId = null);

internal sealed record SetlistDto(System.Guid Id, string Name, System.Guid GroupId, System.DateTime CreatedAt, System.DateTime ChangedAt, bool Removed, long Checksum, bool IsHidden = false);

internal sealed record SetlistItemDto(System.Guid Id, int Position, System.Guid SongId, System.Guid SetlistId, bool Removed);

internal sealed record SongDto(System.Guid Id, string Name, string? Key, float Tempo, string? Beat, string? Lyrics, System.Guid SongbookId, bool Removed, string? MediaLink = null, string? Tags = null, string? OriginalKey = null, string? Artist = null);

internal sealed record SongbookDto(System.Guid Id, string Name, System.Guid? GroupId, bool Removed);

/// <summary>A membership; the role (0 Member, 1 Conductor, 2 Admin) and status (2 Approved) are sent as numbers, as the API does.</summary>
/// <summary>A new song, with every field the API stores (it replaces all fields with what it receives).</summary>
internal sealed record NewSongDto(
    System.Guid Id, string Name, string Key, float Tempo, string Beat, int LengthMilliSeconds, string Lyrics,
    System.Guid SongbookId, System.DateTime CreatedAt, System.DateTime ChangedAt, bool Removed, string MediaLink = "", string Tags = "", string OriginalKey = "", string Artist = "");

/// <summary>A search result from LRCLIB (https://lrclib.net/docs).</summary>
internal sealed record LrclibTrack(long Id, string? TrackName, string? ArtistName, string? AlbumName, double? Duration, bool Instrumental, string? PlainLyrics);

/// <summary>A member's public name only; the API sends more, which is ignored.</summary>
internal sealed record MemberDto(System.Guid Id, string? Name, string? UserName, System.DateTime? LastLoginAt = null, System.Guid? JoinedGroupId = null);

/// <summary>A band's playlog: the songs played on one occasion (e.g. a gig or a rehearsal).</summary>
/// Every field the API stores is included, since new ones are posted whole.
internal sealed record PlaylogDto(System.Guid Id, System.Guid GroupId, System.DateTime CreatedAt, System.DateTime ChangedAt, bool Removed, long Checksum = 0);

/// <summary>A song played, in the key and tempo it was played in, who conducted it, and the setlist it was played from (if any).</summary>
internal sealed record PlayDto(
    System.Guid Id, System.Guid PlaylogId, System.Guid SongId, System.Guid ConductorId,
    string? KeyString, float Tempo, int DurationMilliSeconds, System.DateTime CreatedAt, System.DateTime ChangedAt, bool Removed, long Checksum = 0, System.Guid? SetlistId = null, string? Recording = null);

/// <summary>A recording of a band's session by a member's device: its sound file, when it started, and how long it is.</summary>
internal sealed record SessionRecordingDto(
    System.Guid Id, System.Guid PlaylogId, System.Guid MemberId, string? Sound, System.DateTime StartedAt, int DurationMilliSeconds,
    System.DateTime CreatedAt, System.DateTime ChangedAt, bool Removed, long Checksum = 0);

/// <summary>A member's own settings for a song (their transpose and lyrics).</summary>
internal sealed record SongSettingDto(
    System.Guid Id, System.Guid MemberId, System.Guid SongId, int Transpose, string? Lyrics,
    System.DateTime CreatedAt, System.DateTime ChangedAt, bool Removed, long Checksum = 0, bool TransposeOff = false, string? MidiSound = null);

internal sealed record MembershipDto(System.Guid Id, int RoleEnum, int MembershipStatusEnum, System.Guid GroupId, System.Guid MemberId, bool Removed);

/// <summary>
/// Source-generated JSON, so serialization keeps working when a Release build trims unused code
/// (reflection-based JSON is disabled in trimmed WebAssembly and mobile apps).
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(LoginResponse))]
[JsonSerializable(typeof(MemberAccountDto))]
[JsonSerializable(typeof(ValueRequest))]
[JsonSerializable(typeof(LoginLogDto[]))]
[JsonSerializable(typeof(DeviceDto[]))]
[JsonSerializable(typeof(RegisterRequest))]
[JsonSerializable(typeof(ChangePasswordRequest))]
[JsonSerializable(typeof(EmailCodeRequest))]
[JsonSerializable(typeof(ElevateRequest))]
[JsonSerializable(typeof(ReleaseNoteDto[]))]
[JsonSerializable(typeof(ReleaseNoteSaveDto[]))]
[JsonSerializable(typeof(ChangeEmailRequest))]
[JsonSerializable(typeof(ForgotPasswordRequest))]
[JsonSerializable(typeof(ResetPasswordRequest))]
[JsonSerializable(typeof(EmailInvitationRequest))]
[JsonSerializable(typeof(CreateMemberRequest))]
[JsonSerializable(typeof(PhoneCodeRequest))]
[JsonSerializable(typeof(ChangePhoneRequest))]
[JsonSerializable(typeof(GroupDto))]
[JsonSerializable(typeof(GroupDto[]))]
[JsonSerializable(typeof(SetlistDto))]
[JsonSerializable(typeof(SetlistDto[]))]
[JsonSerializable(typeof(SetlistItemDto))]
[JsonSerializable(typeof(SetlistItemDto[]))]
[JsonSerializable(typeof(SongDto))]
[JsonSerializable(typeof(SongDto[]))]
[JsonSerializable(typeof(SongbookDto))]
[JsonSerializable(typeof(SongbookDto[]))]
[JsonSerializable(typeof(MembershipDto))]
[JsonSerializable(typeof(MembershipDto[]))]
[JsonSerializable(typeof(MemberDto))]
[JsonSerializable(typeof(NewSongDto))]
[JsonSerializable(typeof(System.Guid))]
[JsonSerializable(typeof(System.Guid?))]
[JsonSerializable(typeof(System.Guid[]))]
[JsonSerializable(typeof(JsonElement[]))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(MemberDto[]))]
[JsonSerializable(typeof(NewSongDto[]))]
[JsonSerializable(typeof(LrclibTrack[]))]
[JsonSerializable(typeof(PlaylogDto))]
[JsonSerializable(typeof(PlayDto))]
[JsonSerializable(typeof(SessionRecordingDto))]
[JsonSerializable(typeof(SongSettingDto))]
internal sealed partial class ClientJsonContext : JsonSerializerContext;
