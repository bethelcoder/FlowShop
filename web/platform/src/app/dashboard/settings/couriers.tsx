"use client";

import { useEffect, useState } from "react";
import { Button, Card, ErrorText, Field, Input } from "@/components/ui";
import {
  ApiError, PROVINCES, formatRand, getShippingSettings, saveShippingSettings, testCourierQuote,
  type CourierRate, type ShipFrom, type ShippingSettings,
} from "@/lib/api";
import { canManageTeam, useSession } from "../session";

const blankAddress: ShipFrom = { company: null, street: "", suburb: null, city: "", province: "", postalCode: "" };

/** Bob Go (live courier prices) and Pargo (pickup point map) connections, plus where parcels are collected. */
export function Couriers() {
  const { store } = useSession();
  const storeId = store!.id;
  const canEdit = canManageTeam(store);
  const [settings, setSettings] = useState<ShippingSettings | null>(null);
  const [apiKey, setApiKey] = useState("");
  const [sandbox, setSandbox] = useState(false);
  const [from, setFrom] = useState<ShipFrom>(blankAddress);
  const [weightKg, setWeightKg] = useState("1");
  const [pargoToken, setPargoToken] = useState("");
  const [busy, setBusy] = useState<"save" | "test" | "disconnect" | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  const [rates, setRates] = useState<CourierRate[] | null>(null);

  const load = (s: ShippingSettings) => {
    setSettings(s);
    setSandbox(s.bobGoSandbox);
    setFrom(s.shipFrom ?? blankAddress);
    setWeightKg(String(s.defaultWeightGrams / 1000));
    setPargoToken(s.pargoMapToken ?? "");
    setApiKey("");
  };

  useEffect(() => {
    let cancelled = false;
    getShippingSettings(storeId).then((s) => { if (!cancelled) load(s); }).catch(() => {});
    return () => { cancelled = true; };
  }, [storeId]);

  async function save(disconnect = false) {
    const grams = Math.round(Number(weightKg.replace(",", ".")) * 1000);
    if (!Number.isFinite(grams) || grams <= 0) { setError("Enter the default weight in kg, e.g. 0.5"); return; }
    const hasAddress = [from.street, from.city, from.postalCode].some((v) => v.trim());
    setBusy(disconnect ? "disconnect" : "save");
    setError(null);
    setSaved(false);
    setRates(null);
    try {
      load(await saveShippingSettings(storeId, {
        bobGoApiKey: apiKey.trim() || null, disconnectBobGo: disconnect, bobGoSandbox: sandbox,
        shipFrom: hasAddress ? from : null, defaultWeightGrams: grams, pargoMapToken: pargoToken.trim() || null,
      }));
      setSaved(true);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't save the courier settings.");
    } finally {
      setBusy(null);
    }
  }

  async function test() {
    if (!settings?.shipFrom) return;
    setBusy("test");
    setError(null);
    setRates(null);
    try {
      // A sample parcel to your own address: proves the key, the address and your Bob Go rules work together.
      const s = settings.shipFrom;
      setRates((await testCourierQuote(storeId, { street: s.street, suburb: s.suburb, city: s.city, province: s.province, postalCode: s.postalCode })).rates);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't get prices from Bob Go.");
    } finally {
      setBusy(null);
    }
  }

  if (!settings) return <Card title="Couriers"><p className="text-sm text-neutral-500">Loading…</p></Card>;
  const set = (field: keyof ShipFrom) => (e: React.ChangeEvent<HTMLInputElement | HTMLSelectElement>) =>
    setFrom({ ...from, [field]: e.target.value || (field === "company" || field === "suburb" ? null : "") });

  return (
    <Card title="Couriers">
      <form onSubmit={(e) => { e.preventDefault(); void save(); }}>
        <fieldset disabled={!canEdit} className="grid gap-4 sm:grid-cols-2">
          <div className="sm:col-span-2">
            <h3 className="font-medium">Bob Go: live courier prices</h3>
            <p className="text-sm text-neutral-600">
              Shoppers see the prices and services you set up in Bob Go for their address. Create an API key in Bob Go under
              Settings → API keys. {settings.bobGoConnected
                ? <span className="font-medium text-emerald-700">Connected (key {settings.bobGoKeyHint}).</span>
                : <span>Not connected.</span>}
            </p>
          </div>
          <Field label={settings.bobGoConnected ? "Replace API key (leave empty to keep it)" : "Bob Go API key"}>
            <Input type="password" autoComplete="off" value={apiKey} onChange={(e) => setApiKey(e.target.value)} maxLength={500} />
          </Field>
          <label className="flex items-center gap-2 self-end pb-2 text-sm">
            <input type="checkbox" checked={sandbox} onChange={(e) => setSandbox(e.target.checked)} /> Sandbox key (testing, no real bookings)
          </label>

          <div className="sm:col-span-2">
            <h3 className="font-medium">Collection address</h3>
            <p className="text-sm text-neutral-600">Where couriers collect parcels. Prices are worked out from here.</p>
          </div>
          <Field label="Business name (optional)"><Input maxLength={100} value={from.company ?? ""} onChange={set("company")} /></Field>
          <Field label="Street address"><Input maxLength={120} value={from.street} onChange={set("street")} placeholder="12 Long St" /></Field>
          <Field label="Suburb"><Input maxLength={80} value={from.suburb ?? ""} onChange={set("suburb")} /></Field>
          <Field label="City / town"><Input maxLength={80} value={from.city} onChange={set("city")} /></Field>
          <Field label="Province">
            <select value={from.province} onChange={set("province")} className="rounded-lg border border-neutral-300 px-3 py-2">
              <option value="">Choose…</option>
              {PROVINCES.map((p) => <option key={p}>{p}</option>)}
            </select>
          </Field>
          <Field label="Postal code"><Input inputMode="numeric" maxLength={4} value={from.postalCode} onChange={set("postalCode")} /></Field>
          <Field label="Default weight per item (kg)" hint={<span className="text-xs text-neutral-500">For products without a weight.</span>}>
            <Input inputMode="decimal" value={weightKg} onChange={(e) => setWeightKg(e.target.value)} />
          </Field>

          <div className="sm:col-span-2">
            <h3 className="font-medium">Pargo: pickup point map</h3>
            <p className="text-sm text-neutral-600">
              Pargo gives you a map token when you sign up. With it, shoppers who choose a Pargo delivery option pick their point on Pargo&apos;s map.
            </p>
          </div>
          <Field label="Pargo map token (optional)"><Input autoComplete="off" maxLength={200} value={pargoToken} onChange={(e) => setPargoToken(e.target.value)} /></Field>

          {canEdit && (
            <div className="flex flex-wrap items-center gap-3 sm:col-span-2">
              <Button type="submit" disabled={busy !== null}>{busy === "save" ? "Saving…" : "Save"}</Button>
              {settings.bobGoConnected && settings.shipFrom && (
                <Button type="button" variant="secondary" disabled={busy !== null} onClick={test}>{busy === "test" ? "Asking Bob Go…" : "Test live prices"}</Button>
              )}
              {settings.bobGoConnected && (
                <Button type="button" variant="danger" disabled={busy !== null} onClick={() => save(true)}>Disconnect Bob Go</Button>
              )}
              {saved && <span role="status" className="text-sm text-emerald-700">Saved.</span>}
            </div>
          )}
        </fieldset>
      </form>
      {!canEdit && <p className="mt-2 text-sm text-neutral-500">Only owners and admins can change these.</p>}
      {rates && (
        <div className="mt-4 rounded-lg bg-neutral-50 p-4 text-sm">
          <p className="mb-2 font-medium">Bob Go offered {rates.length === 0 ? "no services for this address. Check your service levels in Bob Go." : "these prices for a sample parcel to your own address:"}</p>
          <ul className="space-y-1">
            {rates.map((r) => <li key={r.id}>{r.name}{r.estimate ? ` · ${r.estimate}` : ""}: <strong>{formatRand(r.priceCents)}</strong></li>)}
          </ul>
        </div>
      )}
      <div className="mt-3"><ErrorText>{error}</ErrorText></div>
    </Card>
  );
}
