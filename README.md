# Flowshop

Online stores for South Africa: a shared .NET backend, Liquid storefront themes, and a Next.js merchant dashboard.

## Layout

```
src/
  BuildingBlocks/            tenant context, RLS session interceptor, ITenantOwned
  Modules/
    Tenancy/                 stores (tenants), subdomain rules, host → store resolver
    Catalog/                 products (tenant-owned, EF filter + Postgres RLS)
    Themes/                  Liquid rendering with Fluid (allow-listed drops, step/recursion limits)
    Identity/                merchant accounts, 2FA, store memberships, roles, staff invitations
  Flowshop.Platform.Host/    merchant API (port 5100); composes modules, onboarding endpoints
  Flowshop.Storefront.Host/  shopper-facing stores, resolved by host name (port 5200)
themes/starter/              first theme: layout, templates, snippets, assets
web/platform/                Next.js: landing, sign-up, sign-in, invites, dashboard
tests/                       unit, integration (in-memory API) and module-boundary tests
db/init/                     creates the non-superuser app role in local Postgres
```

## Merchant sign-in and access (Phase 1)

- **Accounts:** ASP.NET Core Identity. The dashboard signs in with an **HttpOnly cookie** (`flowshop.auth`),
  so no tokens are exposed to browser JavaScript. Passwords: at least 10 characters (length over
  composition rules); 5 failed attempts lock the account for 15 minutes.
- **Two-step sign-in (TOTP):** set up under Dashboard → Security with any authenticator app; recovery codes included.
- **Stores and roles:** a merchant can belong to many stores, each with a role:
  | Role | Can |
  |---|---|
  | Owner | everything; invite Admins and Staff; remove anyone (but the last owner stays) |
  | Admin | run the store; invite and remove Staff |
  | Staff | products and (later) orders |
- **Which store?** Dashboard calls send `X-Flowshop-Store: <store id>`. `StoreAccessMiddleware` checks the
  signed-in user's membership for that store. Only then does it set the tenant and the role claim that
  the `store:member` / `store:admin` / `store:owner` policies check. Not a member → 403.
- **Invitations:** single-use links, valid 7 days, only work for the invited email address; only a
  SHA-256 hash of the token is stored. Until email sending exists, the inviter copies the link from the
  dashboard (it is also written to the API log in development).

### Auth API (Platform host)

| Endpoint | Purpose |
|---|---|
| `POST /api/auth/register`, `POST /api/auth/login?useCookies=true` | create account, sign in (send `twoFactorCode` when asked) |
| `POST /api/auth/logout`, `GET /api/me` | sign out, current user + memberships |
| `POST /api/auth/manage/2fa` | 2FA status / enable / disable |
| `POST /api/stores`, `GET /api/stores/mine` | create a store (you become Owner), list your stores |
| `GET/POST /api/team/...`, `POST /api/invitations/accept` | members, invitations |
| `GET/POST /api/catalog/products` | products of the store in `X-Flowshop-Store` |

## How stores are kept apart

1. **Dashboard/API:** membership check on every store-scoped request (above).
2. **Storefront:** the store is chosen only from the host name (`demo.shops.localhost`).
3. **EF Core:** module DbContexts filter every query by the current store and stamp `TenantId` on insert.
4. **Postgres row-level security:** each connection sets `app.tenant_id`; RLS policies only return that store's rows.
   The apps connect as `flowshop_app`, which is not a superuser and does not own the tables, so RLS always applies.

## Run it locally

Requirements: .NET 10 SDK, Node 22+, Docker Desktop (running). Postgres runs in Docker on port **5433**
(not 5432) so it doesn't clash with a Postgres installed on your machine.

```powershell
docker compose up -d
```

```powershell
dotnet run --project src/Flowshop.Platform.Host
```

In development the Platform host applies migrations (as the admin DB user) and seeds a **Demo Boutique** store
(no owner; create your own store to try the dashboard).

```powershell
dotnet run --project src/Flowshop.Storefront.Host
```

```powershell
cd web/platform; copy .env.example .env.local; npm run dev
```

1. Open http://localhost:3000/signup, create an account and store. You land in the dashboard.
2. Add products, then click **View store** (`http://<address>.shops.localhost:5200`; Chrome and Edge resolve `*.localhost` automatically).
3. Team → invite a colleague, open the link in another browser profile, create the account, join.
4. Security → turn on two-step sign-in.

API reference (dev): http://localhost:5100/openapi/v1.json

## Tests

```powershell
dotnet test Flowshop.slnx
```

The integration tests run the real Platform API in memory (in-memory databases) and cover sign-in, store
access, roles and invitations. They don't cover Postgres RLS; that needs a Testcontainers suite (next step).

## Adding a migration

```powershell
dotnet ef migrations add <Name> --context CatalogDbContext --project src/Modules/Catalog/Flowshop.Modules.Catalog --startup-project src/Flowshop.Platform.Host --output-dir Persistence/Migrations
```

Every new tenant-owned table needs its own RLS policy and grants in its migration (copy `InitialCatalog`).

## Next steps

- **Testcontainers + Postgres** suite to prove RLS and run the real migrations in CI.
- **Email sending** (invites, confirm email, password reset), then require confirmed emails.
- **Phase 2 – Onboarding wizard:** theme pick → first product → payments → delivery → go live.
- **Phase 3–4:** collections, variants, images, cart/checkout with PayFast, Yoco, Ozow and PayShap, VAT invoices.
- **Later:** OpenIddict (OAuth) when third-party apps or a mobile app need API access; the dashboard keeps cookies.
- **Production:** HTTPS-only cookies, dashboard and API on the same site (e.g. `app.flowshop.co.za` and
  `api.flowshop.co.za`), migrations from CI/CD, CDN/output caching for storefronts, custom domains with automatic TLS.

## Licensing note

Built from scratch. Do not copy, port or adapt code from Virto Commerce (its licence treats SaaS use as distribution).
Fluid (MIT) is used for Liquid templating; qrcode.react (ISC) for 2FA QR codes.
