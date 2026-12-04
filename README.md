# Flowshop

Online stores for South Africa: a shared .NET backend, Liquid storefront themes, and a Next.js merchant dashboard.

## Layout

```
src/
  BuildingBlocks/
    Flowshop.BuildingBlocks/ tenant context, RLS helpers, outbox, email layout, blob storage, preview tokens
    Flowshop.ServiceDefaults/ OpenTelemetry, Redis (HybridCache, page cache, invalidation), Data Protection, health checks
  Modules/
    Tenancy/                 stores (tenants), subdomains, host → store resolver (cached), go-live
    Identity/                merchant accounts, 2FA, store memberships, roles, staff invitations
    Catalog/                 products, variants, stock, collections, SEO fields (EF filter + Postgres RLS)
    Themes/                  Liquid rendering with Fluid, theme catalog + settings schemas
    Payments/                PayFast, Yoco, Ozow, bank transfer: the merchant's own accounts, secrets encrypted
    Shipping/                delivery options: courier, pickup point, collection
    Orders/                  carts, orders, per-store order numbers, payment events, VAT invoices
    Notifications/           sends emails from the outbox (SMTP)
  Flowshop.Platform.Host/    merchant API + background worker (port 5100); `migrate` command
  Flowshop.Storefront.Host/  shopper-facing stores, resolved by host name (port 5200); Redis page cache
themes/starter, themes/boutique   Liquid themes; config/theme.json declares each theme's settings
web/platform/                Next.js: landing, sign-up, sign-in, invites, setup wizard, products, collections, orders, settings
tests/                       unit, module-boundary, integration (in-memory API), database (Testcontainers Postgres)
db/                          local Postgres init (non-superuser app role), SeaweedFS S3 config
.github/workflows/ci.yml     build, all tests, dashboard lint/types/build, container images
```

## Architecture (built to scale out)

```
 Next.js dashboard ──► Platform host (API + worker) ──┐
 Shoppers ─► CDN ─► Storefront host (stateless) ──────┤
                                                      ├─► PostgreSQL (one DB, schema per module, RLS per store)
                                                      ├─► Redis (shared cache, page cache, invalidation pub/sub)
                                                      ├─► S3-compatible storage (product photos, logos) + CDN
                                                      └─► SMTP (via the outbox)
```

- **Modular monolith:** one deployable per host; each module owns its schema and talks to others only through
  contracts or messages (enforced by `Flowshop.Architecture.Tests`).
- **Any number of instances:** sessions and protected values use Data Protection keys stored in Postgres;
  caches live in Redis; when a store changes, every instance drops its local copy via Redis pub/sub.
- **Storefront page cache:** pages of live stores are cached in Redis for 5 minutes and evicted by store tag the
  moment a merchant changes a product, theme or goes live.
- **Transactional outbox:** a business change and the messages it causes (emails, "store went live") are saved
  in one transaction. Workers claim batches with `FOR UPDATE SKIP LOCKED`, so many instances never handle a
  message twice. Failures retry with back-off (30 s → 1 h) and give up after 10 attempts.
- **Observability:** OpenTelemetry traces, metrics and logs (ASP.NET Core, HttpClient, Npgsql, outbox,
  `flowshop.onboarding.time_to_live`). Locally they go to the Aspire dashboard at http://localhost:18888.
- **Health:** `/health/live` (process up) and `/health/ready` (Postgres + Redis reachable) for load balancers.
- **Abuse protection:** per-IP rate limits; sign-in endpoints allow 10 attempts a minute.

## Onboarding (Phase 2)

After sign-up the merchant lands on **Dashboard → Setup**, a checklist computed from each module's own data:

1. **Choose your look:** Starter or Boutique, plus theme settings (colour, logo upload, texts, announcement).
   Settings are validated against the theme's schema; logos must be uploaded (no hot-linked images).
2. **Add your first product** with a photo (JPG/PNG/WebP checked by content, max 5 MB) and a rand price (`1 299,00` works).
3. **Set up payments:** PayFast, Yoco, Ozow or bank transfer, on the merchant's own account. Secrets are encrypted
   per store and never sent back to the browser (only `••••1234`).
4. **Set up delivery:** courier, pickup point (Pargo/PUDO style) or collection, with free-delivery thresholds.
5. **Go live** (Owners and Admins). Until then shoppers see an "opening soon" page (`noindex`); the merchant gets a
   2-hour signed preview link. Going live emails the owners and records the time from sign-up to live.

## Catalogue, storefront and checkout (Phases 3 and 4)

**Catalogue.** Products have up to 10 photos (with alt text), up to 3 options (Size, Colour, ...) and up to 100
variants, each with its own price, compare-at price, SKU and optional stock tracking. Status is Active, Draft or
Archived. Collections are ordered lists of products and appear in the theme's menu.

**Storefront** (`Flowshop.Storefront.Host`): `/`, `/collections`, `/collections/all`, `/collections/{handle}?page=`,
`/products/{handle}?variant=`, `/search?q=`, `/cart`, `/sitemap.xml`, `/robots.txt`. Flowshop (not the theme) adds the
meta description, canonical URL, Open Graph tags (WhatsApp/Facebook link previews) and schema.org JSON-LD
(`Product` with offers and stock, `WebSite` with search). Themes get `product.variants`, `product.options`,
`collection`, `collections`, `paginate`, `search` and `cart`.

**Cart and checkout.** The cart cookie holds a random token; only its SHA-256 hash is stored. Every price is read
from the catalogue at checkout, never from the browser. Checkout and order pages are rendered by Flowshop itself
(same safe checkout for every theme), are never cached (`no-store`, `noindex`, `no-referrer`) and every form POST
must come from the store's own origin. Placing an order:

1. reserves stock with one conditional `UPDATE` per line in a transaction (two shoppers can't buy the last item),
2. creates the order with the next per-store number (1001, 1002, ...; one atomic upsert),
3. queues `OrderPlaced` and a delayed `PaymentWindowEnded` in the same transaction,
4. sends the shopper to PayFast (signed form POST), Yoco or Ozow (hosted payment page), or shows bank details.

Unpaid orders cancel themselves and return their stock when the window ends (1 hour for gateways, 72 hours for
EFT). A payment that arrives after that still counts, but the order is flagged for the merchant.

**Payment webhooks:** `POST /api/webhooks/{payfast|yoco|ozow}/{storeId}` on the Platform host. Nothing is trusted
until it is verified: PayFast's signature with the merchant's passphrase **and** PayFast's own server
(`/eng/query/validate`); Yoco's Standard Webhooks HMAC (5-minute window); Ozow's SHA-512 hash. The amount must equal
the order total, and each provider event is stored once (unique index), so retries never pay an order twice.
Set `Payments__WebhookBaseUrl` to the public https address of the Platform API; Yoco's webhook is registered
automatically when a merchant connects Yoco and that address is https.

**Orders in the dashboard:** filter and search, mark EFT orders paid, mark as sent with tracking, cancel (stock goes
back), open the invoice, and a WhatsApp button with a ready-made message.

**Emails** (through the outbox): EFT bank details, payment confirmation, "on its way" with tracking, "cancelled,
not paid in time" to shoppers; new orders to the store's owners and admins.

**VAT invoices.** Prices include VAT. With a VAT number in **Settings → Business details** (10 digits starting
with 4, plus a business address) the invoice is a *Tax Invoice* showing the 15% VAT included
(total × 15/115); otherwise a plain invoice that says the seller isn't VAT-registered.

Known limits:

- **WhatsApp** is a click-to-chat link (`wa.me`) the merchant taps. Automatic WhatsApp messages need the WhatsApp
  Business Platform (Meta business verification and approved templates).
- **PayFast** is checked by unit tests against PayFast's documented signature rules, but not against the live
  sandbox: the shared sandbox merchant (10000100) rejects every signature now, so its passphrase has changed.
  Before going live, create a free account at sandbox.payfast.co.za, set a passphrase, connect it in test mode and
  pay one order end to end (the ITN needs `Payments__WebhookBaseUrl` reachable from the internet, e.g. a tunnel).
- **Yoco and Ozow** follow their public docs and are covered by unit tests (Yoco with the Standard Webhooks test
  vector). Try each with a test account before launch. Ozow's `postpaymentrequest` API is the older of its two APIs.
- Product photos are served at their uploaded size; resizing comes later.

## Moving in, own domains and couriers (Phase 5)

**Import from Shopify or WooCommerce.** Products → *Import from CSV* takes the product export of either platform
(detected from the columns), shows what will happen to every product (create, skip because the URL handle exists,
or problems), and imports on confirmation. Variants, prices, compare-at prices, stock, SEO text, weights and
collections (Shopify *Type*, WooCommerce *Categories*) come across; photos are copied into our storage in the
background (only from public addresses, max 5 MB each, real images only). Limits: 10 MB, 5,000 products per file.

**Custom domains.** Settings → Domains: the merchant adds `www.theirstore.co.za` and gets two DNS records, a TXT
record at `_flowshop.<domain>` proving ownership and a CNAME to `Tenancy:CustomDomainTarget` (A records for bare
domains when `Tenancy:CustomDomainIps` is set). Flowshop checks every 10 minutes for 3 days, then every 6 hours. The
first live domain becomes the store's address and the subdomain redirects to it; if DNS breaks, the store falls back
to its subdomain. A domain belongs to the first store that proves ownership. HTTPS: Caddy with on-demand TLS asks
the storefront's `/__flowshop/tls-allowed?domain=` before getting a certificate (see `deploy/Caddyfile`).

In development, `*.localhost` domains count as verified (`Tenancy:TrustLocalhostDomains`): add `mystore.localhost`,
press *Check now*, and `http://<subdomain>.shops.localhost:5200` redirects to `http://mystore.localhost:5200`.

**Couriers.** Settings → Couriers connects the merchant's **Bob Go** account (API key, encrypted like payment
secrets; sandbox or live) and collection address. A delivery option set to *Live prices from Bob Go* shows the
shopper the services and prices the merchant configured in Bob Go for their address (*Get delivery prices* at
checkout). The price is quoted again when the order is placed, and the shopper is told if it changed. If Bob Go
can't be reached, the option's own flat price is used, so checkout never breaks. Products have an optional weight
(Shopify *Variant Grams* and WooCommerce *Weight (kg)* are imported), with a store-wide default.

A delivery option set to **Pargo** lets shoppers pick a Pargo point on Pargo's map (needs the merchant's Pargo map
token); the point's code and address go on the order. Without a token or JavaScript, shoppers type the point.

To try live prices locally without a Bob Go account, point the sandbox URL at any stand-in that answers
`POST /v2/rates-at-checkout`: `Shipping__BobGoSandboxUrl=http://127.0.0.1:8098` on both hosts.

Known limits: parcels aren't booked with Bob Go yet (the merchant books in Bob Go); Bob Go and Pargo follow their
public docs and are covered by tests against recorded shapes, so try a real sandbox key and Pargo token before launch.

## Merchant sign-in and access (Phase 1)

- **Accounts:** ASP.NET Core Identity. The dashboard signs in with an **HttpOnly cookie** (`flowshop.auth`),
  so no tokens are exposed to browser JavaScript. Passwords: at least 10 characters (length over
  composition rules); 5 failed attempts lock the account for 15 minutes.
- **Two-step sign-in (TOTP):** set up under Dashboard → Security with any authenticator app; recovery codes included.
- **Forgot password:** "Forgot your password?" on the sign-in page emails a link to `/reset-password`. The link
  works once, for one hour, and also confirms the email address and lifts a lockout. The answer is the same
  whether or not the account exists, and an address gets at most one reset email every two minutes.
  A reset or change emails "your password was changed" and signs out other browsers within five minutes
  (two-step sign-in is still required afterwards).
- **Email confirmation:** sign-up emails a link to `/confirm-email` (valid 24 hours). Merchants can work before
  confirming; the dashboard shows a banner with "Send the link again" until they do.
- **Change password:** Dashboard → Security. This browser stays signed in.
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
  SHA-256 hash of the token is stored. The invite is emailed (via the outbox); the link is also shown in the dashboard.

### API (Platform host)

| Endpoint | Purpose |
|---|---|
| `POST /api/auth/register`, `POST /api/auth/login?useCookies=true` | create account, sign in (send `twoFactorCode` when asked) |
| `POST /api/auth/logout`, `GET /api/me` | sign out, current user + memberships |
| `POST /api/auth/manage/2fa` | 2FA status / enable / disable |
| `POST /api/auth/password/forgot`, `POST /api/auth/password/reset` | email a reset link, set a new password with it |
| `POST /api/auth/password/change` | change password while signed in |
| `GET /api/auth/confirmEmail`, `POST /api/auth/resendConfirmationEmail` | confirm an email address, send the link again |
| `POST /api/stores`, `GET /api/stores/mine` | create a store (you become Owner), list your stores |
| `GET/POST /api/team/...`, `POST /api/invitations/accept` | members, invitations |
| `GET/POST /api/catalog/products` | products of the store in `X-Flowshop-Store` |
| `GET /api/onboarding`, `POST /api/onboarding/go-live` | setup checklist, open the store |
| `GET /api/themes`, `GET/PUT /api/store/theme`, `POST /api/store/images` | themes, theme settings, image upload |
| `GET /api/payments/providers`, `GET/PUT/DELETE /api/payments/methods/{provider}` | payment gateways |
| `GET/POST/PUT/DELETE /api/delivery/methods` | delivery options |

## How stores are kept apart

1. **Dashboard/API:** membership check on every store-scoped request (above).
2. **Storefront:** the store is chosen only from the host name (`demo.shops.localhost`).
3. **EF Core:** module DbContexts filter every query by the current store and stamp `TenantId` on insert.
4. **Postgres row-level security:** each connection sets `app.tenant_id`; RLS policies only return that store's rows.
   The apps connect as `flowshop_app`, which is not a superuser and does not own the tables, so RLS always applies.

## Run it locally

Requirements: .NET 10 SDK, Node 22+, Docker Desktop (running).

```powershell
docker compose up -d
```

| Service | Address | Notes |
|---|---|---|
| PostgreSQL 17 | localhost:**5433** | not 5432, so it doesn't clash with a local Postgres |
| Redis 8 | localhost:**6380** | |
| SeaweedFS (S3) | http://localhost:8333 | product photos and logos |
| Mailpit | http://localhost:8025 | every email the app sends lands here |
| Aspire dashboard | http://localhost:18888 | traces, metrics and logs |

```powershell
dotnet run --project src/Flowshop.Platform.Host
```

In development the Platform host applies migrations (as the admin DB user), creates the storage bucket and seeds a
live **Demo Boutique** store (no owner; create your own store to try the dashboard).

```powershell
dotnet run --project src/Flowshop.Storefront.Host
```

```powershell
cd web/platform; copy .env.example .env.local; npm run dev
```

1. Open http://localhost:3001/signup (port 3001, so it doesn't clash with other projects on 3000), create an account and store. You land in the setup wizard.
2. Work through the steps, use **Preview store**, then **Go live**. The store is at
   `http://<address>.shops.localhost:5200` (Chrome and Edge resolve `*.localhost` automatically).
3. Check http://localhost:8025 for the "your store is live" email.
4. Team → invite a colleague; Security → turn on two-step sign-in.

API reference (dev): http://localhost:5100/openapi/v1.json

## Tests

```powershell
dotnet test Flowshop.slnx
```

Docker must be running: `Flowshop.DatabaseTests` starts a throwaway Postgres 17 with Testcontainers, runs the real
migrations and connects as the non-superuser app role. It proves that:

- every table with a `TenantId` has forced row-level security (a new table without a policy fails the build);
- a store can't read, change, delete or move another store's rows, even with EF filters turned off or raw SQL;
- payment secrets are stored encrypted;
- parallel outbox workers handle each message exactly once, and failures are kept and retried;
- 20 shoppers racing for 5 items never oversell, and a multi-line reservation is all-or-nothing;
- order numbers stay unique and sequential per store under load;
- the same payment webhook delivered 5 times at once pays the order once (one `OrderPaid` message).

`Flowshop.IntegrationTests` run the real Platform API in memory: sign-in, store access, roles, invitations, the
whole onboarding flow, signed PayFast notifications, the merchant's order actions and business details, CSV
import, custom domains (with a fake DNS) and courier settings and quotes (with a fake Bob Go).
`Flowshop.UnitTests` cover the PayFast, Yoco and Ozow signatures, VAT, invoices, carts, orders, variants, the
Shopify/WooCommerce CSV readers, domain rules and the Bob Go client.

## Adding a migration

```powershell
dotnet ef migrations add <Name> --context CatalogDbContext --project src/Modules/Catalog/Flowshop.Modules.Catalog --startup-project src/Flowshop.Platform.Host --output-dir Persistence/Migrations
```

Every new tenant-owned table needs `RowLevelSecurity.EnableForTable(...)` in its migration (copy `InitialCatalog`);
other tables the app uses need `RowLevelSecurity.GrantToApp(...)`.


## Deploying

Three images, built by CI (`docker build` from the repo root for the .NET hosts):

| Image | Dockerfile | Scale |
|---|---|---|
| `flowshop-platform` | `src/Flowshop.Platform.Host/Dockerfile` | 2+ instances; also runs the outbox workers |
| `flowshop-storefront` | `src/Flowshop.Storefront.Host/Dockerfile` | stateless, scale freely behind a CDN |
| `flowshop-web` | `web/platform/Dockerfile` (build args `NEXT_PUBLIC_API_URL`, `NEXT_PUBLIC_STORE_ROOT`) | stateless |

Once per deploy, before new instances start (CI/CD step or a job):

```powershell
docker run --rm -e Migrations__AdminConnectionString="<admin connection string>" -e ConnectionStrings__Flowshop="<app connection string>" flowshop-platform migrate
```

Settings (environment variables; `__` = nesting):

- `ConnectionStrings__Flowshop` as the `flowshop_app` role (create it like `db/init`), `ConnectionStrings__Redis`.
  Add `Gss Encryption Mode=Disable` to Postgres connection strings in containers to skip a harmless Kerberos warning.
- `Storage__ServiceUrl`, `Storage__Bucket`, `Storage__AccessKey`, `Storage__SecretKey`, `Storage__PublicBaseUrl` (CDN URL).
- `Smtp__Host`, `Smtp__UserName`, `Smtp__Password`, `Smtp__FromAddress`.
- `OTEL_EXPORTER_OTLP_ENDPOINT` for traces/metrics/logs (e.g. Azure Monitor or Grafana via an OTel collector).
- `ForwardedHeaders__Enabled=true` and `ForwardedHeaders__KnownNetworks__0=<load balancer subnet>` behind a proxy.
- `PlatformWebOrigin` (dashboard URL, for CORS), `Storefront__UrlTemplate`, `Tenancy__RootDomain`.
- `Payments__WebhookBaseUrl`: the public https URL of the Platform API, for payment notifications.
- Custom domains: `Tenancy__CustomDomainTarget` (e.g. `domains.myflowshop.co.za`), `Tenancy__CustomDomainIps__0`
  (the front door's public IPs, for bare domains), `Storefront__CustomDomainUrlTemplate` (default `https://{domain}`).
  Put Caddy (or another proxy with on-demand TLS) in front of the storefront; `deploy/Caddyfile` is a starting point.

Suggested hosting: Azure South Africa North (Container Apps, Azure Database for PostgreSQL Flexible Server,
Azure Cache for Redis, Blob Storage through an S3-compatible gateway or a later Azure Blob adapter, Front Door CDN).
Keeping data in South Africa helps with POPIA.

## Next steps

- Test PayFast, Yoco and Ozow end to end with real sandbox/test accounts (see the known limits above).
- Image resizing (thumbnails, WebP) for faster pages on mobile data.
- Refunds through the gateways' APIs (today the merchant refunds in their PayFast/Yoco/Ozow account).
- Book parcels with Bob Go from the order page (waybills, tracking numbers filled in automatically).
- Try Bob Go with a sandbox key and Pargo with a real map token before launch (see Phase 5's known limits).
- A Redis-backed rate limiter if exact global limits across many instances are needed.

## Licensing note

Built from scratch. Do not copy, port or adapt code from Virto Commerce (its licence treats SaaS use as distribution).
Fluid (MIT) is used for Liquid templating; qrcode.react (ISC) for 2FA QR codes; MailKit (MIT) for email;
AWSSDK.S3 (Apache-2.0) for storage; DnsClient (Apache-2.0) for domain checks; OpenTelemetry (Apache-2.0); Testcontainers (MIT) in tests.
