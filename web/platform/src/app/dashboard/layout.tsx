"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useCallback, useEffect, useState } from "react";
import { ApiError, getMe, logout, myStores, resendConfirmation, storeUrl, type Me, type MyStore } from "@/lib/api";
import { SessionContext } from "./session";

const ACTIVE_STORE_KEY = "flowshop.activeStore";

export default function DashboardLayout({ children }: { children: React.ReactNode }) {
  const router = useRouter();
  const pathname = usePathname();
  const [me, setMe] = useState<Me | null>(null);
  const [stores, setStores] = useState<MyStore[]>([]);
  const [activeId, setActiveId] = useState<string | null>(null);

  const refresh = useCallback(async () => {
    try {
      const [meResult, storeResult] = await Promise.all([getMe(), myStores()]);
      setMe(meResult);
      setStores(storeResult);
      const saved = localStorage.getItem(ACTIVE_STORE_KEY);
      setActiveId(storeResult.some((s) => s.id === saved) ? saved : storeResult[0]?.id ?? null);
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) router.replace(`/login?next=${encodeURIComponent(pathname)}`);
    }
  }, [router, pathname]);

  useEffect(() => {
    // Loading the session is a side effect by nature (cookie → API); the state updates happen after the await.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void refresh();
  }, [refresh]);

  const selectStore = (id: string) => {
    localStorage.setItem(ACTIVE_STORE_KEY, id);
    setActiveId(id);
  };

  async function onLogout() {
    await logout().catch(() => {});
    localStorage.removeItem(ACTIVE_STORE_KEY);
    router.replace("/login");
  }

  if (!me) return <main className="p-8 text-neutral-500">Loading…</main>;

  const store = stores.find((s) => s.id === activeId) ?? null;
  const nav = [
    { href: "/dashboard/setup", label: store?.status === "Onboarding" ? "Finish setup" : "Setup" },
    { href: "/dashboard/orders", label: "Orders" },
    { href: "/dashboard", label: "Products" },
    { href: "/dashboard/settings", label: "Settings" },
    { href: "/dashboard/team", label: "Team" },
    { href: "/dashboard/security", label: "Security" },
  ];

  return (
    <SessionContext.Provider value={{ me, stores, store, selectStore, refresh }}>
      <div className="flex min-h-full flex-1 flex-col bg-neutral-50">
        <header className="border-b border-neutral-200 bg-white">
          <div className="mx-auto flex max-w-5xl flex-wrap items-center gap-4 px-6 py-3">
            <Link href="/dashboard" className="text-lg font-semibold">Flowshop</Link>
            {stores.length > 0 && (
              <select
                aria-label="Store"
                className="rounded-lg border border-neutral-300 px-2 py-1"
                value={store?.id ?? ""}
                onChange={(e) => selectStore(e.target.value)}
              >
                {stores.map((s) => <option key={s.id} value={s.id}>{s.name} ({s.role})</option>)}
              </select>
            )}
            {store && <a className="text-sm text-emerald-700 underline" href={storeUrl(store.subdomain)} target="_blank" rel="noreferrer">View store</a>}
            <nav className="ml-auto flex items-center gap-4 text-sm">
              {nav.map((n) => (
                <Link key={n.href} href={n.href} className={pathname === n.href || (n.href !== "/dashboard" && pathname.startsWith(n.href)) ? "font-semibold" : "text-neutral-600"}>{n.label}</Link>
              ))}
              <span className="text-neutral-400">|</span>
              <span className="text-neutral-600">{me.email}</span>
              <button onClick={onLogout} className="text-neutral-600 underline">Sign out</button>
            </nav>
          </div>
        </header>

        {store?.status === "Onboarding" && pathname !== "/dashboard/setup" && (
          <div className="bg-emerald-50 px-6 py-2 text-center text-sm text-emerald-900">
            {store.name} isn&apos;t open to shoppers yet. <Link href="/dashboard/setup" className="font-medium underline">Finish setting up</Link>.
          </div>
        )}

        {!me.emailConfirmed && <ConfirmEmailBanner email={me.email} />}

        {me.emailConfirmed && !me.twoFactorEnabled && pathname !== "/dashboard/security" && (
          <div className="bg-amber-50 px-6 py-2 text-center text-sm text-amber-900">
            Protect your store: <Link href="/dashboard/security" className="underline">turn on two-step sign-in</Link>.
          </div>
        )}

        <main className="mx-auto flex w-full max-w-5xl flex-col gap-6 px-6 py-8">
          {store || pathname === "/dashboard/security" || pathname === "/dashboard/new-store" ? children : (
            <p>You&apos;re not part of any store yet. <Link className="text-emerald-700 underline" href="/dashboard/new-store">Create a store</Link> or ask a store owner for an invitation.</p>
          )}
        </main>
      </div>
    </SessionContext.Provider>
  );
}

/** Unconfirmed merchants can still work; this asks once per page view until they confirm. */
function ConfirmEmailBanner({ email }: { email: string }) {
  const [state, setState] = useState<"idle" | "sending" | "sent" | "failed">("idle");
  async function resend() {
    setState("sending");
    try {
      await resendConfirmation(email);
      setState("sent");
    } catch {
      setState("failed");
    }
  }
  return (
    <div className="bg-amber-50 px-6 py-2 text-center text-sm text-amber-900">
      {state === "sent" ? <>Sent. Check {email} (and your spam folder) for the link.</> : (
        <>
          Please confirm {email} so you can recover your account if you forget your password.{" "}
          <button className="font-medium underline" disabled={state === "sending"} onClick={resend}>
            {state === "sending" ? "Sending…" : state === "failed" ? "Couldn't send. Try again" : "Send the link again"}
          </button>
        </>
      )}
    </div>
  );
}
