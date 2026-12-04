"use client";

import { useEffect, useState } from "react";
import { Button, Card, ErrorText, Field, Input } from "@/components/ui";
import { ApiError, getBusinessDetails, saveBusinessDetails, type BusinessDetails } from "@/lib/api";
import { canManageTeam, useSession } from "../session";
import { Couriers } from "./couriers";
import { Domains } from "./domains";

const blank: BusinessDetails = { legalName: null, vatNumber: null, address: null, email: null, phone: null };

export default function SettingsPage() {
  const { store } = useSession();
  const storeId = store!.id;
  const canEdit = canManageTeam(store);
  const [details, setDetails] = useState<BusinessDetails | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  useEffect(() => {
    let cancelled = false;
    getBusinessDetails(storeId).then((d) => { if (!cancelled) setDetails(d); }).catch(() => setDetails(blank));
    return () => { cancelled = true; };
  }, [storeId]);

  const set = (field: keyof BusinessDetails) => (e: React.ChangeEvent<HTMLInputElement | HTMLTextAreaElement>) => {
    setSaved(false);
    setDetails((d) => ({ ...(d ?? blank), [field]: e.target.value || null }));
  };

  async function onSave(e: React.FormEvent) {
    e.preventDefault();
    if (!details) return;
    setBusy(true);
    setError(null);
    try {
      setDetails(await saveBusinessDetails(storeId, details));
      setSaved(true);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't save your details.");
    } finally {
      setBusy(false);
    }
  }

  if (!details) return <p className="text-neutral-500">Loading…</p>;

  return (
    <>
      <h1 className="text-2xl font-semibold">Settings</h1>
      <Card title="Business details">
        <p className="mb-4 text-sm text-neutral-600">
          Printed on every invoice. If you&apos;re registered for VAT, add your VAT number and invoices become valid tax invoices
          showing the 15% VAT included in your prices.
        </p>
        <form onSubmit={onSave} className="grid gap-4 sm:grid-cols-2">
          <fieldset disabled={!canEdit} className="contents">
            <Field label="Registered business name (optional)"><Input maxLength={150} value={details.legalName ?? ""} onChange={set("legalName")} placeholder="Mpho Trading (Pty) Ltd" /></Field>
            <Field label="VAT number (only if VAT-registered)"><Input maxLength={15} inputMode="numeric" value={details.vatNumber ?? ""} onChange={set("vatNumber")} placeholder="4xxxxxxxxx" /></Field>
            <div className="sm:col-span-2">
              <Field label="Business address">
                <textarea className="rounded-lg border border-neutral-300 px-3 py-2" rows={3} maxLength={400} value={details.address ?? ""} onChange={set("address")} />
              </Field>
            </div>
            <Field label="Email for customers"><Input type="email" maxLength={254} value={details.email ?? ""} onChange={set("email")} /></Field>
            <Field label="Phone for customers"><Input type="tel" maxLength={20} value={details.phone ?? ""} onChange={set("phone")} /></Field>
            <div className="flex items-center gap-4 sm:col-span-2">
              {canEdit ? <Button type="submit" disabled={busy}>{busy ? "Saving…" : "Save"}</Button>
                : <p className="text-sm text-neutral-500">Only owners and admins can change these.</p>}
              {saved && <span role="status" className="text-sm text-emerald-700">Saved.</span>}
              <ErrorText>{error}</ErrorText>
            </div>
          </fieldset>
        </form>
      </Card>
      <Couriers />
      <Domains />
    </>
  );
}
