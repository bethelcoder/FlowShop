"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { Suspense, useEffect, useState } from "react";
import { Button, ErrorText } from "@/components/ui";
import { acceptInvitation, ApiError, getMe, type Me } from "@/lib/api";

function AcceptInvite() {
  const router = useRouter();
  const token = useSearchParams().get("token") ?? "";
  const [me, setMe] = useState<Me | null | undefined>(undefined);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    getMe().then(setMe).catch(() => setMe(null));
  }, []);

  const here = `/invite?token=${encodeURIComponent(token)}`;

  async function accept() {
    setBusy(true);
    setError(null);
    try {
      const joined = await acceptInvitation(token);
      localStorage.setItem("flowshop.activeStore", joined.storeId);
      router.push("/dashboard");
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't accept the invitation.");
      setBusy(false);
    }
  }

  if (!token) return <ErrorText>This invite link is incomplete. Ask for a new one.</ErrorText>;
  if (me === undefined) return <p className="text-neutral-500">Loading…</p>;

  if (me === null) {
    return (
      <div className="flex flex-col gap-4">
        <p>Sign in or create an account with the email address the invitation was sent to.</p>
        <div className="flex gap-3">
          <Link className="rounded-lg bg-emerald-700 px-4 py-2 font-medium text-white" href={`/login?next=${encodeURIComponent(here)}`}>Sign in</Link>
          <Link className="rounded-lg border border-neutral-300 px-4 py-2 font-medium" href={`/join?next=${encodeURIComponent(here)}`}>Create account</Link>
        </div>
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-4">
      <p>You&apos;re signed in as <strong>{me.email}</strong>.</p>
      <ErrorText>{error}</ErrorText>
      <Button onClick={accept} disabled={busy}>{busy ? "Joining…" : "Join the store"}</Button>
    </div>
  );
}

export default function InvitePage() {
  return (
    <main className="mx-auto w-full max-w-md px-6 py-16">
      <h1 className="mb-6 text-2xl font-semibold">You&apos;ve been invited to a Flowshop store</h1>
      <Suspense>
        <AcceptInvite />
      </Suspense>
    </main>
  );
}
