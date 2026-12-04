"use client";

import Link from "next/link";
import { useCallback, useEffect, useState } from "react";
import { Button, Card, ErrorText, Field, Input } from "@/components/ui";
import { ImagePicker } from "@/components/image-picker";
import {
  ApiError, addDeliveryMethod, createProduct, formatRand, getSetup, getStoreTheme, goLive, listDeliveryMethods,
  listPaymentMethods, listProviders, listThemes, parseRand, removeDeliveryMethod, removePaymentMethod,
  saveStoreTheme, savePaymentMethod,
  type DeliveryKind, type DeliveryMethod, type DeliveryProvider, type PaymentMethod, type ProviderDefinition, type SaveDeliveryMethod,
  type SetupStatus, type StoreTheme, type Theme,
} from "@/lib/api";
import { canManageTeam, useSession } from "../session";

type StepKey = "theme" | "product" | "payments" | "delivery" | "live";

const errorText = (err: unknown, fallback: string) => (err instanceof ApiError ? err.message : fallback);

export default function SetupWizard() {
  const { store, refresh: refreshSession } = useSession();
  const storeId = store!.id;
  const canEdit = canManageTeam(store); // Owner/Admin; the API enforces this too
  const [status, setStatus] = useState<SetupStatus | null>(null);
  const [step, setStep] = useState<StepKey | null>(null);

  const reload = useCallback(async () => {
    const next = await getSetup(storeId);
    setStatus(next);
    return next;
  }, [storeId]);

  useEffect(() => {
    let cancelled = false;
    getSetup(storeId).then((s) => {
      if (cancelled) return;
      setStatus(s);
      // Open on the first unfinished step.
      setStep(s.status === "Live" ? "live" : (s.steps.find((x) => !x.done)?.key ?? "live"));
    }).catch(() => {});
    return () => { cancelled = true; };
  }, [storeId]);

  if (!status || !step) return <p className="text-neutral-500">Loading…</p>;

  const doneCount = status.steps.filter((s) => s.done).length;
  const next = async (current: StepKey) => {
    const s = await reload();
    const order: StepKey[] = ["theme", "product", "payments", "delivery", "live"];
    const after = order.slice(order.indexOf(current) + 1);
    setStep(after.find((k) => k === "live" || !s.steps.find((x) => x.key === k)?.done) ?? "live");
  };

  return (
    <>
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="text-2xl font-semibold">{status.status === "Live" ? "Your store is live" : "Set up your store"}</h1>
          <p className="text-neutral-600">{doneCount} of {status.steps.length} steps done</p>
        </div>
        <a className="text-sm font-medium text-emerald-700 underline" href={status.status === "Live" ? status.storeUrl : status.previewUrl} target="_blank" rel="noreferrer">
          {status.status === "Live" ? "View store" : "Preview store"}
        </a>
      </div>

      <div className="h-2 overflow-hidden rounded-full bg-neutral-200" aria-hidden>
        <div className="h-full bg-emerald-600 transition-all" style={{ width: `${(doneCount / status.steps.length) * 100}%` }} />
      </div>

      {!canEdit && (
        <p className="rounded-lg bg-amber-50 px-4 py-2 text-sm text-amber-900">
          You can add products. Ask a store owner or admin to change the look, payments, delivery or to go live.
        </p>
      )}

      <div className="grid gap-6 md:grid-cols-[14rem_1fr]">
        <nav aria-label="Setup steps">
          <ol className="flex flex-col gap-1">
            {[...status.steps.map((s) => ({ key: s.key as StepKey, title: s.title, done: s.done })),
              { key: "live" as StepKey, title: "Go live", done: status.status === "Live" }].map((s, i) => (
              <li key={s.key}>
                <button type="button" onClick={() => setStep(s.key)}
                  className={`flex w-full items-center gap-3 rounded-lg px-3 py-2 text-left ${step === s.key ? "bg-white font-semibold shadow-sm ring-1 ring-neutral-200" : "hover:bg-neutral-100"}`}>
                  <span className={`grid h-6 w-6 shrink-0 place-items-center rounded-full text-xs ${s.done ? "bg-emerald-600 text-white" : "border border-neutral-300 text-neutral-500"}`}>
                    {s.done ? "✓" : i + 1}
                  </span>
                  {s.title}
                </button>
              </li>
            ))}
          </ol>
        </nav>

        <div className="flex min-w-0 flex-col gap-6">
          {step === "theme" && <LookStep storeId={storeId} canEdit={canEdit} onSaved={() => next("theme")} />}
          {step === "product" && <ProductStep storeId={storeId} onSaved={() => next("product")} />}
          {step === "payments" && <PaymentsStep storeId={storeId} canEdit={canEdit} onChanged={reload} onContinue={() => next("payments")} />}
          {step === "delivery" && <DeliveryStep storeId={storeId} canEdit={canEdit} onChanged={reload} onContinue={() => next("delivery")} />}
          {step === "live" && (
            <GoLiveStep status={status} canEdit={canEdit} onLive={async () => { setStatus(await goLive(storeId)); await refreshSession(); }} goTo={setStep} />
          )}
        </div>
      </div>
    </>
  );
}

// ---------------------------------------------------------------- 1. Look
function LookStep({ storeId, canEdit, onSaved }: { storeId: string; canEdit: boolean; onSaved: () => void }) {
  const [themes, setThemes] = useState<Theme[] | null>(null);
  const [current, setCurrent] = useState<StoreTheme | null>(null);
  const [themeId, setThemeId] = useState("");
  const [values, setValues] = useState<Record<string, string>>({});
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    let cancelled = false;
    Promise.all([listThemes(storeId), getStoreTheme(storeId)]).then(([list, saved]) => {
      if (cancelled) return;
      setThemes(list);
      setCurrent(saved);
      setThemeId(saved.theme);
      setValues(saved.settings);
    }).catch(() => setError("Couldn't load themes."));
    return () => { cancelled = true; };
  }, [storeId]);

  if (!themes || !current) return <Card title="Choose your look"><p className="text-neutral-500">{error ?? "Loading…"}</p></Card>;
  const theme = themes.find((t) => t.id === themeId) ?? themes[0];

  function pick(id: string) {
    if (id === theme.id) return;
    // Switching themes: carry over only what the merchant changed (e.g. their logo or announcement);
    // anything still at the old theme's default takes the new theme's default.
    const next = themes!.find((t) => t.id === id)!;
    const oldDefaults = Object.fromEntries(theme.settings.map((s) => [s.id, s.default]));
    setThemeId(id);
    setValues((old) => Object.fromEntries(next.settings.map((s) => {
      const changed = old[s.id] !== undefined && old[s.id] !== oldDefaults[s.id];
      return [s.id, changed ? old[s.id] : s.default];
    })));
  }

  async function onSave(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await saveStoreTheme(storeId, theme.id, values);
      onSaved();
    } catch (err) {
      setError(errorText(err, "Couldn't save the look."));
    } finally {
      setBusy(false);
    }
  }

  const set = (id: string, value: string) => setValues((v) => ({ ...v, [id]: value }));

  return (
    <Card title="Choose your look">
      <form onSubmit={onSave} className="flex flex-col gap-6">
        <div className="grid gap-4 sm:grid-cols-2">
          {themes.map((t) => (
            <button key={t.id} type="button" disabled={!canEdit} onClick={() => pick(t.id)}
              className={`overflow-hidden rounded-xl border text-left ${t.id === theme.id ? "border-emerald-700 ring-2 ring-emerald-700" : "border-neutral-200 hover:border-neutral-400"}`}>
              <div className="flex h-24 items-end gap-2 p-3" style={{ background: t.preview.background }}>
                <span className="h-10 flex-1 rounded" style={{ background: t.preview.ink, opacity: 0.12 }} />
                <span className="h-14 flex-1 rounded" style={{ background: t.preview.ink, opacity: 0.12 }} />
                <span className="h-6 w-16 rounded" style={{ background: t.id === theme.id ? values.accent_color ?? t.preview.accent : t.preview.accent }} />
              </div>
              <div className="p-3">
                <p className="font-semibold">{t.name} <span className="text-sm font-normal text-neutral-500">· {t.bestFor}</span></p>
                <p className="text-sm text-neutral-600">{t.description}</p>
              </div>
            </button>
          ))}
        </div>

        <fieldset disabled={!canEdit} className="grid gap-4 sm:grid-cols-2">
          {theme.settings.map((s) => {
            const value = values[s.id] ?? s.default;
            switch (s.type) {
              case "color":
                return (
                  <Field key={s.id} label={s.label}>
                    <div className="flex items-center gap-2">
                      <input type="color" value={value} onChange={(e) => set(s.id, e.target.value)} className="h-10 w-14 rounded border border-neutral-300" />
                      <Input value={value} onChange={(e) => set(s.id, e.target.value)} className="w-32 font-mono" />
                    </div>
                  </Field>
                );
              case "image":
                return <div key={s.id} className="sm:col-span-2"><ImagePicker storeId={storeId} label={s.label} value={value} onChange={(url) => set(s.id, url)} /></div>;
              case "checkbox":
                return (
                  <label key={s.id} className="flex items-center gap-2 sm:col-span-2">
                    <input type="checkbox" checked={value === "true"} onChange={(e) => set(s.id, String(e.target.checked))} />
                    {s.label}
                  </label>
                );
              case "select":
                return (
                  <Field key={s.id} label={s.label}>
                    <select value={value} onChange={(e) => set(s.id, e.target.value)} className="rounded-lg border border-neutral-300 px-3 py-2">
                      {s.options?.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
                    </select>
                  </Field>
                );
              default:
                return (
                  <div key={s.id} className="sm:col-span-2">
                    <Field label={s.label} hint={s.help ? <span className="text-xs text-neutral-500">{s.help}</span> : undefined}>
                      <Input value={value} maxLength={s.maxLength} placeholder={s.placeholder} onChange={(e) => set(s.id, e.target.value)} />
                    </Field>
                  </div>
                );
            }
          })}
        </fieldset>

        <ErrorText>{error}</ErrorText>
        {canEdit && <div><Button type="submit" disabled={busy}>{busy ? "Saving…" : "Save look and continue"}</Button></div>}
      </form>
    </Card>
  );
}

// ---------------------------------------------------------------- 2. First product
function ProductStep({ storeId, onSaved }: { storeId: string; onSaved: () => void }) {
  const [title, setTitle] = useState("");
  const [price, setPrice] = useState("");
  const [description, setDescription] = useState("");
  const [image, setImage] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function onSave(e: React.FormEvent) {
    e.preventDefault();
    const priceCents = parseRand(price);
    if (priceCents === null) { setError("Enter a price in rand, e.g. 249.99"); return; }
    setBusy(true);
    setError(null);
    try {
      await createProduct(storeId, { title, priceCents, description: description || undefined, imageUrl: image || undefined });
      onSaved();
    } catch (err) {
      setError(errorText(err, "Couldn't add the product."));
      setBusy(false);
    }
  }

  return (
    <Card title="Add your first product">
      <form onSubmit={onSave} className="grid gap-4 sm:grid-cols-[2fr_1fr]">
        <Field label="Title"><Input required maxLength={200} value={title} onChange={(e) => setTitle(e.target.value)} placeholder="Linen wrap dress" /></Field>
        <Field label="Price (R, VAT incl.)"><Input required inputMode="decimal" value={price} onChange={(e) => setPrice(e.target.value)} placeholder="499.00" /></Field>
        <div className="sm:col-span-2"><ImagePicker storeId={storeId} label="Photo" value={image} onChange={setImage} /></div>
        <div className="sm:col-span-2">
          <Field label="Description (optional)">
            <textarea value={description} onChange={(e) => setDescription(e.target.value)} rows={3} maxLength={10000}
              className="rounded-lg border border-neutral-300 px-3 py-2 outline-none focus:border-emerald-700" />
          </Field>
        </div>
        <div className="flex items-center gap-4 sm:col-span-2">
          <Button type="submit" disabled={busy}>{busy ? "Adding…" : "Add product and continue"}</Button>
          <ErrorText>{error}</ErrorText>
        </div>
      </form>
    </Card>
  );
}

// ---------------------------------------------------------------- 3. Payments
function PaymentsStep({ storeId, canEdit, onChanged, onContinue }: {
  storeId: string; canEdit: boolean; onChanged: () => Promise<unknown>; onContinue: () => void;
}) {
  const [providers, setProviders] = useState<ProviderDefinition[] | null>(null);
  const [methods, setMethods] = useState<PaymentMethod[]>([]);
  const [open, setOpen] = useState<string | null>(null);

  const load = useCallback(() => listPaymentMethods(storeId).then(setMethods), [storeId]);

  useEffect(() => {
    let cancelled = false;
    Promise.all([listProviders(storeId), listPaymentMethods(storeId)]).then(([p, m]) => {
      if (!cancelled) { setProviders(p); setMethods(m); }
    }).catch(() => {});
    return () => { cancelled = true; };
  }, [storeId]);

  if (!providers) return <Card title="Set up payments"><p className="text-neutral-500">Loading…</p></Card>;
  const anyEnabled = methods.some((m) => m.enabled);

  return (
    <Card title="Set up payments">
      <p className="mb-4 text-sm text-neutral-600">
        Use your own gateway accounts: money goes straight to you and Flowshop never holds it. Keys are encrypted and never shown again.
      </p>
      <ul className="flex flex-col gap-3">
        {providers.map((p) => {
          const method = methods.find((m) => m.provider === p.provider);
          return (
            <li key={p.provider} className="rounded-xl border border-neutral-200">
              <div className="flex flex-wrap items-center justify-between gap-3 p-4">
                <div className="min-w-0">
                  <p className="font-semibold">
                    {p.name}
                    {method && <span className={`ml-2 rounded-full px-2 py-0.5 text-xs ${method.enabled ? "bg-emerald-50 text-emerald-800" : "bg-neutral-100 text-neutral-600"}`}>
                      {method.enabled ? (method.testMode ? "Connected · test mode" : "Connected") : "Off"}
                    </span>}
                  </p>
                  <p className="text-sm text-neutral-600">{p.description}</p>
                </div>
                {canEdit && (
                  <Button variant="secondary" type="button" onClick={() => setOpen(open === p.provider ? null : p.provider)}>
                    {open === p.provider ? "Close" : method ? "Edit" : "Connect"}
                  </Button>
                )}
              </div>
              {open === p.provider && (
                <ProviderForm storeId={storeId} provider={p} method={method}
                  onSaved={async () => { setOpen(null); await load(); await onChanged(); }} />
              )}
            </li>
          );
        })}
      </ul>
      <div className="mt-6 flex items-center gap-4">
        <Button type="button" disabled={!anyEnabled} onClick={onContinue}>Continue</Button>
        {!anyEnabled && <span className="text-sm text-neutral-500">Connect at least one way to get paid.</span>}
      </div>
    </Card>
  );
}

function ProviderForm({ storeId, provider, method, onSaved }: {
  storeId: string; provider: ProviderDefinition; method?: PaymentMethod; onSaved: () => Promise<void>;
}) {
  const [fields, setFields] = useState<Record<string, string>>(() => ({ ...(method?.settings ?? {}) }));
  const [testMode, setTestMode] = useState(method?.testMode ?? false);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function onSave(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await savePaymentMethod(storeId, provider.provider, fields, testMode);
      await onSaved();
    } catch (err) {
      setError(errorText(err, "Couldn't save."));
      setBusy(false);
    }
  }

  async function onRemove() {
    if (!confirm(`Disconnect ${provider.name}? Shoppers won't be able to pay with it.`)) return;
    setBusy(true);
    await removePaymentMethod(storeId, provider.provider).catch(() => {});
    await onSaved();
  }

  return (
    <form onSubmit={onSave} className="grid gap-4 border-t border-neutral-200 p-4 sm:grid-cols-2">
      {provider.fields.map((f) => {
        const saved = method?.secretHints[f.id];
        return (
          <Field key={f.id} label={`${f.label}${f.required ? "" : " (optional)"}`}
            hint={<span className="text-xs text-neutral-500">{saved ? `Saved (${saved}). Leave empty to keep it.` : f.help}</span>}>
            <Input type={f.secret ? "password" : "text"} autoComplete="off" required={f.required && !saved}
              placeholder={f.placeholder ?? undefined} value={fields[f.id] ?? ""}
              onChange={(e) => setFields((v) => ({ ...v, [f.id]: e.target.value }))} />
          </Field>
        );
      })}
      {provider.supportsTestMode && (
        <label className="flex items-center gap-2 sm:col-span-2">
          <input type="checkbox" checked={testMode} onChange={(e) => setTestMode(e.target.checked)} />
          Test mode (sandbox payments only)
        </label>
      )}
      <div className="flex items-center gap-4 sm:col-span-2">
        <Button type="submit" disabled={busy}>{busy ? "Saving…" : "Save"}</Button>
        {method && <Button type="button" variant="danger" disabled={busy} onClick={onRemove}>Disconnect</Button>}
        <ErrorText>{error}</ErrorText>
      </div>
    </form>
  );
}

// ---------------------------------------------------------------- 4. Delivery
const PRESETS: { label: string; method: SaveDeliveryMethod }[] = [
  { label: "Door-to-door courier · R99", method: { kind: "Courier", name: "Courier to your door", priceCents: 9900, freeOverCents: null, estimate: "2–4 working days", collectionAddress: null, enabled: true, provider: "None" } },
  { label: "Pickup point or locker · R65", method: { kind: "PickupPoint", name: "Pargo / PUDO pickup point", priceCents: 6500, freeOverCents: null, estimate: "3–5 working days", collectionAddress: null, enabled: true, provider: "None" } },
  { label: "Live courier prices (Bob Go)", method: { kind: "Courier", name: "Courier to your door", priceCents: 9900, freeOverCents: null, estimate: null, collectionAddress: null, enabled: true, provider: "BobGo" } },
  { label: "Pargo point, chosen on a map · R65", method: { kind: "PickupPoint", name: "Pargo pickup point", priceCents: 6500, freeOverCents: null, estimate: "3–5 working days", collectionAddress: null, enabled: true, provider: "Pargo" } },
];
const KIND_LABEL: Record<DeliveryKind, string> = { Courier: "Courier", PickupPoint: "Pickup point / locker", Collection: "Collect from me" };
const PROVIDERS: Record<DeliveryKind, { value: DeliveryProvider; label: string }[]> = {
  Courier: [{ value: "None", label: "My flat price" }, { value: "BobGo", label: "Live prices from Bob Go" }],
  PickupPoint: [{ value: "None", label: "Shoppers type the pickup point" }, { value: "Pargo", label: "Shoppers pick a Pargo point on a map" }],
  Collection: [{ value: "None", label: "My flat price" }],
};

function DeliveryStep({ storeId, canEdit, onChanged, onContinue }: {
  storeId: string; canEdit: boolean; onChanged: () => Promise<unknown>; onContinue: () => void;
}) {
  const [methods, setMethods] = useState<DeliveryMethod[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const blankForm = { kind: "Collection" as DeliveryKind, provider: "None" as DeliveryProvider, name: "", price: "0", freeOver: "", estimate: "", address: "" };
  const [form, setForm] = useState(blankForm);

  useEffect(() => {
    let cancelled = false;
    listDeliveryMethods(storeId).then((m) => { if (!cancelled) setMethods(m); }).catch(() => {});
    return () => { cancelled = true; };
  }, [storeId]);

  async function add(method: SaveDeliveryMethod) {
    setError(null);
    try {
      const created = await addDeliveryMethod(storeId, method);
      setMethods((list) => [...(list ?? []), created]);
      await onChanged();
      return true;
    } catch (err) {
      setError(errorText(err, "Couldn't add that option."));
      return false;
    }
  }

  async function onCustom(e: React.FormEvent) {
    e.preventDefault();
    const priceCents = parseRand(form.price);
    const freeOverCents = form.freeOver.trim() ? parseRand(form.freeOver) : null;
    if (priceCents === null || (form.freeOver.trim() && freeOverCents === null)) { setError("Enter amounts in rand, e.g. 99.00"); return; }
    const ok = await add({
      kind: form.kind, name: form.name || KIND_LABEL[form.kind], priceCents, freeOverCents,
      estimate: form.estimate || null, collectionAddress: form.kind === "Collection" ? form.address : null, enabled: true, provider: form.provider,
    });
    if (ok) setForm(blankForm);
  }

  async function onRemove(id: string) {
    await removeDeliveryMethod(storeId, id).catch(() => {});
    setMethods((list) => (list ?? []).filter((m) => m.id !== id));
    await onChanged();
  }

  const hasEnabled = (methods ?? []).some((m) => m.enabled);

  return (
    <Card title="Set up delivery">
      <p className="mb-4 text-sm text-neutral-600">
        Use your own flat prices, or show live courier prices from your Bob Go account and let shoppers pick a Pargo point on a map.
        Connect Bob Go and Pargo under <Link className="text-emerald-700 underline" href="/dashboard/settings">Settings → Couriers</Link>.
      </p>

      {methods === null ? <p className="text-neutral-500">Loading…</p> : methods.length > 0 && (
        <ul className="mb-6 divide-y divide-neutral-200 rounded-xl border border-neutral-200">
          {methods.map((m) => (
            <li key={m.id} className="flex flex-wrap items-center justify-between gap-3 p-4">
              <div>
                <p className="font-medium">{m.name} <span className="text-sm font-normal text-neutral-500">· {KIND_LABEL[m.kind]}</span></p>
                <p className="text-sm text-neutral-600">
                  {m.provider === "BobGo" ? `Live Bob Go prices (${m.priceCents === 0 ? "free" : formatRand(m.priceCents)} if Bob Go can't be reached)`
                    : m.priceCents === 0 ? "Free" : formatRand(m.priceCents)}
                  {m.provider === "Pargo" ? " · Pargo map" : ""}
                  {m.freeOverCents ? ` · free over ${formatRand(m.freeOverCents)}` : ""}
                  {m.estimate ? ` · ${m.estimate}` : ""}
                  {m.collectionAddress ? ` · ${m.collectionAddress}` : ""}
                </p>
              </div>
              {canEdit && <Button variant="danger" type="button" onClick={() => onRemove(m.id)}>Remove</Button>}
            </li>
          ))}
        </ul>
      )}

      {canEdit && (
        <>
          <p className="mb-2 text-sm font-medium">Quick add</p>
          <div className="mb-6 flex flex-wrap gap-2">
            {PRESETS.map((p) => <Button key={p.label} variant="secondary" type="button" onClick={() => add(p.method)}>+ {p.label}</Button>)}
          </div>

          <form onSubmit={onCustom} className="grid gap-4 rounded-xl bg-neutral-50 p-4 sm:grid-cols-2">
            <p className="text-sm font-medium sm:col-span-2">Or add your own</p>
            <Field label="Type">
              <select value={form.kind} onChange={(e) => setForm({ ...form, kind: e.target.value as DeliveryKind, provider: "None" })} className="rounded-lg border border-neutral-300 px-3 py-2">
                {(Object.keys(KIND_LABEL) as DeliveryKind[]).map((k) => <option key={k} value={k}>{KIND_LABEL[k]}</option>)}
              </select>
            </Field>
            {PROVIDERS[form.kind].length > 1 && (
              <Field label="Pricing / pickup">
                <select value={form.provider} onChange={(e) => setForm({ ...form, provider: e.target.value as DeliveryProvider })} className="rounded-lg border border-neutral-300 px-3 py-2">
                  {PROVIDERS[form.kind].map((p) => <option key={p.value} value={p.value}>{p.label}</option>)}
                </select>
              </Field>
            )}
            <Field label="Name shoppers see"><Input maxLength={80} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} placeholder={KIND_LABEL[form.kind]} /></Field>
            <Field label={form.provider === "BobGo" ? "Fallback price (R) if Bob Go can't be reached" : "Price (R)"}><Input inputMode="decimal" value={form.price} onChange={(e) => setForm({ ...form, price: e.target.value })} /></Field>
            <Field label="Free over (R, optional)"><Input inputMode="decimal" value={form.freeOver} onChange={(e) => setForm({ ...form, freeOver: e.target.value })} placeholder="750.00" /></Field>
            <Field label="Delivery time (optional)"><Input maxLength={60} value={form.estimate} onChange={(e) => setForm({ ...form, estimate: e.target.value })} placeholder="1–2 working days" /></Field>
            {form.kind === "Collection" && (
              <Field label="Collection address"><Input required maxLength={300} value={form.address} onChange={(e) => setForm({ ...form, address: e.target.value })} placeholder="12 Long St, Cape Town" /></Field>
            )}
            <div className="sm:col-span-2"><Button type="submit" variant="secondary">Add option</Button></div>
          </form>
        </>
      )}

      <ErrorText>{error}</ErrorText>
      <div className="mt-6 flex items-center gap-4">
        <Button type="button" disabled={!hasEnabled} onClick={onContinue}>Continue</Button>
        {!hasEnabled && <span className="text-sm text-neutral-500">Add at least one delivery option.</span>}
      </div>
    </Card>
  );
}

// ---------------------------------------------------------------- 5. Go live
function GoLiveStep({ status, canEdit, onLive, goTo }: {
  status: SetupStatus; canEdit: boolean; onLive: () => Promise<void>; goTo: (step: StepKey) => void;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  if (status.status === "Live") {
    return (
      <Card title="You're live!">
        <p className="mb-4">Shoppers can now visit <a className="font-medium text-emerald-700 underline" href={status.storeUrl} target="_blank" rel="noreferrer">{status.storeUrl}</a>.</p>
        <p className="text-sm text-neutral-600">Share the link on WhatsApp, Instagram and Facebook to get your first orders.</p>
      </Card>
    );
  }

  async function onGoLive() {
    if (!confirm("Open your store to shoppers?")) return;
    setBusy(true);
    setError(null);
    try {
      await onLive();
    } catch (err) {
      setError(errorText(err, "Couldn't go live."));
      setBusy(false);
    }
  }

  return (
    <Card title="Go live">
      <ul className="mb-6 flex flex-col gap-2">
        {status.steps.map((s) => (
          <li key={s.key} className="flex items-center justify-between gap-3">
            <span className={s.done ? "" : "text-neutral-500"}>{s.done ? "✓" : "○"} {s.title}</span>
            {!s.done && <button type="button" className="text-sm text-emerald-700 underline" onClick={() => goTo(s.key)}>Do this now</button>}
          </li>
        ))}
      </ul>
      <p className="mb-4 text-sm text-neutral-600">
        Until you go live, shoppers see an &ldquo;opening soon&rdquo; page. <a className="text-emerald-700 underline" href={status.previewUrl} target="_blank" rel="noreferrer">Preview your store</a> (only you can see it).
      </p>
      <div className="flex items-center gap-4">
        <Button type="button" disabled={!status.canGoLive || !canEdit || busy} onClick={onGoLive}>{busy ? "Opening…" : "Go live"}</Button>
        <ErrorText>{error}</ErrorText>
      </div>
    </Card>
  );
}
