"use client";

import Link from "next/link";
import { useState } from "react";
import { Button, ErrorText, Field, Input } from "@/components/ui";
import { ApiError, forgotPassword } from "@/lib/api";

export default function ForgotPasswordPage() {
  const [email, setEmail] = useState("");
  const [sent, setSent] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function onSubmit(e: React.FormEvent) {
    e.preventDefault();
    setSubmitting(true);
    setError(null);
    try {
      await forgotPassword(email.trim());
      setSent(true);
    } catch (err) {
      setError(err instanceof ApiError && err.status === 429 ? "Too many requests. Wait a minute and try again." : "Something went wrong. Please try again.");
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <main className="mx-auto w-full max-w-md px-6 py-16">
      <h1 className="text-2xl font-semibold">Reset your password</h1>
      {sent ? (
        <div className="mt-6 flex flex-col gap-4">
          <p>If there&apos;s a Flowshop account for <strong>{email.trim()}</strong>, we&apos;ve emailed it a link to choose a new password.</p>
          <p className="text-sm text-neutral-600">The link works for one hour. Nothing there? Check your spam folder, or wait two minutes and ask again.</p>
          <Link className="text-emerald-700 underline" href="/login">Back to sign in</Link>
        </div>
      ) : (
        <>
          <p className="mt-1 text-neutral-600">Enter the email you sign in with and we&apos;ll send you a link.</p>
          <form onSubmit={onSubmit} className="mt-8 flex flex-col gap-5">
            <Field label="Email">
              <Input type="email" required autoFocus autoComplete="email" value={email} onChange={(e) => setEmail(e.target.value)} />
            </Field>
            <ErrorText>{error}</ErrorText>
            <Button type="submit" disabled={submitting}>{submitting ? "Sending…" : "Send reset link"}</Button>
            <Link className="text-sm text-emerald-700 underline" href="/login">Back to sign in</Link>
          </form>
        </>
      )}
    </main>
  );
}
