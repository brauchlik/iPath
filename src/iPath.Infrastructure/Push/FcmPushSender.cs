using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using iPath.Application.Push;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Push;

// PUSH1: the one outbound call of push. Two fixed Google addresses and nothing else, whatever the key file or the database says:
//   https://oauth2.googleapis.com/token                                   the OAuth2 token for the service account (a signed JWT is exchanged for an access token),
//   https://fcm.googleapis.com/v1/projects/<project id>/messages:send     the FCM HTTP v1 send.
// The project id is validated (letters, digits, hyphens) where it is saved and again where it is read from the configuration. The token address inside a key file is
// not used. No redirect is followed, the timeout is short, there is no retry. A failure is logged by status code only: never a token, a body, a key or an exception text.
// The access token (about an hour) is kept in memory per key and never leaves this class.
public sealed class FcmPushSender(IHttpClientFactory clients, TimeProvider time, ILogger<FcmPushSender> logger) : IPushSender
{
    public const string ClientName = "fcm";
    public static readonly Uri TokenAddress = new("https://oauth2.googleapis.com/token");
    public const string SendAddressFormat = "https://fcm.googleapis.com/v1/projects/{0}/messages:send";
    private const string Scope = "https://www.googleapis.com/auth/firebase.messaging";
    private const int MaxAnswerChars = 8192;

    // How long a push may wait at the phone's end (Firebase's default is four weeks: a stale "new task" is worse than none).
    public const string TimeToLive = "3600s";

    private readonly SemaphoreSlim _gate = new(1, 1);
    // One immutable object, swapped whole: read without the gate (Volatile), written under the gate or nulled on a 401.
    private sealed record AccessToken(string Key, string Token, DateTimeOffset ExpiresOn);

    private AccessToken? _access;

    public async Task<PushSendOutcome> SendAsync(EffectivePush push, string token, PushMessage message, CancellationToken ct)
    {
        if (push is not { IsOn: true, Account: { } account, ProjectId: { } projectId })
        {
            return PushSendOutcome.Failed;
        }

        try
        {
            var access = await AccessTokenAsync(account, ct);
            if (access is null)
            {
                return PushSendOutcome.Failed;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(string.Format(System.Globalization.CultureInfo.InvariantCulture, SendAddressFormat, projectId)))
            {
                Content = new StringContent(Body(token, message), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var response = await clients.CreateClient(ClientName).SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
            if (response.IsSuccessStatusCode)
            {
                return PushSendOutcome.Sent;
            }

            var status = (int)response.StatusCode;
            var answer = await ReadLimitedAsync(response, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // The cached access token was refused: the next push signs in again.
                Volatile.Write(ref _access, null);
            }

            logger.LogWarning("FCM answered {Status} for a {Kind} push", status, message.Kind);
            return TokenIsInvalid(response.StatusCode, answer) ? PushSendOutcome.TokenInvalid : PushSendOutcome.Failed;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("FCM was not reached for a {Kind} push ({ExceptionType})", message.Kind, e.GetType().Name);
            return PushSendOutcome.Failed;
        }
    }

    // Data only: no "notification" block, so Android shows nothing by itself and the app decides what to show. The payload is the message's Data (kind and id).
    public static string Body(string token, PushMessage message) => JsonSerializer.Serialize(new
    {
        message = new
        {
            token,
            data = message.Data,
            android = new { collapse_key = message.CollapseKey, priority = "HIGH", ttl = TimeToLive },
        },
    });

    // 404 (UNREGISTERED), a 400 that says the registration token is not valid (INVALID_ARGUMENT for the token), and 403 SENDER_ID_MISMATCH (a token of another Firebase
    // project). A 400 for any other reason (our own payload) never clears a token.
    public static bool TokenIsInvalid(HttpStatusCode status, string answer) => status switch
    {
        HttpStatusCode.NotFound => true,
        HttpStatusCode.BadRequest => answer.Contains("registration token", StringComparison.OrdinalIgnoreCase) || answer.Contains("message.token", StringComparison.OrdinalIgnoreCase),
        HttpStatusCode.Forbidden => answer.Contains("SENDER_ID_MISMATCH", StringComparison.Ordinal),
        _ => false,
    };

    private async Task<string?> AccessTokenAsync(PushServiceAccount account, CancellationToken ct)
    {
        var key = account.ClientEmail + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account.PrivateKeyPem)));
        var now = time.GetUtcNow();
        if (Volatile.Read(ref _access) is { } cached && cached.Key == key && cached.ExpiresOn > now.AddMinutes(1))
        {
            return cached.Token;
        }

        await _gate.WaitAsync(ct);
        try
        {
            now = time.GetUtcNow();
            if (Volatile.Read(ref _access) is { } again && again.Key == key && again.ExpiresOn > now.AddMinutes(1))
            {
                return again.Token;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, TokenAddress)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                    ["assertion"] = SignedAssertion(account, now),
                }),
            };
            using var response = await clients.CreateClient(ClientName).SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("The Google token address answered {Status}", (int)response.StatusCode);
                return null;
            }

            using var document = JsonDocument.Parse(await ReadLimitedAsync(response, ct));
            var root = document.RootElement;
            if (!root.TryGetProperty("access_token", out var tokenElement) || tokenElement.ValueKind != JsonValueKind.String || tokenElement.GetString() is not { Length: > 0 } token)
            {
                logger.LogWarning("The Google token address answered without an access token");
                return null;
            }

            var seconds = root.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var s) && s > 0 ? s : 3600;
            Volatile.Write(ref _access, new AccessToken(key, token, now.AddSeconds(seconds)));
            return token;
        }
        finally
        {
            _gate.Release();
        }
    }

    // RFC 7523 / Google's service-account flow: an RS256 JWT with the account's e-mail, the one scope and the token address as audience.
    public static string SignedAssertion(PushServiceAccount account, DateTimeOffset now)
    {
        var header = Base64Url(Encoding.UTF8.GetBytes("""{"alg":"RS256","typ":"JWT"}"""));
        var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = account.ClientEmail,
            scope = Scope,
            aud = TokenAddress.ToString(),
            iat = now.ToUnixTimeSeconds(),
            exp = now.ToUnixTimeSeconds() + 3600,
        }));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(account.PrivateKeyPem);
        var signature = rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{claims}.{Base64Url(signature)}";
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var buffer = new char[MaxAnswerChars];
        var read = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
        return new string(buffer, 0, read);
    }
}
