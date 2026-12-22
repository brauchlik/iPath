using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using iPath.Api.Accounts;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.SignIn;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace iPath.Api.Security;

public static class RateLimits
{
    // The account endpoints that strangers can call: per client address and endpoint (the route, not the raw path, so
    // another spelling of the path shares the budget).
    public const string Account = "account";

    // R31: "forgot password" mails an address on a stranger's request: its own budget per client address, stricter than the account endpoints.
    public const string PasswordForgot = "password-forgot";

    // EMAIL3: asking for a new address mails a link to any address the caller names: its own budget per signed-in caller, apart from the per-address one.
    public const string OwnEmail = "own-email";

    // Adding a community member by email tells whether an address has an account (decision Q1): per signed-in caller.
    public const string MemberLookup = "member-lookup";
    public const string MemberSearch = "member-search";

    // The anonymous community entry page: generous, per client address.
    public const string EntryPage = "entry-page";
    public const string SystemStatus = "system-status";

    // CT1: news and page reads, per signed-in user (a higher budget), else per address; not the entry-page bucket of the sign-in pages.
    public const string Content = "content";

    // K1c: the ICD-O value-set reads (a picker searches as the user types): per signed-in user, a generous budget.
    public const string ValueSets = "value-sets";

    // The test mail and send-now (E1): each opens a connection to the SMTP server or drops retry waits; per signed-in admin and route.
    public const string MailAdmin = "mail-admin";

    // Image uploads (CE1 fix round): per signed-in caller.
    public const string Upload = "upload";

    // UPLINK1: making an upload link, and the two small reads a converter makes (the link's identity, the limits): their own bucket, per upload link (per signed-in user when
    // there is none), so a converter that polls them cannot use up the creator's upload budget. Same numbers as the upload bucket.
    public const string UploadLinkReads = "upload-link-reads";

    // UPRES1: the resumable upload's calls (start, a chunk, which chunks, complete, abort): a bucket of their own, per signed-in user (the link's creator for a link request), generous: a 4 GB file in
    // 8 MiB chunks is 512 calls.
    public const string UploadChunks = "upload-chunks";

    // Stored files, slide descriptors and slide tiles: per signed-in caller, sized for the bursts of a viewer (V1a).
    public const string Files = "files";

    // The phone's sync (MOB3): per signed-in caller; a first sync is many pages.
    public const string Sync = "sync";

    // In-app messages (N1a): per signed-in sender.
    public const string Message = "message";

    // Opening the live notification stream (N1b fix round, S4): per signed-in user.
    public const string NotificationStream = "notification-stream";

    // Feedback (FB1): per signed-in user.
    public const string Feedback = "feedback";

    // The case room (CR1): starting a room per signed-in user; joining by an invitation per address; opening a room stream per user or address.
    public const string RoomCreate = "room-create";
    public const string RoomJoin = "room-join";
    public const string RoomStream = "room-stream";

    // Every other room route (reads, leave, presenter, switch, invite, close) per user or address, and the presenter's syncs (the store's bucket is the real limit).
    public const string RoomMember = "room-member";
    public const string RoomSync = "room-sync";

    // AUDIO1: signalling messages between the audio members of a room (offers, answers and many candidates): per user or address.
    public const string RoomSignal = "room-signal";

    // AI1a: the case assist call (it may reach a paid or shared model): per signed-in user, a few a minute.
    public const string CaseAssist = "case-assist";

    // MOB1: the app's pairing call (anonymous: per client address) and a signed-in user creating pairing codes.
    public const string PairingRedeem = "pairing-redeem";
    public const string PairingCreate = "pairing-create";

    // PUSH1: a phone registers or clears its push token: per device (the token's own device), else per account.
    public const string PushToken = "push-token";
}

public static class ExternalClaims
{
    // Google's "the address is verified" flag; without it, an external sign-in never finds or creates an account.
    public const string EmailVerified = "email_verified";
}

// The cookie mechanics: who is signed in (cookie), how a session ends (security stamp revalidation), who may call at
// all (fallback policy: everything needs a login unless an endpoint allows anonymous), and how fast the anonymous
// account endpoints may be called. The business decisions behind a sign-in, and every role or community check, are the
// handlers'.
public static class AuthenticationSetup
{
    public const string CookieName = "__Host-iPath";
    public const string ExternalCookieName = "__Host-iPath.External";
    public const string GoogleCallbackPath = "/api/account/google/signin";
    public const string OidcCallbackPath = "/api/account/oidc/signin";

    // What the provider list endpoint calls the generic OpenIdConnect sign-in when no display name is configured.
    public const string OidcDefaultDisplayName = SystemSettings.OidcDefaultDisplayName;
    public static readonly TimeSpan DefaultStampValidationInterval = TimeSpan.FromMinutes(2);

    public static WebApplicationBuilder AddIPathAuthentication(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;

        services.AddSingleton<ICurrentUser, HttpCurrentUser>();

        // GOOGLE1: registered before AddAuthentication, which would add the plain provider.
        services.AddSingleton<ISignInConfiguration, ConfigurationSignIn>();
        services.AddSingleton<SignInProviderCatalog>();
        services.AddSingleton<IAuthenticationSchemeProvider, DynamicAuthenticationSchemeProvider>();
        services.AddSingleton<ISignInProviderCheck, SignInProviderCheck>();
        services.AddHttpClient(SignInProviderCheck.ClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) });
        new IdentityBuilder(typeof(User), typeof(IdentityRole<Guid>), services).AddSignInManager<IPathSignInManager>();

        // MOB1, TOKEN1, UPLINK1: the default scheme picks the cookie or, for a bearer request without a cookie, the device token, the API token or the upload link (BearerRequest.KindOf). Signing
        // in and out stay with the cookie.
        var authentication = services.AddAuthentication(o =>
        {
            o.DefaultScheme = DeviceSecurity.PolicyScheme;
            o.DefaultSignInScheme = IdentityConstants.ApplicationScheme;
            o.DefaultSignOutScheme = IdentityConstants.ApplicationScheme;
        });
        authentication.AddPolicyScheme(DeviceSecurity.PolicyScheme, null, o =>
            o.ForwardDefaultSelector = context => BearerRequest.KindOf(context.Request) switch
            {
                BearerKind.Device => DeviceSecurity.DeviceScheme,
                BearerKind.ApiToken => DeviceSecurity.ApiTokenScheme,
                BearerKind.UploadLink => DeviceSecurity.UploadLinkScheme,
                _ => IdentityConstants.ApplicationScheme,
            });
        authentication.AddScheme<AuthenticationSchemeOptions, DeviceAuthenticationHandler>(DeviceSecurity.DeviceScheme, null);
        authentication.AddScheme<AuthenticationSchemeOptions, ApiTokenAuthenticationHandler>(DeviceSecurity.ApiTokenScheme, null);
        authentication.AddScheme<AuthenticationSchemeOptions, UploadLinkAuthenticationHandler>(DeviceSecurity.UploadLinkScheme, null);
        authentication.AddIdentityCookies();
        services.ConfigureApplicationCookie(o =>
        {
            o.Cookie.Name = CookieName;
            o.Cookie.HttpOnly = true;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.ExpireTimeSpan = TimeSpan.FromDays(14);
            o.SlidingExpiration = true;

            // There is no server-side login page: an API caller gets the status code, never a redirect.
            o.Events.OnRedirectToLogin = context => SetStatus(context.Response, StatusCodes.Status401Unauthorized);
            o.Events.OnRedirectToAccessDenied = context => SetStatus(context.Response, StatusCodes.Status403Forbidden);

            // ADMIN2FA1: every sign-in gets a random session id in the ticket's properties (kept by every refresh), which the verified-code mark
            // is bound to. It is in the encrypted cookie only; a client cannot choose it. The sign-in time and external provider let a passwordless
            // account re-authenticate for two-factor changes through a recent external sign-in.
            o.Events.OnSigningIn = context =>
            {
                context.Properties.Items.TryAdd(SessionKeys.Id, Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)));
                var time = context.HttpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
                context.Properties.Items.TryAdd(SessionKeys.SignedInAt, time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
                if (context.Principal?.FindFirstValue(ClaimTypes.AuthenticationMethod) is { Length: > 0 } method)
                {
                    context.Properties.Items.TryAdd(SessionKeys.SignInMethod, method);
                }

                return Task.CompletedTask;
            };
        });
        services.ConfigureExternalCookie(o =>
        {
            o.Cookie.Name = ExternalCookieName;
            o.Cookie.HttpOnly = true;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Lax;
        });

        var interval = configuration.GetValue("Authentication:SecurityStampValidationInterval", DefaultStampValidationInterval);
        if (interval < TimeSpan.FromMinutes(1) || interval > TimeSpan.FromMinutes(5))
        {
            throw new InvalidOperationException("'Authentication:SecurityStampValidationInterval' must be between 1 and 5 minutes.");
        }

        services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = interval);

        // GOOGLE1: both handlers are registered always; whether a provider is offered, and with which client id, secret and authority, is decided by the
        // SignInProviderCatalog from the system settings (else the Authentication:* configuration) on every request. A provider that is not active has no scheme
        // (DynamicAuthenticationSchemeProvider): its endpoints answer 404 and the sign-in page does not list it.
        authentication.AddGoogle(_ => { });
        authentication.AddOpenIdConnect(LoginProviders.Oidc, SystemSettings.OidcDefaultDisplayName, _ => { });
        SignInProviderOptions.Configure(services);

        // The configuration source of the OpenID Connect provider, as before: an http:// authority needs the development flag. Checked at startup, because the
        // handler's own check would fail on every request (the options are built per request), taking the whole site down. An authority saved in the
        // admin area is checked when it is saved.
        var oidc = configuration.GetSection("Authentication:Oidc");
        if (!string.IsNullOrEmpty(oidc["Authority"]) && !string.IsNullOrEmpty(oidc["ClientId"]) && !string.IsNullOrEmpty(oidc["ClientSecret"])
            && oidc.GetValue("RequireHttpsMetadata", true) && !oidc["Authority"]!.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "'Authentication:Oidc:Authority' must be an https:// address, unless 'Authentication:Oidc:RequireHttpsMetadata' is false (a local test provider).");
        }

        // Endpoints only require a login; roles and community scope are decided by the handlers' authorizer, which
        // reads them from the database on every request, not from the cookie.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        var limits = configuration.GetSection("RateLimiting:Account");
        var permitLimit = limits.GetValue("PermitLimit", 10);
        var window = limits.GetValue("Window", TimeSpan.FromMinutes(1));
        var passwordForgot = configuration.GetSection("RateLimiting:PasswordForgot");
        var passwordForgotLimit = passwordForgot.GetValue("PermitLimit", 5);
        var passwordForgotWindow = passwordForgot.GetValue("Window", TimeSpan.FromMinutes(10));
        var ownEmail = configuration.GetSection("RateLimiting:OwnEmail");
        var ownEmailLimit = ownEmail.GetValue("PermitLimit", 5);
        var ownEmailWindow = ownEmail.GetValue("Window", TimeSpan.FromHours(1));
        var memberLookup = configuration.GetSection("RateLimiting:MemberLookup");
        var memberLookupLimit = memberLookup.GetValue("PermitLimit", 30);
        var memberLookupWindow = memberLookup.GetValue("Window", TimeSpan.FromMinutes(1));
        var memberSearch = configuration.GetSection("RateLimiting:MemberSearch");
        var memberSearchLimit = memberSearch.GetValue("PermitLimit", 30);
        var memberSearchWindow = memberSearch.GetValue("Window", TimeSpan.FromMinutes(1));
        var entryPage = configuration.GetSection("RateLimiting:EntryPage");
        var entryPageLimit = entryPage.GetValue("PermitLimit", 120);
        var entryPageWindow = entryPage.GetValue("Window", TimeSpan.FromMinutes(1));
        var systemStatus = configuration.GetSection("RateLimiting:SystemStatus");
        var systemStatusLimit = systemStatus.GetValue("PermitLimit", 120);
        var systemStatusWindow = systemStatus.GetValue("Window", TimeSpan.FromMinutes(1));
        var content = configuration.GetSection("RateLimiting:Content");
        var contentLimit = content.GetValue("PermitLimit", 120);
        var contentSignedInLimit = content.GetValue("SignedInPermitLimit", 600);
        var contentWindow = content.GetValue("Window", TimeSpan.FromMinutes(1));
        var valueSets = configuration.GetSection("RateLimiting:ValueSets");
        var valueSetsLimit = valueSets.GetValue("PermitLimit", 600);
        var valueSetsWindow = valueSets.GetValue("Window", TimeSpan.FromMinutes(1));
        var mailAdmin = configuration.GetSection("RateLimiting:MailAdmin");
        var mailAdminLimit = mailAdmin.GetValue("PermitLimit", 1);
        var mailAdminWindow = mailAdmin.GetValue("Window", TimeSpan.FromSeconds(10));
        var upload = configuration.GetSection("RateLimiting:Upload");
        var uploadLimit = upload.GetValue("PermitLimit", 120);
        var uploadWindow = upload.GetValue("Window", TimeSpan.FromMinutes(1));
        var files = configuration.GetSection("RateLimiting:Files");
        var filesLimit = files.GetValue("PermitLimit", 6000);
        var filesWindow = files.GetValue("Window", TimeSpan.FromMinutes(1));
        var sync = configuration.GetSection("RateLimiting:Sync");
        var syncLimit = sync.GetValue("PermitLimit", 120);
        var syncWindow = sync.GetValue("Window", TimeSpan.FromMinutes(1));
        var message = configuration.GetSection("RateLimiting:Message");
        var messageLimit = message.GetValue("PermitLimit", 20);
        var messageWindow = message.GetValue("Window", TimeSpan.FromMinutes(10));
        var stream = configuration.GetSection("RateLimiting:NotificationStream");
        var streamLimit = stream.GetValue("PermitLimit", 10);
        var streamWindow = stream.GetValue("Window", TimeSpan.FromMinutes(1));
        var feedback = configuration.GetSection("RateLimiting:Feedback");
        var feedbackLimit = feedback.GetValue("PermitLimit", 10);
        var feedbackWindow = feedback.GetValue("Window", TimeSpan.FromMinutes(10));
        var caseAssist = configuration.GetSection("RateLimiting:CaseAssist");
        var caseAssistLimit = caseAssist.GetValue("PermitLimit", 6);
        var caseAssistWindow = caseAssist.GetValue("Window", TimeSpan.FromMinutes(1));
        var pairingRedeem = configuration.GetSection("RateLimiting:PairingRedeem");
        var pairingRedeemLimit = pairingRedeem.GetValue("PermitLimit", 10);
        var pairingRedeemWindow = pairingRedeem.GetValue("Window", TimeSpan.FromMinutes(1));
        var pairingCreate = configuration.GetSection("RateLimiting:PairingCreate");
        var pairingCreateLimit = pairingCreate.GetValue("PermitLimit", 10);
        var pairingCreateWindow = pairingCreate.GetValue("Window", TimeSpan.FromMinutes(10));
        var pushToken = configuration.GetSection("RateLimiting:PushToken");
        var pushTokenLimit = pushToken.GetValue("PermitLimit", 10);
        var pushTokenWindow = pushToken.GetValue("Window", TimeSpan.FromMinutes(1));
        services.AddRateLimiter(o =>
        {
            o.AddPolicy(RateLimits.PushToken, context => RateLimitPartition.GetFixedWindowLimiter(
                $"push-token:{context.User.FindFirstValue(DeviceClaims.DeviceId) ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}"}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = pushTokenLimit, Window = pushTokenWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.PairingRedeem, context => RateLimitPartition.GetFixedWindowLimiter(
                $"pairing-redeem:{SignInAddress.Key(context.Connection.RemoteIpAddress)}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = pairingRedeemLimit, Window = pairingRedeemWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.PairingCreate, context => RateLimitPartition.GetFixedWindowLimiter(
                $"pairing-create:{context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}"}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = pairingCreateLimit, Window = pairingCreateWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.RoomMember, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = configuration.GetValue("RateLimiting:RoomMember:PermitLimit", 240), Window = configuration.GetValue("RateLimiting:RoomMember:Window", TimeSpan.FromMinutes(1)), QueueLimit = 0 }));
            o.AddPolicy(RateLimits.RoomSync, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = configuration.GetValue("RateLimiting:RoomSync:PermitLimit", 1200), Window = configuration.GetValue("RateLimiting:RoomSync:Window", TimeSpan.FromMinutes(1)), QueueLimit = 0 }));
            o.AddPolicy(RateLimits.RoomSignal, context => RateLimitPartition.GetFixedWindowLimiter(
                $"room-signal:{context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}"}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = configuration.GetValue("RateLimiting:RoomSignal:PermitLimit", 1200), Window = configuration.GetValue("RateLimiting:RoomSignal:Window", TimeSpan.FromMinutes(1)), QueueLimit = 0 }));
            o.AddPolicy(RateLimits.RoomCreate, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = configuration.GetValue("RateLimiting:RoomCreate:PermitLimit", 10), Window = configuration.GetValue("RateLimiting:RoomCreate:Window", TimeSpan.FromMinutes(10)), QueueLimit = 0 }));
            o.AddPolicy(RateLimits.RoomJoin, context => RateLimitPartition.GetFixedWindowLimiter(
                $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = configuration.GetValue("RateLimiting:RoomJoin:PermitLimit", 30), Window = configuration.GetValue("RateLimiting:RoomJoin:Window", TimeSpan.FromMinutes(1)), QueueLimit = 0 }));
            o.AddPolicy(RateLimits.RoomStream, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = configuration.GetValue("RateLimiting:RoomStream:PermitLimit", 20), Window = configuration.GetValue("RateLimiting:RoomStream:Window", TimeSpan.FromMinutes(1)), QueueLimit = 0 }));
            o.AddPolicy(RateLimits.Feedback, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = feedbackLimit, Window = feedbackWindow, QueueLimit = 0 }));
            // A paired device has its own budget, so a phone that keeps reconnecting cannot use up the browser's.
            o.AddPolicy(RateLimits.NotificationStream, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(DeviceClaims.DeviceId) ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = streamLimit, Window = streamWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.CaseAssist, context => RateLimitPartition.GetFixedWindowLimiter(
                $"case-assist:{context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}"}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = caseAssistLimit, Window = caseAssistWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.Message, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = messageLimit, Window = messageWindow, QueueLimit = 0 }));
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(RateLimits.Upload, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = uploadLimit, Window = uploadWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.UploadChunks, context => RateLimitPartition.GetFixedWindowLimiter(
                $"upload-chunks:{context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}"}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = configuration.GetValue("RateLimiting:UploadChunks:PermitLimit", 1200), Window = configuration.GetValue("RateLimiting:UploadChunks:Window", TimeSpan.FromMinutes(1)), QueueLimit = 0 }));
            o.AddPolicy(RateLimits.UploadLinkReads, context => RateLimitPartition.GetFixedWindowLimiter(
                $"link-reads:{context.User.FindFirstValue(UploadLinkClaims.LinkId) ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}"}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = uploadLimit, Window = uploadWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.Files, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = filesLimit, Window = filesWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.Sync, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = syncLimit, Window = syncWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.MemberLookup, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = memberLookupLimit, Window = memberLookupWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.MemberSearch, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = memberSearchLimit, Window = memberSearchWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.EntryPage, context => RateLimitPartition.GetFixedWindowLimiter(
                $"{context.Connection.RemoteIpAddress}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = entryPageLimit, Window = entryPageWindow, QueueLimit = 0 }));
            // The band poll of every open tab: its own partition (the signed-in user, else the address), so a hospital's shared address cannot
            // starve the sign-in pages' reads that share the entry-page limit.
            o.AddPolicy(RateLimits.SystemStatus, context => RateLimitPartition.GetFixedWindowLimiter(
                $"status:{context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}"}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = systemStatusLimit, Window = systemStatusWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.Content, context =>
            {
                var user = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
                return RateLimitPartition.GetFixedWindowLimiter(
                    $"content:{user ?? $"{context.Connection.RemoteIpAddress}"}",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = user is null ? contentLimit : contentSignedInLimit, Window = contentWindow, QueueLimit = 0 });
            });
            o.AddPolicy(RateLimits.ValueSets, context => RateLimitPartition.GetFixedWindowLimiter(
                $"value-sets:{context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}"}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = valueSetsLimit, Window = valueSetsWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.MailAdmin, context => RateLimitPartition.GetFixedWindowLimiter(
                $"{context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}"}|{(context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = mailAdminLimit, Window = mailAdminWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.PasswordForgot, context => RateLimitPartition.GetFixedWindowLimiter(
                $"password-forgot:{SignInAddress.Key(context.Connection.RemoteIpAddress)}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = passwordForgotLimit, Window = passwordForgotWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.OwnEmail, context => RateLimitPartition.GetFixedWindowLimiter(
                $"own-email:{context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{context.Connection.RemoteIpAddress}"}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = ownEmailLimit, Window = ownEmailWindow, QueueLimit = 0 }));
            o.AddPolicy(RateLimits.Account, context => RateLimitPartition.GetFixedWindowLimiter(
                $"{SignInAddress.Key(context.Connection.RemoteIpAddress)}|{(context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = window, QueueLimit = 0 }));
        });

        return builder;
    }

    public static void ConfigureGoogle(GoogleOptions options, string clientId, string clientSecret)
    {
        options.ClientId = clientId;
        options.ClientSecret = clientSecret;
        options.SignInScheme = IdentityConstants.ExternalScheme;
        options.CallbackPath = GoogleCallbackPath;
        options.ClaimActions.MapJsonKey(ExternalClaims.EmailVerified, "email_verified");
        options.Events.OnRemoteFailure = RemoteFailure;
    }

    // The person cancelled at the provider, or the round trip is broken (a tampered state, a lost correlation cookie):
    // back to the sign-in page, like any refused external sign-in, instead of the host's 500.
    private static Task RemoteFailure(RemoteFailureContext context)
    {
        context.Response.Redirect($"{ExternalLoginEndpoints.LoginPage}?error={Uri.EscapeDataString(AccountErrors.ExternalLoginMissing.Code)}");
        context.HandleResponse();
        return Task.CompletedTask;
    }

    // The inbound claim mapping is left on, so the id_token arrives with the same claim types Google's handler gives
    // (sub as the name identifier, email and the names as the standard types, email_verified unmapped and therefore
    // with its own name, as ExternalClaims.EmailVerified). The user info endpoint only replaces the values, not the
    // claim types.
    public static void ConfigureOidc(OpenIdConnectOptions options, string authority, string clientId, string clientSecret, bool requireHttpsMetadata)
    {
        options.Authority = authority;
        options.ClientId = clientId;
        options.ClientSecret = clientSecret;
        options.RequireHttpsMetadata = requireHttpsMetadata;
        options.SignInScheme = IdentityConstants.ExternalScheme;
        options.CallbackPath = OidcCallbackPath;
        options.ResponseType = OpenIdConnectResponseType.Code;
        options.UsePkce = true;
        options.Scope.Clear();
        options.Scope.Add("openid");
        options.Scope.Add("profile");
        options.Scope.Add("email");
        options.SaveTokens = false;
        options.GetClaimsFromUserInfoEndpoint = true;
        options.MapInboundClaims = true;
        options.Events.OnRemoteFailure = RemoteFailure;
    }

    private static Task SetStatus(HttpResponse response, int statusCode)
    {
        response.StatusCode = statusCode;
        return Task.CompletedTask;
    }
}
