using iPath.Api.Observability;
using iPath.Domain.ErrorLog;
using iPath.Infrastructure.ErrorLog;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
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
        var aggregate = new AggregateException("several", new ArgumentException($"bad {Address}"), new TimeoutException("slow"));
        var outer = new InvalidOperationException("outer", aggregate);

        var stack = ErrorLogText.StackTrace(outer)!;

        stack.Should().Contain("outer").And.Contain(typeof(ArgumentException).FullName!).And.Contain("slow").And.Contain("[email]");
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
        var logger = new LoggerConfiguration().WriteTo.Sink(Sink(queue)).CreateLogger();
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
        var logger = new LoggerConfiguration().WriteTo.Sink(Sink(queue)).CreateLogger();
        var exception = new InvalidOperationException("boom");

        logger.Error(exception, "first");
        logger.Error(exception, "second");

        queue.Pending.Should().Be(1);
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
