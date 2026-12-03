"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { Button, ErrorText, Field, Input } from "@/components/ui";
import { ApiError, checkSubdomain, createStore, login, register, STORE_ROOT, type SubdomainAvailability } from "@/lib/api";

function suggestSubdomain(name: string) {
  return name.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 63);
}

export default function SignupPage() {
  const router = useRouter();
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [name, setName] = useState("");
  const [subdomain, setSubdomain] = useState("");
  const [touchedSubdomain, setTouchedSubdomain] = useState(false);
  const [availability, setAvailability] = useState<SubdomainAvailability | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const address = touchedSubdomain ? subdomain : suggestSubdomain(name);
  // Only show a result that belongs to what is typed now.
  const shown = address.length >= 3 && availability?.subdomain === address ? availability : null;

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
      await register(email, password);
      await login(email, password);
      await createStore(name, address);
      router.push("/dashboard/setup");
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Something went wrong. Please try again.");
      setSubmitting(false);
    }
  }

  return (
    <main className="mx-auto w-full max-w-md px-6 py-16">
      <h1 className="text-2xl font-semibold">Start your Flowshop store</h1>
      <p className="mt-1 text-neutral-600">
        Already have an account? <Link className="text-emerald-700 underline" href="/login">Sign in</Link>
      </p>

      <form onSubmit={onSubmit} className="mt-8 flex flex-col gap-5">
        <Field label="Email">
          <Input type="email" required autoComplete="email" value={email} onChange={(e) => setEmail(e.target.value)} />
        </Field>
        <Field label="Password" hint={<span className="text-xs text-neutral-500">At least 10 characters. A short sentence works well.</span>}>
          <Input type="password" required minLength={10} autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} />
        </Field>

        <hr className="border-neutral-200" />

        <Field label="Store name">
          <Input required maxLength={120} value={name} onChange={(e) => setName(e.target.value)} placeholder="Mama's Kitchen" />
        </Field>
        <Field
          label="Store address"
          hint={shown && (
            <span className={shown.available ? "text-sm text-emerald-700" : "text-sm text-red-600"}>
              {shown.available ? "Available" : shown.reason}
            </span>
          )}
        >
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
        </Field>

        <ErrorText>{error}</ErrorText>
        <Button type="submit" disabled={submitting || shown?.available === false}>
          {submitting ? "Creating your store…" : "Create account and store"}
        </Button>
      </form>
    </main>
  );
}
