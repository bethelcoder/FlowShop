# Commerce

A multi-store e-commerce platform for South Africa: shared .NET backend, Liquid storefront themes, Next.js platform site.

> `Commerce` is a placeholder name. Rename the solution and namespaces once the brand is chosen.

## Layout

```
src/
  BuildingBlocks/          tenant context, RLS session interceptor, ITenantOwned
  Modules/
    Tenancy/               stores (tenants), subdomain rules, host → store resolver, onboarding API
    Catalog/               products (tenant-owned, EF filter + Postgres RLS)
    Themes/                Liquid rendering with Fluid (allow-listed drops, step/recursion limits)
  Commerce.Platform.Host/  admin/onboarding API (port 5100)
  Commerce.Storefront.Host/ shopper-facing stores, resolved by host name (port 5200)
themes/starter/            first theme: layout, templates, snippets, assets
web/platform/              Next.js marketing site + sign-up (admin dashboard comes next)
tests/                     unit tests + module-boundary architecture tests
db/init/                   creates the non-superuser app role in local Postgres
```

## How stores are kept apart

1. **Storefront:** the store is chosen only from the host name (`demo.shops.localhost`).
2. **EF Core:** `CatalogDbContext` filters every query by the current store and stamps `TenantId` on insert.
3. **Postgres row-level security:** each connection sets `app.tenant_id`, and RLS policies only return that store's rows.
   The apps connect as `commerce_app`, which is not a superuser and does not own the tables, so RLS always applies.

## Run it locally

Requirements: .NET 10 SDK, Node 22+, Docker Desktop (running).

```powershell
docker compose up -d
```

```powershell
dotnet run --project src/Commerce.Platform.Host
```

In development the Platform host applies migrations (as the admin DB user) and seeds a **Demo Boutique** store.

```powershell
dotnet run --project src/Commerce.Storefront.Host
```

Open http://demo.shops.localhost:5200. Chrome and Edge resolve `*.localhost` to your machine automatically.

```powershell
cd web/platform; copy .env.example .env.local; npm run dev
```

Open http://localhost:3000/signup to create a store, then visit it at `http://<address>.shops.localhost:5200`.

### Try the admin API

API reference (dev): http://localhost:5100/openapi/v1.json. Until sign-in exists, pick the store with the
dev-only `X-Store-Id` header:

```powershell
Invoke-RestMethod -Method Post http://localhost:5100/api/catalog/products -Headers @{ "X-Store-Id" = "<store id>" } -ContentType application/json -Body '{"title":"Veldskoen","priceCents":79900}'
```

## Tests

```powershell
dotnet test Commerce.slnx
```

## Adding a migration

```powershell
dotnet ef migrations add <Name> --context CatalogDbContext --project src/Modules/Catalog/Commerce.Modules.Catalog --startup-project src/Commerce.Platform.Host --output-dir Persistence/Migrations
```

Every new tenant-owned table needs its own RLS policy and grants in its migration (copy `InitialCatalog`).

## Next steps (from the build plan)

- **Phase 1 – Auth:** ASP.NET Core Identity + OpenIddict for merchants (MFA, staff roles); replace the `X-Store-Id` header with the signed-in merchant's store claim.
- **Integration tests:** Testcontainers + Postgres to prove the RLS layer (the unit tests cover the EF layer only).
- **Phase 2 – Onboarding wizard** in Next.js: theme pick → first product → payments → delivery → go live.
- **Phase 3–4:** collections, variants, images, cart/checkout with PayFast, Yoco, Ozow and PayShap, VAT invoices.
- **Production:** run migrations from CI/CD, not on startup; output caching/CDN for storefront pages; custom domains with automatic TLS.

## Licensing note

Built from scratch. Do not copy, port or adapt code from Virto Commerce (its licence treats SaaS use as distribution).
Fluid (MIT) is used for Liquid templating.
