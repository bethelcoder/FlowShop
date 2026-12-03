namespace Flowshop.Modules.Catalog.Contracts;

public sealed record ProductDto(
    Guid Id,
    string Title,
    string Handle,
    string? Description,
    long PriceCents,
    long? CompareAtPriceCents,
    string? ImageUrl);

public sealed record CreateProductRequest(string Title, long PriceCents, string? Description, string? ImageUrl, string? Handle);
