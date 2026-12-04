using System.Net;
using System.Text;
using iPath.Api.Security;

namespace iPath.Api.Tests.Infrastructure;

// GOOGLE1: the answers of the "Check configuration" request in every test host: nothing reaches the network. By default a provider with a valid discovery
// document; a test replaces Respond to script a failure (a status, a certificate error, no connection).
public sealed class ScriptedSignInHttp
{
    public const string ValidMetadata = """{"issuer":"https://idp.example.org","authorization_endpoint":"https://idp.example.org/authorize","token_endpoint":"https://idp.example.org/token"}""";

    private readonly List<Uri> _requests = [];

    public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => Json(ValidMetadata);

    public IReadOnlyList<Uri> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public void Reset() => Respond = _ => Json(ValidMetadata);

    public HttpMessageHandler Handler() => new Forwarding(this);

    public static string ClientName => SignInProviderCheck.ClientName;

    // A new handler for every client the factory builds, so the factory's disposing of an old one leaves the script alone.
    private sealed class Forwarding(ScriptedSignInHttp owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (owner._requests)
            {
                owner._requests.Add(request.RequestUri!);
            }

            return Task.FromResult(owner.Respond(request));
        }
    }
}
