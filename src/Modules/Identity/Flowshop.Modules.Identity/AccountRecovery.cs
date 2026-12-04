using System.Security.Claims;
using System.Text;
using Flowshop.BuildingBlocks.Email;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Identity.Domain;
using Flowshop.Modules.Identity.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Identity;

public sealed record ForgotPasswordRequest(string Email);
public sealed record ResetPasswordRequest(Guid UserId, string Code, string NewPassword);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>Password reset links work for one hour (email confirmation links keep Identity's default of one day).</summary>
public sealed class PasswordResetTokenProviderOptions : DataProtectionTokenProviderOptions
{
    public const string ProviderName = "PasswordReset";

    public PasswordResetTokenProviderOptions()
    {
        Name = ProviderName;
        TokenLifespan = TimeSpan.FromHours(1);
    }
}

public sealed class PasswordResetTokenProvider(
    IDataProtectionProvider dataProtection,
    IOptions<PasswordResetTokenProviderOptions> options,
    ILogger<DataProtectorTokenProvider<MerchantUser>> logger)
    : DataProtectorTokenProvider<MerchantUser>(dataProtection, options, logger);

/// <summary>
/// "Forgot password" for merchants. Unlike Identity's built-in /forgotPassword, this also works for
/// accounts whose email isn't confirmed yet: the link goes to the address on the account, so clicking it
/// proves the merchant owns that address (and confirms it).
/// </summary>
public static class AccountRecovery
{
    /// <summary>One reset email per address every two minutes, so nobody can flood someone's inbox.</summary>
    private static readonly TimeSpan EmailCooldown = TimeSpan.FromMinutes(2);

    public static IEndpointRouteBuilder MapAccountRecoveryEndpoints(this IEndpointRouteBuilder app)
    {
        var password = app.MapGroup("/api/auth/password").WithTags("Auth");

        // Always 202, whether or not the account exists. (Sign-up already reveals whether an email is
        // registered, so this is about not leaking more, plus the inbox-flood guard.)
        password.MapPost("/forgot", async (ForgotPasswordRequest request, UserManager<MerchantUser> users,
            IEmailSender<MerchantUser> email, IMemoryCache recent) =>
        {
            var address = request.Email?.Trim() ?? "";
            if (address.Length is 0 or > 256) return Results.Accepted();

            var user = await users.FindByEmailAsync(address);
            if (user?.Email is null) return Results.Accepted();

            var key = "reset-email:" + user.Id;
            if (recent.TryGetValue(key, out _)) return Results.Accepted();
            recent.Set(key, true, EmailCooldown);

            var token = await users.GeneratePasswordResetTokenAsync(user);
            await email.SendPasswordResetCodeAsync(user, user.Email, Encode(token));
            return Results.Accepted();
        });

        password.MapPost("/reset", async (ResetPasswordRequest request, UserManager<MerchantUser> users,
            FlowshopIdentityDbContext db, TimeProvider clock) =>
        {
            var user = await users.FindByIdAsync(request.UserId.ToString());
            var token = Decode(request.Code);
            if (user is null || token is null) return Expired();

            var result = await users.ResetPasswordAsync(user, token, request.NewPassword ?? "");
            if (!result.Succeeded)
            {
                return result.Errors.Any(e => e.Code == "InvalidToken")
                    ? Expired()
                    : Results.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = result.Errors.Select(e => e.Description).ToArray() });
            }

            // The link reached their inbox, so the address is theirs. A forgotten password usually comes
            // with failed attempts, so lift any lockout too.
            if (!user.EmailConfirmed)
            {
                user.EmailConfirmed = true;
                await users.UpdateAsync(user);
            }
            await users.ResetAccessFailedCountAsync(user);
            await users.SetLockoutEndDateAsync(user, null);

            await TellThemAsync(db, user, clock);
            return Results.NoContent();
        });

        // Identity's /manage/info can change a password too, but it leaves this browser's cookie with the
        // old security stamp, so the merchant would be signed out minutes later. This re-issues the cookie.
        password.MapPost("/change", async (ChangePasswordRequest request, ClaimsPrincipal principal,
            UserManager<MerchantUser> users, SignInManager<MerchantUser> signIn, FlowshopIdentityDbContext db, TimeProvider clock) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null) return Results.Unauthorized();

            var result = await users.ChangePasswordAsync(user, request.CurrentPassword ?? "", request.NewPassword ?? "");
            if (!result.Succeeded)
            {
                var field = result.Errors.Any(e => e.Code == "PasswordMismatch") ? "currentPassword" : "newPassword";
                var messages = field == "currentPassword"
                    ? ["Your current password isn't right."]
                    : result.Errors.Select(e => e.Description).ToArray();
                return Results.ValidationProblem(new Dictionary<string, string[]> { [field] = messages });
            }

            await signIn.RefreshSignInAsync(user); // other browsers are signed out by the new security stamp
            await TellThemAsync(db, user, clock);
            return Results.NoContent();
        }).RequireAuthorization();

        return app;
    }

    private static async Task TellThemAsync(FlowshopIdentityDbContext db, MerchantUser user, TimeProvider clock)
    {
        db.Enqueue(EmailLayout.Build(user.Email!, "Your Flowshop password was changed",
        [
            $"The password for {user.Email} was changed on {clock.GetUtcNow().ToOffset(TimeSpan.FromHours(2)):d MMMM yyyy 'at' HH:mm} (SAST).",
            "If this wasn't you, reset your password right away and turn on two-step sign-in.",
        ]));
        await db.SaveChangesAsync();
    }

    internal static string Encode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    private static string? Decode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 2048) return null;
        try { return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code)); }
        catch (FormatException) { return null; }
    }

    private static IResult Expired() => Results.Problem(
        "This reset link has expired or was already used. Ask for a new one.", statusCode: StatusCodes.Status400BadRequest);
}
