using System.Text.Json.Serialization;
using iPath.Api.Accounts;
using iPath.Api.Admin;
using iPath.Api.Cases;
using iPath.Api.Communities;
using iPath.Api.Content;
using iPath.Api.Devices;
using iPath.Api.Groups;
using iPath.Api.Http;
using iPath.Api.Memberships;
using iPath.Api.LegacyImport;
using iPath.Api.Mail;
using iPath.Api.Push;
using iPath.Api.SignIn;
using iPath.Api.Notifications;
using iPath.Api.TaskAssignments;
using iPath.Api.Rooms;
using iPath.Api.UserFeedback;
using iPath.Api.ValueSets;
using iPath.Api.Questionnaires;
using iPath.Api.Observability;
using iPath.Api.Security;
using iPath.Infrastructure;
using iPath.Infrastructure.ErrorLog;
using JasperFx;
using JasperFx.CodeGeneration;
using Serilog;
using Serilog.Events;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Wolverine;

iPath.Api.Admin.StdoutGuard.RedirectIfRequested(args);

var builder = WebApplication.CreateBuilder(args);

// preserveStaticLogger: each host keeps its own logger; several hosts in one process (tests) must not share one.
// The overrides are pinned in code, after the configuration, so no configuration can lower them: at Debug the
// EF Core key repository logs every Data Protection key in full, the hosting log writes whole URLs, including
// the one-time code of an OAuth callback, and below Information the OpenID Connect and OAuth handlers log the
// callback's message (code and state) and the claims of the person signing in.
builder.Services.AddSerilog(
    (services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .MinimumLevel.Override("Microsoft.AspNetCore.DataProtection", LogEventLevel.Information)
    .MinimumLevel.Override("Microsoft.AspNetCore.Hosting.Diagnostics", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.AspNetCore.Authentication.OpenIdConnect", LogEventLevel.Information)
    .MinimumLevel.Override("Microsoft.AspNetCore.Authentication.OAuth", LogEventLevel.Information)
    .MinimumLevel.Override("Microsoft.AspNetCore.Authentication.Google", LogEventLevel.Information)
    .Enrich.FromLogContext()
    .Enrich.With<MessagePayloadRedactor>()
    .WriteToErrorLogIfRegistered(services),
    preserveStaticLogger: true);

PasswordRuleFloor.Enforce(builder.Environment, builder.Configuration);
builder.Services.AddInfrastructure(builder.Configuration);

// ERRLOG1: the error log table is written by the web host only; a command (import, create-admin, seed, ...) has no sink. Added after the
// infrastructure, so its writer starts after the migrator has made the table.
if (ErrorLogHost.IsWebHost(args))
{
    builder.Services.AddErrorLog(builder.Configuration);
    builder.Services.AddSingleton<ErrorLogSink>();
}

builder.AddIPathHosting();
builder.AddIPathAuthentication();
builder.Services.AddDeviceCors();
builder.Services.AddIPathResponseCompression();

builder.Services.CritterStackDefaults(x =>
{
    x.Development.GeneratedCodeMode = TypeLoadMode.Dynamic;
    x.Production.GeneratedCodeMode = TypeLoadMode.Static;
});
builder.Host.UseWolverine(opts =>
{
    opts.ApplicationAssembly = typeof(Program).Assembly;
    opts.ConfigureIPath();
});

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks();
builder.Services.AddSingleton(NotificationStreamSettings.FromConfiguration(builder.Configuration));
builder.Services.AddScoped<RoomCallers>();
builder.AddOptionalOpenTelemetry();

var app = builder.Build();

PasswordRuleFloor.WarnIfRelaxed(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PasswordRuleFloor)), app.Configuration);

app.Services.GetRequiredService<iPath.Application.UploadLinks.UploadLinkSettings>().WarnIfCapped(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("iPath.Uploads"));

OpenTelemetrySetup.WarnIfNoEndpoint(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("iPath.Api.Observability.OpenTelemetry"), app.Configuration);

app.UseIPathHosting();
app.UseIPathSecurityHeaders();
app.UseIPathStaticFiles();

// Request logging wraps the exception handler, so it logs the status code the client actually receives.
// The origin check and the rate limiter refuse before any password is checked (that happens in the handlers). The
// rate limiter runs after the cookie is read, so a limit can be kept per signed-in caller (member lookup). The terms gate
// comes after authorization, so a caller who is not signed in still gets 401.
app.UseSerilogRequestLogging(o => o.Logger = app.Services.GetRequiredService<Serilog.ILogger>());
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseIPathResponseCompression();
app.UseCors(DeviceSecurity.CorsPolicy);
app.UseMiddleware<OriginCheckMiddleware>();
app.UseMiddleware<BearerScopeMiddleware>();
app.UseAuthentication();
app.UseMiddleware<DevicePrincipalGuardMiddleware>();
app.UseMiddleware<UploadLinkGuardMiddleware>();
app.UseMiddleware<ApiTokenScopeGuardMiddleware>();
app.UseRateLimiter();
app.UseAuthorization();
app.UseMiddleware<ReadOnlyMiddleware>();
app.UseMiddleware<TermsGateMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = HealthResponse.WriteAsync }).AllowAnonymous();

var api = app.MapGroup("/api");
api.MapCommunityEndpoints();
api.MapGroupEndpoints();
api.MapMembershipEndpoints();
api.MapPersonEndpoints();
api.MapCaseEndpoints();
api.MapUploadLinkEndpoints();
api.MapUploadSessionEndpoints();
api.MapAccountEndpoints();
api.MapTwoFactorEndpoints();
api.MapDeviceEndpoints();
api.MapExternalLoginEndpoints();
api.MapMailEndpoints();
api.MapErrorLogEndpoints();
api.MapSignInProviderEndpoints();
api.MapPushSettingsEndpoints();
api.MapStorageEndpoints();
api.MapEmailImportEndpoints();
api.MapAdminEndpoints();
api.MapApiTokenEndpoints();
// The developer tools (legacy import) are for a developer's own machine: not mapped in Production unless asked for.
if (!app.Environment.IsProduction() || app.Configuration.GetValue<bool>("Hosting:EnableDevTools"))
{
    api.MapLegacyImportEndpoints();
}

api.MapQuestionnaireEndpoints();
api.MapNotificationEndpoints();
api.MapTaskEndpoints();
api.MapRoomEndpoints();
api.MapFeedbackEndpoints();
api.MapContentEndpoints();
api.MapValueSetEndpoints();
app.MapIPathSpaFallback();

// import-legacy-content sets Environment.ExitCode to 2 for "finished, but a group failed"; JasperFx alone returns 0 or 1.
var exitCode = await app.RunJasperFxCommands(args);
return exitCode != 0 && Environment.ExitCode > exitCode ? Environment.ExitCode : exitCode;

public partial class Program;
