using iPath.Api.Observability;
using iPath.Domain.ErrorLog;
using iPath.Infrastructure.ErrorLog;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Npgsql;
using Serilog;

namespace iPath.Api.Tests.ErrorLog;

// ERRLOG1: the parts that need no database. What reaches a row's text (masking, database errors by code only), the one rule for the request
// path, which hosts get the sink, and that the sink and the writer swallow their own failures.
public sealed class ErrorLogTextTests
{
    private const string Address = "jane.doe@example.org";
    private const string UserName = "janedoe-secret-name";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A Postgres unique violation on a user row: the key VALUE (an address, a user name) is in Detail, and in the message Npgsql builds from it.
    private static PostgresException UniqueViolationOnAUser() => new(
        messageText: "duplicate key value violates unique constraint \"ix_users_normalized_email\"",
        severity: "ERROR",
        invariantSeverity: "ERROR",
        sqlState: PostgresErrorCodes.UniqueViolation,
        detail: $"Key (normalized_email)=({Address.ToUpperInvariant()}) already exists. Key (user_name)=({UserName}).",
        hint: $"Use another address than {Address}",
        where: $"SQL statement \"INSERT ... '{Address}' ...\"",
        schemaName: "public",
        tableName: "users",
        constraintName: "ix_users_normalized_email");

    [Fact(Timeout = TestTimeouts.Flow)]
    public void StackTrace_PostgresUniqueViolationOnAUser_HasCodesAndNamesOnly()
    {
        var exception = new InvalidOperationException("An error occurred while saving.", UniqueViolationOnAUser());
        exception.Data["email"] = Address;
        exception.InnerException!.Data["name"] = UserName;

        var stack = ErrorLogText.StackTrace(exception)!;

        stack.Should().Contain("23505").And.Contain("ix_users_normalized_email").And.Contain("users").And.Contain(typeof(InvalidOperationException).FullName!);
        stack.Should().NotContainEquivalentOf(Address).And.NotContainEquivalentOf("jane.doe").And.NotContain(UserName);
        ErrorLogText.ExceptionType(exception).Should().Be(typeof(InvalidOperationException).FullName);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Describe_PostgresException_NeverReadsMessageDetailHintWhereOrData()
    {
        var postgres = UniqueViolationOnAUser();
        postgres.Data["value"] = Address;

        var text = ErrorLogText.Describe(postgres);

        text.Should().Be($"{typeof(PostgresException).FullName}: SQLSTATE 23505 constraint ix_users_normalized_email table users");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void StackTrace_NestedAndAggregateExceptions_ListEveryInnerOneMasked()
    {
        var aggregate = new AggregateException("several", new InvalidOperationException($"bad {Address}"), new TimeoutException("slow"));
        var outer = new InvalidOperationException("outer", aggregate);

        var stack = ErrorLogText.StackTrace(outer)!;

        stack.Should().Contain("outer").And.Contain(typeof(InvalidOperationException).FullName!).And.Contain("slow").And.Contain("[email]");
        stack.Should().NotContain(Address);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Could not find jane.doe@example.org in the list", "Could not find [email] in the list")]
    [InlineData("User 'a+b@sub.example.org' failed", "User '[email]' failed")]
    [InlineData("insurance 756.1234.5678.97 and phone 0791234567", "insurance [number] and phone [number]")]
    [InlineData("case 123456 line 42 port 5432", "case 123456 line 42 port 5432")]
    [InlineData("Duplicate entry 'jane.doe@example.org' for key 'IX_Users'", "Duplicate entry [value] for key 'IX_Users'")]
    [InlineData("Key (email)=(x@y.example) already exists.", "Key [value] already exists.")]
    public void Mask_ReplacesAddressesLongDigitRunsAndKeyValues(string text, string expected) =>
        ErrorLogText.Mask(text).Should().Be(expected);

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Mask_KeepsGuids()
    {
        var id = Guid.CreateVersion7();

        ErrorLogText.Mask($"Case {id} not found, number 12345678").Should().Be($"Case {id} not found, number [number]");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Message_IsCappedAfterTheMasking_WithAMarker()
    {
        var text = string.Concat(Enumerable.Repeat($"{Address} ", 2000));

        var message = ErrorLogText.Message(text);

        message.Length.Should().Be(ErrorLogEntry.MessageMaxLength);
        message.Should().EndWith(ErrorLogEntry.TruncationMarker).And.NotContain("example.org");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void StackTrace_IsCapped()
    {
        var exception = new InvalidOperationException(new string('x', 40_000));

        var stack = ErrorLogText.StackTrace(exception)!;

        stack.Length.Should().Be(ErrorLogEntry.StackTraceMaxLength);
        stack.Should().EndWith(ErrorLogEntry.TruncationMarker);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("/api/accounts/reset/{token}", "/api/accounts/reset/{token}")]
    [InlineData("/api/upload-links/{linkSecret}/files", "/api/upload-links/{token}/files")]
    [InlineData("/api/rooms/{inviteCode}/join", "/api/rooms/{token}/join")]
    [InlineData("/api/devices/pair/{pairingCode:length(8)}", "/api/devices/pair/{token}")]
    [InlineData("/api/guest/{guestToken}", "/api/guest/{token}")]
    [InlineData("/api/cases/{id:guid}/images/{imageId:guid}", "/api/cases/{id}/images/{imageId}")]
    [InlineData("/api/c/{slug}", "/api/c/{slug}")]
    [InlineData("/{**path}", "/{path}")]
    public void RequestPath_FromATemplate_ShowsTheTemplateAndMasksSecretParameters(string template, string expected) =>
        ErrorLogRequestPath.FromTemplate(template).Should().Be(expected);

    [Fact(Timeout = TestTimeouts.Flow)]
    public void RequestPath_AMatchedEndpointShowsItsTemplate_NeverTheRawPathOrQuery()
    {
        var endpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/api/links/{token}/join"), 0, null, null);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/links/s3cretT0kenValue/join";
        context.Request.QueryString = new QueryString("?email=jane.doe@example.org");
        context.SetEndpoint(endpoint);

        ErrorLogRequestPath.Of(context).Should().Be("/api/links/{token}/join");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void RequestPath_NothingMatched_IsAFixedPlaceholder()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/users/jane.doe@example.org/profile";

        ErrorLogRequestPath.Of(context).Should().Be(ErrorLogRequestPath.Unmatched);
        ErrorLogRequestPath.Of((HttpContext?)null).Should().Be(ErrorLogRequestPath.Unmatched);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "run" }, true)]
    [InlineData(new[] { "--urls", "http://localhost:5000" }, true)]
    [InlineData(new[] { "import-legacy-users", "--target", "x" }, false)]
    [InlineData(new[] { "create-admin" }, false)]
    [InlineData(new[] { "seed-dev" }, false)]
    [InlineData(new[] { "codegen", "write" }, false)]
    [InlineData(new[] { "check-legacy-images" }, false)]
    public void IsWebHost_OnlyTheWebHostWritesTheErrorLog(string[] args, bool expected) =>
        ErrorLogHost.IsWebHost(args).Should().Be(expected);

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sink_AHostWithoutTheSinkRegistered_AddsNothing()
    {
        var services = new ServiceCollection().BuildServiceProvider();

        var logger = new LoggerConfiguration().WriteToErrorLogIfRegistered(services).CreateLogger();
        logger.Error("nothing listens");

        // No exception, and nothing to assert on: a command host has no queue at all.
        services.GetService<ErrorLogQueue>().Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sink_TakesErrorAndFatalOnly_AndNothingWhileTheWriterRuns()
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var logger = new LoggerConfiguration().WriteTo.Sink(Sink(queue)).CreateLogger();

        logger.Warning("a warning");
        logger.Information("info");
        using (ErrorLogSuppression.Begin())
        {
            logger.Error("the writer's own failure");
        }

        queue.Pending.Should().Be(0);
        logger.Error("an error");
        logger.Fatal("a fatal");
        queue.Pending.Should().Be(2);
        queue.Reader.TryRead(out var first).Should().BeTrue();
        queue.Reader.TryRead(out var second).Should().BeTrue();
        (first!.Level, second!.Level).Should().Be((ErrorLogEntry.ErrorLevel, ErrorLogEntry.FatalLevel));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sink_ExceptionAndMessageWithAnAddress_NeitherAppearsInTheItem()
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var logger = new LoggerConfiguration().WriteTo.Sink(Sink(queue)).CreateLogger().ForContext("SourceContext", "iPath.Test.Own");
        var exception = new InvalidOperationException($"No account for {Address}", UniqueViolationOnAUser());

        logger.Error(exception, "Sending to {Recipient} failed", Address);

        queue.Reader.TryRead(out var item).Should().BeTrue();
        var all = string.Join('\n', item!.Message, item.ExceptionType, item.StackTrace, item.RequestPath, item.RequestMethod);
        all.Should().NotContainEquivalentOf(Address).And.NotContainEquivalentOf("jane.doe").And.NotContain(UserName);
        item.Message.Should().Be("Sending to \"[email]\" failed");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sink_AnExceptionLoggedTwice_IsOneItem()
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var logger = new LoggerConfiguration().WriteTo.Sink(Sink(queue)).CreateLogger().ForContext("SourceContext", "iPath.Test.Own");
        var exception = new InvalidOperationException("boom");

        logger.Error(exception, "first");
        logger.Error(exception, "second");

        queue.Pending.Should().Be(1);
        queue.Reader.TryRead(out var item).Should().BeTrue();
        item!.Message.Should().Be("first", "the first event of an exception wins");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sink_ItsOwnFailure_IsSwallowed()
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(_ => throw new InvalidOperationException("accessor broke"));
        var logger = new LoggerConfiguration().WriteTo.Sink(new ErrorLogSink(queue, accessor, iPath.Application.Devices.BuildInfo.From(null, null))).CreateLogger();

        var log = () => logger.Error("still logging");

        log.Should().NotThrow();
        queue.Pending.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Queue_WhenFull_DropsAndCountsInsteadOfWaiting()
    {
        var queue = new ErrorLogQueue(new ErrorLogOptions(20, 10));
        var item = new ErrorLogItem(DateTimeOffset.UtcNow, "Error", "m", null, null, null, null, null, null, null);

        var accepted = Enumerable.Range(0, 25).Count(_ => queue.TryWrite(item));

        accepted.Should().Be(10);
        queue.Pending.Should().Be(10);
        queue.TakeDropped().Should().Be(15);
        queue.TakeDropped().Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Writer_ADatabaseThatFails_IsSwallowed_AndTheNextBatchIsTried()
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var scopes = Substitute.For<IServiceScopeFactory>();
        var attempts = 0;
        scopes.CreateScope().Returns(_ =>
        {
            attempts++;
            throw new InvalidOperationException("the database is down");
        });
        var writer = new ErrorLogWriter(queue, new ErrorLogRecorder(ErrorLogOptions.Default, TimeProvider.System), scopes);
        var item = new ErrorLogItem(DateTimeOffset.UtcNow, "Error", "m", null, null, null, null, null, null, null);

        await writer.StartAsync(Ct);
        queue.TryWrite(item);
        await WaitForAsync(() => queue.Pending == 0);
        queue.TryWrite(item);
        await WaitForAsync(() => queue.Pending == 0);
        await writer.StopAsync(Ct);

        attempts.Should().Be(2);
        queue.Pending.Should().Be(0);
    }

    // ---- B1: no ordinary exception message and no foreign property value reaches a row ----

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(UserValueExceptions))]
    public void Describe_ExceptionsThatCarryAUserValue_AreTheTypeNameOnly(Exception exception)
    {
        ErrorLogText.Describe(exception).Should().Be(exception.GetType().FullName);
        var stack = ErrorLogText.StackTrace(new InvalidOperationException("wrapper", exception))!;
        stack.Should().NotContain("Hans Muster").And.NotContain("Müller");
        ErrorLogText.MessageIsKnownSafe(exception).Should().BeFalse();
    }

    public static TheoryData<Exception> UserValueExceptions() => new()
    {
        new FormatException("The input string 'Hans Muster' was not in a correct format."),
        new KeyNotFoundException("The given key 'Hans Muster' was not present in the dictionary."),
        new FileNotFoundException("Could not find file '/data/Hans Muster.png'."),
        new DirectoryNotFoundException("Could not find a part of the path '/data/Hans Muster/'."),
        new ArgumentOutOfRangeException("age", 12345678, "Actual value was Hans Muster."),
        new ArgumentException("Hans Muster is not valid"),
        new UriFormatException("Invalid URI: Hans Muster"),
        new System.Text.Json.JsonException("Hans Muster could not be converted"),
        new HttpRequestException("No such host is known (Hans Muster:443)"),
    };

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Describe_OwnTypesAndTheFixedTextTypes_KeepTheirMessage()
    {
        ErrorLogText.Describe(new InvalidOperationException("Simulated failure")).Should().EndWith("Simulated failure");
        ErrorLogText.Describe(new TimeoutException("timed out")).Should().EndWith("timed out");
        ErrorLogText.Describe(new iPath.Application.Jobs.JobException("own text")).Should().EndWith("own text");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sink_AForeignEventWithAPropertyValue_StoresTheTemplateNotTheValue()
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var logger = new LoggerConfiguration().WriteTo.Sink(Sink(queue)).CreateLogger();

        logger.ForContext("SourceContext", "Some.Library.Client").Error("Sign-in of {Name} refused: {Reason}", "Hans Muster", "no such person Hans Muster");
        logger.Error("No source context for {Name}", "Hans Muster");

        queue.Reader.TryRead(out var first).Should().BeTrue();
        queue.Reader.TryRead(out var second).Should().BeTrue();
        first!.Message.Should().Be("Sign-in of {Name} refused: {Reason}");
        second!.Message.Should().Be("No source context for {Name}");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sink_AJobOrImportFailure_NoValueOfTheLegacyDataReachesTheRow()
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var logger = new LoggerConfiguration().WriteTo.Sink(Sink(queue)).CreateLogger().ForContext("SourceContext", "iPath.Infrastructure.Jobs.JobWorker");
        var exception = new InvalidOperationException("The mapping failed", new FormatException("The input string 'Hans Muster' was not in a correct format."));

        logger.Error(exception, "Job worker for {JobType} failed; it tries again after the next wake-up or poll", "legacy-import");

        queue.Reader.TryRead(out var item).Should().BeTrue();
        string.Join('\n', item!.Message, item.ExceptionType, item.StackTrace).Should().NotContain("Hans Muster")
            .And.Contain("The mapping failed").And.Contain(typeof(FormatException).FullName!);
        item.Message.Should().Be("Job worker for \"legacy-import\" failed; it tries again after the next wake-up or poll");
    }

    // The real order of the pipeline: the redactor (an enricher) runs before the sink, so a Wolverine failure line reaches it with the payload reduced to a type name.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sink_WolverineInvocationFailed_ArrivesAfterTheRedactor()
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var logger = new LoggerConfiguration().Enrich.With<MessagePayloadRedactor>().WriteTo.Sink(Sink(queue)).CreateLogger();

        logger.ForContext("SourceContext", "Wolverine.Runtime.WolverineRuntime").Error(new InvalidOperationException("x"), MessagePayloadRedactor.WolverineInvocationFailedTemplate, "AddComment { Text = Hans Muster }");

        queue.Reader.TryRead(out var item).Should().BeTrue();
        item!.Message.Should().Be("Invocation of \"AddComment\" failed!");
    }

    // ---- S1 / S2: client-driven exceptions and the API's own 409s are no rows ----

    public static TheoryData<Exception> ClientDriven() => new()
    {
        new OperationCanceledException(),
        new TaskCanceledException(),
        new InvalidOperationException("wrapper", new OperationCanceledException()),
        new AggregateException(new TimeoutException(), new TaskCanceledException()),
        new BadHttpRequestException("Unexpected end of request content.", 400),
        new IOException("The client reset the request stream.", new Microsoft.AspNetCore.Connections.ConnectionResetException("reset")),
        new Microsoft.AspNetCore.Connections.ConnectionAbortedException("aborted"),
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(ClientDriven))]
    public void Sink_ClientDrivenExceptions_AreNotStoredAndCostNoBudget(Exception exception)
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var logger = new LoggerConfiguration().WriteTo.Sink(Sink(queue)).CreateLogger().ForContext("SourceContext", "iPath.Test.Own");

        logger.Error(exception, "failed");

        queue.Pending.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sink_ABadHttpRequestOf500_IsStored()
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var logger = new LoggerConfiguration().WriteTo.Sink(Sink(queue)).CreateLogger().ForContext("SourceContext", "iPath.Test.Own");

        logger.Error(new BadHttpRequestException("server side", 500), "failed");

        queue.Pending.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sink_ARequestThatWasAborted_StoresNothing()
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext { RequestAborted = new CancellationToken(true) } };
        var logger = new LoggerConfiguration().WriteTo.Sink(new ErrorLogSink(queue, accessor, iPath.Application.Devices.BuildInfo.From(null, null))).CreateLogger();

        logger.Error(new InvalidOperationException("something broke while the client left"), "failed");

        queue.Pending.Should().Be(0);
    }

    public static TheoryData<Exception> Conflicts() => new()
    {
        new DbUpdateException("save", new Microsoft.Data.Sqlite.SqliteException("UNIQUE constraint failed", 19, 2067)),
        new DbUpdateException("save", new Microsoft.Data.Sqlite.SqliteException("FOREIGN KEY constraint failed", 19, 787)),
        new Microsoft.Data.Sqlite.SqliteException("UNIQUE constraint failed", 19, 1555),
        new DbUpdateConcurrencyException("the row changed"),
        new InvalidOperationException("wrapper", new DbUpdateException("save", UniqueViolationOnAUser())),
        UniqueViolationOnAUser(),
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Conflicts))]
    public void Sink_ConflictsTheApiAnswersAs409_AreNotStoredInARequest_ButAreOutsideOne(Exception exception)
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var build = iPath.Application.Devices.BuildInfo.From(null, null);
        // HttpContextAccessor keeps its context in one shared AsyncLocal: the same accessor is set for the request and cleared for the job.
        var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        var requestLogger = new LoggerConfiguration().WriteTo.Sink(new ErrorLogSink(queue, accessor, build)).CreateLogger();
        var jobLogger = new LoggerConfiguration().WriteTo.Sink(new ErrorLogSink(queue, accessor, build)).CreateLogger();

        requestLogger.Error(exception, "failed in a request");
        var afterRequest = queue.Pending;
        accessor.HttpContext = null;
        jobLogger.Error(exception, "failed in a job");

        afterRequest.Should().Be(0);
        queue.Pending.Should().Be(1, "in a job the same exception is a fault");
    }

    // ---- the request-log line ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sink_TheRequestLogLine_IsSkippedWithoutAnException_AndItsTextReplacedWithOne()
    {
        var queue = new ErrorLogQueue(ErrorLogOptions.Default);
        var logger = new LoggerConfiguration().WriteTo.Sink(Sink(queue)).CreateLogger().ForContext("SourceContext", "Serilog.AspNetCore.RequestLoggingMiddleware");

        logger.Error("HTTP {RequestMethod} {RequestPath} responded {StatusCode}", "GET", "/api/users/jane.doe@example.org/profile", 500);
        queue.Pending.Should().Be(0);
        logger.Error(new InvalidOperationException("nobody handled this"), "HTTP {RequestMethod} {RequestPath} responded {StatusCode}", "GET", "/api/users/jane.doe@example.org/profile", 500);

        queue.Reader.TryRead(out var item).Should().BeTrue();
        item!.Message.Should().Be("Unhandled exception in the request pipeline");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Truncate_NeverCutsASurrogatePair_AndMaskStripsNul()
    {
        var text = new string('a', ErrorLogEntry.MessageMaxLength - ErrorLogEntry.TruncationMarker.Length - 1) + "😀" + new string('b', 50);

        var cut = ErrorLogEntry.Truncate(text, ErrorLogEntry.MessageMaxLength);

        cut.Length.Should().BeLessThanOrEqualTo(ErrorLogEntry.MessageMaxLength);
        cut.Should().EndWith(ErrorLogEntry.TruncationMarker);
        cut.Any(char.IsHighSurrogate).Should().BeFalse();
        ErrorLogText.Mask("a\0b").Should().Be("ab");
    }

    private static ErrorLogSink Sink(ErrorLogQueue queue) =>
        new(queue, new HttpContextAccessor(), iPath.Application.Devices.BuildInfo.From(null, null));

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(20);
        while (!condition() && TimeProvider.System.GetUtcNow() < deadline)
        {
            await Task.Delay(20, Ct);
        }

        condition().Should().BeTrue();
    }
}
