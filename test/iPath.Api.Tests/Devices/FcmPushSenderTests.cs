using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using iPath.Application.Push;
using iPath.Domain.Notifications;
using iPath.Infrastructure.Push;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.Devices;

// PUSH1: the real sender against a scripted HTTP handler (no network, no host). It talks to two fixed Google addresses only, signs the OAuth assertion with the account's key,
// sends a data-only message of kind and id, keeps the access token between pushes, tells "token invalid" from every other failure, and logs by status only.
public sealed class FcmPushSenderTests
{
    private const string Project = "ipath-push-test";
    private static readonly string Token = "device-token-" + new string('x', 40) + ":AB-12_cd";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Script : HttpMessageHandler, IHttpClientFactory
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];

        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = request => request.RequestUri!.Host == "oauth2.googleapis.com"
            ? Json("""{"access_token":"ya29.fake-access","expires_in":3600,"token_type":"Bearer"}""")
            : Json("""{"name":"projects/p/messages/1"}""");

        public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add((request, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));
            return Respond(request);
        }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
    }

    private sealed class ListLogger : ILogger<FcmPushSender>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + (exception is null ? string.Empty : exception.ToString()));
    }

    private static (EffectivePush Push, RSA PublicKey) NewPush()
    {
        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportPkcs8PrivateKeyPem();
        var publicKey = RSA.Create();
        publicKey.ImportRSAPublicKey(rsa.ExportRSAPublicKey(), out _);
        return (new EffectivePush(PushState.On, Project, PushValueSource.Settings, PushValueSource.Settings, new PushServiceAccount("sender@ipath-push-test.iam.gserviceaccount.com", pem)), publicKey);
    }

    private static PushMessage Message() => new(NotificationKind.TaskProposed, Guid.Parse("0199aaaa-0000-7000-8000-000000000001"));

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_TwoFixedAddresses_SignedAssertion_DataOnlyKindAndId()
    {
        var script = new Script();
        var (push, publicKey) = NewPush();
        var sender = new FcmPushSender(script, new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero)), new ListLogger());

        (await sender.SendAsync(push, Token, Message(), Ct)).Should().Be(PushSendOutcome.Sent);

        script.Calls.Should().HaveCount(2);
        script.Calls.Select(c => c.Request.RequestUri!.GetLeftPart(UriPartial.Path)).Should().Equal("https://oauth2.googleapis.com/token", $"https://fcm.googleapis.com/v1/projects/{Project}/messages:send");

        // The OAuth request: the JWT bearer grant, an RS256 assertion over the account's e-mail, the one scope and the fixed audience, signed with the key.
        var form = System.Web.HttpUtility.ParseQueryString(script.Calls[0].Body);
        form["grant_type"].Should().Be("urn:ietf:params:oauth:grant-type:jwt-bearer");
        var parts = form["assertion"]!.Split('.');
        parts.Should().HaveCount(3);
        static byte[] Decode(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '='));
        JsonDocument.Parse(Decode(parts[0])).RootElement.GetProperty("alg").GetString().Should().Be("RS256");
        var claims = JsonDocument.Parse(Decode(parts[1])).RootElement;
        claims.GetProperty("iss").GetString().Should().Be("sender@ipath-push-test.iam.gserviceaccount.com");
        claims.GetProperty("scope").GetString().Should().Be("https://www.googleapis.com/auth/firebase.messaging");
        claims.GetProperty("aud").GetString().Should().Be("https://oauth2.googleapis.com/token");
        publicKey.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Decode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).Should().BeTrue();

        // The send: bearer access token, a data message with exactly kind and id, no notification block, a collapse key, the token.
        script.Calls[1].Request.Headers.Authorization!.ToString().Should().Be("Bearer ya29.fake-access");
        var body = JsonDocument.Parse(script.Calls[1].Body).RootElement;
        body.EnumerateObject().Select(p => p.Name).Should().Equal("message");
        var message = body.GetProperty("message");
        message.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["token", "data", "android"], "no notification block: Android shows nothing by itself");
        message.GetProperty("token").GetString().Should().Be(Token);
        message.GetProperty("data").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["kind", "id"]);
        message.GetProperty("data").GetProperty("kind").GetString().Should().Be("TaskProposed");
        message.GetProperty("data").GetProperty("id").GetString().Should().Be("0199aaaa-0000-7000-8000-000000000001");
        message.GetProperty("android").GetProperty("collapse_key").GetString().Should().Be("TaskProposed");

        // The access token is kept: the next push signs nobody in again.
        (await sender.SendAsync(push, Token, Message(), Ct)).Should().Be(PushSendOutcome.Sent);
        script.Calls.Count(c => c.Request.RequestUri!.Host == "oauth2.googleapis.com").Should().Be(1);
        script.Calls.Select(c => c.Request.RequestUri!.Host).Distinct().Should().BeEquivalentTo(["oauth2.googleapis.com", "fcm.googleapis.com"]);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(404, """{"error":{"code":404,"status":"NOT_FOUND","details":[{"errorCode":"UNREGISTERED"}]}}""", PushSendOutcome.TokenInvalid)]
    [InlineData(400, """{"error":{"code":400,"message":"The registration token is not a valid FCM registration token","status":"INVALID_ARGUMENT"}}""", PushSendOutcome.TokenInvalid)]
    [InlineData(403, """{"error":{"code":403,"status":"PERMISSION_DENIED","details":[{"errorCode":"SENDER_ID_MISMATCH"}]}}""", PushSendOutcome.TokenInvalid)]
    [InlineData(400, """{"error":{"code":400,"message":"Invalid JSON payload received","status":"INVALID_ARGUMENT"}}""", PushSendOutcome.Failed)]
    [InlineData(401, """{"error":{"code":401,"status":"UNAUTHENTICATED"}}""", PushSendOutcome.Failed)]
    [InlineData(403, """{"error":{"code":403,"status":"PERMISSION_DENIED"}}""", PushSendOutcome.Failed)]
    [InlineData(429, """{"error":{"code":429,"status":"QUOTA_EXCEEDED"}}""", PushSendOutcome.Failed)]
    [InlineData(500, "oops", PushSendOutcome.Failed)]
    public async Task Send_FcmRefusals_OnlyAnInvalidTokenIsClearable_NeverLogged(int status, string answer, PushSendOutcome expected)
    {
        var script = new Script();
        var (push, _) = NewPush();
        var logger = new ListLogger();
        script.Respond = request => request.RequestUri!.Host == "oauth2.googleapis.com" ? Script.Json("""{"access_token":"ya29.fake","expires_in":3600}""") : Script.Json(answer, (HttpStatusCode)status);
        var sender = new FcmPushSender(script, TimeProvider.System, logger);

        (await sender.SendAsync(push, Token, Message(), Ct)).Should().Be(expected);

        logger.Lines.Should().ContainSingle().Which.Should().Contain(status.ToString()).And.NotContain(Token).And.NotContain(answer).And.NotContain("ya29");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_AnUnauthorizedAnswer_DropsTheCachedAccessToken()
    {
        var script = new Script();
        var (push, _) = NewPush();
        var sender = new FcmPushSender(script, TimeProvider.System, new ListLogger());
        (await sender.SendAsync(push, Token, Message(), Ct)).Should().Be(PushSendOutcome.Sent);
        script.Respond = request => request.RequestUri!.Host == "oauth2.googleapis.com" ? Script.Json("""{"access_token":"ya29.second","expires_in":3600}""") : Script.Json("{}", HttpStatusCode.Unauthorized);

        (await sender.SendAsync(push, Token, Message(), Ct)).Should().Be(PushSendOutcome.Failed);
        script.Respond = request => request.RequestUri!.Host == "oauth2.googleapis.com" ? Script.Json("""{"access_token":"ya29.third","expires_in":3600}""") : Script.Json("{}");
        (await sender.SendAsync(push, Token, Message(), Ct)).Should().Be(PushSendOutcome.Sent);

        script.Calls.Count(c => c.Request.RequestUri!.Host == "oauth2.googleapis.com").Should().Be(2, "the refused token was dropped and fetched again");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_NoConnection_TokenAddressRefusing_OrNotOn_IsAFailureLoggedByTypeOnly()
    {
        var (push, _) = NewPush();
        var logger = new ListLogger();
        var script = new Script { Respond = _ => throw new HttpRequestException($"cannot reach {Token}") };
        var sender = new FcmPushSender(script, TimeProvider.System, logger);

        (await sender.SendAsync(push, Token, Message(), Ct)).Should().Be(PushSendOutcome.Failed);
        logger.Lines.Should().ContainSingle().Which.Should().Contain("HttpRequestException").And.NotContain(Token);

        script.Respond = _ => Script.Json("{}", HttpStatusCode.Forbidden);
        (await sender.SendAsync(push, Token, Message(), Ct)).Should().Be(PushSendOutcome.Failed);
        script.Respond = _ => Script.Json("""{"nothing":true}""");
        (await sender.SendAsync(push, Token, Message(), Ct)).Should().Be(PushSendOutcome.Failed);

        script.Calls.Clear();
        (await sender.SendAsync(EffectivePush.Off, Token, Message(), Ct)).Should().Be(PushSendOutcome.Failed);
        script.Calls.Should().BeEmpty("a state that is not On never opens a connection");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Key_OnlyAServiceAccountKeyWithAUsablePrivateKey_AndTheTokenAddressInTheFileIsNotRead()
    {
        var json = PushTests.NewKeyJson("a@b.example");
        var parsed = PushServiceAccountKey.Parse(json);
        parsed.IsSuccess.Should().BeTrue();
        parsed.Value.ClientEmail.Should().Be("a@b.example");
        parsed.Value.ToString().Should().NotContain("PRIVATE KEY", "the printed form of the key never lists the key");
        typeof(PushServiceAccount).GetProperties().Select(p => p.Name).Should().BeEquivalentTo(["ClientEmail", "PrivateKeyPem"], "there is no place for the token address of the file");

        foreach (var bad in new[] { "", "{}", "[]", "null", "{\"type\":\"service_account\"}", "{\"type\":\"service_account\",\"client_email\":\"a@b.example\",\"private_key\":\"nope\"}" })
        {
            PushServiceAccountKey.Parse(bad).IsFailure.Should().BeTrue(bad);
        }
    }
}
