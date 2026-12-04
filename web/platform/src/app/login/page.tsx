"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { Suspense, useState } from "react";
import { Button, ErrorText, Field, Input } from "@/components/ui";
import { ApiError, login } from "@/lib/api";

/** Only allow redirects back into this app (never to another site). */
function safeNext(next: string | null) {
  return next && next.startsWith("/") && !next.startsWith("//") ? next : "/dashboard";
}

function LoginForm() {
  const router = useRouter();
  const next = safeNext(useSearchParams().get("next"));
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [needsCode, setNeedsCode] = useState(false);
  const [useRecovery, setUseRecovery] = useState(false);
  const [code, setCode] = useState("");
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function onSubmit(e: React.FormEvent) {
    e.preventDefault();
    setSubmitting(true);
    setError(null);
    try {
      const second = !needsCode ? undefined
        : useRecovery ? { twoFactorRecoveryCode: code.trim() }
        : { twoFactorCode: code.replace(/\s/g, "") };
      await login(email, password, second);
      router.push(next);
    } catch (err) {
      if (err instanceof ApiError && err.detail === "RequiresTwoFactor") {
        setNeedsCode(true);
      } else if (err instanceof ApiError && err.detail === "LockedOut") {
        setError("Too many attempts. Try again in 15 minutes, or reset your password to get back in now.");
      } else {
        setError(needsCode ? "That code didn't work." : "Wrong email or password.");
      }
      setSubmitting(false);
    }
  }

  return (
    <form onSubmit={onSubmit} className="mt-8 flex flex-col gap-5">
      <Field label="Email">
        <Input type="email" required autoComplete="email" value={email} onChange={(e) => setEmail(e.target.value)} disabled={needsCode} />
      </Field>
      <Field label="Password" hint={!needsCode && <Link className="self-start text-sm text-emerald-700 underline" href="/forgot-password">Forgot your password?</Link>}>
        <Input type="password" required autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} disabled={needsCode} />
      </Field>

      {needsCode && (
        <Field label={useRecovery ? "Recovery code" : "6-digit code from your authenticator app"}>
          <Input autoFocus required inputMode={useRecovery ? "text" : "numeric"} autoComplete="one-time-code" value={code} onChange={(e) => setCode(e.target.value)} />
          <button type="button" className="self-start text-sm text-emerald-700 underline" onClick={() => { setUseRecovery(!useRecovery); setCode(""); }}>
            {useRecovery ? "Use authenticator code instead" : "Lost your phone? Use a recovery code"}
          </button>
        </Field>
      )}

      <ErrorText>{error}</ErrorText>
      <Button type="submit" disabled={submitting}>{submitting ? "Signing in…" : "Sign in"}</Button>
    </form>
  );
}

export default function LoginPage() {
  return (
    <main className="mx-auto w-full max-w-md px-6 py-16">
      <h1 className="text-2xl font-semibold">Sign in to Flowshop</h1>
      <p className="mt-1 text-neutral-600">
        New here? <Link className="text-emerald-700 underline" href="/signup">Start a store</Link>
      </p>
      <Suspense>
        <LoginForm />
      </Suspense>
    </main>
  );
}
