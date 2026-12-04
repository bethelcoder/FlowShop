using System.Security.Claims;
using Flowshop.BuildingBlocks;
using Flowshop.BuildingBlocks.Email;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Identity.Application;
using Flowshop.Modules.Identity.Authorization;
using Flowshop.Modules.Identity.Contracts;
using Flowshop.Modules.Identity.Domain;
using Flowshop.Modules.Identity.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Identity;

public sealed class IdentityModuleOptions
{
    /// <summary>Where the merchant dashboard lives; used to build invite links.</summary>
    public string PlatformWebOrigin { get; set; } = "http://localhost:3000";
}

public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddBuildingBlocks();
        services.Configure<IdentityModuleOptions>(o => o.PlatformWebOrigin = configuration["PlatformWebOrigin"] ?? o.PlatformWebOrigin);
        services.AddSingleton(TimeProvider.System);

        services.AddDbContext<FlowshopIdentityDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("Flowshop"),
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", FlowshopIdentityDbContext.Schema)));

        services.AddAuthorizationBuilder().AddStorePolicies();

        services
            .AddIdentityApiEndpoints<MerchantUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Password.RequiredLength = 10;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireDigit = false; // length beats composition rules (NIST SP 800-63B)
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                // Sign-in works before the email is confirmed (merchants can start straight away); the
                // dashboard nags until they confirm, and a password reset confirms it.
                o.SignIn.RequireConfirmedEmail = false;
                o.Tokens.PasswordResetTokenProvider = PasswordResetTokenProviderOptions.ProviderName;
            })
            .AddEntityFrameworkStores<FlowshopIdentityDbContext>()
            .AddTokenProvider<PasswordResetTokenProvider>(PasswordResetTokenProviderOptions.ProviderName);

        // A password reset or change signs out the merchant's other browsers within five minutes.
        services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(5));
        services.AddMemoryCache();

        // The dashboard signs in with an HttpOnly cookie (no tokens in browser JavaScript).
        services.ConfigureApplicationCookie(o =>
        {
            o.Cookie.Name = "flowshop.auth";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // Always in production (HTTPS)
            o.ExpireTimeSpan = TimeSpan.FromHours(8);
            o.SlidingExpiration = true;
        });

        services.AddSingleton<IEmailSender<MerchantUser>, OutboxEmailSender>();
        services.AddScoped<MembershipService>();
        return services;
    }

    /// <summary>Must run after UseAuthentication and before UseAuthorization.</summary>
    public static IApplicationBuilder UseStoreAccess(this IApplicationBuilder app) => app.UseMiddleware<StoreAccessMiddleware>();

    public static IEndpointRouteBuilder MapIdentityModuleEndpoints(this IEndpointRouteBuilder app)
    {
        // Built-in endpoints: /register, /login (?useCookies=true), /manage/2fa, /manage/info,
        // /forgotPassword, /resetPassword, /confirmEmail ...
        var auth = app.MapGroup("/api/auth").WithTags("Auth");
        auth.MapIdentityApi<MerchantUser>();
        app.MapAccountRecoveryEndpoints();

        auth.MapPost("/logout", async (SignInManager<MerchantUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization();

        app.MapGet("/api/me", async (ClaimsPrincipal principal, UserManager<MerchantUser> users, MembershipService memberships, CancellationToken ct) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null) return Results.Unauthorized();
            return Results.Ok(new MeDto(user.Id, user.Email!, user.EmailConfirmed, user.TwoFactorEnabled,
                await memberships.GetMembershipsAsync(user.Id, ct)));
        }).RequireAuthorization().WithTags("Auth");

        var team = app.MapGroup("/api/team").WithTags("Team");

        team.MapGet("/members", async (ClaimsPrincipal user, MembershipService memberships, CancellationToken ct) =>
            Results.Ok(await memberships.ListMembersAsync(user.CurrentStoreId()!.Value, ct)))
            .RequireAuthorization(StorePolicies.Member);

        team.MapGet("/invitations", async (ClaimsPrincipal user, MembershipService memberships, CancellationToken ct) =>
            Results.Ok(await memberships.ListPendingInvitationsAsync(user.CurrentStoreId()!.Value, ct)))
            .RequireAuthorization(StorePolicies.Admin);

        team.MapPost("/invitations", async (InviteRequest request, ClaimsPrincipal user, MembershipService memberships,
            IOptions<IdentityModuleOptions> options,
            CancellationToken ct) =>
        {
            string LinkFor(string token) => $"{options.Value.PlatformWebOrigin.TrimEnd('/')}/invite?token={Uri.EscapeDataString(token)}";
            var inviter = user.FindFirstValue(ClaimTypes.Email) ?? "A colleague";

            var result = await memberships.InviteAsync(user.CurrentStoreId()!.Value, user.UserId()!.Value,
                user.CurrentStoreRole()!.Value, request, ct,
                email: (invitation, token) => EmailLayout.Build(invitation.Email, "You're invited to a store on Flowshop",
                [
                    $"{inviter} invited you to help run their online store on Flowshop as {invitation.Role}.",
                    $"The invitation works once and expires on {invitation.ExpiresAt:d MMMM yyyy}.",
                ], "Accept invitation", LinkFor(token)));
            if (result.Error is not null) return ToProblem(result);
            var (invitation, token) = result.Value;

            // The link is also returned so the inviter can share it another way (e.g. WhatsApp).
            var url = LinkFor(token);
            return Results.Created($"/api/team/invitations/{invitation.Id}",
                new InvitationCreated(invitation.Id, invitation.Email, invitation.Role, url, invitation.ExpiresAt));
        }).RequireAuthorization(StorePolicies.Admin);

        team.MapDelete("/invitations/{id:guid}", async (Guid id, ClaimsPrincipal user, MembershipService memberships, CancellationToken ct) =>
            await memberships.RevokeInvitationAsync(user.CurrentStoreId()!.Value, id, ct) ? Results.NoContent() : Results.NotFound())
            .RequireAuthorization(StorePolicies.Admin);

        team.MapDelete("/members/{userId:guid}", async (Guid userId, ClaimsPrincipal user, MembershipService memberships, CancellationToken ct) =>
        {
            var result = await memberships.RemoveMemberAsync(user.CurrentStoreId()!.Value, user.CurrentStoreRole()!.Value,
                user.UserId()!.Value, userId, ct);
            return result.Error is null ? Results.NoContent() : ToProblem(result);
        }).RequireAuthorization(StorePolicies.Admin);

        app.MapPost("/api/invitations/accept", async (AcceptInvitationRequest request, ClaimsPrincipal principal,
            UserManager<MerchantUser> users, MembershipService memberships, CancellationToken ct) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null) return Results.Unauthorized();
            var result = await memberships.AcceptAsync(user.Id, user.Email!, request.Token, ct);
            return result.Value is { } accepted ? Results.Ok(accepted) : ToProblem(result);
        }).RequireAuthorization().WithTags("Team");

        return app;
    }

    private static IResult ToProblem<T>(Result<T> result) => result.Forbidden
        ? Results.Problem(result.Error, statusCode: StatusCodes.Status403Forbidden)
        : Results.ValidationProblem(new Dictionary<string, string[]> { ["request"] = [result.Error!] });
}
