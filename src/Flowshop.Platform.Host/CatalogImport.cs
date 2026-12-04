using Flowshop.BuildingBlocks.Messaging;
using Flowshop.BuildingBlocks.Net;
using Flowshop.BuildingBlocks.Storage;
using Flowshop.BuildingBlocks.Storefront;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Application.Import;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Persistence;
using Flowshop.Modules.Identity.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;

namespace Flowshop.Platform.Host;

/// <summary>
/// Shopify/WooCommerce product import: the upload endpoint, and the background job that copies each
/// product's photos from the old store into our storage.
/// </summary>
public static class CatalogImport
{
    public const string HttpClientName = "remote-images";

    public static IServiceCollection AddCatalogImport(this IServiceCollection services, IConfiguration configuration, IHostEnvironment env)
    {
        // Only a developer's machine may fetch from private addresses (to test with a local file server).
        var allowPrivate = env.IsDevelopment() && configuration.GetValue("Import:AllowPrivateNetworks", false);
        services.AddHttpClient(HttpClientName, c =>
            {
                c.Timeout = TimeSpan.FromSeconds(30);
                c.DefaultRequestHeaders.UserAgent.ParseAdd("FlowshopImageImport/1.0");
            })
            .ConfigurePrimaryHttpMessageHandler(() => PublicOnlyHttp.CreateHandler(allowPrivate));
        services.AddScoped<RemoteImages>();
        services.AddMessageHandler<CopyProductImages, CopyProductImagesHandler>();
        services.AddOutboxProcessor<CatalogDbContext>();
        return services;
    }

    public static IEndpointRouteBuilder MapCatalogImportEndpoints(this IEndpointRouteBuilder app)
    {
        // ?save=false (default) previews; ?save=true imports. Admins only: it can add thousands of products.
        app.MapPost("/api/catalog/import", async (IFormFile file, bool? save, HttpContext http, ProductImportService import,
            IOutputCacheStore pages, CancellationToken ct) =>
        {
            if (file.Length is 0 or > ProductImportService.MaxFileBytes)
                return Invalid("Choose a CSV file under 10 MB.");

            await using var stream = new MemoryStream();
            await file.CopyToAsync(stream, ct);
            try
            {
                var report = await import.RunAsync(stream.ToArray(), save == true, ct);
                if (report.Imported && report.Created > 0 && http.User.CurrentStoreId() is { } storeId)
                    await pages.EvictByTagAsync(StorefrontPages.Tag(storeId), ct);
                return Results.Ok(report);
            }
            catch (Exception ex) when (ex is FormatException or CsvTooLargeException)
            {
                return Invalid(ex.Message);
            }
        })
        .WithTags("Catalog")
        .RequireAuthorization(StorePolicies.Admin)
        .DisableAntiforgery() // cookie + X-Flowshop-Store header API, like image uploads (see SetupEndpoints)
        .WithMetadata(new RequestSizeLimitAttribute(ProductImportService.MaxFileBytes + 64 * 1024));
        return app;
    }

    private static IResult Invalid(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [message] });
}

public sealed class RemoteImageException(string message) : Exception(message);

/// <summary>
/// Downloads photos from URLs found in an uploaded file, so it guards against server-side request
/// forgery: http(s) only, every connection (redirects included) must go to a public IP address
/// (<see cref="PublicOnlyHttp"/>), at most 5 MB, and the bytes must really be a JPEG, PNG or WebP.
/// </summary>
public sealed class RemoteImages(IHttpClientFactory clients)
{
    public async Task<(byte[] Bytes, string ContentType, string Extension)> DownloadAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new RemoteImageException("not an http(s) link");

        using var response = await clients.CreateClient(CatalogImport.HttpClientName)
            .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new RemoteImageException($"the old store answered {(int)response.StatusCode}");
        if (response.Content.Headers.ContentLength > ImageFiles.MaxBytes) throw new RemoteImageException("bigger than 5 MB");

        await using var body = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > ImageFiles.MaxBytes) throw new RemoteImageException("bigger than 5 MB");
        }

        var bytes = buffer.ToArray();
        var kind = ImageFiles.Detect(bytes.AsSpan(0, Math.Min(bytes.Length, 16)))
            ?? throw new RemoteImageException("not a JPG, PNG or WebP image");
        return (bytes, kind.ContentType, kind.Extension);
    }
}

/// <summary>
/// Copies an imported product's photos. A photo that can't be fetched is skipped (and logged): the
/// merchant can upload it by hand. Storage being down throws, so the whole message is retried later.
/// </summary>
public sealed class CopyProductImagesHandler(TenantContext tenant, ProductService products, RemoteImages remote,
    IBlobStorage storage, IOutputCacheStore pages, ILogger<CopyProductImagesHandler> log) : IMessageHandler<CopyProductImages>
{
    public async Task HandleAsync(CopyProductImages message, CancellationToken ct)
    {
        tenant.SetTenant(message.StoreId);
        var copied = new List<ProductImageDto>();
        foreach (var image in message.Images.Take(ProductService.MaxImages))
        {
            (byte[] Bytes, string ContentType, string Extension) file;
            try
            {
                file = await remote.DownloadAsync(image.Url, ct);
            }
            catch (Exception ex) when (ex is RemoteImageException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                log.LogWarning("Skipped imported photo {Url} for product {ProductId}: {Reason}", image.Url, message.ProductId, ex.Message);
                continue;
            }

            using var stream = new MemoryStream(file.Bytes);
            var key = $"stores/{message.StoreId:N}/images/{Guid.CreateVersion7():N}.{file.Extension}";
            copied.Add(new ProductImageDto(await storage.PutPublicAsync(key, stream, file.ContentType, ct), image.Alt));
        }

        if (copied.Count == 0) return;
        if (await products.AddImagesAsync(message.ProductId, copied, ct))
            await pages.EvictByTagAsync(StorefrontPages.Tag(message.StoreId), ct);
    }
}
