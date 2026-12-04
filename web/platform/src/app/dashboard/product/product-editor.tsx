"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { useEffect, useMemo, useState } from "react";
import { Button, Card, ErrorText, Field, Input } from "@/components/ui";
import { ImagePicker } from "@/components/image-picker";
import {
  ApiError, createProduct, deleteProduct, formatRand, getProduct, listCollections, parseRand, updateProduct,
  type Collection, type Product, type ProductImage, type ProductStatus, type SaveProduct, type VariantInput,
} from "@/lib/api";
import { useSession } from "../session";

type OptionRow = { name: string; values: string };
type VariantRow = { id: string | null; values: string[]; price: string; compareAt: string; sku: string; track: boolean; stock: string };

const MAX_IMAGES = 10;
const MAX_VARIANTS = 100;
const textArea = "rounded-lg border border-neutral-300 px-3 py-2 outline-none focus:border-emerald-700";
const rands = (cents: number | null | undefined) => (cents == null ? "" : (cents / 100).toFixed(2));
const key = (values: (string | null)[]) => values.map((v) => (v ?? "").toLowerCase()).join("\u001f");

/** Every combination of the option values, in order (S/Black, S/White, M/Black, ...). */
function combinations(options: { name: string; values: string[] }[]): string[][] {
  return options.reduce<string[][]>((acc, o) => acc.flatMap((prefix) => o.values.map((v) => [...prefix, v])), [[]]);
}

const splitValues = (text: string) => [...new Set(text.split(",").map((v) => v.trim()).filter(Boolean))];

function rowsFor(product: Product): VariantRow[] {
  return product.variants.map((v) => ({
    id: v.id, values: [v.option1, v.option2, v.option3].filter((x): x is string => x !== null),
    price: rands(v.priceCents), compareAt: rands(v.compareAtPriceCents), sku: v.sku ?? "",
    track: v.trackInventory, stock: String(v.inventoryQuantity),
  }));
}

export default function ProductEditor() {
  const { store } = useSession();
  const storeId = store!.id;
  const router = useRouter();
  const id = useSearchParams().get("id");

  const [loaded, setLoaded] = useState(!id);
  const [title, setTitle] = useState("");
  const [description, setDescription] = useState("");
  const [status, setStatus] = useState<ProductStatus>("Active");
  const [images, setImages] = useState<ProductImage[]>([]);
  const [options, setOptions] = useState<OptionRow[]>([]);
  const [variants, setVariants] = useState<VariantRow[]>([{ id: null, values: [], price: "", compareAt: "", sku: "", track: false, stock: "0" }]);
  const [collections, setCollections] = useState<Collection[]>([]);
  const [collectionIds, setCollectionIds] = useState<string[]>([]);
  const [handle, setHandle] = useState("");
  const [seoTitle, setSeoTitle] = useState("");
  const [seoDescription, setSeoDescription] = useState("");
  const [weightKg, setWeightKg] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  useEffect(() => {
    let cancelled = false;
    listCollections(storeId).then((c) => { if (!cancelled) setCollections(c); }).catch(() => {});
    if (id) {
      getProduct(storeId, id).then((p) => {
        if (cancelled) return;
        setTitle(p.title); setDescription(p.description ?? ""); setStatus(p.status); setImages(p.images);
        setOptions(p.options.map((o) => ({ name: o.name, values: o.values.join(", ") })));
        setVariants(rowsFor(p)); setCollectionIds(p.collectionIds);
        setHandle(p.handle); setSeoTitle(p.seoTitle ?? ""); setSeoDescription(p.seoDescription ?? "");
        setWeightKg(p.weightGrams ? String(p.weightGrams / 1000) : "");
        setLoaded(true);
      }).catch(() => setError("Couldn't load this product."));
    }
    return () => { cancelled = true; };
  }, [storeId, id]);

  const cleanOptions = useMemo(
    () => options.map((o) => ({ name: o.name.trim(), values: splitValues(o.values) })).filter((o) => o.name && o.values.length > 0),
    [options]);

  /** Options changed: rebuild the variant list, keeping prices/stock (and ids) of combinations that still exist. */
  function applyOptions(next: OptionRow[]) {
    setOptions(next);
    const parsed = next.map((o) => ({ name: o.name.trim(), values: splitValues(o.values) })).filter((o) => o.name && o.values.length > 0);
    setVariants((current) => {
      const byKey = new Map(current.map((v) => [key(v.values), v]));
      const template = current[0] ?? { id: null, values: [], price: "", compareAt: "", sku: "", track: false, stock: "0" };
      const combos = parsed.length === 0 ? [[]] : combinations(parsed);
      return combos.slice(0, MAX_VARIANTS).map((values) => byKey.get(key(values))
        ?? (current.length === 1 && current[0].values.length === 0 && values.length > 0 && combos.length === 1
          ? { ...current[0], values } // first option on a simple product: keep the existing variant
          : { ...template, id: null, values, sku: "", stock: template.track ? "0" : template.stock }));
    });
  }

  const updateVariant = (index: number, change: Partial<VariantRow>) =>
    setVariants((list) => list.map((v, i) => (i === index ? { ...v, ...change } : v)));

  async function onSave(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    setSaved(false);

    const inputs: VariantInput[] = [];
    for (const v of variants) {
      const price = parseRand(v.price);
      const compare = v.compareAt.trim() ? parseRand(v.compareAt) : null;
      const stock = Number(v.stock || "0");
      const name = v.values.join(" / ") || "the product";
      if (price === null) { setError(`Enter a price for ${name}, e.g. 249.99`); return; }
      if (v.compareAt.trim() && compare === null) { setError(`The "compare at" price for ${name} isn't a valid amount.`); return; }
      if (v.track && (!Number.isInteger(stock) || stock < 0)) { setError(`Stock for ${name} must be a whole number.`); return; }
      inputs.push({
        id: v.id, option1: v.values[0] ?? null, option2: v.values[1] ?? null, option3: v.values[2] ?? null, priceCents: price,
        compareAtPriceCents: compare, sku: v.sku.trim() || null, trackInventory: v.track, inventoryQuantity: v.track ? stock : 0,
      });
    }

    const weight = weightKg.trim() ? Math.round(Number(weightKg.trim().replace(",", ".")) * 1000) : null;
    if (weight !== null && (!Number.isFinite(weight) || weight <= 0)) { setError("Enter the weight in kg, e.g. 0.75"); return; }

    const body: SaveProduct = {
      title, description: description.trim() || null, status, images, options: cleanOptions, variants: inputs,
      priceCents: Math.min(...inputs.map((v) => v.priceCents)), handle: handle.trim() || null,
      seoTitle: seoTitle.trim() || null, seoDescription: seoDescription.trim() || null, collectionIds, weightGrams: weight,
    };

    setBusy(true);
    try {
      const result = id ? await updateProduct(storeId, id, body) : await createProduct(storeId, body);
      if (!id) { router.replace(`/dashboard/product?id=${result.id}`); return; }
      setVariants(rowsFor(result));
      setHandle(result.handle);
      setSaved(true);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't save the product.");
    } finally {
      setBusy(false);
    }
  }

  async function onDelete() {
    if (!id || !confirm(`Delete "${title}"? Shoppers won't be able to find it any more. Past orders keep their details.`)) return;
    setBusy(true);
    try {
      await deleteProduct(storeId, id);
      router.replace("/dashboard");
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't delete the product.");
      setBusy(false);
    }
  }

  if (!loaded) return error ? <ErrorText>{error}</ErrorText> : <p className="text-neutral-500">Loading…</p>;

  const simple = cleanOptions.length === 0;
  const previewTitle = seoTitle.trim() || title || "Product title";
  const previewDescription = seoDescription.trim() || description.trim().slice(0, 160) || "Add a description so shoppers (and Google) know what this is.";
  const previewUrl = `${store!.storeUrl}/products/${handle || "…"}`;

  return (
    <form onSubmit={onSave} className="flex flex-col gap-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <Link href="/dashboard" className="text-sm text-neutral-600 underline">← Products</Link>
          <h1 className="text-2xl font-semibold">{id ? title || "Product" : "Add product"}</h1>
        </div>
        <div className="flex items-center gap-3">
          {id && status === "Active" && <a href={previewUrl} target="_blank" rel="noreferrer" className="text-sm text-emerald-700 underline">View in store</a>}
          <Button type="submit" disabled={busy}>{busy ? "Saving…" : "Save"}</Button>
        </div>
      </div>
      <ErrorText>{error}</ErrorText>
      {saved && <p role="status" className="text-sm text-emerald-700">Saved. The store shows the change within a few seconds.</p>}

      <div className="grid gap-6 lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
        <div className="flex min-w-0 flex-col gap-6">
          <Card title="Details">
            <div className="flex flex-col gap-4">
              <Field label="Title"><Input required maxLength={200} value={title} onChange={(e) => setTitle(e.target.value)} placeholder="Shweshwe wrap dress" /></Field>
              <Field label="Description">
                <textarea className={textArea} rows={6} maxLength={10_000} value={description} onChange={(e) => setDescription(e.target.value)}
                  placeholder="Fabric, fit, sizing, care. Shoppers read this before they buy." />
              </Field>
            </div>
          </Card>

          <Card title={`Photos (${images.length}/${MAX_IMAGES})`}>
            <div className="flex flex-col gap-4">
              {images.map((image, i) => (
                <div key={image.url} className="flex items-center gap-3">
                  {/* eslint-disable-next-line @next/next/no-img-element -- merchant uploads on our storage/CDN */}
                  <img src={image.url} alt="" className="h-16 w-16 rounded-lg border border-neutral-200 object-cover" />
                  <Input className="flex-1" maxLength={200} placeholder="Describe the photo (helps blind shoppers and Google)" value={image.alt ?? ""}
                    onChange={(e) => setImages((list) => list.map((x, j) => (j === i ? { ...x, alt: e.target.value } : x)))} />
                  <div className="flex gap-1 text-sm">
                    <button type="button" disabled={i === 0} className="px-1 disabled:opacity-30" aria-label="Move up"
                      onClick={() => setImages((list) => { const next = [...list]; [next[i - 1], next[i]] = [next[i], next[i - 1]]; return next; })}>↑</button>
                    <button type="button" className="px-1 text-red-700" onClick={() => setImages((list) => list.filter((_, j) => j !== i))}>Remove</button>
                  </div>
                </div>
              ))}
              {images.length < MAX_IMAGES && (
                <ImagePicker storeId={storeId} label={images.length ? "Add another photo" : "Add a photo (the first one is the main photo)"} value=""
                  onChange={(url) => url && setImages((list) => [...list, { url, alt: null }])} />
              )}
            </div>
          </Card>

          <Card title="Options" action={options.length < 3 && (
            <Button type="button" variant="secondary" onClick={() => applyOptions([...options, { name: options.length === 0 ? "Size" : options.length === 1 ? "Colour" : "Material", values: "" }])}>
              Add option
            </Button>)}>
            {options.length === 0 ? (
              <p className="text-sm text-neutral-500">Does it come in different sizes or colours? Add an option and Flowshop makes a variant for each combination.</p>
            ) : (
              <div className="flex flex-col gap-3">
                {options.map((o, i) => (
                  <div key={i} className="grid gap-3 sm:grid-cols-[10rem_1fr_auto] sm:items-end">
                    <Field label="Option"><Input maxLength={40} value={o.name} onChange={(e) => applyOptions(options.map((x, j) => (j === i ? { ...x, name: e.target.value } : x)))} /></Field>
                    <Field label="Values, separated by commas">
                      <Input value={o.values} placeholder="S, M, L, XL" onChange={(e) => applyOptions(options.map((x, j) => (j === i ? { ...x, values: e.target.value } : x)))} />
                    </Field>
                    <Button type="button" variant="danger" onClick={() => applyOptions(options.filter((_, j) => j !== i))}>Remove</Button>
                  </div>
                ))}
              </div>
            )}
          </Card>

          <Card title={simple ? "Price and stock" : `Variants (${variants.length})`}>
            {simple ? (
              <VariantFields row={variants[0]} onChange={(c) => updateVariant(0, c)} />
            ) : (
              <div className="overflow-x-auto">
                <table className="w-full text-sm">
                  <thead className="text-left text-neutral-500">
                    <tr><th className="py-2 pr-3 font-medium">Variant</th><th className="pr-3 font-medium">Price (R)</th><th className="pr-3 font-medium">Compare at</th>
                      <th className="pr-3 font-medium">SKU</th><th className="pr-3 font-medium">Track stock</th><th className="font-medium">Stock</th></tr>
                  </thead>
                  <tbody className="divide-y divide-neutral-200">
                    {variants.map((v, i) => (
                      <tr key={key(v.values)}>
                        <td className="py-2 pr-3 font-medium">{v.values.join(" / ")}</td>
                        <td className="pr-3"><Input className="w-24" inputMode="decimal" value={v.price} onChange={(e) => updateVariant(i, { price: e.target.value })} aria-label={`Price for ${v.values.join(" / ")}`} /></td>
                        <td className="pr-3"><Input className="w-24" inputMode="decimal" value={v.compareAt} onChange={(e) => updateVariant(i, { compareAt: e.target.value })} aria-label="Compare at price" /></td>
                        <td className="pr-3"><Input className="w-28" maxLength={64} value={v.sku} onChange={(e) => updateVariant(i, { sku: e.target.value })} aria-label="SKU" /></td>
                        <td className="pr-3 text-center"><input type="checkbox" checked={v.track} onChange={(e) => updateVariant(i, { track: e.target.checked })} aria-label="Track stock" /></td>
                        <td><Input className="w-20" inputMode="numeric" disabled={!v.track} value={v.track ? v.stock : ""} onChange={(e) => updateVariant(i, { stock: e.target.value })} aria-label="Stock" /></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
                {variants.length > 1 && (
                  <button type="button" className="mt-3 text-sm text-emerald-700 underline"
                    onClick={() => setVariants((list) => list.map((v) => ({ ...v, price: list[0].price, compareAt: list[0].compareAt })))}>
                    Use the first variant&apos;s price for all
                  </button>
                )}
              </div>
            )}
          </Card>
        </div>

        <div className="flex min-w-0 flex-col gap-6">
          <Card title="Status">
            <select className="w-full rounded-lg border border-neutral-300 px-3 py-2" value={status} onChange={(e) => setStatus(e.target.value as ProductStatus)}>
              <option value="Active">Active: for sale in the store</option>
              <option value="Draft">Draft: hidden while you work on it</option>
              <option value="Archived">Archived: no longer sold</option>
            </select>
          </Card>

          <Card title="Shipping">
            <Field label="Weight per item (kg)" hint={<span className="text-xs text-neutral-500">Packed weight, for courier prices. Empty uses your store&apos;s default.</span>}>
              <Input inputMode="decimal" value={weightKg} onChange={(e) => setWeightKg(e.target.value)} placeholder="0.5" />
            </Field>
          </Card>

          <Card title="Collections">
            {collections.length === 0 ? (
              <p className="text-sm text-neutral-500">Group products (e.g. &quot;Dresses&quot;, &quot;Sale&quot;) in <Link className="underline" href="/dashboard/collections">collections</Link>. They appear in your store&apos;s menu.</p>
            ) : (
              <div className="flex flex-col gap-2">
                {collections.map((c) => (
                  <label key={c.id} className="flex items-center gap-2 text-sm">
                    <input type="checkbox" checked={collectionIds.includes(c.id)}
                      onChange={(e) => setCollectionIds((ids) => (e.target.checked ? [...ids, c.id] : ids.filter((x) => x !== c.id)))} />
                    {c.title}{!c.published && <span className="text-neutral-400">(hidden)</span>}
                  </label>
                ))}
              </div>
            )}
          </Card>

          <Card title="Search engines">
            <div className="flex flex-col gap-4">
              <div className="rounded-lg bg-neutral-50 p-3 text-sm" aria-label="Google preview">
                <p className="truncate text-xs text-neutral-600">{previewUrl}</p>
                <p className="truncate text-base text-blue-800">{previewTitle} – {store!.name}</p>
                <p className="line-clamp-2 text-neutral-600">{previewDescription}</p>
              </div>
              <Field label="URL handle" hint={<span className="text-xs text-neutral-500">Letters, numbers and dashes. Changing it breaks links you&apos;ve shared.</span>}>
                <Input maxLength={100} value={handle} onChange={(e) => setHandle(e.target.value)} placeholder="made from the title" />
              </Field>
              <Field label={`Page title (${seoTitle.length}/70)`}><Input maxLength={70} value={seoTitle} onChange={(e) => setSeoTitle(e.target.value)} placeholder={title} /></Field>
              <Field label={`Description (${seoDescription.length}/320)`}>
                <textarea className={textArea} rows={3} maxLength={320} value={seoDescription} onChange={(e) => setSeoDescription(e.target.value)} />
              </Field>
            </div>
          </Card>

          {id && <Button type="button" variant="danger" disabled={busy} onClick={onDelete}>Delete product</Button>}
        </div>
      </div>
    </form>
  );
}

function VariantFields({ row, onChange }: { row: VariantRow; onChange: (change: Partial<VariantRow>) => void }) {
  const price = parseRand(row.price);
  const compare = parseRand(row.compareAt);
  return (
    <div className="grid gap-4 sm:grid-cols-2">
      <Field label="Price (R, VAT incl.)"><Input required inputMode="decimal" value={row.price} placeholder="249.99" onChange={(e) => onChange({ price: e.target.value })} /></Field>
      <Field label="Compare-at price (optional)" hint={price !== null && compare !== null && compare > price
        ? <span className="text-xs text-emerald-700">Shows as on sale: {formatRand(compare)} → {formatRand(price)}</span>
        : <span className="text-xs text-neutral-500">The old price, shown crossed out.</span>}>
        <Input inputMode="decimal" value={row.compareAt} onChange={(e) => onChange({ compareAt: e.target.value })} />
      </Field>
      <Field label="SKU (optional)"><Input maxLength={64} value={row.sku} onChange={(e) => onChange({ sku: e.target.value })} /></Field>
      <div className="flex flex-col gap-1.5">
        <label className="flex items-center gap-2 text-sm font-medium">
          <input type="checkbox" checked={row.track} onChange={(e) => onChange({ track: e.target.checked })} /> Track stock
        </label>
        {row.track
          ? <Input inputMode="numeric" aria-label="Stock" value={row.stock} onChange={(e) => onChange({ stock: e.target.value })} />
          : <span className="text-xs text-neutral-500">Turn on to stop selling when it runs out.</span>}
      </div>
    </div>
  );
}
