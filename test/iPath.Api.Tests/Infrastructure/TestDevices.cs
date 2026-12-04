using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using iPath.Application.Devices;
using iPath.Domain.Devices;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Infrastructure;

public sealed record TestDevice(Guid Id, string Token, HttpClient Client);

// The mobile app as a test sees it: https, no cookies, the app's origin, and (once paired) the bearer token.
public static class TestDevices
{
    public const string AppOrigin = "https://localhost";

    public static HttpClient CreateAppClient(this ApiFactory factory, string? token = null)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });
        client.DefaultRequestHeaders.Add("Origin", AppOrigin);
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    public static async Task<PairingCodeDto> CreatePairingCodeAsync(this HttpClient browser, CancellationToken ct)
    {
        var response = await browser.PostAsync("/api/devices/pairing-codes", null, ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PairingCodeDto>(ct))!;
    }

    // Signed-in web session creates the code, the app redeems it: the whole flow through the API.
    public static async Task<TestDevice> PairAsync(this ApiFactory factory, HttpClient browser, string name, CancellationToken ct)
    {
        var code = await browser.CreatePairingCodeAsync(ct);
        using var app = factory.CreateAppClient();
        var response = await app.PostAsJsonAsync("/api/devices/pair", new { code = code.Code, deviceName = name }, ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var paired = (await response.Content.ReadFromJsonAsync<PairedDeviceDto>(ct))!;
        return new TestDevice(paired.DeviceId, paired.Token, factory.CreateAppClient(paired.Token));
    }

    // A device row written straight into the table, for the limit and the expiry; the token is returned.
    public static async Task<TestDevice> SeedDeviceAsync(
        this ApiFactory factory,
        Guid accountId,
        string name,
        CancellationToken ct,
        DateTimeOffset? pairedOn = null,
        DateTimeOffset? lastUsedOn = null,
        bool removed = false)
    {
        var (token, hash) = DeviceTokens.Generate();
        var paired = pairedOn ?? factory.Time.GetUtcNow();
        var device = Device.Pair(Guid.CreateVersion7(), accountId, name, hash, paired);
        await factory.WithDbContextAsync(async db =>
        {
            db.Devices.Add(device);
            await db.SaveChangesAsync(ct);
            if (lastUsedOn is { } used)
            {
                await db.Devices.Where(d => d.Id == device.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.LastUsedOn, used), ct);
            }

            if (removed)
            {
                await db.Devices.Where(d => d.Id == device.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.RemovedOn, paired), ct);
            }

            return 0;
        });
        return new TestDevice(device.Id, token, factory.CreateAppClient(token));
    }

    public static Task<Device> FindDeviceAsync(this ApiFactory factory, Guid id, CancellationToken ct) =>
        factory.WithDbContextAsync(db => db.Devices.AsNoTracking().SingleAsync(d => d.Id == id, ct));
}
