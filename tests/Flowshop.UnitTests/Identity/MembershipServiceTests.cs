using Flowshop.Modules.Identity.Application;
using Flowshop.Modules.Identity.Contracts;
using Flowshop.Modules.Identity.Domain;
using Flowshop.Modules.Identity.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace Flowshop.UnitTests.Identity;

public class MembershipServiceTests
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.Parse("2026-12-03T10:00:00Z"));
    private readonly FlowshopIdentityDbContext _db = new(new DbContextOptionsBuilder<FlowshopIdentityDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private MembershipService Service => new(_db, _clock);

    [Theory]
    [InlineData(StoreRole.Owner, StoreRole.Admin, true)]
    [InlineData(StoreRole.Owner, StoreRole.Staff, true)]
    [InlineData(StoreRole.Owner, StoreRole.Owner, false)]
    [InlineData(StoreRole.Admin, StoreRole.Staff, true)]
    [InlineData(StoreRole.Admin, StoreRole.Admin, false)]
    [InlineData(StoreRole.Staff, StoreRole.Staff, false)]
    public void Role_rules(StoreRole actor, StoreRole target, bool allowed) =>
        Assert.Equal(allowed, MembershipService.CanAssign(actor, target));

    [Fact]
    public async Task Invitation_tokens_are_stored_hashed_and_expire()
    {
        var store = Guid.NewGuid();
        var result = await Service.InviteAsync(store, Guid.NewGuid(), StoreRole.Owner, new InviteRequest("thandi@example.com", StoreRole.Staff));
        var (invitation, token) = result.Value;

        Assert.Null(result.Error);
        Assert.NotEqual(token, invitation.TokenHash);
        Assert.Equal(64, invitation.TokenHash.Length);

        _clock.Advance(MembershipService.InvitationLifetime + TimeSpan.FromMinutes(1));
        var accept = await Service.AcceptAsync(Guid.NewGuid(), "thandi@example.com", token);
        Assert.Contains("expired", accept.Error);
    }

    [Fact]
    public async Task Accepting_matches_email_case_insensitively_and_creates_the_membership()
    {
        var store = Guid.NewGuid();
        var (_, token) = (await Service.InviteAsync(store, Guid.NewGuid(), StoreRole.Admin, new InviteRequest("Sipho@Example.com", StoreRole.Staff))).Value;
        var userId = Guid.NewGuid();

        var accept = await Service.AcceptAsync(userId, "sipho@example.COM", token);

        Assert.Equal(new AcceptedInvitation(store, StoreRole.Staff), accept.Value);
        Assert.Equal(StoreRole.Staff, await Service.GetRoleAsync(userId, store));
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("")]
    [InlineData("a@b.com, c@d.com")]
    public async Task Rejects_bad_emails(string email) =>
        Assert.NotNull((await Service.InviteAsync(Guid.NewGuid(), Guid.NewGuid(), StoreRole.Owner, new InviteRequest(email, StoreRole.Staff))).Error);

    [Fact]
    public async Task Admin_cannot_remove_an_owner_and_last_owner_stays()
    {
        var store = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var admin = Guid.NewGuid();
        await Service.AddOwnerAsync(store, owner);
        _db.Memberships.Add(new StoreMembership(store, admin, StoreRole.Admin));
        await _db.SaveChangesAsync();

        Assert.True((await Service.RemoveMemberAsync(store, StoreRole.Admin, admin, owner)).Forbidden);
        Assert.NotNull((await Service.RemoveMemberAsync(store, StoreRole.Owner, owner, owner)).Error);
        Assert.Null((await Service.RemoveMemberAsync(store, StoreRole.Owner, owner, admin)).Error);
    }
}
