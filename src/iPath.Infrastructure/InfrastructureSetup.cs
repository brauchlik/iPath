using iPath.Application.Abstractions;
using iPath.Application.Admin;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Communities;
using iPath.Application.Devices;
using iPath.Application.CaseAssist;
using iPath.Application.EmailImport;
using iPath.Infrastructure.EmailImport;
using iPath.Infrastructure.ApiTokens;
using iPath.Infrastructure.UploadLinks;
using iPath.Infrastructure.UploadSessions;
using iPath.Application.UploadSessions;
using iPath.Infrastructure.CaseAssist;
using iPath.Infrastructure.Devices;
using iPath.Application.Files;
using iPath.Application.LegacyImport;
using iPath.Application.Mail;
using iPath.Application.Push;
using iPath.Application.Questionnaires;
using iPath.Infrastructure.Push;
using iPath.Domain.LegacyImport;
using iPath.Domain.Mail;
using iPath.Infrastructure.Accounts;
using iPath.Infrastructure.Development;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.Files.Drive;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.TaskAssignments;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Mail;
using iPath.Infrastructure.Messaging;
using iPath.Infrastructure.Notifications;
using iPath.Infrastructure.Rooms;
using iPath.Application.Rooms;
using iPath.Application.TaskAssignments;
using iPath.Application.Notifications;
using iPath.Application.ValueSets;
using iPath.Infrastructure.ValueSets;
using iPath.Infrastructure.Persistence;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.Persistence;

namespace iPath.Infrastructure;

public static class InfrastructureSetup
{
    // Service registrations only; all settings are read here, one section per concern ("Database", "Mail", "Jobs:*",
    // "App", "Profile", "Files"). ICurrentUser is the host's: only it knows who is signed in.
    // The order of the hosted services matters: they start in registration order, so the journal mode and the schema
    // are in place before the job workers read their tables.
    // Absent, empty or 0: unlimited.
    private static long OptionalBytes(IConfiguration configuration, string key) =>
        long.TryParse(configuration[key], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bytes) ? bytes : 0;

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var database = DatabaseSettings.FromConfiguration(configuration);
        var mail = MailSettings.FromConfiguration(configuration);

        services.AddSingleton(database);
        services.AddSingleton(MobileConfiguration.FromConfiguration(configuration));
        services.AddSingleton(BuildConfiguration.FromConfiguration(configuration));
        services.AddSingleton<PairingCodes>();
        services.AddScoped<DeviceAuthenticator>();
        services.AddSingleton(ApiTokenThrottleSettings.FromConfiguration(configuration));
        services.AddSingleton<ApiTokenFailureThrottle>();
        services.AddSingleton<ApiTokenAuditWriter>();
        services.AddSingleton<ApiTokenUsedGate>();
        services.AddScoped<ApiTokenAuthenticator>();
        services.AddSingleton(UploadLinkConfiguration.FromConfiguration(configuration));
        services.AddSingleton<UploadLinkFailureThrottle>();
        services.AddScoped<UploadLinkAuthenticator>();
        services.AddSingleton<ApiTokenUsageCounter>();
        services.AddSingleton<ApiTokenUsageFlush>();
        services.AddHostedService<ApiTokenUsageHost>();
        if (database.Provider == DatabaseProvider.Sqlite)
        {
            services.AddHostedService<SqliteJournalMode>();
        }

        if (database.MigrateOnStartup)
        {
            services.AddHostedService<DatabaseMigrator>();
        }

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IOperationClock, OperationClock>();
        services.AddSingleton<JobWakeUp>();
        services.AddSingleton<NotificationBroadcaster>();
        services.AddSingleton<LiveEventDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<LiveEventDispatcher>());

        // PUSH1: optional push with the app closed. Off until an admin switches it on; the sender is the one place that calls Google (two fixed addresses, no redirect, 5 s).
        services.AddSingleton<IPushConfiguration, PushConfiguration>();
        services.AddSingleton<IPushKeyProtector, DataProtectionPushKeyProtector>();
        services.AddSingleton<PushCatalog>();
        services.AddSingleton<IPushStatus>(sp => sp.GetRequiredService<PushCatalog>());
        services.AddSingleton<IPushSender, FcmPushSender>();
        services.AddHttpClient(FcmPushSender.ClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(5);
                client.MaxResponseContentBufferSize = 64 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        services.AddSingleton<PushDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<PushDispatcher>());
        services.AddSingleton(RoomSettings.FromConfiguration(configuration));
        services.AddSingleton<RoomStore>();
        services.AddSingleton<RoomJanitor>();
        services.AddHostedService(sp => sp.GetRequiredService<RoomJanitor>());
        services.AddDbContext<AppDbContext>((sp, options) => options
            .UseIPathDatabase(database.Provider, database.ConnectionString)
            .AddInterceptors(sp.GetServices<IInterceptor>()));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddIPathIdentity(configuration);
        services.AddScoped<IAuthorizer, Authorizer>();
        services.AddScoped<RoleBootstrap>();
        services.AddScoped<AdminCreation>();
        services.AddScoped<DevelopmentSeed>();
        services.AddScoped<DevelopmentContentSeed>();
        services.AddScoped<DevelopmentLegacySeed>();
        services.AddScoped<DemoSeed>();

        services.AddSingleton<ValueSetCatalog>();
        services.AddSingleton<IValueSetCatalog>(sp => sp.GetRequiredService<ValueSetCatalog>());
        services.AddHostedService<ValueSetLoading>();

        services.AddSingleton(FileSettings.FromConfiguration(configuration));
        services.AddSingleton<IServerInfoSource, ServerInfoSource>();
        services.AddSingleton<IStorageProfileType, FileSystemStorageType>();
        services.AddSingleton<ThrottledLog>();
        services.AddSingleton<DriveIndex>();
        services.AddSingleton<IDriveClientFactory, GoogleDriveClientFactory>();
        services.AddSingleton<DriveStoreOptions>();
        services.AddSingleton<IStorageProfileType, GoogleDriveStorageType>();
        services.AddSingleton<IStorageProfileStatus, DriveSyncStatus>();
        services.AddSingleton<CaseJsonBuilder>();
        services.AddSingleton<DriveFolderSync>();
        services.AddHostedService(sp => sp.GetRequiredService<DriveFolderSync>());
        services.AddSingleton<UploadSpool>();
        services.AddSingleton<WriteBehindUploads>();
        services.AddHostedService(sp => sp.GetRequiredService<WriteBehindUploads>());
        services.AddSingleton<StorageProfileCatalog>();
        services.AddSingleton<IStorageProfiles>(sp => sp.GetRequiredService<StorageProfileCatalog>());
        services.AddSingleton<IBlobStorage>(sp => new BlobStorage(sp.GetRequiredService<StorageProfileCatalog>(), sp.GetRequiredService<ILogger<BlobStorage>>()));
        services.AddSingleton<BlobCache>();
        services.AddSingleton<IDailyCleanup, BlobCacheSweep>();
        services.AddSingleton<IDziSlides, DziSlides>();
        services.AddSingleton<IThumbnails, MagickThumbnails>();
        services.AddCaseAssist();
        services.AddSingleton<IImageInspector, MagickImageInspector>();
        services.AddSingleton<IViewThumbnails, MagickViewThumbnails>();
        services.AddSingleton<IUploadClassifier, UploadClassifier>();
        services.AddSingleton<UploadLedger>();
        services.AddSingleton<ImageFileCleanup>();
        services.AddScoped<PendingBlobs>();
        services.AddScoped<IPendingBlobs>(sp => sp.GetRequiredService<PendingBlobs>());
        services.AddSingleton<IDailyCleanup, OrphanBlobCleanup>();
        var uploadLimits = new UploadLimits(
            configuration.GetValue(UploadLimits.MaxBytesKey, UploadLimits.DefaultMaxBytes),
            configuration.GetValue(UploadLimits.MaxImagesPerCaseKey, UploadLimits.DefaultMaxImagesPerCase),
            configuration.GetValue(UploadLimits.MaxConcurrentPerUserKey, UploadLimits.DefaultMaxConcurrentPerUser),
            OptionalBytes(configuration, UploadLimits.MaxStoredBytesPerUserKey),
            OptionalBytes(configuration, UploadLimits.MaxBytesPerUserPerDayKey),
            OptionalBytes(configuration, UploadLimits.MaxUncompressedBytesKey));
        services.AddSingleton(uploadLimits is { MaxBytes: > 0, MaxImagesPerCase: > 0, MaxConcurrentPerUser: > 0, MaxStoredBytesPerUser: >= 0, MaxBytesPerUserPerDay: >= 0, MaxUncompressedBytes: >= 0 }
            ? uploadLimits
            : throw new InvalidOperationException($"'{UploadLimits.MaxBytesKey}' and '{UploadLimits.MaxImagesPerCaseKey}' and '{UploadLimits.MaxConcurrentPerUserKey}' must be positive."));
        services.AddSingleton(UploadSessionConfiguration.From(configuration, uploadLimits));
        services.AddSingleton<UploadSessionStore>();
        services.AddSingleton<IUploadSessions>(sp => sp.GetRequiredService<UploadSessionStore>());
        services.AddSingleton<UploadSessionSweep>();
        services.AddHostedService(sp => sp.GetRequiredService<UploadSessionSweep>());
        var questionnaireLimits = new QuestionnaireLimits(configuration.GetValue(QuestionnaireLimits.MaxBytesKey, QuestionnaireLimits.DefaultMaxBytes));
        services.AddSingleton(questionnaireLimits.MaxBytes > 0
            ? questionnaireLimits
            : throw new InvalidOperationException($"'{QuestionnaireLimits.MaxBytesKey}' must be positive."));
        services.AddSingleton<IImagePlaceholder, MagickImagePlaceholder>();
        services.AddSingleton<ILegacyHtmlSanitizer, LegacyHtmlSanitizer>();

        services.AddSingleton(mail);
        if (!mail.IsConfigured)
        {
            services.AddHostedService<UnconfiguredMailNotice>();
        }

        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddSingleton<OutgoingMailSource>();
        services.AddSingleton<IMailConfiguration>(sp => sp.GetRequiredService<OutgoingMailSource>());
        services.AddScoped<MailSendGate>();
        services.AddScoped<IMailQueueControl, MailQueueControl>();
        services.AddSingleton<IBounceSuspension, BounceSuspension>();
        services.AddSingleton<IOutboundMail, SmtpOutboundMail>();
        services.AddSingleton<IMailRenderer, RazorMailRenderer>();
        services.AddScoped<IMailQueue, MailQueue>();
        services.AddScoped<TaskMailer>();
        services.AddScoped<NewCaseMailer>();
        services.AddScoped<CommentMailer>();
        services.AddJobQueue<MailMessage, SendMailJobHandler>(
            JobQueueSettings.FromConfiguration(configuration, MailSettings.QueueDefaults),
            s => s.SetProperty(m => m.Model, string.Empty),
            mayRun: (sp, ct) => sp.GetRequiredService<MailSendGate>().MaySendAsync(ct));

        var legacyImport = LegacyImportSettings.FromConfiguration(configuration);
        services.AddSingleton(legacyImport);
        services.AddSingleton<ILegacyTakeoverWindow>(legacyImport);
        services.AddScoped<LegacyUserImport>();
        var legacyOptions = LegacyContentSettings.Options(configuration);
        services.AddSingleton(legacyOptions);
        services.AddSingleton(new LegacyContentSource(legacyImport, legacyOptions, LegacyContentSettings.TimeZone(configuration)));
        services.AddSingleton<ILegacyGroupDirectory>(sp => sp.GetRequiredService<LegacyContentSource>());
        services.AddSingleton(LegacyImageSourceSettings.FromConfiguration(configuration));
        services.AddSingleton<ILegacyImageSource, S3LegacyImageSource>();
        services.AddSingleton(LegacyOriginalLimits.FromConfiguration(configuration));
        services.AddSingleton(LegacyContentSettings.BatchSizes(configuration));
        services.AddSingleton<LegacyImportHooks>();
        services.AddScoped<ILegacyImportQueue, LegacyImportQueue>();
        services.AddJobQueue<LegacyGroupImportJob, LegacyGroupImport>(
            JobQueueSettings.FromConfiguration(configuration, LegacyContentSettings.QueueDefaults));
        services.AddScoped<LegacyRunRows>();
        services.AddScoped<LegacyProgress.PhaseProgress>();
        services.AddSingleton<LegacyProgress.IClock, LegacyProgress.StopwatchClock>();
        services.AddScoped<LegacyReviewPlaybook>();
        services.AddScoped<LegacyGroupImport>();
        services.AddSingleton(LegacyContentSettings.Structure(configuration));
        services.AddScoped<LegacyStructureImport>();
        services.AddScoped<LegacyContentImport>();
        services.AddScoped<LegacyRunAbandon>();
        services.AddSingleton<LegacyImageCheck>();
        services.AddSingleton<LegacyImageMove>();
        services.AddSingleton<iPath.Application.Admin.ILegacyImagesShare, LegacyImagesShare>();
        services.AddSingleton<IDailyCleanup, JobRetentionCleanup>();
        services.AddSingleton<IDailyCleanup, LegacyTakeoverCleanup>();
        services.AddSingleton(D1Settings.SignInThrottle(configuration));
        services.AddSingleton(D1Settings.Comments(configuration));
        services.AddSingleton(D1Settings.CaseList(configuration));
        services.AddSingleton(D1Settings.DraftTrash(configuration));
        services.AddSingleton<IDailyCleanup, DraftTrashSweep>();
        services.AddSingleton<IDailyCleanup, DraftPurgeCleanup>();
        services.AddSingleton<IDailyCleanup, AuditRetentionCleanup>();
        services.AddSingleton<IDailyCleanup, ErrorLogRetentionCleanup>();
        services.AddSingleton<IDailyCleanup, ApiTokenUsageCleanup>();
        services.AddSingleton<IDailyCleanup, UploadLinkCleanup>();
        services.AddSingleton<IDailyCleanup, SignInFailureCleanup>();
        services.AddSingleton<IDailyCleanup, UnreadDigestCleanup>();
        services.AddSingleton<IDailyCleanup, NotificationSummaryCleanup>();
        services.AddScoped<BreakGlass>();
        services.AddScoped<FileReclassifier>();
        services.AddHostedService<DailyCleanupService>();
        var emailImport = EmailImportSettings.FromConfiguration(configuration);
        services.AddSingleton(emailImport);
        services.TryAddSingleton<IMailboxSource, MailKitMailboxSource>();
        services.AddSingleton<EmailImportRunner>();
        services.AddSingleton<IEmailImportRunner>(sp => sp.GetRequiredService<EmailImportRunner>());
        services.AddSingleton<IDailyCleanup, EmailImportLogCleanup>();
        if (emailImport.Enabled)
        {
            services.AddHostedService<EmailImportHost>();
        }

        services.AddSingleton<TaskTimeoutJob>();
        services.AddHostedService<TaskTimeoutHost>();
        services.AddSingleton<CommentPublicationJob>();
        services.AddHostedService<CommentPublicationHost>();
        return services;
    }

    // For a command-line run that does not start the host (the legacy import): the journal mode and the migrations, as
    // the host would apply them at startup.
    public static async Task PrepareDatabaseAsync(this IServiceProvider services, CancellationToken ct)
    {
        foreach (var service in services.GetServices<IHostedService>().Where(s => s is SqliteJournalMode or DatabaseMigrator))
        {
            await service.StartAsync(ct);
        }
    }

    // For a read-only command-line run: it must not migrate, and reading must not create a Sqlite file. False when the
    // database does not exist, cannot be reached, or has migrations pending.
    public static async Task<bool> IsMigratedAsync(this IServiceProvider services, CancellationToken ct)
    {
        var settings = services.GetRequiredService<DatabaseSettings>();
        if (settings.Provider == DatabaseProvider.Sqlite && !File.Exists(new SqliteConnectionStringBuilder(settings.ConnectionString).DataSource))
        {
            return false;
        }

        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return !(await db.Database.GetPendingMigrationsAsync(ct)).Any();
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            return false;
        }
    }

    // The one place where Wolverine middleware and policies are configured. Wolverine is the mediator only: no message
    // persistence, no outbox, no durable queues.
    public static WolverineOptions ConfigureIPath(this WolverineOptions opts)
    {
        opts.Discovery.IncludeAssembly(typeof(CreateCommunity).Assembly);

        // The handler and AppDbContext must share the scoped clock; inline construction would give each its own.
        opts.CodeGeneration.AlwaysUseServiceLocationFor<IOperationClock>();

        // Built by the container, so they share the scoped AppDbContext that the middleware saves.
        opts.CodeGeneration.AlwaysUseServiceLocationFor<UserManager<User>>();
        opts.CodeGeneration.AlwaysUseServiceLocationFor<IProvenAccount>();
        opts.CodeGeneration.AlwaysUseServiceLocationFor<IAuthorizer>();

        // Singleton in production, scoped in the test host (a script can reach the attempt's own context): the generated code must not differ.
        opts.CodeGeneration.AlwaysUseServiceLocationFor<IOutboundMail>();

        // The handler and AppDbContext must share the scope's pending blobs (CE1 fix round).
        opts.CodeGeneration.AlwaysUseServiceLocationFor<IPendingBlobs>();

        // Lightweight: SaveChangesAsync after the handler, nothing else. The default (Eager) mode needs Wolverine's
        // message store: without one, every command fails in EfCoreEnvelopeTransaction's constructor.
        opts.UseEntityFrameworkCoreTransactions(TransactionMiddlewareMode.Lightweight)
            .WithDbContextAbstraction<IAppDbContext, AppDbContext>();
        opts.Policies.Add(new TransactionPolicy());

        return opts;
    }
}

public static class CaseAssistSetup
{
    // AI1a: the providers of the Ai section, the limits, the audit writer and the pictures. The fake provider is accepted in Development and Testing only.
    public static IServiceCollection AddCaseAssist(this IServiceCollection services)
    {
        services.AddSingleton(sp =>
        {
            var environment = sp.GetRequiredService<IHostEnvironment>();
            return CaseAssistConfiguration.Read(
                sp.GetRequiredService<IConfiguration>(),
                environment.IsDevelopment() || environment.IsEnvironment("Testing"),
                sp.GetRequiredService<ILoggerFactory>().CreateLogger("iPath.CaseAssist"));
        });
        services.AddSingleton(sp => sp.GetRequiredService<CaseAssistConfiguration>().Limits);
        services.AddSingleton<FakeCaseAssistScript>();
        services.AddHttpClient(CaseAssistClients.ClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<CaseAssistModels>();
        services.AddSingleton<ICaseAssistModels>(sp => sp.GetRequiredService<CaseAssistModels>());
        services.AddSingleton<IAssistImages, AssistImages>();
        services.AddSingleton<ICaseAssistAudit, CaseAssistAuditWriter>();
        return services;
    }
}
