// Client for the Flowshop Platform API. Sign-in uses an HttpOnly cookie set by the API,
// so every call sends credentials and no token ever touches JavaScript.

export const API_URL = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5100";
export const STORE_ROOT = process.env.NEXT_PUBLIC_STORE_ROOT ?? "shops.localhost:5200";
const STORE_HEADER = "X-Flowshop-Store";

export type StoreRole = "Owner" | "Admin" | "Staff";
export type Membership = { storeId: string; role: StoreRole };
export type Me = { id: string; email: string; emailConfirmed: boolean; twoFactorEnabled: boolean; memberships: Membership[] };
/** storeUrl: where shoppers find the store (its own domain when one is live, otherwise the subdomain). */
export type MyStore = { id: string; name: string; subdomain: string; status: string; role: StoreRole; storeUrl: string };
export type SubdomainAvailability = { subdomain: string; available: boolean; reason: string | null };
export type ProductStatus = "Draft" | "Active" | "Archived";
export type ProductSummary = {
  id: string; title: string; handle: string; status: ProductStatus; priceCents: number; compareAtPriceCents: number | null;
  imageUrl: string | null; variantCount: number; inventory: number | null; available: boolean; updatedAt: string;
};
export type ProductImage = { url: string; alt: string | null };
export type ProductOption = { name: string; values: string[] };
export type Variant = {
  id: string; title: string; option1: string | null; option2: string | null; option3: string | null; priceCents: number;
  compareAtPriceCents: number | null; sku: string | null; trackInventory: boolean; inventoryQuantity: number; available: boolean;
};
export type Product = {
  id: string; title: string; handle: string; description: string | null; status: ProductStatus; priceCents: number;
  compareAtPriceCents: number | null; imageUrl: string | null; seoTitle: string | null; seoDescription: string | null;
  images: ProductImage[]; options: ProductOption[]; variants: Variant[]; collectionIds: string[]; updatedAt: string; available: boolean;
  weightGrams: number | null;
};
export type VariantInput = {
  id: string | null; option1: string | null; option2: string | null; option3: string | null; priceCents: number;
  compareAtPriceCents: number | null; sku: string | null; trackInventory: boolean; inventoryQuantity: number;
};
export type SaveProduct = {
  title: string; priceCents: number; description?: string | null; imageUrl?: string | null; handle?: string | null; status?: ProductStatus;
  seoTitle?: string | null; seoDescription?: string | null; images?: ProductImage[]; options?: ProductOption[]; variants?: VariantInput[];
  compareAtPriceCents?: number | null; sku?: string | null; trackInventory?: boolean; inventoryQuantity?: number; collectionIds?: string[];
  weightGrams?: number | null;
};
export type Collection = {
  id: string; title: string; handle: string; description: string | null; imageUrl: string | null; published: boolean;
  seoTitle: string | null; seoDescription: string | null; productIds: string[]; updatedAt: string;
};
export type SaveCollection = Omit<Collection, "id" | "updatedAt" | "handle"> & { handle?: string | null };
export type Member = { userId: string; email: string; role: StoreRole; joinedAt: string };
export type Invitation = { id: string; email: string; role: StoreRole; expiresAt: string };
export type InvitationCreated = Invitation & { inviteUrl: string };
export type TwoFactorInfo = { sharedKey: string; recoveryCodesLeft: number; recoveryCodes: string[] | null; isTwoFactorEnabled: boolean; isMachineRemembered: boolean };

export class ApiError extends Error {
  constructor(message: string, public status: number, public detail?: string) {
    super(message);
  }
}

async function api<T>(path: string, init: RequestInit & { storeId?: string; json?: unknown } = {}): Promise<T> {
  const headers = new Headers(init.headers);
  if (init.json !== undefined) headers.set("Content-Type", "application/json");
  if (init.storeId) headers.set(STORE_HEADER, init.storeId);

  const res = await fetch(`${API_URL}${path}`, {
    ...init,
    headers,
    credentials: "include",
    body: init.json !== undefined ? JSON.stringify(init.json) : init.body,
  });

  if (res.ok) {
    return (res.status === 204 || res.headers.get("content-length") === "0" ? undefined : await res.json().catch(() => undefined)) as T;
  }

  const problem = await res.json().catch(() => null);
  const firstError = problem?.errors ? Object.values(problem.errors as Record<string, string[]>).flat()[0] : undefined;
  const message = firstError ?? problem?.detail ?? problem?.error ?? problem?.title ?? `Request failed (${res.status})`;
  throw new ApiError(message, res.status, problem?.detail);
}

export const storeUrl = (subdomain: string) => `http://${subdomain}.${STORE_ROOT}`;

// ---- auth ----
export const register = (email: string, password: string) => api<void>("/api/auth/register", { method: "POST", json: { email, password } });

/** Throws ApiError with detail "RequiresTwoFactor" when an authenticator code is needed. */
export const login = (email: string, password: string, code?: { twoFactorCode?: string; twoFactorRecoveryCode?: string }) =>
  api<void>("/api/auth/login?useCookies=true", { method: "POST", json: { email, password, ...code } });

// ---- passwords and email ----
export const forgotPassword = (email: string) => api<void>("/api/auth/password/forgot", { method: "POST", json: { email } });
export const resetPassword = (userId: string, code: string, newPassword: string) =>
  api<void>("/api/auth/password/reset", { method: "POST", json: { userId, code, newPassword } });
export const changePassword = (currentPassword: string, newPassword: string) =>
  api<void>("/api/auth/password/change", { method: "POST", json: { currentPassword, newPassword } });
/** Passes the link's query (userId, code, changedEmail) straight to Identity. */
export const confirmEmail = (query: string) => api<void>(`/api/auth/confirmEmail?${query}`);
export const resendConfirmation = (email: string) => api<void>("/api/auth/resendConfirmationEmail", { method: "POST", json: { email } });

export const logout = () => api<void>("/api/auth/logout", { method: "POST" });
export const getMe = () => api<Me>("/api/me");

// ---- two-factor ----
export const twoFactorStatus = () => api<TwoFactorInfo>("/api/auth/manage/2fa", { method: "POST", json: {} });
export const enableTwoFactor = (twoFactorCode: string) =>
  api<TwoFactorInfo>("/api/auth/manage/2fa", { method: "POST", json: { enable: true, twoFactorCode, resetRecoveryCodes: true } });
export const disableTwoFactor = () => api<TwoFactorInfo>("/api/auth/manage/2fa", { method: "POST", json: { enable: false, resetSharedKey: true } });

// ---- stores ----
export const checkSubdomain = (subdomain: string, signal?: AbortSignal) =>
  api<SubdomainAvailability>(`/api/stores/availability/${encodeURIComponent(subdomain)}`, { signal });
export const createStore = (name: string, subdomain: string) => api<MyStore>("/api/stores", { method: "POST", json: { name, subdomain } });
export const myStores = () => api<MyStore[]>("/api/stores/mine");

// ---- catalog (store-scoped) ----
export const listProducts = (storeId: string, q?: string) =>
  api<ProductSummary[]>(`/api/catalog/products${q ? `?q=${encodeURIComponent(q)}` : ""}`, { storeId });
export const getProduct = (storeId: string, id: string) => api<Product>(`/api/catalog/products/${id}`, { storeId });
export const createProduct = (storeId: string, product: SaveProduct) =>
  api<Product>("/api/catalog/products", { method: "POST", storeId, json: product });
export const updateProduct = (storeId: string, id: string, product: SaveProduct) =>
  api<Product>(`/api/catalog/products/${id}`, { method: "PUT", storeId, json: product });
export const deleteProduct = (storeId: string, id: string) => api<void>(`/api/catalog/products/${id}`, { method: "DELETE", storeId });

export const listCollections = (storeId: string) => api<Collection[]>("/api/catalog/collections", { storeId });
export const saveCollection = (storeId: string, id: string | null, collection: SaveCollection) =>
  api<Collection>(id ? `/api/catalog/collections/${id}` : "/api/catalog/collections", { method: id ? "PUT" : "POST", storeId, json: collection });
export const deleteCollection = (storeId: string, id: string) => api<void>(`/api/catalog/collections/${id}`, { method: "DELETE", storeId });

// ---- orders (store-scoped) ----
export type OrderStatus = "AwaitingPayment" | "Paid" | "Fulfilled" | "Cancelled";
export type OrderLine = {
  variantId: string; productId: string; title: string; variantTitle: string | null; sku: string | null; imageUrl: string | null;
  unitPriceCents: number; quantity: number; totalCents: number;
};
export type Address = { line1: string; line2: string | null; suburb: string | null; city: string; province: string; postalCode: string };
export type OrderSummary = {
  id: string; number: number; status: OrderStatus; customerName: string; email: string; totalCents: number; itemCount: number;
  paymentProvider: string; attention: string | null; createdAt: string;
};
export type Order = {
  id: string; number: number; status: OrderStatus; accessToken: string; email: string; phone: string; firstName: string; lastName: string;
  note: string | null; deliveryType: "Courier" | "PickupPoint" | "Collection"; deliveryName: string; deliveryEstimate: string | null;
  shippingAddress: Address | null; pickupDetails: string | null; lines: OrderLine[]; subtotalCents: number; shippingCents: number;
  totalCents: number; vatCents: number; paymentProvider: string; paymentTestMode: boolean; paymentReference: string | null;
  paymentDueAt: string | null; attention: string | null; trackingNumber: string | null; trackingUrl: string | null; createdAt: string;
  paidAt: string | null; fulfilledAt: string | null; cancelledAt: string | null; cancelReason: string | null; customerName: string; itemCount: number;
};
export const listOrders = (storeId: string, status?: OrderStatus | "", q?: string) => {
  const params = new URLSearchParams();
  if (status) params.set("status", status);
  if (q) params.set("q", q);
  return api<OrderSummary[]>(`/api/orders${params.size ? `?${params}` : ""}`, { storeId });
};
export const getOrder = (storeId: string, id: string) => api<Order>(`/api/orders/${id}`, { storeId });
export const markOrderPaid = (storeId: string, id: string) => api<Order>(`/api/orders/${id}/mark-paid`, { method: "POST", storeId });
export const fulfilOrder = (storeId: string, id: string, trackingNumber: string, trackingUrl: string) =>
  api<Order>(`/api/orders/${id}/fulfil`, { method: "POST", storeId, json: { trackingNumber: trackingNumber || null, trackingUrl: trackingUrl || null } });
export const cancelOrder = (storeId: string, id: string, reason: string) =>
  api<Order>(`/api/orders/${id}/cancel`, { method: "POST", storeId, json: { reason } });
export const clearOrderAttention = (storeId: string, id: string) => api<void>(`/api/orders/${id}/clear-attention`, { method: "POST", storeId });

/** The invoice needs the store header, so it's fetched here and opened from a blob URL. */
export async function openInvoice(storeId: string, id: string) {
  const res = await fetch(`${API_URL}/api/orders/${id}/invoice`, { credentials: "include", headers: { [STORE_HEADER]: storeId } });
  if (!res.ok) throw new ApiError("Couldn't load the invoice.", res.status);
  const url = URL.createObjectURL(new Blob([await res.text()], { type: "text/html" }));
  window.open(url, "_blank", "noopener");
  setTimeout(() => URL.revokeObjectURL(url), 60_000);
}

// ---- business details (printed on invoices) ----
export type BusinessDetails = { legalName: string | null; vatNumber: string | null; address: string | null; email: string | null; phone: string | null };
export const getBusinessDetails = (storeId: string) => api<BusinessDetails>("/api/store/details", { storeId });
export const saveBusinessDetails = (storeId: string, details: BusinessDetails) =>
  api<BusinessDetails>("/api/store/details", { method: "PUT", storeId, json: details });

/** Uploads a JPG/PNG/WebP (max 5 MB) to the store's media storage and returns its public URL. */
export const uploadImage = (storeId: string, file: File) => {
  const body = new FormData();
  body.append("file", file);
  return api<{ url: string }>("/api/store/images", { method: "POST", storeId, body });
};

// ---- custom domains ----
export type DnsRecord = { type: "TXT" | "CNAME" | "A" | "AAAA"; name: string; value: string; purpose: string; found: boolean };
export type StoreDomain = {
  id: string; hostname: string; verified: boolean; pointsHere: boolean; isPrimary: boolean; live: boolean;
  createdAt: string; lastCheckedAt: string | null; problem: string | null; records: DnsRecord[];
};
export const listDomains = (storeId: string) => api<StoreDomain[]>("/api/store/domains", { storeId });
export const addDomain = (storeId: string, hostname: string) => api<StoreDomain>("/api/store/domains", { method: "POST", storeId, json: { hostname } });
export const checkDomain = (storeId: string, id: string) => api<StoreDomain>(`/api/store/domains/${id}/check`, { method: "POST", storeId });
export const makeDomainPrimary = (storeId: string, id: string) => api<StoreDomain>(`/api/store/domains/${id}/primary`, { method: "POST", storeId });
export const removeDomain = (storeId: string, id: string) => api<void>(`/api/store/domains/${id}`, { method: "DELETE", storeId });

// ---- product import (Shopify / WooCommerce CSV) ----
export type ImportOutcome = "Create" | "AlreadyExists" | "Invalid";
export type ImportProductRow = {
  row: number; title: string; handle: string; variants: number; photos: number; status: ProductStatus; outcome: ImportOutcome; problem: string | null;
};
export type ImportReport = {
  format: "Shopify" | "WooCommerce"; imported: boolean; created: number; alreadyExist: number; invalid: number; photosQueued: number;
  newCollections: string[]; products: ImportProductRow[]; warnings: { row: number; product: string; message: string }[];
};
/** save=false previews (nothing is stored); save=true imports. Send the same file both times. */
export const importProducts = (storeId: string, file: File, save: boolean) => {
  const body = new FormData();
  body.append("file", file);
  return api<ImportReport>(`/api/catalog/import?save=${save}`, { method: "POST", storeId, body });
};

// ---- onboarding (store-scoped) ----
export type SetupStep = { key: "theme" | "product" | "payments" | "delivery"; title: string; done: boolean };
export type SetupStatus = {
  storeId: string; status: "Onboarding" | "Live" | "Suspended"; steps: SetupStep[]; canGoLive: boolean;
  storeUrl: string; previewUrl: string; createdAt: string; wentLiveAt: string | null;
};
export const getSetup = (storeId: string) => api<SetupStatus>("/api/onboarding", { storeId });
export const goLive = (storeId: string) => api<SetupStatus>("/api/onboarding/go-live", { method: "POST", storeId });

// ---- themes ----
export type ThemeSettingDef = {
  id: string; type: "color" | "text" | "image" | "checkbox" | "select"; label: string; default: string;
  maxLength?: number; placeholder?: string; help?: string; options?: { value: string; label: string }[];
};
export type Theme = { id: string; name: string; description: string; bestFor: string; preview: { background: string; accent: string; ink: string }; settings: ThemeSettingDef[] };
export type StoreTheme = { theme: string; settings: Record<string, string>; chosen: boolean };
export const listThemes = (storeId: string) => api<Theme[]>("/api/themes", { storeId });
export const getStoreTheme = (storeId: string) => api<StoreTheme>("/api/store/theme", { storeId });
export const saveStoreTheme = (storeId: string, theme: string, settings: Record<string, string>) =>
  api<StoreTheme>("/api/store/theme", { method: "PUT", storeId, json: { theme, settings } });

// ---- payments ----
export type PaymentProvider = "PayFast" | "Yoco" | "Ozow" | "BankTransfer";
export type ProviderField = { id: string; label: string; secret: boolean; required: boolean; help?: string | null; placeholder?: string | null };
export type ProviderDefinition = { provider: PaymentProvider; name: string; description: string; supportsTestMode: boolean; fields: ProviderField[] };
export type PaymentMethod = {
  provider: PaymentProvider; name: string; enabled: boolean; testMode: boolean;
  settings: Record<string, string>; secretHints: Record<string, string>; updatedAt: string; notice?: string | null;
};
export const listProviders = (storeId: string) => api<ProviderDefinition[]>("/api/payments/providers", { storeId });
export const listPaymentMethods = (storeId: string) => api<PaymentMethod[]>("/api/payments/methods", { storeId });
/** Leave secret fields empty to keep the saved value. */
export const savePaymentMethod = (storeId: string, provider: PaymentProvider, fields: Record<string, string>, testMode: boolean, enabled = true) =>
  api<PaymentMethod>(`/api/payments/methods/${provider}`, { method: "PUT", storeId, json: { fields, testMode, enabled } });
export const removePaymentMethod = (storeId: string, provider: PaymentProvider) =>
  api<void>(`/api/payments/methods/${provider}`, { method: "DELETE", storeId });

// ---- delivery ----
export type DeliveryKind = "Courier" | "PickupPoint" | "Collection";
/** BobGo: live courier prices for the shopper's address (priceCents is the fallback). Pargo: shoppers pick a point on Pargo's map. */
export type DeliveryProvider = "None" | "BobGo" | "Pargo";
export type DeliveryMethod = {
  id: string; kind: DeliveryKind; name: string; priceCents: number; freeOverCents: number | null;
  estimate: string | null; collectionAddress: string | null; enabled: boolean; provider: DeliveryProvider;
};
export type SaveDeliveryMethod = Omit<DeliveryMethod, "id">;
export const listDeliveryMethods = (storeId: string) => api<DeliveryMethod[]>("/api/delivery/methods", { storeId });
export const addDeliveryMethod = (storeId: string, method: SaveDeliveryMethod) =>
  api<DeliveryMethod>("/api/delivery/methods", { method: "POST", storeId, json: method });
export const removeDeliveryMethod = (storeId: string, id: string) => api<void>(`/api/delivery/methods/${id}`, { method: "DELETE", storeId });

export type ShipFrom = { company: string | null; street: string; suburb: string | null; city: string; province: string; postalCode: string };
export type ShippingSettings = {
  bobGoConnected: boolean; bobGoKeyHint: string | null; bobGoSandbox: boolean; shipFrom: ShipFrom | null;
  defaultWeightGrams: number; pargoMapToken: string | null;
};
/** An empty bobGoApiKey keeps the saved key. */
export type SaveShippingSettings = {
  bobGoApiKey?: string | null; disconnectBobGo?: boolean; bobGoSandbox: boolean; shipFrom: ShipFrom | null;
  defaultWeightGrams: number; pargoMapToken: string | null;
};
export type CourierRate = { id: string; name: string; priceCents: number; estimate: string | null };
export type QuoteAddress = { street: string; suburb: string | null; city: string; province: string; postalCode: string };
export const getShippingSettings = (storeId: string) => api<ShippingSettings>("/api/delivery/settings", { storeId });
export const saveShippingSettings = (storeId: string, settings: SaveShippingSettings) =>
  api<ShippingSettings>("/api/delivery/settings", { method: "PUT", storeId, json: settings });
export const testCourierQuote = (storeId: string, to: QuoteAddress) =>
  api<{ rates: CourierRate[] }>("/api/delivery/settings/test-quote", { method: "POST", storeId, json: to });
export const PROVINCES = ["Eastern Cape", "Free State", "Gauteng", "KwaZulu-Natal", "Limpopo", "Mpumalanga", "Northern Cape", "North West", "Western Cape"];

// ---- team (store-scoped) ----
export const listMembers = (storeId: string) => api<Member[]>("/api/team/members", { storeId });
export const listInvitations = (storeId: string) => api<Invitation[]>("/api/team/invitations", { storeId });
export const invite = (storeId: string, email: string, role: StoreRole) =>
  api<InvitationCreated>("/api/team/invitations", { method: "POST", storeId, json: { email, role } });
export const revokeInvitation = (storeId: string, id: string) => api<void>(`/api/team/invitations/${id}`, { method: "DELETE", storeId });
export const removeMember = (storeId: string, userId: string) => api<void>(`/api/team/members/${userId}`, { method: "DELETE", storeId });
export const acceptInvitation = (token: string) => api<{ storeId: string; role: StoreRole }>("/api/invitations/accept", { method: "POST", json: { token } });

/** "249,99" or "249.99" → 24999; null when it isn't a valid amount. */
export const parseRand = (value: string): number | null => {
  const rands = Number(value.trim().replace(/\s/g, "").replace(",", "."));
  return value.trim() !== "" && Number.isFinite(rands) && rands >= 0 ? Math.round(rands * 100) : null;
};

export const formatRand = (cents: number) =>
  "R" + (cents / 100).toLocaleString("en-US", { minimumFractionDigits: 2, maximumFractionDigits: 2 });

/** "0821234567" / "+27 82..." → a wa.me link (WhatsApp click-to-chat). Null if it isn't a usable number. */
export const whatsAppLink = (phone: string, text: string) => {
  let digits = phone.replace(/\D/g, "");
  if (digits.startsWith("0") && digits.length === 10) digits = "27" + digits.slice(1);
  return digits.length >= 10 ? `https://wa.me/${digits}?text=${encodeURIComponent(text)}` : null;
};

export const formatDate = (iso: string) =>
  new Date(iso).toLocaleString("en-ZA", { day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit", timeZone: "Africa/Johannesburg" });
