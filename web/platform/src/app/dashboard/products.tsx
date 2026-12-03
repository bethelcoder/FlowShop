"use client";

import { useEffect, useState } from "react";
import { Button, Card, ErrorText, Field, Input } from "@/components/ui";
import { ImagePicker } from "@/components/image-picker";
import { ApiError, createProduct, formatRand, listProducts, parseRand, type Product } from "@/lib/api";
import { useSession } from "./session";

export default function ProductsPage() {
  const { store } = useSession();
  const storeId = store!.id;
  const [products, setProducts] = useState<Product[] | null>(null);
  const [title, setTitle] = useState("");
  const [price, setPrice] = useState("");
  const [description, setDescription] = useState("");
  const [image, setImage] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    listProducts(storeId).then((p) => { if (!cancelled) setProducts(p); }).catch(() => {});
    return () => { cancelled = true; };
  }, [storeId]);

  async function onAdd(e: React.FormEvent) {
    e.preventDefault();
    const priceCents = parseRand(price);
    if (priceCents === null) {
      setError("Enter a price in rand, e.g. 249.99");
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const created = await createProduct(storeId, { title, priceCents, description: description || undefined, imageUrl: image || undefined });
      setProducts((list) => [created, ...(list ?? [])]);
      setTitle(""); setPrice(""); setDescription(""); setImage("");
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't add the product.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <h1 className="text-2xl font-semibold">Products</h1>

      <Card title="Add a product">
        <form onSubmit={onAdd} className="grid gap-4 sm:grid-cols-[2fr_1fr]">
          <Field label="Title"><Input required maxLength={200} value={title} onChange={(e) => setTitle(e.target.value)} /></Field>
          <Field label="Price (R, VAT incl.)"><Input required inputMode="decimal" value={price} onChange={(e) => setPrice(e.target.value)} placeholder="249.99" /></Field>
          <div className="sm:col-span-2"><ImagePicker storeId={storeId} label="Photo (optional)" value={image} onChange={setImage} /></div>
          <div className="sm:col-span-2">
            <Field label="Description (optional)"><Input value={description} onChange={(e) => setDescription(e.target.value)} /></Field>
          </div>
          <div className="flex items-center gap-4 sm:col-span-2">
            <Button type="submit" disabled={busy}>{busy ? "Adding…" : "Add product"}</Button>
            <ErrorText>{error}</ErrorText>
          </div>
        </form>
      </Card>

      <Card title={`All products${products ? ` (${products.length})` : ""}`}>
        {products === null ? <p className="text-neutral-500">Loading…</p>
          : products.length === 0 ? <p className="text-neutral-500">No products yet.</p>
          : (
            <ul className="divide-y divide-neutral-200">
              {products.map((p) => (
                <li key={p.id} className="flex items-center justify-between gap-4 py-3">
                  {p.imageUrl
                    // eslint-disable-next-line @next/next/no-img-element -- merchant uploads on our storage/CDN
                    ? <img src={p.imageUrl} alt="" className="h-12 w-12 shrink-0 rounded-lg object-cover" />
                    : <div className="h-12 w-12 shrink-0 rounded-lg bg-neutral-100" aria-hidden />}
                  <div className="min-w-0 flex-1">
                    <p className="font-medium">{p.title}</p>
                    <p className="text-sm text-neutral-500">/products/{p.handle}</p>
                  </div>
                  <span className="font-medium">{formatRand(p.priceCents)}</span>
                </li>
              ))}
            </ul>
          )}
      </Card>
    </>
  );
}
