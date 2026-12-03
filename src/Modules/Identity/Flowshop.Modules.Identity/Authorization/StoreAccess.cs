using System.Security.Claims;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Identity.Application;
using Flowshop.Modules.Identity.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace Flowshop.Modules.Identity.Authorization;

public static class StorePolicies
{
    /// <summary>Signed in and a member of the store named in the X-Flowshop-Store header.</summary>
    public const string Member = "store:member";
    /// <summary>Owner or Admin of that store.</summary>
    public const string Admin = "store:admin";
    /// <summary>Owner of that store.</summary>
    public const string Owner = "store:owner";

    public const string StoreHeader = "X-Flowshop-Store";
    public const string RoleClaim = "flowshop:store_role";
    public const string StoreClaim = "flowshop:store_id";

    public static AuthorizationBuilder AddStorePolicies(this AuthorizationBuilder builder) => builder
        .AddPolicy(Member, p => p.RequireAuthenticatedUser().RequireClaim(RoleClaim))
        .AddPolicy(Admin, p => p.RequireAuthenticatedUser().RequireClaim(RoleClaim, nameof(StoreRole.Owner), nameof(StoreRole.Admin)))
        .AddPolicy(Owner, p => p.RequireAuthenticatedUser().RequireClaim(RoleClaim, nameof(StoreRole.Owner)));

    public static Guid? CurrentStoreId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(StoreClaim), out var id) ? id : null;

    public static StoreRole? CurrentStoreRole(this ClaimsPrincipal user) =>
        Enum.TryParse<StoreRole>(user.FindFirstValue(RoleClaim), out var role) ? role : null;

    public static Guid? UserId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}

/// <summary>
/// Runs after authentication. When a request names a store (X-Flowshop-Store header), checks that the
/// signed-in merchant is a member of it. Only then does it set the tenant for the request and add the
/// store role as a claim for the policies above. A store the user doesn't belong to → 403, nothing set.
/// </summary>
public sealed class StoreAccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, MembershipService memberships, TenantContext tenant)
    {
        if (!context.Request.Headers.TryGetValue(StorePolicies.StoreHeader, out var header))
        {
            await next(context);
            return;
        }

        if (!Guid.TryParse(header.ToString(), out var storeId))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { error = $"{StorePolicies.StoreHeader} must be a store id." });
            return;
        }

        if (context.User.UserId() is not { } userId)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var role = await memberships.GetRoleAsync(userId, storeId, context.RequestAborted);
        if (role is null)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "You don't have access to this store." });
            return;
        }

        tenant.SetTenant(storeId);
        context.User.AddIdentity(new ClaimsIdentity(
        [
            new Claim(StorePolicies.StoreClaim, storeId.ToString()),
            new Claim(StorePolicies.RoleClaim, role.Value.ToString()),
        ]));

        await next(context);
    }
}

/// <summary>DEVELOPMENT: writes emails (confirm, reset password) to the log instead of sending them.</summary>
public sealed class LogEmailSender(ILogger<LogEmailSender> logger) : IEmailSender<MerchantUser>
{
    public Task SendConfirmationLinkAsync(MerchantUser user, string email, string confirmationLink) => Log(email, "Confirm your email", confirmationLink);
    public Task SendPasswordResetLinkAsync(MerchantUser user, string email, string resetLink) => Log(email, "Reset your password", resetLink);
    public Task SendPasswordResetCodeAsync(MerchantUser user, string email, string resetCode) => Log(email, "Password reset code", resetCode);

    private Task Log(string email, string subject, string body)
    {
        logger.LogInformation("[dev email] To: {Email} | {Subject} | {Body}", email, subject, body);
        return Task.CompletedTask;
    }
}
