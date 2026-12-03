"use client";

import { useRouter } from "next/navigation";
import { useState } from "react";
import { Button, Card, ErrorText, Field, Input } from "@/components/ui";
import { ApiError, createStore, STORE_ROOT } from "@/lib/api";
import { useSession } from "../session";

/** For signed-in merchants (e.g. invited staff) who want a store of their own. */
export default function NewStorePage() {
  const router = useRouter();
  const { refresh, selectStore } = useSession();
  const [name, setName] = useState("");
  const [subdomain, setSubdomain] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function onSubmit(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const store = await createStore(name, subdomain.toLowerCase());
      await refresh();
      selectStore(store.id);
      router.push("/dashboard/setup");
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't create the store.");
      setBusy(false);
    }
  }

  return (
    <Card title="Create a store">
      <form onSubmit={onSubmit} className="flex max-w-md flex-col gap-4">
        <Field label="Store name"><Input required value={name} onChange={(e) => setName(e.target.value)} /></Field>
        <Field label={`Store address (…${STORE_ROOT.split(":")[0]})`}><Input required value={subdomain} onChange={(e) => setSubdomain(e.target.value)} /></Field>
        <ErrorText>{error}</ErrorText>
        <Button type="submit" disabled={busy}>{busy ? "Creating…" : "Create store"}</Button>
      </form>
    </Card>
  );
}
