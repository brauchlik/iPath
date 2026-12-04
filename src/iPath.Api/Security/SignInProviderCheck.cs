using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Text.Json;
using iPath.Application.SignIn;
using iPath.Domain.Communities;

namespace iPath.Api.Security;

// GOOGLE1 "Check configuration": one GET of the provider's discovery document, the same document the handler reads at the first sign-in. The result names
// the reason in a way an admin can act on: above all an untrusted certificate (a provider behind an internal CA: the CA is a container setting, mounted
// as a bundle and named by SSL_CERT_FILE, see the RUNBOOK). The request carries no secret and no client id; the answer is read up to a small size and
// only its field names are looked at. A redirect is not followed (an authority that redirects is reported, not trusted).
public sealed class SignInProviderCheck(IHttpClientFactory clients) : ISignInProviderCheck
{
    public const string ClientName = "SignInCheck";
    public const string GoogleDiscovery = "https://accounts.google.com/.well-known/openid-configuration";
    private const int MaxBytes = 256 * 1024;

    public static readonly string[] RequiredFields = ["issuer", "authorization_endpoint", "token_endpoint"];

    public async Task<SignInCheckResult> CheckAsync(string provider, string? authority, CancellationToken ct)
    {
        var address = provider == SignInProviderIds.Google ? GoogleDiscovery : $"{authority!.TrimEnd('/')}/.well-known/openid-configuration";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await clients.CreateClient(ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return Fail("HttpStatus", $"The provider answered {(int)response.StatusCode} for its discovery document. Check the authority (for Keycloak: the address of the realm).");
            }

            await using var body = await response.Content.ReadAsStreamAsync(ct);
            using var limited = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await body.ReadAsync(buffer, ct)) > 0)
            {
                limited.Write(buffer, 0, read);
                if (limited.Length > MaxBytes)
                {
                    return Fail("MetadataInvalid", "The discovery document is far larger than expected; this is not an OpenID Connect provider.");
                }
            }

            limited.Position = 0;
            using var document = await JsonDocument.ParseAsync(limited, cancellationToken: ct);
            var missing = document.RootElement.ValueKind == JsonValueKind.Object
                ? RequiredFields.Where(f => !document.RootElement.TryGetProperty(f, out var v) || v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString())).ToList()
                : [.. RequiredFields];
            return missing.Count == 0
                ? new SignInCheckResult(true, "Ok", "The provider's discovery document was read. The client id and the secret are not tested by this check.")
                : Fail("MetadataInvalid", $"The discovery document lacks {string.Join(", ", missing)}; this is not an OpenID Connect provider address.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Fail("Timeout", "The provider did not answer in time.");
        }
        catch (JsonException)
        {
            return Fail("MetadataInvalid", "The provider's answer is not a JSON document; this is not an OpenID Connect provider address.");
        }
        catch (HttpRequestException e) when (IsCertificateProblem(e))
        {
            return Fail("CertificateNotTrusted", "The server does not trust the certificate of the provider: mount the CA that signed it (a bundle named by SSL_CERT_FILE), see the RUNBOOK.");
        }
        catch (HttpRequestException)
        {
            return Fail("Unreachable", "The provider could not be reached (name, port or network). Check the address and that the server may connect to it.");
        }
    }

    private static SignInCheckResult Fail(string code, string message) => new(false, code, message);

    private static bool IsCertificateProblem(HttpRequestException e)
    {
        for (Exception? inner = e; inner is not null; inner = inner.InnerException)
        {
            if (inner is AuthenticationException || inner is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError })
            {
                return true;
            }
        }

        return false;
    }
}
