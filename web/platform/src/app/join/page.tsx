"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { Suspense, useState } from "react";
import { Button, ErrorText, Field, Input } from "@/components/ui";
import { ApiError, login, register } from "@/lib/api";

/** Account only (no store): used by invited staff. */
function JoinForm() {
  const router = useRouter();
  const raw = useSearchParams().get("next");
  const next = raw && raw.startsWith("/") && !raw.startsWith("//") ? raw : "/dashboard";
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function onSubmit(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await register(email, password);
      await login(email, password);
      router.push(next);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Something went wrong.");
      setBusy(false);
    }
  }

  return (
    <form onSubmit={onSubmit} className="mt-8 flex flex-col gap-5">
      <Field label="Email (the one your invitation was sent to)">
        <Input type="email" required autoComplete="email" value={email} onChange={(e) => setEmail(e.target.value)} />
      </Field>
      <Field label="Password" hint={<span className="text-xs text-neutral-500">At least 10 characters.</span>}>
        <Input type="password" required minLength={10} autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} />
      </Field>
      <ErrorText>{error}</ErrorText>
      <Button type="submit" disabled={busy}>{busy ? "Creating account…" : "Create account"}</Button>
    </form>
  );
}

export default function JoinPage() {
  return (
    <main className="mx-auto w-full max-w-md px-6 py-16">
      <h1 className="text-2xl font-semibold">Create your Flowshop account</h1>
      <p className="mt-1 text-neutral-600">
        Want your own store instead? <Link className="text-emerald-700 underline" href="/signup">Start a store</Link>
      </p>
      <Suspense>
        <JoinForm />
      </Suspense>
    </main>
  );
}
