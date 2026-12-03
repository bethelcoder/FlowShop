"use client";

import { useEffect, useState } from "react";
import { checkSubdomain, createStore, STORE_ROOT, storeUrl, type StoreInfo, type SubdomainAvailability } from "@/lib/api";

function suggestSubdomain(name: string) {
  return name.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 63);
}

export default function SignupPage() {
  const [name, setName] = useState("");
  const [subdomain, setSubdomain] = useState("");
  const [touchedSubdomain, setTouchedSubdomain] = useState(false);
  const [availability, setAvailability] = useState<SubdomainAvailability | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [created, setCreated] = useState<StoreInfo | null>(null);

  const address = touchedSubdomain ? subdomain : suggestSubdomain(name);

  // Only show a result that belongs to what is typed now.
  const shown = address.length >= 3 && availability?.subdomain === address ? availability : null;

  // Live availability check, debounced.
  useEffect(() => {
    if (address.length < 3) return;
    const controller = new AbortController();
    const timer = setTimeout(() => {
      checkSubdomain(address, controller.signal).then(setAvailability).catch(() => {});
    }, 300);
    return () => {
      clearTimeout(timer);
      controller.abort();
    };
  }, [address]);

  async function onSubmit(e: React.FormEvent) {
    e.preventDefault();
    setSubmitting(true);
    setError(null);
    try {
      setCreated(await createStore(name, address));
    } catch (err) {
      setError(err instanceof Error ? err.message : "Something went wrong.");
    } finally {
      setSubmitting(false);
    }
  }

  if (created) {
    return (
      <main className="mx-auto w-full max-w-md px-6 py-16">
        <h1 className="text-2xl font-semibold">{created.name} is ready 🎉</h1>
        <p className="mt-2 text-neutral-600">Your store address:</p>
        <a className="mt-1 block font-medium text-emerald-700 underline" href={storeUrl(created.subdomain)}>
          {storeUrl(created.subdomain)}
        </a>
        <p className="mt-6 text-sm text-neutral-500">
          Next: add products, connect payments and choose delivery options (coming in the onboarding steps).
        </p>
      </main>
    );
  }

  return (
    <main className="mx-auto w-full max-w-md px-6 py-16">
      <h1 className="text-2xl font-semibold">Start your store</h1>
      <form onSubmit={onSubmit} className="mt-8 flex flex-col gap-6">
        <label className="flex flex-col gap-2">
          <span className="font-medium">Store name</span>
          <input
            required
            maxLength={120}
            value={name}
            onChange={(e) => setName(e.target.value)}
            className="rounded-lg border border-neutral-300 px-3 py-2"
            placeholder="Mama's Kitchen"
          />
        </label>

        <label className="flex flex-col gap-2">
          <span className="font-medium">Store address</span>
          <div className="flex items-center rounded-lg border border-neutral-300 px-3 py-2">
            <input
              required
              value={address}
              onChange={(e) => {
                setTouchedSubdomain(true);
                setSubdomain(e.target.value.toLowerCase());
              }}
              className="min-w-0 flex-1 outline-none"
              placeholder="mamas-kitchen"
            />
            <span className="text-neutral-500">.{STORE_ROOT.split(":")[0]}</span>
          </div>
          {shown && (
            <span className={shown.available ? "text-sm text-emerald-700" : "text-sm text-red-600"}>
              {shown.available ? "Available" : shown.reason}
            </span>
          )}
        </label>

        {error && <p className="text-sm text-red-600">{error}</p>}

        <button
          type="submit"
          disabled={submitting || !name || shown?.available === false}
          className="rounded-lg bg-emerald-700 px-6 py-3 font-medium text-white hover:bg-emerald-800 disabled:opacity-50"
        >
          {submitting ? "Creating…" : "Create store"}
        </button>
      </form>
    </main>
  );
}
