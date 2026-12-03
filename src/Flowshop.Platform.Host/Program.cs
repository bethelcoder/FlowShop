using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog;
using Flowshop.Modules.Tenancy;
using Flowshop.Platform.Host;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddTenancyModule(builder.Configuration);
builder.Services.AddCatalogModule(builder.Configuration);
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.WithOrigins(builder.Configuration["PlatformWebOrigin"] ?? "http://localhost:3000").AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.UseCors();

// DEV ONLY: picks the store from an X-Store-Id header so the admin API can be tried before sign-in exists.
// Phase 1 replaces this with the store claim of the signed-in merchant, checked against their memberships.
app.Use(async (context, next) =>
{
    if (context.Request.Headers.TryGetValue("X-Store-Id", out var value) && Guid.TryParse(value, out var storeId))
        context.RequestServices.GetRequiredService<TenantContext>().SetTenant(storeId);
    await next();
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapTenancyEndpoints();
app.MapCatalogEndpoints();

await DevDatabase.PrepareAsync(app);
app.Run();
