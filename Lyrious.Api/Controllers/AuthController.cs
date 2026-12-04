using System.Net.Mail;
using Lyrious.Api.Hubs;
using Lyrious.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Lyrious.CoreLib;
using Lyrious.CoreLib.ApiModels;
using Lyrious.CoreLib.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Lyrious.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(
	SignInManager<Member> signInManager,
	UserManager<Member> userManager,
	JwtSettings jwtSettings,
	IEmailSender emailSender,
	ISmsSender smsSender,
	RegistrationCodes registrationCodes,
	LyriousRepository repo,
	LyriousContext database,
	IHubContext<LyriousHub> hub,
	HubConnectionRegistry registry,
	ILogger<AuthController> logger) : ControllerBase
{
	// The purpose of the codes that confirm a password change (see ChangePassword).
	private const string ChangePasswordPurpose = "ChangePassword";

	/// <summary>
	/// Emails a 6-digit code to the address someone wants to register with; registering needs it
	/// (see <see cref="Register"/>), so every account's email address is known to be theirs.
	/// </summary>
	[HttpPost("register/send-code")]
	public async Task<IActionResult> SendRegistrationCode([FromBody] EmailCodeModel model, CancellationToken cancellationToken)
	{
		if (CleanEmail(model.Email) is not { } email)
		{
			return Problem("That isn't an email address.");
		}

		if (await EmailTakenAsync(email, exceptMemberId: null))
		{
			return Problem("That email address belongs to another account. Log in with it, or use \"Forgot my password\".");
		}

		if (registrationCodes.Issue(userManager.NormalizeEmail(email)) is not { } code)
		{
			return Problem("A code was sent a moment ago; wait a little before asking for another.");
		}

		var language = AccountTexts.Language(model.Language);
		await emailSender.SendAsync(
			email,
			AccountTexts.T(language, "Your Lyrious verification code"),
			AccountTexts.T(language, "Your code for creating your Lyrious account is {0}. It expires in {1} minutes.\n\nIf you didn't ask for this, you can ignore this email.", code, RegistrationCodes.Lifetime.TotalMinutes.ToString("0", System.Globalization.CultureInfo.InvariantCulture)),
			cancellationToken);
		return Ok();
	}

	/// <summary>
	/// Texts a 6-digit code to the phone number someone wants to register with instead of an email
	/// address; registering needs it (see <see cref="Register"/>), so the number is known to be theirs.
	/// </summary>
	[HttpPost("register/send-sms-code")]
	public async Task<IActionResult> SendRegistrationSmsCode([FromBody] PhoneCodeModel model, CancellationToken cancellationToken)
	{
		if (PhoneNumbers.Clean(model.PhoneNumber) is not { } phone)
		{
			return Problem("That isn't a phone number.");
		}

		if (PhoneTaken(phone, exceptMemberId: null))
		{
			return Problem("That phone number belongs to another account. Log in with it, or use \"Forgot my password\".");
		}

		if (registrationCodes.Issue(PhoneKey(phone)) is not { } code)
		{
			return Problem("A code was sent a moment ago; wait a little before asking for another.");
		}

		var language = AccountTexts.Language(model.Language);
		await smsSender.SendAsync(
			phone,
			AccountTexts.T(language, "Your code for creating your Lyrious account is {0}. It expires in {1} minutes.", code, RegistrationCodes.Lifetime.TotalMinutes.ToString("0", System.Globalization.CultureInfo.InvariantCulture)),
			cancellationToken);
		return Ok();
	}

	// A phone number's registration code, kept apart from email addresses' (see RegistrationCodes).
	private static string PhoneKey(string phone) => "phone:" + phone;

	/// <summary>
	/// Creates a member, with the code emailed to their address (see <see cref="SendRegistrationCode"/>),
	/// or texted to their phone number when they register with that instead (see <see cref="SendRegistrationSmsCode"/>).
	/// </summary>
	[HttpPost("register")]
	public async Task<IActionResult> Register([FromBody] RegisterModel model)
	{
		// With a phone number instead of an email address: verified by its texted code.
		if (string.IsNullOrWhiteSpace(model.Email) && !string.IsNullOrWhiteSpace(model.PhoneNumber))
		{
			return await RegisterWithPhoneAsync(model);
		}

		if (CleanEmail(model.Email) is not { } email)
		{
			return Problem("An email address is needed, to verify the account and to reset a forgotten password.");
		}

		if (!registrationCodes.Verify(userManager.NormalizeEmail(email), model.Code))
		{
			return Problem("The code is wrong or has expired. Ask for a new one.");
		}

		if (await EmailTakenAsync(email, exceptMemberId: null))
		{
			return Problem("That email address belongs to another account.");
		}

		var member = Member.Create(model.UserName, model.Name, email, model.PhoneNumber);
		member.EmailConfirmed = true;
		// The language chosen when registering (the device's, unless changed): the app's and the emails'.
		member.Settings = AccountTexts.WithLanguage(member.Settings, AccountTexts.Language(model.Language));
		var result = await userManager.CreateAsync(member, model.Password);

		if (result.Succeeded)
		{
			// Registering doesn't log in; the client calls login to get a token.
			return Ok(new TokenModel { Token = "", Member = PublicProfile(member) });
		}

		return BadRequest(result.Errors);
	}

	/// <summary>A member with a phone number instead of an email address, the number verified by its texted code (and so able to get codes).</summary>
	private async Task<IActionResult> RegisterWithPhoneAsync(RegisterModel model)
	{
		if (PhoneNumbers.Clean(model.PhoneNumber) is not { } phone)
		{
			return Problem("That isn't a phone number.");
		}

		if (!registrationCodes.Verify(PhoneKey(phone), model.Code))
		{
			return Problem("The code is wrong or has expired. Ask for a new one.");
		}

		if (PhoneTaken(phone, exceptMemberId: null))
		{
			return Problem("That phone number belongs to another account.");
		}

		var member = Member.Create(model.UserName, model.Name, email: null, phone);
		member.PhoneNumberConfirmed = true;
		member.Settings = AccountTexts.WithLanguage(member.Settings, AccountTexts.Language(model.Language));
		var result = await userManager.CreateAsync(member, model.Password);
		return result.Succeeded
			? Ok(new TokenModel { Token = "", Member = PublicProfile(member) })
			: BadRequest(result.Errors);
	}

	/// <summary>
	/// Logs in with the username, or the email address or phone number of the account (when only
	/// one account has it), and the password.
	/// </summary>
	[HttpPost("login")]
	public async Task<IActionResult> Login([FromBody] LoginModel model)
	{
		var (member, _) = await FindAccountAsync(model.Username, forLogin: true);
		if (member == null)
		{
			return Unauthorized("Invalid username or password.");
		}

		var how = model.How is LoginLog.Saved or LoginLog.Renewed ? model.How : LoginLog.Typed;
		// Verifies the password (and lockout state) without creating a cookie session.
		var result = await signInManager.CheckPasswordSignInAsync(member, model.Password, lockoutOnFailure: false);
		if (result.IsLockedOut)
		{
			await LogLoginAsync(member, how, LoginLog.Disabled, model.Client);
			// Disabled by a site manager. Not 401 (a wrong password, which the app would also forget
			// offline) nor 403 (taken for a server that isn't there): a refusal that says why.
			return BadRequest("This account has been disabled. Ask the site's managers to enable it again.");
		}

		if (!result.Succeeded)
		{
			await LogLoginAsync(member, how, LoginLog.WrongPassword, model.Client);
			return Unauthorized("Invalid username or password.");
		}

		// Logged out on all devices, or on this one, since its session began: the saved password (or
		// the one kept for logging in again) no longer logs in by itself; typing it does.
		var device = model.DeviceId is { } deviceId ? await database.Devices.FindAsync(member.Id, deviceId) : null;
		var since = model.Since ?? DateTime.MinValue;
		if (how != LoginLog.Typed && (since < member.SessionsEndedAt || since < device?.EndedAt))
		{
			await LogLoginAsync(member, how, LoginLog.LoggedOut, model.Client);
			Response.Headers[LoggedOutHeader] = "true";
			return Unauthorized("You've been logged out on this device. Log in again with your password.");
		}

		await LogLoginAsync(member, how, LoginLog.Succeeded, model.Client);
		await RecordDeviceAsync(member, device, model);

		// Every member has a private band, joined if they haven't joined another, so a new member
		// can add songs and setlists straight away.
		repo.SetIdentity(new System.Security.Principal.GenericIdentity(member.UserName ?? ""));
		if (repo.EnsurePrivateGroup() is { } privateGroup && member.JoinedGroupId == null)
		{
			member.JoinedGroupId = privateGroup.Id;
		}

		member.LastLoginAt = DateTime.Now;
		await userManager.UpdateAsync(member);
		// A normal login: a member's rights, also for a listed site manager (who elevates with api/auth/elevate).
		return Ok(new TokenModel
		{
			Token = jwtSettings.CreateToken(member, deviceId: model.DeviceId),
			Member = PublicProfile(member),
			CanElevate = LyriousRepository.IsSiteManagerAccount(member),
			SessionStart = how != LoginLog.Typed && model.Since is { } began ? began : DateTime.UtcNow,
		});
	}

	/// <summary>The header on a refused saved or renewed login when the member was logged out on all devices, or on that one: the app then forgets the saved password.</summary>
	public const string LoggedOutHeader = "X-Lyrious-Logged-Out";

	/// <summary>Notes the login on the member's device: its system and app version now, and when. A new device is added to theirs.</summary>
	private async Task RecordDeviceAsync(Member member, Device? device, LoginModel model)
	{
		if (model.DeviceId is not { } deviceId)
		{
			return; // An older app, which doesn't say.
		}

		if (device == null)
		{
			device = new Device { MemberId = member.Id, DeviceId = deviceId };
			database.Devices.Add(device);
		}

		device.System = Cut(string.IsNullOrWhiteSpace(model.System) ? BrowserName.From(Request.Headers.UserAgent.ToString()) : model.System, 100) ?? "";
		device.Version = Cut(model.Version, 50) ?? "";
		device.LastLoginAt = DateTime.UtcNow;
		try
		{
			await database.SaveChangesAsync();
		}
		catch (DbUpdateException ex)
		{
			// Two logins at once on a new device (e.g. two browser tabs): the other one has added it.
			database.Entry(device).State = EntityState.Detached;
			logger.LogInformation(ex, "The device was added by another login.");
		}
	}

	private static string? Cut(string? text, int length)
		=> string.IsNullOrWhiteSpace(text) ? null : text.Length > length ? text[..length] : text;

	/// <summary>Notes a login to the member's account in the login log, keeping only the newest ones.</summary>
	private async Task LogLoginAsync(Member member, string how, string result, string? client)
	{
		var forwarded = Request.Headers["X-Forwarded-For"].ToString();
		var address = forwarded.Length > 0 ? forwarded.Split(',')[0].Trim() : HttpContext.Connection.RemoteIpAddress?.ToString();
		client = string.IsNullOrWhiteSpace(client) ? Request.Headers.UserAgent.ToString() : client;
		database.LoginLogs.Add(new LoginLog
		{
			MemberId = member.Id,
			How = how,
			Result = result,
			Address = Cut(address, 64),
			Client = Cut(client, 200),
		});
		await database.SaveChangesAsync();

		var oldest = database.LoginLogs.Where(log => log.MemberId == member.Id)
			.OrderByDescending(log => log.At)
			.Skip(LoginLog.KeptPerMember)
			.Select(log => (DateTime?)log.At)
			.FirstOrDefault();
		if (oldest is { } cutoff)
		{
			await database.LoginLogs.Where(log => log.MemberId == member.Id && log.At <= cutoff).ExecuteDeleteAsync();
		}
	}

	/// <summary>
	/// The elevated login of a member listed as a site manager (SITE_MANAGERS): with their password
	/// again, a token with site-manager rights (admin of every band). Refused for anyone not listed.
	/// </summary>
	[Authorize]
	[HttpPost("elevate")]
	public async Task<IActionResult> Elevate([FromBody] ElevateModel model)
	{
		var member = await userManager.FindByNameAsync(User.Identity?.Name ?? string.Empty);
		if (member == null)
		{
			return Unauthorized();
		}

		if (!LyriousRepository.IsSiteManagerAccount(member))
		{
			return StatusCode(StatusCodes.Status403Forbidden, "You aren't a site manager.");
		}

		var result = await signInManager.CheckPasswordSignInAsync(member, model.Password, lockoutOnFailure: false);
		await LogLoginAsync(member, LoginLog.Elevated, result.Succeeded ? LoginLog.Succeeded : LoginLog.WrongPassword, null);
		if (!result.Succeeded)
		{
			return Problem("Wrong password.");
		}

		return Ok(new TokenModel { Token = jwtSettings.CreateToken(member, siteManager: true, LyriousRepository.DeviceIdOf(User.Identity)), Member = PublicProfile(member), IsSiteManager = true, CanElevate = true });
	}

	[Authorize]
	[HttpPost("change-password")]
	public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordModel model)
	{
		var member = await userManager.FindByNameAsync(User.Identity?.Name ?? string.Empty);
		if (member == null)
		{
			return Unauthorized();
		}

		// The code emailed to the member's address proves it's them, as well as the current password.
		if (string.IsNullOrWhiteSpace(member.Email))
		{
			return Problem("Your account has no email address. Add one first (Profile → Email), to receive the code.");
		}

		if (string.IsNullOrWhiteSpace(model.Code)
		    || !await userManager.VerifyUserTokenAsync(member, TokenOptions.DefaultEmailProvider, ChangePasswordPurpose, model.Code.Trim()))
		{
			return Problem("The code is wrong or has expired. Ask for a new one.");
		}

		// Checks the current password and applies the password rules; errors come back as Identity errors.
		var result = await userManager.ChangePasswordAsync(member, model.CurrentPassword, model.NewPassword);
		return result.Succeeded ? Ok() : BadRequest(result.Errors);
	}

	/// <summary>Emails a 6-digit code to the member's address, needed to change the password (see <see cref="ChangePassword"/>).</summary>
	[Authorize]
	[HttpPost("change-password/send-code")]
	public async Task<IActionResult> SendPasswordChangeCode([FromQuery] string? by, CancellationToken cancellationToken)
	{
		var member = await userManager.FindByNameAsync(User.Identity?.Name ?? string.Empty);
		if (member == null)
		{
			return Unauthorized();
		}

		// By text instead, to the member's verified phone number (?by=sms).
		if (by == "sms")
		{
			if (string.IsNullOrWhiteSpace(member.PhoneNumber) || !member.PhoneNumberConfirmed)
			{
				return Problem("Your account has no verified phone number. Add one first (Profile → Phone).");
			}

			var smsCode = await userManager.GenerateUserTokenAsync(member, TokenOptions.DefaultEmailProvider, ChangePasswordPurpose);
			await smsSender.SendAsync(member.PhoneNumber, AccountTexts.T(AccountTexts.LanguageOf(member), "Your Lyrious code for changing your password is {0}. It expires in a few minutes.", smsCode), cancellationToken);
			return Ok();
		}

		if (string.IsNullOrWhiteSpace(member.Email))
		{
			return Problem("Your account has no email address. Add one first (Profile → Email), to receive the code.");
		}

		var code = await userManager.GenerateUserTokenAsync(member, TokenOptions.DefaultEmailProvider, ChangePasswordPurpose);
		var language = AccountTexts.LanguageOf(member);
		await emailSender.SendAsync(
			member.Email,
			AccountTexts.T(language, "Your Lyrious code for changing your password"),
			AccountTexts.T(language, "Hi {0},\n\nYour code for changing your Lyrious password is {1}. It expires in a few minutes.\n\nIf you didn't ask for this, someone may know your password: change it.", member.Name, code),
			cancellationToken);
		return Ok();
	}

	/// <summary>
	/// Emails a 6-digit code to the address the member wants instead of theirs; changing to it
	/// needs the code (see <see cref="ChangeEmail"/>), so the new address is known to be theirs.
	/// </summary>
	[Authorize]
	[HttpPost("change-email/send-code")]
	public async Task<IActionResult> SendEmailChangeCode([FromBody] EmailCodeModel model, CancellationToken cancellationToken)
	{
		var member = await userManager.FindByNameAsync(User.Identity?.Name ?? string.Empty);
		if (member == null)
		{
			return Unauthorized();
		}

		if (CleanEmail(model.Email) is not { } email)
		{
			return Problem("That isn't an email address.");
		}

		if (string.Equals(userManager.NormalizeEmail(email), member.NormalizedEmail, StringComparison.Ordinal))
		{
			return Problem("That's your email address already.");
		}

		if (await EmailTakenAsync(email, member.Id))
		{
			return Problem("That email address belongs to another account.");
		}

		var code = await userManager.GenerateChangeEmailTokenAsync(member, email);
		var language = AccountTexts.LanguageOf(member);
		await emailSender.SendAsync(
			email,
			AccountTexts.T(language, "Your Lyrious code for changing your email address"),
			AccountTexts.T(language, "Hi {0},\n\nYour code for making this your Lyrious email address is {1}. It expires in a few minutes.\n\nIf you didn't ask for this, you can ignore this email.", member.Name, code),
			cancellationToken);
		return Ok();
	}

	/// <summary>Changes the member's email address, with the code emailed to it (see <see cref="SendEmailChangeCode"/>).</summary>
	[Authorize]
	[HttpPost("change-email")]
	public async Task<IActionResult> ChangeEmail([FromBody] ChangeEmailModel model)
	{
		var member = await userManager.FindByNameAsync(User.Identity?.Name ?? string.Empty);
		if (member == null)
		{
			return Unauthorized();
		}

		if (CleanEmail(model.NewEmail) is not { } email)
		{
			return Problem("That isn't an email address.");
		}

		if (await EmailTakenAsync(email, member.Id))
		{
			return Problem("That email address belongs to another account.");
		}

		// Sets the address and marks it confirmed, if the code is the one sent to it.
		var result = await userManager.ChangeEmailAsync(member, email, model.Code.Trim());
		if (result.Succeeded)
		{
			return Ok();
		}

		var errors = result.Errors.Select(error => error.Code == "InvalidToken"
			? new IdentityError { Code = error.Code, Description = "The code is wrong or has expired. Ask for a new one." }
			: error);
		return BadRequest(errors);
	}

	/// <summary>
	/// A band's admin makes an account for someone new: no password (they set their own, with "Forgot
	/// my password?" and the code sent to them, so the admin never knows it), told their username and
	/// how to start by email, or by text when a phone number is given instead. The admin's app then
	/// invites the account to the band, as any member. Answers the new member's public profile.
	/// </summary>
	[Authorize]
	[HttpPost("create-member")]
	public async Task<IActionResult> CreateMember([FromBody] CreateMemberModel model, CancellationToken cancellationToken)
	{
		repo.SetIdentity(User.Identity);
		if (!repo.IsAdminOf(model.GroupId) || repo.FindGroup(model.GroupId) is not { IsPrivate: false } group)
		{
			return StatusCode(StatusCodes.Status403Forbidden, "Only the group's admins can make accounts for it.");
		}

		var userName = model.UserName.Trim();
		var name = model.Name.Trim();
		if (userName.Length == 0 || name.Length == 0)
		{
			return Problem("Enter their name and a username.");
		}

		// Told by email, or else by text: one of the two, and where it can be sent.
		var byPhone = string.IsNullOrWhiteSpace(model.Email);
		string? email = null, phone = null;
		if (!byPhone)
		{
			if ((email = CleanEmail(model.Email)) == null)
			{
				return Problem("That isn't an email address.");
			}

			if (await EmailTakenAsync(email, exceptMemberId: null))
			{
				return Problem("That email address belongs to an account already: invite them with it instead.");
			}

			// Without the email they couldn't set a password, and the account would be of no use.
			if (!emailSender.CanSend)
			{
				return Problem("The server isn't set up to send email, so it can't tell them about the account.");
			}
		}
		else
		{
			if ((phone = PhoneNumbers.Clean(model.PhoneNumber)) == null)
			{
				return Problem("Enter their email address or phone number.");
			}

			if (PhoneTaken(phone, exceptMemberId: null))
			{
				return Problem("That phone number belongs to an account already: invite them with it instead.");
			}

			if (!smsSender.CanSend)
			{
				return Problem("The server isn't set up to send texts, so it can't tell them about the account. Use their email address instead.");
			}
		}

		if (await userManager.FindByNameAsync(userName) != null)
		{
			return Problem("That username is taken. Choose another.");
		}

		// Their language (the admin's, unless chosen otherwise): kept as theirs, and the invitation's.
		var language = AccountTexts.Language(model.Language);
		var member = Member.Create(userName, name, email, phone);
		member.Settings = AccountTexts.WithLanguage(member.Settings, language);
		var result = await userManager.CreateAsync(member);
		if (!result.Succeeded)
		{
			return BadRequest(result.Errors);
		}

		var inviter = !string.IsNullOrWhiteSpace(repo.Me?.Name) ? repo.Me.Name : repo.Me?.UserName ?? AccountTexts.T(language, "A group admin");
		// Where the caller reached the API is where the web app is, too.
		var appUrl = $"{Request.Scheme}://{Request.Host}{Request.PathBase}/app/";
		try
		{
			if (byPhone)
			{
				// Short: a text of more than 160 characters is sent (and paid) as several. The address
				// without "https://" (phones make "www.lyrious.se/app" a link all the same).
				await smsSender.SendAsync(
					phone!,
					AccountTexts.T(language, "{0} has made you a Lyrious account in {1}. Username: {2}. Set your password at {3} with \"Forgot my password?\" and this number.", inviter, group.Name, userName, $"{Request.Host}{Request.PathBase}/app"),
					cancellationToken);
			}
			else
			{
				await emailSender.SendAsync(
					email!,
					AccountTexts.T(language, "{0} invites you to {1} on Lyrious", inviter, group.Name),
					AccountTexts.T(language, "Hi {0},\n\n{1} has made you an account on Lyrious and invites you to the group {2}, where the group keeps its setlists and lyrics.\n\nYour username: {3}\n\nTo start, set your password: open {4}, choose \"Forgot my password?\" and enter your username or this email address. You'll be emailed a code to set it with. Then log in and join {2}.\n\nIf you don't know who this is from, you can ignore this email.", name, inviter, group.Name, userName, appUrl),
					cancellationToken);
			}
		}
		catch (Exception ex)
		{
			// They'd never hear of an account they can't use: take it away again, so the admin can try once more.
			logger.LogError(ex, "Couldn't tell a new member about their account; the account was removed again");
			await userManager.DeleteAsync(member);
			return Problem(byPhone
				? "The text to them couldn't be sent, so no account was made. Try again in a while."
				: "The email to them couldn't be sent, so no account was made. Try again in a while.");
		}
		logger.LogInformation("An admin made an account for a new member of a band");
		return Ok(PublicProfile(member));
	}

	/// <summary>
	/// Texts a code to the phone number the member wants as theirs; changing to it needs the code
	/// (see <see cref="ChangePhone"/>), so the number is known to be theirs and can get their codes.
	/// </summary>
	[Authorize]
	[HttpPost("change-phone/send-code")]
	public async Task<IActionResult> SendPhoneChangeCode([FromBody] PhoneCodeModel model, CancellationToken cancellationToken)
	{
		var member = await userManager.FindByNameAsync(User.Identity?.Name ?? string.Empty);
		if (member == null)
		{
			return Unauthorized();
		}

		if (PhoneNumbers.Clean(model.PhoneNumber) is not { } phone)
		{
			return Problem("That isn't a phone number.");
		}

		if (PhoneTaken(phone, member.Id))
		{
			return Problem("That phone number belongs to another account.");
		}

		var code = await userManager.GenerateChangePhoneNumberTokenAsync(member, phone);
		await smsSender.SendAsync(phone, AccountTexts.T(AccountTexts.LanguageOf(member), "Your Lyrious code for adding this phone number is {0}. It expires in a few minutes.", code), cancellationToken);
		return Ok();
	}

	/// <summary>
	/// Sets the member's phone number, with the code texted to it (see <see cref="SendPhoneChangeCode"/>),
	/// marked verified; an empty number removes theirs. Answers the number as kept (empty when removed).
	/// </summary>
	[Authorize]
	[HttpPost("change-phone")]
	public async Task<IActionResult> ChangePhone([FromBody] ChangePhoneModel model)
	{
		var member = await userManager.FindByNameAsync(User.Identity?.Name ?? string.Empty);
		if (member == null)
		{
			return Unauthorized();
		}

		if (string.IsNullOrWhiteSpace(model.PhoneNumber))
		{
			var removed = await userManager.SetPhoneNumberAsync(member, null);
			return removed.Succeeded ? Ok(new PhoneCodeModel { PhoneNumber = "" }) : BadRequest(removed.Errors);
		}

		if (PhoneNumbers.Clean(model.PhoneNumber) is not { } phone)
		{
			return Problem("That isn't a phone number.");
		}

		if (PhoneTaken(phone, member.Id))
		{
			return Problem("That phone number belongs to another account.");
		}

		// Sets the number and marks it verified, if the code is the one texted to it.
		var result = await userManager.ChangePhoneNumberAsync(member, phone, model.Code?.Trim() ?? "");
		if (result.Succeeded)
		{
			// The number as kept (+46701740610), for the app to show.
			return Ok(new PhoneCodeModel { PhoneNumber = phone });
		}

		var errors = result.Errors.Select(error => error.Code == "InvalidToken"
			? new IdentityError { Code = error.Code, Description = "The code is wrong or has expired. Ask for a new one." }
			: error);
		return BadRequest(errors);
	}

	/// <summary>Whether another member (not <paramref name="exceptMemberId"/>) has this phone number (in its clean form).</summary>
	private bool PhoneTaken(string phone, Guid? exceptMemberId)
		=> userManager.Users.Any(m => m.PhoneNumber == phone && m.Id != exceptMemberId);

	/// <summary>The address trimmed, if it's an email address; else null.</summary>
	private static string? CleanEmail(string? value)
	{
		var email = value?.Trim();
		return !string.IsNullOrEmpty(email) && email.Contains('@') && MailAddress.TryCreate(email, out var address) && address.Address == email
			? email
			: null;
	}

	/// <summary>Whether another member (not <paramref name="exceptMemberId"/>) has this email address.</summary>
	private async Task<bool> EmailTakenAsync(string email, Guid? exceptMemberId)
	{
		var normalized = userManager.NormalizeEmail(email);
		return await Task.FromResult(userManager.Users.Any(m => m.NormalizedEmail == normalized && m.Id != exceptMemberId));
	}

	/// <summary>A refusal the client shows as it is: a list with one error, as Identity's refusals are.</summary>
	private BadRequestObjectResult Problem(string message)
		=> BadRequest(new[] { new IdentityError { Code = "Refused", Description = message } });

	/// <summary>
	/// Sends a short-lived 6-digit code for resetting the password: by text when the member entered
	/// their phone number (or has no email address, only a phone number), else by email. Always
	/// answers 200, whether or not the account exists or can be reached, so it can't be used to find
	/// out who has an account.
	/// </summary>
	[HttpPost("forgot-password")]
	public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordModel model, CancellationToken cancellationToken)
	{
		var (member, byPhone) = await FindAccountAsync(model.UserNameOrEmail);
		if (member == null)
		{
			logger.LogInformation("Password reset requested for an unknown account");
			return Ok();
		}

		var bySms = byPhone || (string.IsNullOrWhiteSpace(member.Email) && CanTextCodesTo(member));
		if (!bySms && string.IsNullOrWhiteSpace(member.Email))
		{
			logger.LogInformation("Password reset requested for an account without an email address or a phone number to text");
			return Ok();
		}

		var code = await userManager.GeneratePasswordResetTokenAsync(member);
		var language = AccountTexts.LanguageOf(member);
		if (bySms)
		{
			await smsSender.SendAsync(member.PhoneNumber!, AccountTexts.T(language, "Your Lyrious code for a new password is {0}. It expires in a few minutes.", code), cancellationToken);
		}
		else
		{
			await emailSender.SendAsync(
				member.Email!,
				AccountTexts.T(language, "Your Lyrious password reset code"),
				AccountTexts.T(language, "Hi {0},\n\nYour code for resetting your Lyrious password is {1}. It expires in a few minutes.\n\nIf you didn't ask for this, you can ignore this email.", member.Name, code),
				cancellationToken);
		}

		return Ok();
	}

	/// <summary>Sets a new password using the code from <see cref="ForgotPassword"/>.</summary>
	[HttpPost("reset-password")]
	public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordModel model)
	{
		var (member, _) = await FindAccountAsync(model.UserNameOrEmail);
		if (member == null)
		{
			// Same answer as a wrong code, so this doesn't reveal which accounts exist.
			return BadRequest(new[] { new IdentityError { Code = "InvalidToken", Description = "The code is wrong or has expired." } });
		}

		var result = await userManager.ResetPasswordAsync(member, model.Code.Trim(), model.NewPassword);
		if (result.Succeeded)
		{
			return Ok();
		}

		// Identity reports a wrong or expired code as "Invalid token."; say it in the user's terms.
		var errors = result.Errors.Select(error => error.Code == "InvalidToken"
			? new IdentityError { Code = error.Code, Description = "The code is wrong or has expired." }
			: error);
		return BadRequest(errors);
	}

	/// <summary>
	/// Finds a member by username, else by email, else by phone number (<c>ByPhone</c> then true).
	/// Emails aren't required to be unique, so an email shared by several members matches none of
	/// them; likewise a phone number. Only a number codes may be texted to counts (see <see cref="CanTextCodesTo"/>),
	/// except <paramref name="forLogin"/>, where the password is checked next.
	/// </summary>
	private async Task<(Member? Member, bool ByPhone)> FindAccountAsync(string userNameOrEmailOrPhone, bool forLogin = false)
	{
		var value = userNameOrEmailOrPhone.Trim();
		var member = await userManager.FindByNameAsync(value);
		if (member != null)
		{
			return (member, false);
		}

		if (value.Contains('@'))
		{
			var normalizedEmail = userManager.NormalizeEmail(value);
			var matches = userManager.Users.Where(m => m.NormalizedEmail == normalizedEmail).Take(2).ToList();
			return (matches.Count == 1 ? matches[0] : null, false);
		}

		if (PhoneNumbers.Clean(value) is { } phone)
		{
			var matches = userManager.Users.Where(m => m.PhoneNumber == phone).Take(2).ToList();
			return matches.Count == 1 && (forLogin || CanTextCodesTo(matches[0])) ? (matches[0], true) : (null, false);
		}

		return (null, false);
	}

	/// <summary>
	/// Whether codes may be texted to the member's phone number: it's verified (see <see cref="ChangePhone"/>),
	/// or the account has no password yet (an admin made it with that number, and its owner sets the
	/// first password). Else whoever typed the number in could take over the account.
	/// </summary>
	private static bool CanTextCodesTo(Member member)
		=> !string.IsNullOrWhiteSpace(member.PhoneNumber) && (member.PhoneNumberConfirmed || member.PasswordHash == null);

	/// <summary>A member's account details, for a site manager: email address, phone number, whether they have a password, and when they were last logged out on all devices.</summary>
	[Authorize]
	[HttpGet("members/{id:guid}/account")]
	public async Task<IActionResult> GetAccountOf(Guid id)
	{
		if (await MemberForSiteManagerAsync(id) is not { } member)
		{
			return NotFoundOrRefused();
		}

		return Ok(new MemberAccountModel
		{
			Email = member.Email,
			EmailConfirmed = member.EmailConfirmed,
			PhoneNumber = member.PhoneNumber,
			PhoneNumberConfirmed = member.PhoneNumberConfirmed,
			HasPassword = member.PasswordHash != null,
			SessionsEndedAt = member.SessionsEndedAt,
		});
	}

	/// <summary>Sets a member's email address, as a site manager (counted as theirs, so codes go to it); none removes it.</summary>
	[Authorize]
	[HttpPut("members/{id:guid}/email")]
	public async Task<IActionResult> PutEmailOf(Guid id, [FromBody] ValueModel model)
	{
		if (await MemberForSiteManagerAsync(id) is not { } member)
		{
			return NotFoundOrRefused();
		}

		if (string.IsNullOrWhiteSpace(model.Value))
		{
			var removed = await userManager.SetEmailAsync(member, null);
			return removed.Succeeded ? Ok() : BadRequest(removed.Errors);
		}

		if (CleanEmail(model.Value) is not { } email)
		{
			return Problem("That isn't an email address.");
		}

		if (await EmailTakenAsync(email, member.Id))
		{
			return Problem("That email address belongs to another account.");
		}

		var result = await userManager.SetEmailAsync(member, email);
		if (!result.Succeeded)
		{
			return BadRequest(result.Errors);
		}

		member.EmailConfirmed = true;
		var confirmed = await userManager.UpdateAsync(member);
		return confirmed.Succeeded ? Ok() : BadRequest(confirmed.Errors);
	}

	/// <summary>Sets a member's phone number, as a site manager (counted as verified, so codes may be texted to it); none removes it.</summary>
	[Authorize]
	[HttpPut("members/{id:guid}/phone")]
	public async Task<IActionResult> PutPhoneOf(Guid id, [FromBody] ValueModel model)
	{
		if (await MemberForSiteManagerAsync(id) is not { } member)
		{
			return NotFoundOrRefused();
		}

		if (string.IsNullOrWhiteSpace(model.Value))
		{
			var removed = await userManager.SetPhoneNumberAsync(member, null);
			return removed.Succeeded ? Ok(new PhoneCodeModel { PhoneNumber = "" }) : BadRequest(removed.Errors);
		}

		if (PhoneNumbers.Clean(model.Value) is not { } phone)
		{
			return Problem("That isn't a phone number.");
		}

		if (PhoneTaken(phone, member.Id))
		{
			return Problem("That phone number belongs to another account.");
		}

		var result = await userManager.SetPhoneNumberAsync(member, phone);
		if (!result.Succeeded)
		{
			return BadRequest(result.Errors);
		}

		member.PhoneNumberConfirmed = true;
		var confirmed = await userManager.UpdateAsync(member);
		// The number as kept (+46701740610), for the app to show.
		return confirmed.Succeeded ? Ok(new PhoneCodeModel { PhoneNumber = phone }) : BadRequest(confirmed.Errors);
	}

	/// <summary>Gives a member a new password, as a site manager (without the old one or a code), with the password rules.</summary>
	[Authorize]
	[HttpPut("members/{id:guid}/password")]
	public async Task<IActionResult> PutPasswordOf(Guid id, [FromBody] ValueModel model)
	{
		if (await MemberForSiteManagerAsync(id) is not { } member)
		{
			return NotFoundOrRefused();
		}

		if (string.IsNullOrEmpty(model.Value))
		{
			return Problem("Type the new password.");
		}

		// Through a reset token: the password rules are checked before the old password is replaced.
		var token = await userManager.GeneratePasswordResetTokenAsync(member);
		var result = await userManager.ResetPasswordAsync(member, token, model.Value);
		return result.Succeeded ? Ok() : BadRequest(result.Errors);
	}

	/// <summary>
	/// Logs a member out on all their devices, as a site manager: their tokens stop working, the
	/// devices connected now log out at once, and the others when they next reach the server. Their
	/// apps forget the saved password, so they log in again by typing it.
	/// </summary>
	[Authorize]
	[HttpPost("members/{id:guid}/log-out-everywhere")]
	public async Task<IActionResult> LogOutEverywhere(Guid id)
	{
		if (await MemberForSiteManagerAsync(id) is not { } member)
		{
			return NotFoundOrRefused();
		}

		member.SessionsEndedAt = DateTime.UtcNow;
		var result = await userManager.UpdateAsync(member);
		if (!result.Succeeded)
		{
			return BadRequest(result.Errors);
		}

		var connections = registry.GetConnections(member.Id.ToString()).ToList();
		if (connections.Count > 0)
		{
			await hub.Clients.Clients(connections).SendAsync(LyriousHub.LoggedOutEverywhereMethod);
		}

		return Ok();
	}

	/// <summary>A member's logins, newest first, as a site manager (see <see cref="LoginLog"/>).</summary>
	[Authorize]
	[HttpGet("members/{id:guid}/logins")]
	public async Task<IActionResult> GetLoginsOf(Guid id)
	{
		if (await MemberForSiteManagerAsync(id) is not { } member)
		{
			return NotFoundOrRefused();
		}

		var logins = await database.LoginLogs.AsNoTracking()
			.Where(log => log.MemberId == member.Id)
			.OrderByDescending(log => log.At)
			.Take(LoginLog.KeptPerMember)
			.Select(log => new LoginLogModel { At = DateTime.SpecifyKind(log.At, DateTimeKind.Utc), How = log.How, Result = log.Result, Address = log.Address, Client = log.Client })
			.ToListAsync();
		return Ok(logins);
	}

	/// <summary>The devices a member is logged in on, the one asking first, then the last used: their own, or any member's for a site manager.</summary>
	[Authorize]
	[HttpGet("members/{id:guid}/devices")]
	public async Task<IActionResult> GetDevicesOf(Guid id)
	{
		if (!MayManageDevicesOf(id))
		{
			return NotFoundOrRefused();
		}

		var current = repo.Me?.Id == id ? LyriousRepository.DeviceIdOf(User.Identity) : null;
		var devices = await database.Devices.AsNoTracking()
			// Logged out from this list, and not logged in on since: no longer theirs.
			.Where(device => device.MemberId == id && (device.EndedAt == null || device.LastLoginAt > device.EndedAt))
			.OrderByDescending(device => device.LastLoginAt)
			.ToListAsync();
		return Ok(devices.Select(device => new DeviceModel
		{
			DeviceId = device.DeviceId,
			Name = device.Name,
			System = device.System,
			Version = device.Version,
			FirstLoginAt = DateTime.SpecifyKind(device.FirstLoginAt, DateTimeKind.Utc),
			LastLoginAt = DateTime.SpecifyKind(device.LastLoginAt, DateTimeKind.Utc),
			IsThis = device.DeviceId == current,
		}).OrderByDescending(device => device.IsThis));
	}

	/// <summary>Names a member's device (none: called by its system again): their own, or any member's as a site manager.</summary>
	[Authorize]
	[HttpPut("members/{id:guid}/devices/{deviceId:guid}/name")]
	public async Task<IActionResult> PutDeviceName(Guid id, Guid deviceId, [FromBody] ValueModel model)
	{
		if (!MayManageDevicesOf(id))
		{
			return NotFoundOrRefused();
		}

		if (await database.Devices.FindAsync(id, deviceId) is not { } device)
		{
			return NotFound();
		}

		device.Name = Cut(model.Value?.Trim(), Device.MaxNameLength);
		await database.SaveChangesAsync();
		return Ok();
	}

	/// <summary>
	/// Logs a member out on one device, their own or any member's as a site manager: at once if it's
	/// online, else when it next reaches the server. The app there forgets the saved password, and the
	/// device is no longer listed until they log in on it again.
	/// </summary>
	[Authorize]
	[HttpPost("members/{id:guid}/devices/{deviceId:guid}/log-out")]
	public async Task<IActionResult> LogOutDevice(Guid id, Guid deviceId)
	{
		if (!MayManageDevicesOf(id))
		{
			return NotFoundOrRefused();
		}

		if (await database.Devices.FindAsync(id, deviceId) is not { } device)
		{
			return NotFound();
		}

		device.EndedAt = DateTime.UtcNow;
		await database.SaveChangesAsync();
		await hub.Clients.Group(LyriousHub.DeviceName(id, deviceId)).SendAsync(LyriousHub.LoggedOutEverywhereMethod);
		return Ok();
	}

	/// <summary>Whether the caller may see and manage the member's devices: it's them, or they're a site manager (logged in elevated).</summary>
	private bool MayManageDevicesOf(Guid memberId)
	{
		repo.SetIdentity(User.Identity);
		return repo.Me?.Id == memberId || (repo.IsSiteManager && repo.MemberForSiteManager(memberId) is not null);
	}

	/// <summary>The member, for the caller as a site manager (logged in elevated); null for anyone else, or if there's no such member.</summary>
	private async Task<Member?> MemberForSiteManagerAsync(Guid id)
	{
		repo.SetIdentity(User.Identity);
		return repo.IsSiteManager && repo.MemberForSiteManager(id) is not null
			? await userManager.FindByIdAsync(id.ToString())
			: null;
	}

	/// <summary>403 for someone who isn't a site manager; 404 when there's no such member.</summary>
	private IActionResult NotFoundOrRefused()
		=> repo.IsSiteManager ? NotFound() : StatusCode(StatusCodes.Status403Forbidden, "Only site managers manage other members' accounts.");

	[HttpPost("logout")]
	public IActionResult Logout()
	{
		// Tokens are stateless: logging out means the client discards its token.
		// A token stays valid until it expires (Jwt:LifetimeDays).
		return Ok("Logged out successfully.");
	}

	// Identity fields (password hash, security stamp, ...) never leave the server.
	private static Member PublicProfile(Member member) => new()
	{
		Id = member.Id,
		UserName = member.UserName,
		Name = member.Name,
		Email = member.Email,
		PhoneNumber = member.PhoneNumber,
		PhoneNumberConfirmed = member.PhoneNumberConfirmed,
		JoinedGroupId = member.JoinedGroupId,
		CreatedAt = member.CreatedAt,
		ChangedAt = member.ChangedAt,
	};
}
