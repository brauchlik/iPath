using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Infrastructure;

public sealed record TestAccount(Guid Id, string Email, string UserName, string? Password);

// Email: the new address of an own-address change link (EMAIL3), else null.
public sealed record MailLink(string Page, Guid UserId, string Token, string Url, string? Email = null);

public enum UnableToAct
{
    Banned,
    Disabled,
    Unconfirmed,
    Locked,
    AwaitingTakeover,
}

// Accounts as a test needs them, and a browser-like client: https (the cookie is Secure), cookies kept, redirects
// not followed, so a test sees every 302.
public static partial class TestAccounts
{
    // Meets the rules: 10+ characters, upper and lower case, a digit and a symbol.
    public const string Password = "Correct-horse-1";
    public const string OtherPassword = "Battery-staple-2";

    private static readonly TimeSpan MailTimeout = TimeSpan.FromSeconds(60);

    public static string NewUserName(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..Math.Min(prefix.Length + 13, 50)];

    public static HttpClient CreateBrowser(this ApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = true,
        });

    // Written straight through UserManager, as an admin or an import would; the test decides what is already done.
    public static async Task<TestAccount> CreateAccountAsync(
        this ApiFactory factory,
        string prefix,
        CancellationToken ct,
        bool confirmed = true,
        string? password = Password,
        string? userName = null,
        params string[] roles)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = Guid.CreateVersion7();
        var account = new TestAccount(id, Mailpit.Recipient(prefix), userName ?? NewUserName(prefix), password);
        var user = User.Register(id, account.UserName, account.Email, RegistrationMethods.EmailAndPassword, confirmed, factory.Time.GetUtcNow());
        var created = password is null ? await users.CreateAsync(user) : await users.CreateAsync(user, password);
        created.Succeeded.Should().BeTrue(string.Join(", ", created.Errors.Select(e => e.Code)));
        foreach (var role in roles.Prepend(Roles.User))
        {
            (await users.AddToRoleAsync(user, role)).Succeeded.Should().BeTrue();
        }

        db.UserProfiles.Add(UserProfile.Create(id, "Test", "Person").Value);
        await db.SaveChangesAsync(ct);
        return account;
    }

    public static Task<HttpResponseMessage> LoginAsync(this HttpClient client, string email, string? password, CancellationToken ct) =>
        client.PostAsJsonAsync("/api/account/login", new { identifier = email, password }, ct);

    public static async Task<HttpClient> SignInAsync(this ApiFactory factory, TestAccount account, CancellationToken ct)
    {
        var client = factory.CreateBrowser();
        var response = await client.LoginAsync(account.Email, account.Password, ct);
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        return client;
    }

    public static async Task<(HttpClient Client, TestAccount Account)> SignedInClientAsync(
        this ApiFactory factory,
        string prefix,
        CancellationToken ct,
        params string[] roles)
    {
        var account = await factory.CreateAccountAsync(prefix, ct, roles: roles);
        return (await factory.SignInAsync(account, ct), account);
    }

    // Tests set Banned and Disabled directly; the admin API (A5) and the legacy cleanup (A4) do it later.
    public static async Task SetStatusAsync(this ApiFactory factory, Guid userId, AccountStatus status, CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(u => u.Id == userId, ct);
        db.Entry(user).Property(u => u.Status).CurrentValue = status;
        await db.SaveChangesAsync(ct);
    }

    // An account the authorizer refuses (User.ActRefusal), each way it can happen.
    public static async Task MakeUnableToActAsync(this ApiFactory factory, Guid userId, UnableToAct state)
    {
        if (state is UnableToAct.Banned or UnableToAct.Disabled)
        {
            await factory.SetStatusAsync(userId, state == UnableToAct.Banned ? AccountStatus.Banned : AccountStatus.Disabled, CancellationToken.None);
            return;
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(u => u.Id == userId, CancellationToken.None);
        switch (state)
        {
            case UnableToAct.Locked:
                user.LockByAdmin(factory.Time.GetUtcNow());
                break;
            case UnableToAct.Unconfirmed:
                db.Entry(user).Property(u => u.EmailConfirmed).CurrentValue = false;
                break;
            default:
                db.Entry(user).Property(u => u.ImportedOn).CurrentValue = factory.Time.GetUtcNow();
                break;
        }

        await db.SaveChangesAsync(CancellationToken.None);
    }

    public static Task<User> FindUserAsync(this ApiFactory factory, Guid userId, CancellationToken ct) =>
        factory.WithDbContextAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, ct));

    // The browser's round trip: challenge (the fake provider signs in at once), then the callback it redirects to.
    // provider: the scheme the test challenges; the route's segment is its lower-cased name.
    public static async Task<HttpResponseMessage> ExternalSignInAsync(
        this HttpClient browser,
        FakeExternalIdentity person,
        CancellationToken ct,
        string provider = LoginProviders.Google,
        string returnUrl = "/cases")
    {
        using var challenge = new HttpRequestMessage(HttpMethod.Get, $"/api/account/{provider.ToLowerInvariant()}?returnUrl={Uri.EscapeDataString(returnUrl)}");
        challenge.Headers.Add(FakeExternalIdentity.Header, person.ToHeader());
        var toCallback = await browser.SendAsync(challenge, ct);
        toCallback.StatusCode.Should().Be(HttpStatusCode.Redirect);
        return await browser.GetAsync(toCallback.Headers.Location, ct);
    }

    // Waits until the recipient has at least `count` mails, and returns them oldest first.
    public static async Task<IReadOnlyList<MailpitMessage>> ReceivedMailsAsync(this ApiFactory factory, string recipient, int count, CancellationToken ct)
    {
        var deadline = TimeProvider.System.GetUtcNow() + MailTimeout;
        while (true)
        {
            var summaries = await factory.Mailpit.MessagesToAsync(recipient, ct);
            if (summaries.Count >= count)
            {
                var messages = new List<MailpitMessage>();
                foreach (var summary in summaries.Reverse())
                {
                    messages.Add(await factory.Mailpit.MessageAsync(summary.ID, ct));
                }

                return messages;
            }

            if (TimeProvider.System.GetUtcNow() > deadline)
            {
                throw new TimeoutException($"Expected {count} mails, found {summaries.Count}.");
            }

            await Task.Delay(100, ct);
        }
    }

    public static async Task<MailpitMessage> ReceivedMailAsync(this ApiFactory factory, string recipient, int count, CancellationToken ct) =>
        (await factory.ReceivedMailsAsync(recipient, count, ct))[count - 1];

    public const string ConfirmSubject = "Confirm your iPath email address";

    public const string ResetSubject = "Reset your iPath password";

    // The newest of the first `count` mails with this subject: some steps send two mails close together (confirming the
    // address of a registration with an application sends "received"), and the workers send them in either order.
    public static async Task<MailpitMessage> ReceivedMailAsync(
        this ApiFactory factory,
        string recipient,
        int count,
        string subject,
        CancellationToken ct)
    {
        var mails = await factory.ReceivedMailsAsync(recipient, count, ct);
        return mails.Take(count).Last(m => m.Subject == subject);
    }

    public static MailLink LinkIn(MailpitMessage message)
    {
        var match = LinkPattern().Match(message.Text);
        match.Success.Should().BeTrue($"the mail '{message.Subject}' must contain an account link");
        return new MailLink(
            match.Groups["page"].Value,
            Guid.Parse(match.Groups["id"].Value),
            Uri.UnescapeDataString(match.Groups["token"].Value),
            match.Value,
            match.Groups["email"].Success ? Uri.UnescapeDataString(match.Groups["email"].Value) : null);
    }

    [GeneratedRegex(@"https://ipath\.example\.test/account/(?<page>[a-z-]+)#userId=(?<id>[0-9a-f-]{36})(?:&email=(?<email>[^&\s]+))?&token=(?<token>\S+)")]
    private static partial Regex LinkPattern();
}
