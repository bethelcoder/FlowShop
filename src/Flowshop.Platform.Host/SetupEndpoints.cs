using System.Diagnostics.Metrics;
using System.Security.Claims;
using Flowshop.BuildingBlocks.Storage;
using Flowshop.BuildingBlocks.Storefront;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Identity.Authorization;
using Flowshop.Modules.Payments.Application;
using Flowshop.Modules.Shipping.Application;
using Flowshop.Modules.Tenancy.Application;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Themes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;

namespace Flowshop.Platform.Host;

public sealed class StorefrontOptions
{
    /// <summary>Public address of a store. {subdomain} is replaced. Production: https://{subdomain}.myflowshop.co.za</summary>
    public string UrlTemplate { get; set; } = "http://{subdomain}.shops.localhost:5200";
    public string UrlFor(string subdomain) => UrlTemplate.Replace("{subdomain}", subdomain, StringComparison.Ordinal);

    /// <summary>Address of a merchant's own domain. {domain} is replaced. Development: http://{domain}:5200</summary>
    public string CustomDomainUrlTemplate { get; set; } = "https://{domain}";

    /// <summary>The store's own domain when one is live, otherwise its subdomain address.</summary>
    public string UrlFor(StoreInfo store) => store.PrimaryDomain is { } domain
        ? CustomDomainUrlTemplate.Replace("{domain}", domain, StringComparison.Ordinal)
        : UrlFor(store.Subdomain);
}

public sealed record SetupStep(string Key, string Title, bool Done);
public sealed record SetupStatus(Guid StoreId, string Status, IReadOnlyList<SetupStep> Steps, bool CanGoLive,
    string StoreUrl, string PreviewUrl, DateTimeOffset CreatedAt, DateTimeOffset? WentLiveAt);
public sealed record ChooseThemeRequest(string Theme, Dictionary<string, string?>? Settings);
public sealed record StoreThemeDto(string Theme, IReadOnlyDictionary<string, string> Settings, bool Chosen);
public sealed record UploadedImage(string Url);

/// <summary>
/// Phase 2 onboarding: look (theme) → first product → payments → delivery → go live.
/// The checklist is computed from each module's own data, so it can never drift out of sync.
/// </summary>
public static class SetupEndpoints
{
    private static readonly Meter Meter = new("Flowshop.Onboarding");
    // The number the business cares about: how long from sign-up until a store is open.
    private static readonly Histogram<double> TimeToLive =
        Meter.CreateHistogram<double>("flowshop.onboarding.time_to_live", unit: "h", description: "Hours from store creation to going live");
    private static readonly Counter<long> WentLive = Meter.CreateCounter<long>("flowshop.onboarding.went_live");

    public static IEndpointRouteBuilder MapSetupEndpoints(this IEndpointRouteBuilder app)
    {
        var setup = app.MapGroup("/api/onboarding").WithTags("Onboarding").RequireAuthorization(StorePolicies.Member);

        setup.MapGet("/", async (ClaimsPrincipal user, IServiceProvider sp, CancellationToken ct) =>
            await StatusAsync(user.CurrentStoreId()!.Value, sp, ct) is { } status ? Results.Ok(status) : Results.NotFound());

        setup.MapPost("/go-live", async (ClaimsPrincipal user, IServiceProvider sp, StoreService stores,
            IOutputCacheStore pages, ILogger<SetupStatus> logger, CancellationToken ct) =>
        {
            var storeId = user.CurrentStoreId()!.Value;
            var status = await StatusAsync(storeId, sp, ct);
            if (status is null) return Results.NotFound();
            if (!status.CanGoLive)
            {
                var missing = status.Steps.Where(s => !s.Done).Select(s => s.Title).ToArray();
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["setup"] = ["Finish these first: " + string.Join(", ", missing)] });
            }

            var (store, error) = await stores.GoLiveAsync(storeId, ct);
            if (store is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["setup"] = [error!] });

            var hours = (store.WentLiveAt!.Value - store.CreatedAt).TotalHours;
            TimeToLive.Record(hours);
            WentLive.Add(1);
            logger.LogInformation("Store {StoreId} went live {Hours:F1} hours after sign-up", storeId, hours);

            await pages.EvictByTagAsync(StorefrontPages.Tag(storeId), ct);
            return Results.Ok(await StatusAsync(storeId, sp, ct));
        }).RequireAuthorization(StorePolicies.Admin);

        // ---- Look: theme + settings
        app.MapGet("/api/themes", (ThemeCatalog themes) => Results.Ok(themes.List()))
            .WithTags("Themes").RequireAuthorization(StorePolicies.Member);

        var theme = app.MapGroup("/api/store/theme").WithTags("Themes").RequireAuthorization(StorePolicies.Member);

        theme.MapGet("/", async (ClaimsPrincipal user, StoreService stores, ThemeCatalog themes, IBlobStorage storage, CancellationToken ct) =>
        {
            var store = await stores.FindAsync(user.CurrentStoreId()!.Value, ct);
            if (store is null) return Results.NotFound();
            var manifest = themes.Find(store.ThemeName);
            var values = manifest is null
                ? store.ThemeSettings
                : themes.Validate(manifest, store.ThemeSettings.ToDictionary(kv => kv.Key, kv => (string?)kv.Value), storage.IsOwnPublicUrl).Values;
            return Results.Ok(new StoreThemeDto(store.ThemeName, values, store.ThemeChosen));
        });

        theme.MapPut("/", async (ChooseThemeRequest request, ClaimsPrincipal user, StoreService stores, ThemeCatalog themes,
            IBlobStorage storage, IOutputCacheStore pages, CancellationToken ct) =>
        {
            var manifest = themes.Find(request.Theme ?? "");
            if (manifest is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["theme"] = ["Pick one of the themes."] });

            var result = themes.Validate(manifest, request.Settings, storage.IsOwnPublicUrl);
            if (!result.IsValid) return Results.ValidationProblem(new Dictionary<string, string[]> { ["settings"] = result.Errors.ToArray() });

            var storeId = user.CurrentStoreId()!.Value;
            var store = await stores.ChooseThemeAsync(storeId, manifest.Id, result.Values, ct);
            if (store is null) return Results.NotFound();
            await pages.EvictByTagAsync(StorefrontPages.Tag(storeId), ct);
            return Results.Ok(new StoreThemeDto(store.ThemeName, result.Values, true));
        }).RequireAuthorization(StorePolicies.Admin);

        // ---- Images (product photos, logos). Checked by content, stored under the store's own prefix.
        // Antiforgery is off because this API is cookie + custom-header (X-Flowshop-Store) only: browsers
        // can't send that header cross-site without a CORS preflight, which only the dashboard origin passes.
        app.MapPost("/api/store/images", async (IFormFile file, ClaimsPrincipal user, IBlobStorage storage, CancellationToken ct) =>
        {
            if (file.Length is 0 or > ImageFiles.MaxBytes)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Images must be under 5 MB."] });

            await using var stream = new MemoryStream();
            await file.CopyToAsync(stream, ct);
            var kind = ImageFiles.Detect(stream.GetBuffer().AsSpan(0, (int)Math.Min(stream.Length, 16)));
            if (kind is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Use a JPG, PNG or WebP image."] });

            stream.Position = 0;
            var key = $"stores/{user.CurrentStoreId()!.Value:N}/images/{Guid.CreateVersion7():N}.{kind.Value.Extension}";
            var url = await storage.PutPublicAsync(key, stream, kind.Value.ContentType, ct);
            return Results.Ok(new UploadedImage(url));
        })
        .WithTags("Images")
        .RequireAuthorization(StorePolicies.Member)
        .DisableAntiforgery()
        .WithMetadata(new RequestSizeLimitAttribute(ImageFiles.MaxBytes + 64 * 1024));

        return app;
    }

    private static async Task<SetupStatus?> StatusAsync(Guid storeId, IServiceProvider sp, CancellationToken ct)
    {
        var store = await sp.GetRequiredService<StoreService>().FindAsync(storeId, ct);
        if (store is null) return null;

        // Sequential on purpose: each service uses its own DbContext, but they share this request's scope.
        var products = await sp.GetRequiredService<ProductService>().CountAsync(ct);
        var payments = await sp.GetRequiredService<PaymentMethodService>().CountEnabledAsync(ct);
        var delivery = await sp.GetRequiredService<DeliveryMethodService>().CountEnabledAsync(ct);

        SetupStep[] steps =
        [
            new("theme", "Choose your look", store.ThemeChosen),
            new("product", "Add your first product", products > 0),
            new("payments", "Set up payments", payments > 0),
            new("delivery", "Set up delivery", delivery > 0),
        ];

        var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorefrontOptions>>().Value;
        var storeUrl = options.UrlFor(store);
        var preview = sp.GetRequiredService<PreviewTokens>().Create(store.Id);
        return new SetupStatus(store.Id, store.Status, steps,
            CanGoLive: store.Status == "Onboarding" && steps.All(s => s.Done),
            storeUrl, $"{storeUrl}/__preview?token={Uri.EscapeDataString(preview)}",
            store.CreatedAt, store.WentLiveAt);
    }
}
