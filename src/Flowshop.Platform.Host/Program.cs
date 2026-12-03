using System.Text.Json.Serialization;
using Flowshop.Modules.Catalog;
using Flowshop.Modules.Identity;
using Flowshop.Modules.Identity.Authorization;
using Flowshop.Modules.Tenancy;
using Flowshop.Platform.Host;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddTenancyModule(builder.Configuration);
builder.Services.AddCatalogModule(builder.Configuration);
builder.Services.AddIdentityModule(builder.Configuration);

// The dashboard (Next.js) calls this API with the auth cookie, so CORS must allow credentials
// from exactly that origin (never "*").
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration["PlatformWebOrigin"] ?? "http://localhost:3000")
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()));

var app = builder.Build();

if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.UseCors();
app.UseAuthentication();
app.UseStoreAccess();   // X-Flowshop-Store header → membership check → tenant + role claim
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapIdentityModuleEndpoints();
app.MapTenancyEndpoints();
app.MapOnboardingEndpoints();
app.MapCatalogEndpoints().RequireAuthorization(StorePolicies.Member);

await DevDatabase.PrepareAsync(app);
app.Run();

public partial class Program; // for integration tests (WebApplicationFactory)
