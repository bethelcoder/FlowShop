// Client for the Flowshop Platform API. Sign-in uses an HttpOnly cookie set by the API,
// so every call sends credentials and no token ever touches JavaScript.

export const API_URL = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5100";
export const STORE_ROOT = process.env.NEXT_PUBLIC_STORE_ROOT ?? "shops.localhost:5200";
const STORE_HEADER = "X-Flowshop-Store";

export type StoreRole = "Owner" | "Admin" | "Staff";
export type Membership = { storeId: string; role: StoreRole };
export type Me = { id: string; email: string; emailConfirmed: boolean; twoFactorEnabled: boolean; memberships: Membership[] };
export type MyStore = { id: string; name: string; subdomain: string; status: string; role: StoreRole };
export type SubdomainAvailability = { subdomain: string; available: boolean; reason: string | null };
export type Product = { id: string; title: string; handle: string; description: string | null; priceCents: number; compareAtPriceCents: number | null; imageUrl: string | null };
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
export const listProducts = (storeId: string) => api<Product[]>("/api/catalog/products", { storeId });
export const createProduct = (storeId: string, product: { title: string; priceCents: number; description?: string; imageUrl?: string }) =>
  api<Product>("/api/catalog/products", { method: "POST", storeId, json: product });

/** Uploads a JPG/PNG/WebP (max 5 MB) to the store's media storage and returns its public URL. */
export const uploadImage = (storeId: string, file: File) => {
  const body = new FormData();
  body.append("file", file);
  return api<{ url: string }>("/api/store/images", { method: "POST", storeId, body });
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
  settings: Record<string, string>; secretHints: Record<string, string>; updatedAt: string;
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
export type DeliveryMethod = {
  id: string; kind: DeliveryKind; name: string; priceCents: number; freeOverCents: number | null;
  estimate: string | null; collectionAddress: string | null; enabled: boolean;
};
export type SaveDeliveryMethod = Omit<DeliveryMethod, "id">;
export const listDeliveryMethods = (storeId: string) => api<DeliveryMethod[]>("/api/delivery/methods", { storeId });
export const addDeliveryMethod = (storeId: string, method: SaveDeliveryMethod) =>
  api<DeliveryMethod>("/api/delivery/methods", { method: "POST", storeId, json: method });
export const removeDeliveryMethod = (storeId: string, id: string) => api<void>(`/api/delivery/methods/${id}`, { method: "DELETE", storeId });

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
