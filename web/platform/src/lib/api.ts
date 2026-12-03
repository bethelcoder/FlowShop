// Thin client for the .NET Platform API. Later: generate this from the API's OpenAPI document.

export const API_URL = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5100";
export const STORE_ROOT = process.env.NEXT_PUBLIC_STORE_ROOT ?? "shops.localhost:5200";

export type StoreInfo = {
  id: string;
  name: string;
  subdomain: string;
  themeName: string;
  currency: string;
  status: string;
};

export type SubdomainAvailability = {
  subdomain: string;
  available: boolean;
  reason: string | null;
};

export function storeUrl(subdomain: string) {
  return `http://${subdomain}.${STORE_ROOT}`;
}

export async function checkSubdomain(subdomain: string, signal?: AbortSignal): Promise<SubdomainAvailability> {
  const res = await fetch(`${API_URL}/api/stores/availability/${encodeURIComponent(subdomain)}`, { signal });
  if (!res.ok) throw new Error(`Availability check failed (${res.status})`);
  return res.json();
}

export async function createStore(name: string, subdomain: string): Promise<StoreInfo> {
  const res = await fetch(`${API_URL}/api/stores`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ name, subdomain }),
  });
  if (res.ok) return res.json();

  // ASP.NET validation problem: { errors: { store: ["message"] } }
  const problem = await res.json().catch(() => null);
  const message = problem?.errors ? Object.values(problem.errors as Record<string, string[]>).flat()[0] : null;
  throw new Error(message ?? `Could not create the store (${res.status})`);
}
