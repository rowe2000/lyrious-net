using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Lyrious.Client.Offline;
using Lyrious.UILib;
using Lyrious.UILib.Login;
using Lyrious.UILib.Localization;

namespace Lyrious.Client;

/// <summary>
/// The account calls of the Lyrious API (api/auth/...) over plain HttpClient, so it works in every
/// host, including WebAssembly (CoreLib's ApiClient drags in EF Core/SQLite and doesn't).
/// <para>
/// Login also works without the server for members who have logged in online on this device before
/// (see <see cref="OfflineLogins"/>): the session is then offline (no token) until
/// <see cref="ReauthenticateAsync"/> logs in again when the server is back. Registering, changing
/// and resetting passwords need the server.
/// </para>
/// </summary>
public sealed class HttpAuthService : IAuthService
{
    /// <summary>How long to wait for the server before treating it as unreachable (offline).</summary>
    private static readonly System.TimeSpan RequestTimeout = System.TimeSpan.FromSeconds(15);

    private readonly OfflineLogins offlineLogins;
    private readonly ISettingsStore store;
    private HttpClient http;

    // The current session's login, kept in memory only, to log in again when the server comes back.
    private string? sessionUserName;
    private string? sessionPassword;

    // How the session's next login with the server counts (see LoginRequest.How): typed or saved for
    // its first one (also after an offline login), renewed for the ones after.
    private string sessionHow = "typed";

    // For an offline session: the server its offline login came from (its joined group is kept there).
    private string? offlineServer;

    /// <param name="store">Where offline logins are kept on this device; without one, offline login isn't possible.</param>
    /// <param name="hasher">Computes the offline login's password hash; .NET's own by default (the browser supplies its Web Crypto).</param>
    public HttpAuthService(HttpClient http, ISettingsStore? store = null, IPasswordHasher? hasher = null)
    {
        this.http = http;
        this.store = store ?? new MemorySettingsStore();
        offlineLogins = new OfflineLogins(this.store, hasher ?? new DotNetPasswordHasher());
        try
        {
            http.Timeout = RequestTimeout;
        }
        catch (System.InvalidOperationException)
        {
            // The client has been used already; keep its timeout.
        }
    }

    /// <summary>Creates a service for the API at <paramref name="apiBaseUrl"/>, e.g. https://www.lyrious.se.</summary>
    public HttpAuthService(string apiBaseUrl, ISettingsStore? store = null)
        : this(CreateClient(new System.Uri(apiBaseUrl.TrimEnd('/') + "/")), store)
    {
    }

    /// <summary>
    /// An HttpClient for the API. Outside the browser, idle connections are closed after a few
    /// seconds: while the server is away something else may answer on its port (macOS's AirPlay
    /// Receiver on 5000 and 7000), and a kept-alive connection to that would hide the server's return for a
    /// minute. The browser manages its own connections.
    /// </summary>
    private static HttpClient CreateClient(System.Uri baseAddress)
    {
        var client = OperatingSystem.IsBrowser()
            ? new HttpClient()
            : new HttpClient(new SocketsHttpHandler { PooledConnectionIdleTimeout = System.TimeSpan.FromSeconds(5) });
        client.BaseAddress = baseAddress;
        client.Timeout = RequestTimeout;
        return client;
    }

    /// <summary>Whether the member logged in without the server; API calls need <see cref="ReauthenticateAsync"/> first.</summary>
    public bool IsOfflineSession { get; private set; }

    /// <summary>Whether the app is used without an account: this device's own data, never the server's.</summary>
    public bool IsGuest { get; private set; }

    /// <summary>
    /// Uses the app without an account: the member is this device's guest (the same id each time,
    /// so its songbook stays), with no token and no server. Logging in ends it.
    /// </summary>
    public void StartGuestSession()
    {
        LogOut();
        if (!Guid.TryParse(store.Get(SettingKeys.GuestMemberId), out var guestId))
        {
            guestId = Guid.NewGuid();
            store.Set(SettingKeys.GuestMemberId, guestId.ToString());
        }

        MemberId = guestId;
        IsGuest = true;
        Session++;
        LoggedIn?.Invoke();
    }

    /// <summary>
    /// Uses the app as the member last logged in on this device, with their data kept here, before they log in
    /// (see <see cref="IAuthService.StartLastMemberSession"/>): an offline session without a password, so nothing
    /// is sent (<see cref="CanReauthenticate"/> is false) until they log in.
    /// </summary>
    public bool HasLoggedInHere => offlineLogins.Any();

    public AuthenticatedUser? StartLastMemberSession(string userName)
    {
        if (offlineLogins.Newest(ServerAddress, userName) is not { } login)
        {
            return null;
        }

        LogOut();
        MemberId = login.MemberId;
        JoinedGroupId = login.JoinedGroupId;
        IsOfflineSession = true;
        offlineServer = login.Server;
        Session++;
        LoggedIn?.Invoke();
        return new AuthenticatedUser(login.UserName, login.DisplayName) { NeedsLogin = true };
    }

    /// <summary>Whether this session can log in with the server again by itself (it has the password); not before the member has logged in.</summary>
    internal bool CanReauthenticate => sessionUserName != null && sessionPassword != null;

    /// <summary>This device's guest member id, if the app has been used without an account here.</summary>
    internal Guid? GuestMemberId => Guid.TryParse(store.Get(SettingKeys.GuestMemberId), out var id) ? id : null;

    /// <summary>Whether a member is logged in (online or offline).</summary>
    public bool IsLoggedIn => MemberId != null;

    /// <summary>The bearer token from the last successful login, for authenticated API calls.</summary>
    public string? AccessToken { get; private set; }

    /// <summary>The logged-in member's id, from the last successful login.</summary>
    public System.Guid? MemberId { get; private set; }

    /// <summary>The group the member last joined: from the last successful login, or chosen since.</summary>
    public System.Guid? JoinedGroupId { get; internal set; }

    /// <summary>The HttpClient (with the API base address), shared with the other API services.</summary>
    internal HttpClient Http => http;

    /// <summary>
    /// Whether the Lyrious server is there: its api/ping answers "Pong". Something else answering on
    /// the address (a proxy's error page, macOS's AirPlay Receiver on ports 5000 and 7000) doesn't count.
    /// </summary>
    internal async Task<bool> IsServerUpAsync(CancellationToken cancellationToken = default)
    {
        // No network at all: no need to wait for an answer.
        if (!IsNetworkAvailable)
        {
            return false;
        }

        // A sign of life comes at once or not at all: no waiting the full request time for it.
        using var quick = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        quick.CancelAfter(PingTimeout);
        try
        {
            using var response = await http.PostAsync("api/ping", content: null, quick.Token);
            return response.IsSuccessStatusCode && (await response.Content.ReadAsStringAsync(quick.Token)).Contains("Pong");
        }
        catch (System.Exception ex) when (IsNetworkFailure(ex, cancellationToken))
        {
            return false;
        }
    }

    // How long a sign of life from the server is waited for.
    private static readonly System.TimeSpan PingTimeout = System.TimeSpan.FromSeconds(5);

    /// <summary>
    /// Whether the device has a network at all (as the device says; in a browser, where that can't be
    /// asked here, it's taken that it has). Without one the server isn't tried: the app goes on offline at once.
    /// </summary>
    public static bool IsNetworkAvailable
    {
        get
        {
            try
            {
                return System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable();
            }
            catch (System.Exception)
            {
                return true;
            }
        }
    }

    public string ServerAddress => http.BaseAddress?.ToString().TrimEnd('/') ?? "";

    /// <summary>
    /// Checks an address for a server: whether it's a web address at all ("http://" is assumed when
    /// no scheme is given), and whether a Lyrious API answers there (POST api/ping says "Pong").
    /// </summary>
    public async Task<ServerCheck> CheckServerAsync(string address, CancellationToken cancellationToken = default)
    {
        var text = address.Trim();
        if (!text.Contains("://"))
        {
            text = "http://" + text;
        }

        if (!System.Uri.TryCreate(text.TrimEnd('/') + "/", System.UriKind.Absolute, out var uri)
            || (uri.Scheme != System.Uri.UriSchemeHttp && uri.Scheme != System.Uri.UriSchemeHttps))
        {
            return new ServerCheck(null, false, L.T("That isn't a web address. Use for example https://www.lyrious.se."));
        }

        var normalized = uri.ToString().TrimEnd('/');
        using var candidate = CreateClient(uri);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(System.TimeSpan.FromSeconds(10));
            using var response = await candidate.PostAsync("api/ping", content: null, timeout.Token);
            if (!response.IsSuccessStatusCode || !(await response.Content.ReadAsStringAsync(timeout.Token)).Contains("Pong"))
            {
                return new ServerCheck(normalized, false, L.T("{0} answered {1} {2}; it doesn't look like a Lyrious server.", normalized, (int)response.StatusCode, response.ReasonPhrase));
            }
        }
        catch (System.Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new ServerCheck(normalized, false, L.T("{0} doesn't answer right now.", normalized));
        }

        return new ServerCheck(normalized, true, null);
    }

    /// <summary>
    /// Uses the server at <paramref name="address"/> (as returned by <see cref="CheckServerAsync"/>)
    /// for all calls from now on, and logs out: a login belongs to the server that gave it.
    /// </summary>
    public void UseServer(string address)
    {
        LogOut();
        http = CreateClient(new System.Uri(address.TrimEnd('/') + "/"));
    }

    /// <summary>
    /// Logs in with the server; if it can't be reached, against the member's last online login on
    /// this device (an offline session). Throws when neither is possible.
    /// </summary>
    public async Task<LoginResult> LoginAsync(string userName, string password, CancellationToken cancellationToken = default, bool saved = false)
    {
        var result = await LoginOnlineOrOfflineAsync(userName, password, saved ? "saved" : "typed", cancellationToken);
        if (result.User != null)
        {
            Session++;
            LoggedIn?.Invoke();
        }

        return result;
    }

    /// <summary>Counts successful logins (online or offline), so each new session can be told apart from the last.</summary>
    public int Session { get; private set; }

    /// <summary>Raised after every successful login, online or offline (not when logging in again in the background).</summary>
    public event System.Action? LoggedIn;

    private async Task<LoginResult> LoginOnlineOrOfflineAsync(string userName, string password, string how, CancellationToken cancellationToken)
    {
        LogOut();
        sessionHow = how;
        try
        {
            // No network: straight to the offline login, without waiting for the server.
            if (!IsNetworkAvailable)
            {
                throw new HttpRequestException("No network.");
            }

            return await LoginOnlineAsync(userName, password, cancellationToken);
        }
        catch (System.Exception ex) when (IsNetworkFailure(ex, cancellationToken))
        {
            // Any server's offline login will do: there may be no server reachable at all, or the
            // host may have been changed to one this device hasn't logged in to yet.
            if (await offlineLogins.VerifyAsync(ServerAddress, userName, password) is { } login)
            {
                sessionHow = how; // LogOut (above) put it back.
                MemberId = login.MemberId;
                JoinedGroupId = login.JoinedGroupId;
                IsOfflineSession = true;
                offlineServer = login.Server;
                sessionUserName = userName;
                sessionPassword = password;
                return LoginResult.Success(new AuthenticatedUser(login.UserName, login.DisplayName));
            }

            if (offlineLogins.Has(ServerAddress, userName))
            {
                return LoginResult.Failure(L.T("Wrong username or password."));
            }

            throw new HttpRequestException(
                L.T("The server at {0} can't be reached, and you haven't logged in on this device before, so you can't log in offline yet. Check the host (below the form) and that the server is running.", ServerAddress), ex);
        }
    }

    /// <summary>Why <see cref="ReauthenticateAsync"/> last failed, for the member; null if it didn't.</summary>
    public string? ReauthenticationProblem { get; private set; }

    /// <summary>
    /// Logs in with the server again with this session's login, e.g. when it's back after an offline
    /// login, or when the token has expired. True when it worked; false when the server refused the
    /// login (the password was changed elsewhere) or knows the username as another account (another
    /// server than the offline login's): the session stays offline then, so changes made offline
    /// can't end up in someone else's account. Throws when the server can't be reached.
    /// </summary>
    public async Task<bool> ReauthenticateAsync(CancellationToken cancellationToken = default)
    {
        ReauthenticationProblem = null;
        if (sessionUserName == null || sessionPassword == null)
        {
            return false;
        }

        // The member's joined group may have been changed offline and not synced yet: keep it.
        var joined = JoinedGroupId;
        var result = await LoginOnlineAsync(sessionUserName, sessionPassword, cancellationToken, expectedMemberId: MemberId);
        if (result.LoggedOutEverywhere)
        {
            LogOut();
            LoggedOutEverywhere?.Invoke();
            return false;
        }

        if (result.User == null)
        {
            ReauthenticationProblem = result.Error;
            return false;
        }

        JoinedGroupId = joined ?? JoinedGroupId;
        return true;
    }

    /// <param name="expectedMemberId">When logging in again for a session: the server must know the username as this same account.</param>
    private async Task<LoginResult> LoginOnlineAsync(string userName, string password, CancellationToken cancellationToken, System.Guid? expectedMemberId = null)
    {
        // A typed login starts a new session; the others say when theirs began (see LoginRequest).
        var since = sessionHow == "typed" ? null : SessionStartOf(userName);
        var request = new LoginRequest(userName, password, sessionHow, since, ClientDescription, DeviceId, SystemName, Lyrious.UILib.ReleaseNotes.AppVersion);
        // Throws when the server can't be reached (or CORS blocks the call).
        using var response = await http.PostAsJsonAsync("api/auth/login", request, ClientJsonContext.Default.LoginRequest, cancellationToken);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            // The password may have been changed elsewhere: it mustn't keep working offline.
            offlineLogins.Remove(ServerAddress, userName);
            if (response.Headers.Contains("X-Lyrious-Logged-Out"))
            {
                store.Set(SessionStartKey(userName), null);
                return new LoginResult(null, L.T("You've been logged out on this device. Log in again with your password."), LoggedOutEverywhere: true);
            }

            return LoginResult.Failure(L.T("Wrong username or password."));
        }

        // The Lyrious API answers a login with 200, 400 or 401. Anything else means it isn't there: a
        // proxy saying it's down (502-504), or something else on the port (e.g. macOS's AirPlay
        // Receiver on 5000 and 7000 answers 403). Treat that as unreachable, not as a refusal.
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound || (int)response.StatusCode >= 500)
        {
            throw new HttpRequestException(L.T("The Lyrious server isn't answering ({0} {1}).", (int)response.StatusCode, response.ReasonPhrase));
        }

        if (!response.IsSuccessStatusCode)
        {
            return LoginResult.Failure(await ReadErrorAsync(response, cancellationToken));
        }

        var body = await response.Content.ReadFromJsonAsync(ClientJsonContext.Default.LoginResponse, cancellationToken);
        if (body is not { Token.Length: > 0, Member: { } member })
        {
            return LoginResult.Failure(L.T("The server sent an unexpected response."));
        }

        if (expectedMemberId is { } expected && member.Id != expected)
        {
            return LoginResult.Failure(
                L.T("{0} has another account called {1} than the one you logged in with offline, so this session stays offline. Log out and in again to use {2}; changes made offline stay on this device.", ServerAddress, userName, ServerAddress));
        }

        AccessToken = body.Token;
        offlineServer = null;
        MemberId = member.Id;
        Email = string.IsNullOrWhiteSpace(member.Email) ? null : member.Email;
        // Only a verified number gets codes, so only that one counts as theirs here.
        PhoneNumber = member.PhoneNumberConfirmed && !string.IsNullOrWhiteSpace(member.PhoneNumber) ? member.PhoneNumber : null;
        CanElevate = body.CanElevate;
        // A login (also one made again in the background) has a member's rights: elevated no more.
        SetSiteManager(body.IsSiteManager);
        JoinedGroupId = member.JoinedGroupId;
        IsOfflineSession = false;
        sessionUserName = userName;
        sessionPassword = password;
        sessionHow = "renewed";
        if (body.SessionStart is { } start)
        {
            store.Set(SessionStartKey(userName), start.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        }

        var name = string.IsNullOrWhiteSpace(member.Name) ? userName : member.Name;
        var user = new AuthenticatedUser(member.UserName ?? userName, name);
        await offlineLogins.SaveAsync(ServerAddress, userName, password, new OfflineLogin(member.Id, user.UserName, user.DisplayName, member.JoinedGroupId));
        return LoginResult.Success(user);
    }

    /// <summary>Where this device keeps when its session for the username on this server began.</summary>
    private string SessionStartKey(string userName) => $"session-start.{ServerAddress}|{userName.Trim().ToLowerInvariant()}";

    private System.DateTime? SessionStartOf(string userName)
        => System.DateTime.TryParse(store.Get(SessionStartKey(userName)), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var start)
            ? start
            : null;

    /// <summary>The app and system, e.g. "Lyrious 0.2.21, macOS 26.2", for the server's login log.</summary>
    private static string ClientDescription
        => $"Lyrious {Lyrious.UILib.ReleaseNotes.AppVersion}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}";

    /// <summary>This device's id, the same at every login here (made the first time).</summary>
    private System.Guid DeviceId
    {
        get
        {
            if (!System.Guid.TryParse(store.Get(SettingKeys.DeviceId), out var id))
            {
                id = System.Guid.NewGuid();
                store.Set(SettingKeys.DeviceId, id.ToString());
            }

            return id;
        }
    }

    /// <summary>The device's system as its owner knows it, e.g. "macOS 26.2"; null in a browser, whose requests say what it is.</summary>
    private static string? SystemName
    {
        get
        {
            var version = System.Environment.OSVersion.Version;
            return OperatingSystem.IsBrowser() ? null
                : OperatingSystem.IsIOS() ? $"iOS {version.Major}.{version.Minor}"
                : OperatingSystem.IsMacOS() ? $"macOS {version.Major}.{version.Minor}"
                : OperatingSystem.IsAndroid() ? "Android"
                // Windows 11 still calls itself 10; its builds start at 22000.
                : OperatingSystem.IsWindows() ? (version.Build >= 22000 ? "Windows 11" : "Windows 10")
                : "Linux";
        }
    }

    /// <summary>
    /// Raised (on any thread) when the member has been logged out on all devices, or on this one: the
    /// server said so, or refused this session's login made again in the background. The app logs
    /// out and forgets the saved password.
    /// </summary>
    public event System.Action? LoggedOutEverywhere;

    /// <summary>The member was logged out on all devices, or on this one (the live connection said so): forgets this session's login.</summary>
    internal void EndSessionEverywhere()
    {
        if (sessionUserName is { } userName)
        {
            offlineLogins.Remove(ServerAddress, userName);
            store.Set(SessionStartKey(userName), null);
        }

        LogOut();
        LoggedOutEverywhere?.Invoke();
    }

    /// <summary>The member joined another group: also remembered for their next offline login.</summary>
    internal void SetJoinedGroup(System.Guid groupId)
    {
        JoinedGroupId = groupId;
        if (sessionUserName != null)
        {
            offlineLogins.SetJoinedGroup(offlineServer ?? ServerAddress, sessionUserName, groupId);
        }
    }

    /// <summary>
    /// Whether the exception means the server couldn't be reached (no answer, timeout, blocked), as
    /// opposed to an answer with an error. A cancellation the caller asked for isn't one.
    /// </summary>
    internal static bool IsNetworkFailure(System.Exception ex, CancellationToken cancellationToken = default) => ex switch
    {
        HttpRequestException { StatusCode: null } => true,
        TaskCanceledException => !cancellationToken.IsCancellationRequested,
        _ => false,
    };

    public async Task<AuthResult> RegisterAsync(Registration registration, CancellationToken cancellationToken = default)
    {
        // The API's model requires every property, so Email and PhoneNumber are sent even when null.
        var request = new RegisterRequest(registration.UserName, registration.Password, registration.DisplayName, registration.Email, registration.PhoneNumber, registration.Code, registration.Language);
        using var response = await http.PostAsJsonAsync("api/auth/register", request, ClientJsonContext.Default.RegisterRequest, cancellationToken);

        return response.IsSuccessStatusCode
            ? AuthResult.Success()
            : AuthResult.Failure(await ReadErrorAsync(response, cancellationToken));
    }

    public async Task<AuthResult> SendRegistrationSmsCodeAsync(string phoneNumber, string? language = null, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/auth/register/send-sms-code", new PhoneCodeRequest(phoneNumber.Trim(), language), ClientJsonContext.Default.PhoneCodeRequest, cancellationToken);

        return response.IsSuccessStatusCode
            ? AuthResult.Success()
            : AuthResult.Failure(await ReadErrorAsync(response, cancellationToken));
    }

    public async Task<AuthResult> SendRegistrationCodeAsync(string email, string? language = null, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/auth/register/send-code", new EmailCodeRequest(email, language), ClientJsonContext.Default.EmailCodeRequest, cancellationToken);

        return response.IsSuccessStatusCode
            ? AuthResult.Success()
            : AuthResult.Failure(await ReadErrorAsync(response, cancellationToken));
    }

    /// <summary>The logged-in member's email address, from the last online login (or changed since).</summary>
    public string? Email { get; private set; }

    /// <summary>The logged-in member's verified phone number, from the last online login (or changed since).</summary>
    public string? PhoneNumber { get; private set; }

    /// <summary>Whether the logged-in member is logged in elevated, as a site manager (admin of every band).</summary>
    public bool IsSiteManager { get; private set; }

    /// <summary>Whether the logged-in member is listed as a site manager, so may log in elevated (<see cref="ElevateAsync"/>).</summary>
    public bool CanElevate { get; private set; }

    /// <summary>Raised when <see cref="IsSiteManager"/> changes (elevating, or a login or logout ending it), on any thread.</summary>
    public event System.Action? SiteManagerChanged;

    private void SetSiteManager(bool on)
    {
        if (IsSiteManager != on)
        {
            IsSiteManager = on;
            SiteManagerChanged?.Invoke();
        }
    }

    public async Task<AuthResult> ElevateAsync(string password, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(AccessToken))
        {
            return AuthResult.Failure(IsOfflineSession ? L.T("Logging in as site manager needs a connection to the server.") : L.T("Log in first."));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/elevate")
        {
            Content = JsonContent.Create(new ElevateRequest(password), ClientJsonContext.Default.ElevateRequest),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return AuthResult.Failure(L.T("Your session has expired. Log in again."));
        }

        if (!response.IsSuccessStatusCode)
        {
            return AuthResult.Failure(await ReadErrorAsync(response, cancellationToken));
        }

        var body = await response.Content.ReadFromJsonAsync(ClientJsonContext.Default.LoginResponse, cancellationToken);
        if (body is not { Token.Length: > 0 })
        {
            return AuthResult.Failure(L.T("The server sent an unexpected response."));
        }

        // The elevated token from now on (until logging out, or a login made again in the background).
        AccessToken = body.Token;
        SetSiteManager(body.IsSiteManager);
        return AuthResult.Success();
    }

    public Task<AuthResult> SendPasswordChangeCodeAsync(bool bySms = false, CancellationToken cancellationToken = default)
        => PostAsMemberAsync(bySms ? "api/auth/change-password/send-code?by=sms" : "api/auth/change-password/send-code", null, L.T("Changing your password needs a connection to the server."), cancellationToken);

    public Task<AuthResult> SendPhoneChangeCodeAsync(string phoneNumber, CancellationToken cancellationToken = default)
        => PostAsMemberAsync(
            "api/auth/change-phone/send-code",
            JsonContent.Create(new PhoneCodeRequest(phoneNumber.Trim()), ClientJsonContext.Default.PhoneCodeRequest),
            L.T("Changing your phone number needs a connection to the server."),
            cancellationToken);

    public async Task<AuthResult> ChangePhoneAsync(string? phoneNumber, string? code, CancellationToken cancellationToken = default)
    {
        string? kept = null;
        var result = await PostAsMemberAsync(
            "api/auth/change-phone",
            JsonContent.Create(new ChangePhoneRequest(phoneNumber?.Trim(), code?.Trim()), ClientJsonContext.Default.ChangePhoneRequest),
            L.T("Changing your phone number needs a connection to the server."),
            cancellationToken,
            async response => kept = (await response.Content.ReadFromJsonAsync(ClientJsonContext.Default.PhoneCodeRequest, cancellationToken))?.PhoneNumber);
        if (result.Succeeded)
        {
            PhoneNumber = string.IsNullOrWhiteSpace(kept) ? null : kept;
        }

        return result;
    }

    public async Task<AuthResult> SendEmailChangeCodeAsync(string newEmail, CancellationToken cancellationToken = default)
        => await PostAsMemberAsync(
            "api/auth/change-email/send-code",
            JsonContent.Create(new EmailCodeRequest(newEmail), ClientJsonContext.Default.EmailCodeRequest),
            L.T("Changing your email address needs a connection to the server."),
            cancellationToken);

    public async Task<AuthResult> ChangeEmailAsync(string newEmail, string code, CancellationToken cancellationToken = default)
    {
        var result = await PostAsMemberAsync(
            "api/auth/change-email",
            JsonContent.Create(new ChangeEmailRequest(newEmail, code), ClientJsonContext.Default.ChangeEmailRequest),
            L.T("Changing your email address needs a connection to the server."),
            cancellationToken);
        if (result.Succeeded)
        {
            Email = newEmail.Trim();
        }

        return result;
    }

    /// <summary>Posts as the logged-in member (with the token); a failure says why, e.g. offline or the session expired.</summary>
    /// <param name="onSuccess">Reads the answer, when it's a success.</param>
    private async Task<AuthResult> PostAsMemberAsync(string path, HttpContent? content, string offlineMessage, CancellationToken cancellationToken, Func<HttpResponseMessage, Task>? onSuccess = null)
    {
        if (string.IsNullOrEmpty(AccessToken))
        {
            return AuthResult.Failure(IsOfflineSession ? offlineMessage : L.T("Log in first."));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return AuthResult.Failure(L.T("Your session has expired. Log in again."));
        }

        if (!response.IsSuccessStatusCode)
        {
            return AuthResult.Failure(await ReadErrorAsync(response, cancellationToken));
        }

        if (onSuccess != null)
        {
            await onSuccess(response);
        }

        return AuthResult.Success();
    }

    public async Task<AuthResult> ChangePasswordAsync(string currentPassword, string newPassword, string code, CancellationToken cancellationToken = default)
    {
        var result = await PostAsMemberAsync(
            "api/auth/change-password",
            JsonContent.Create(new ChangePasswordRequest(currentPassword, newPassword, code), ClientJsonContext.Default.ChangePasswordRequest),
            L.T("Changing your password needs a connection to the server."),
            cancellationToken);
        if (!result.Succeeded)
        {
            return result;
        }

        // The offline login follows the new password.
        if (sessionUserName != null && MemberId is { } memberId
            && await offlineLogins.VerifyAsync(ServerAddress, sessionUserName, currentPassword) is { } login)
        {
            await offlineLogins.SaveAsync(ServerAddress, sessionUserName, newPassword, login with { MemberId = memberId, JoinedGroupId = JoinedGroupId });
        }

        sessionPassword = newPassword;
        return AuthResult.Success();
    }

    /// <summary>
    /// Forgets the token and member. Tokens are stateless, so there is nothing to cancel on the
    /// server; the token simply isn't sent any more.
    /// </summary>
    public void LogOut()
    {
        AccessToken = null;
        MemberId = null;
        Email = null;
        PhoneNumber = null;
        CanElevate = false;
        SetSiteManager(false);
        JoinedGroupId = null;
        IsOfflineSession = false;
        IsGuest = false;
        offlineServer = null;
        sessionUserName = null;
        sessionPassword = null;
        sessionHow = "typed";
    }

    public async Task<AuthResult> RequestPasswordResetAsync(string userNameOrEmail, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/auth/forgot-password", new ForgotPasswordRequest(userNameOrEmail), ClientJsonContext.Default.ForgotPasswordRequest, cancellationToken);

        return response.IsSuccessStatusCode
            ? AuthResult.Success()
            : AuthResult.Failure(await ReadErrorAsync(response, cancellationToken));
    }

    public async Task<AuthResult> ResetPasswordAsync(string userNameOrEmail, string code, string newPassword, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/auth/reset-password", new ResetPasswordRequest(userNameOrEmail, code, newPassword), ClientJsonContext.Default.ResetPasswordRequest, cancellationToken);

        return response.IsSuccessStatusCode
            ? AuthResult.Success()
            : AuthResult.Failure(await ReadErrorAsync(response, cancellationToken));
    }

    /// <summary>
    /// Turns an error response into one readable message. The API answers with either a list of
    /// Identity errors ([{ "code", "description" }]), an ASP.NET validation problem
    /// ({ "errors": { field: [messages] } }) or plain text.
    /// </summary>
    internal static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        var messages = new List<string>();
        try
        {
            using var json = JsonDocument.Parse(text);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                messages.AddRange(root.EnumerateArray()
                    .Select(error => error.TryGetProperty("description", out var description) ? description.GetString() : null)
                    .OfType<string>());
            }
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                messages.AddRange(errors.EnumerateObject()
                    .SelectMany(field => field.Value.ValueKind == JsonValueKind.Array ? field.Value.EnumerateArray() : Enumerable.Empty<JsonElement>())
                    .Select(message => message.GetString())
                    .OfType<string>());
            }
            else if (root.ValueKind == JsonValueKind.String)
            {
                messages.Add(root.GetString() ?? "");
            }
        }
        catch (JsonException)
        {
            messages.Add(text);
        }

        var message = string.Join(" ", messages.Where(m => !string.IsNullOrWhiteSpace(m)));
        return message.Length > 0 ? message : L.T("The server answered {0} {1}.", (int)response.StatusCode, response.ReasonPhrase);
    }
}
