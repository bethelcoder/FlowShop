"use client";

import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { useEffect, useState } from "react";
import { Button, ErrorText, Field, Input } from "@/components/ui";
import { ApiError, resetPassword } from "@/lib/api";

export default function ResetPasswordForm() {
  const params = useSearchParams();
  // Read the code once, then take it out of the address bar (and so out of history and screenshots).
  const [link] = useState(() => ({ userId: params.get("user") ?? "", code: params.get("code") ?? "" }));
  const [password, setPassword] = useState("");
  const [repeat, setRepeat] = useState("");
  const [done, setDone] = useState(false);
  const [expired, setExpired] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (window.location.search) window.history.replaceState(null, "", window.location.pathname);
  }, []);

  if (!link.userId || !link.code || expired) {
    return (
      <div className="mt-6 flex flex-col gap-4">
        <p>{expired ? "This link has expired or was already used." : "This link is incomplete."} Reset links work once, for one hour.</p>
        <Link className="text-emerald-700 underline" href="/forgot-password">Send me a new link</Link>
      </div>
    );
  }

  if (done) {
    return (
      <div className="mt-6 flex flex-col gap-4">
        <p className="text-emerald-700">Your password has been changed. We&apos;ve emailed you to let you know.</p>
        <Link className="text-emerald-700 underline" href="/login">Sign in</Link>
      </div>
    );
  }

  async function onSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (password !== repeat) return setError("The two passwords don't match.");
    setSubmitting(true);
    setError(null);
    try {
      await resetPassword(link.userId, link.code, password);
      setDone(true);
    } catch (err) {
      // An expired or used link comes back as a problem with a detail; a weak password as field errors.
      if (err instanceof ApiError && err.status === 400 && err.detail) setExpired(true);
      else setError(err instanceof ApiError ? err.message : "Something went wrong. Please try again.");
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <form onSubmit={onSubmit} className="mt-8 flex flex-col gap-5">
      <Field label="New password" hint={<span className="text-xs text-neutral-500">At least 10 characters. A short sentence is easy to remember and hard to guess.</span>}>
        <Input type="password" required minLength={10} autoFocus autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} />
      </Field>
      <Field label="Type it again">
        <Input type="password" required minLength={10} autoComplete="new-password" value={repeat} onChange={(e) => setRepeat(e.target.value)} />
      </Field>
      <ErrorText>{error}</ErrorText>
      <Button type="submit" disabled={submitting}>{submitting ? "Saving…" : "Save new password"}</Button>
    </form>
  );
}
