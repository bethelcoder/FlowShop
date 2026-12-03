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
export const createProduct = (storeId: string, product: { title: string; priceCents: number; description?: string }) =>
  api<Product>("/api/catalog/products", { method: "POST", storeId, json: product });

// ---- team (store-scoped) ----
export const listMembers = (storeId: string) => api<Member[]>("/api/team/members", { storeId });
export const listInvitations = (storeId: string) => api<Invitation[]>("/api/team/invitations", { storeId });
export const invite = (storeId: string, email: string, role: StoreRole) =>
  api<InvitationCreated>("/api/team/invitations", { method: "POST", storeId, json: { email, role } });
export const revokeInvitation = (storeId: string, id: string) => api<void>(`/api/team/invitations/${id}`, { method: "DELETE", storeId });
export const removeMember = (storeId: string, userId: string) => api<void>(`/api/team/members/${userId}`, { method: "DELETE", storeId });
export const acceptInvitation = (token: string) => api<{ storeId: string; role: StoreRole }>("/api/invitations/accept", { method: "POST", json: { token } });

export const formatRand = (cents: number) =>
  "R" + (cents / 100).toLocaleString("en-US", { minimumFractionDigits: 2, maximumFractionDigits: 2 });
