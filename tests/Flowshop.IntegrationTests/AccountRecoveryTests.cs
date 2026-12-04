using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Flowshop.BuildingBlocks.Email;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Identity.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Flowshop.IntegrationTests;

public partial class AccountRecoveryTests(FlowshopApiFactory factory) : IClassFixture<FlowshopApiFactory>
{
    private const string Password = "correct-horse-battery";
    private const string NewPassword = "a-brand-new-passphrase";

    [Fact]
    public async Task A_reset_link_changes_the_password_once_and_confirms_the_email()
    {
        var email = UniqueEmail();
        await Register(email);
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/auth/password/forgot", new { email })).StatusCode);
        var link = LinkIn(Assert.Single(await EmailsTo(email, "Reset your Flowshop password")));
        Assert.Equal("/reset-password", link.AbsolutePath);
        var query = QueryHelpers.ParseQuery(link.Query);
        var reset = new { userId = Guid.Parse(query["user"]!), code = query["code"].ToString(), newPassword = NewPassword };

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/auth/password/reset", reset)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/auth/password/reset", reset)).StatusCode); // used up

        Assert.False((await Login(email, Password)).IsSuccessStatusCode);
        var signedIn = await SignedIn(email, NewPassword);
        var me = await signedIn.GetFromJsonAsync<JsonElement>("/api/me");
        Assert.True(me.GetProperty("emailConfirmed").GetBoolean());
        Assert.Single(await EmailsTo(email, "Your Flowshop password was changed"));
    }

    [Fact]
    public async Task Unknown_addresses_get_the_same_answer_and_no_email()
    {
        var email = UniqueEmail();
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/password/forgot", new { email });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Empty(await EmailsTo(email));
    }

    [Fact]
    public async Task Asking_twice_in_a_row_sends_one_email()
    {
        var email = UniqueEmail();
        await Register(email);
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/auth/password/forgot", new { email });
        await client.PostAsJsonAsync("/api/auth/password/forgot", new { email = email.ToUpperInvariant() });
        Assert.Single(await EmailsTo(email, "Reset your Flowshop password"));
    }

    [Fact]
    public async Task A_weak_password_is_refused_without_using_up_the_link()
    {
        var email = UniqueEmail();
        await Register(email);
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/auth/password/forgot", new { email });
        var query = QueryHelpers.ParseQuery(LinkIn(Assert.Single(await EmailsTo(email, "Reset your Flowshop password"))).Query);
        var userId = Guid.Parse(query["user"]!);

        var weak = await client.PostAsJsonAsync("/api/auth/password/reset", new { userId, code = query["code"].ToString(), newPassword = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.Contains("newPassword", await weak.Content.ReadAsStringAsync());

        var strong = await client.PostAsJsonAsync("/api/auth/password/reset", new { userId, code = query["code"].ToString(), newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, strong.StatusCode);
    }

    [Theory]
    [InlineData("not-base64!!")]
    [InlineData("")]
    public async Task Forged_codes_are_refused(string code)
    {
        var email = UniqueEmail();
        await Register(email);
        var userId = (await (await SignedIn(email, Password)).GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("id").GetGuid();

        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/password/reset", new { userId, code, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await Login(email, Password)).IsSuccessStatusCode);
    }

    [Fact]
    public async Task A_reset_lifts_a_lockout()
    {
        var email = UniqueEmail();
        await Register(email);
        for (var i = 0; i < 5; i++) await Login(email, "wrong-password-here");
        Assert.Contains("LockedOut", await (await Login(email, Password)).Content.ReadAsStringAsync());

        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/auth/password/forgot", new { email });
        var query = QueryHelpers.ParseQuery(LinkIn(Assert.Single(await EmailsTo(email, "Reset your Flowshop password"))).Query);
        await client.PostAsJsonAsync("/api/auth/password/reset", new { userId = Guid.Parse(query["user"]!), code = query["code"].ToString(), newPassword = NewPassword });

        Assert.True((await Login(email, NewPassword)).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Sign_up_sends_a_confirmation_link_to_the_dashboard()
    {
        var email = UniqueEmail();
        await Register(email);
        var link = LinkIn(Assert.Single(await EmailsTo(email, "Confirm your email address")));
        Assert.Equal("/confirm-email", link.AbsolutePath);

        // The dashboard page passes the query straight on to Identity's confirm endpoint.
        var confirm = await factory.CreateClient().GetAsync("/api/auth/confirmEmail" + link.Query);
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);

        var me = await (await SignedIn(email, Password)).GetFromJsonAsync<JsonElement>("/api/me");
        Assert.True(me.GetProperty("emailConfirmed").GetBoolean());
    }

    [Fact]
    public async Task Changing_the_password_keeps_this_browser_signed_in()
    {
        var email = UniqueEmail();
        await Register(email);
        var client = await SignedIn(email, Password);

        var wrong = await client.PostAsJsonAsync("/api/auth/password/change", new { currentPassword = "not-my-password", newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("currentPassword", await wrong.Content.ReadAsStringAsync());

        var changed = await client.PostAsJsonAsync("/api/auth/password/change", new { currentPassword = Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);
        Assert.True((await Login(email, NewPassword)).IsSuccessStatusCode);
        Assert.Single(await EmailsTo(email, "Your Flowshop password was changed"));
    }

    [Fact]
    public async Task Changing_the_password_needs_a_session()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/password/change", new { currentPassword = Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---- helpers ----

    private async Task Register(string email)
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/register", new { email, password = Password });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private Task<HttpResponseMessage> Login(string email, string password) =>
        factory.CreateClient().PostAsJsonAsync("/api/auth/login?useCookies=true", new { email, password });

    private async Task<HttpClient> SignedIn(string email, string password)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var login = await client.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email, password });
        Assert.True(login.IsSuccessStatusCode, await login.Content.ReadAsStringAsync());
        return client;
    }

    /// <summary>The outbox isn't polled in these tests, so queued emails are still in the identity outbox.</summary>
    private async Task<List<SendEmail>> EmailsTo(string email, string? subject = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FlowshopIdentityDbContext>();
        var payloads = await db.Set<OutboxMessage>().Select(m => m.Payload).ToListAsync();
        return payloads
            .Select(p => JsonSerializer.Deserialize<SendEmail>(p, new JsonSerializerOptions(JsonSerializerDefaults.Web))!)
            .Where(m => m.To == email && (subject is null || m.Subject == subject))
            .ToList();
    }

    private static Uri LinkIn(SendEmail email) => new(LinkPattern().Match(email.TextBody).Value);

    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex LinkPattern();

    private static string UniqueEmail() => $"user-{Guid.NewGuid():N}@example.com";
}
