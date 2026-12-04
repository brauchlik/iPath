using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using iPath.Application.ApiTokens;
using iPath.Application.Devices;
using iPath.Domain.ApiTokens;
using iPath.Domain.Audit;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Infrastructure;

public sealed record TestApiToken(Guid Id, string Secret, HttpClient Client);

// A script as a test sees it: https, no cookies, no Origin header, and the bearer token.
public static class TestApiTokens
{
    public static readonly string[] AllScopes = [.. ApiScopes.All.Select(s => s.Name)];

    public static HttpClient CreateTokenClient(this ApiFactory factory, string? token = null)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    // Through the API, as the admin UI does it.
    public static async Task<TestApiToken> CreateApiTokenAsync(
        this ApiFactory factory,
        HttpClient admin,
        CancellationToken ct,
        string[]? scopes = null,
        int? expiresInDays = null,
        Guid? actsAs = null)
    {
        var response = await admin.PostAsJsonAsync("/api/admin/api-tokens", new { name = $"Script {Guid.NewGuid():N}", scopes = scopes ?? AllScopes, expiresInDays, accountId = actsAs }, ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = (await response.Content.ReadFromJsonAsync<ApiTokenCreatedDto>(ct))!;
        return new TestApiToken(created.Id, created.Token, factory.CreateTokenClient(created.Token));
    }

    // A row written straight into the table (no limit, no mail), for the scope walk.
    public static async Task<TestApiToken> SeedApiTokenAsync(this ApiFactory factory, Guid accountId, IEnumerable<string> scopes, CancellationToken ct, Guid? createdById = null)
    {
        var (secret, hash) = BearerTokens.Generate(ApiTokenFormat.Prefix);
        var token = ApiToken.Create(Guid.CreateVersion7(), accountId, createdById ?? accountId, $"Seeded {Guid.NewGuid():N}", hash, secret[..ApiTokenFormat.DisplayPrefixLength], scopes, factory.Time.GetUtcNow(), null);
        await factory.SaveAsync(db => db.ApiTokens.Add(token), ct);
        return new TestApiToken(token.Id, secret, factory.CreateTokenClient(secret));
    }

    // "Used" is written after the response has been handed on, so a test waits for it.
    public static async Task<IReadOnlyList<AuditLogEntry>> ApiTokenAuditAsync(this ApiFactory factory, Guid tokenId, string action, int expected, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var entries = await factory.WithDbContextAsync(db => db.AuditLog
                .Where(e => e.ObjectType == "ApiToken" && e.ObjectId == tokenId.ToString() && e.Action == action)
                .OrderBy(e => e.Id)
                .ToListAsync(ct));
            if (entries.Count >= expected || attempt >= 100)
            {
                return entries;
            }

            await Task.Delay(50, ct);
        }
    }
}
