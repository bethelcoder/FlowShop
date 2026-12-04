"use client";

import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { useEffect, useState } from "react";
import { confirmEmail, getMe } from "@/lib/api";

export default function ConfirmEmail() {
  const params = useSearchParams();
  const [query] = useState(() => {
    const keep = new URLSearchParams();
    for (const name of ["userId", "code", "changedEmail"]) {
      const value = params.get(name);
      if (value) keep.set(name, value);
    }
    return keep.get("userId") && keep.get("code") ? keep.toString() : null;
  });
  const [state, setState] = useState<"working" | "done" | "failed">(query ? "working" : "failed");

  useEffect(() => {
    if (window.location.search) window.history.replaceState(null, "", window.location.pathname);
    if (!query) return;
    let current = true;
    // An old link stops working once the account's security stamp changes (e.g. after setting up
    // two-step sign-in). If the address is confirmed already, that's still a success for the merchant.
    confirmEmail(query)
      .catch(() => getMe().then((me) => { if (!me.emailConfirmed) throw new Error("not confirmed"); }))
      .then(() => current && setState("done"), () => current && setState("failed"));
    return () => { current = false; };
  }, [query]);

  if (state === "working") return <p className="mt-6 text-neutral-500">Confirming…</p>;
  return (
    <div className="mt-6 flex flex-col gap-4">
      {state === "done"
        ? <p className="text-emerald-700">Thanks, your email address is confirmed.</p>
        : <p>This link has expired or isn&apos;t complete. Confirmation links work for 24 hours. Sign in and we&apos;ll offer to send a new one.</p>}
      <Link className="text-emerald-700 underline" href="/dashboard">Go to your dashboard</Link>
    </div>
  );
}
