"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { Button, Card, ErrorText, Field, Input } from "@/components/ui";
import { ImagePicker } from "@/components/image-picker";
import {
  ApiError, deleteCollection, listCollections, listProducts, saveCollection, storeUrl, type Collection, type ProductSummary,
} from "@/lib/api";
import { useSession } from "../session";

type Draft = { id: string | null; title: string; description: string; imageUrl: string; published: boolean; productIds: string[] };
const empty: Draft = { id: null, title: "", description: "", imageUrl: "", published: true, productIds: [] };

export default function CollectionsPage() {
  const { store } = useSession();
  const storeId = store!.id;
  const [collections, setCollections] = useState<Collection[] | null>(null);
  const [products, setProducts] = useState<ProductSummary[]>([]);
  const [draft, setDraft] = useState<Draft | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    Promise.all([listCollections(storeId), listProducts(storeId)])
      .then(([c, p]) => { if (!cancelled) { setCollections(c); setProducts(p); } })
      .catch(() => {});
    return () => { cancelled = true; };
  }, [storeId]);

  const edit = (c: Collection) => setDraft({
    id: c.id, title: c.title, description: c.description ?? "", imageUrl: c.imageUrl ?? "", published: c.published, productIds: c.productIds,
  });

  async function onSave(e: React.FormEvent) {
    e.preventDefault();
    if (!draft) return;
    setBusy(true);
    setError(null);
    try {
      const saved = await saveCollection(storeId, draft.id, {
        title: draft.title, description: draft.description.trim() || null, imageUrl: draft.imageUrl || null,
        published: draft.published, seoTitle: null, seoDescription: null, productIds: draft.productIds,
      });
      setCollections((list) => [...(list ?? []).filter((c) => c.id !== saved.id), saved].sort((a, b) => a.title.localeCompare(b.title)));
      setDraft(null);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't save the collection.");
    } finally {
      setBusy(false);
    }
  }

  async function onDelete(c: Collection) {
    if (!confirm(`Delete the "${c.title}" collection? The products themselves stay.`)) return;
    try {
      await deleteCollection(storeId, c.id);
      setCollections((list) => (list ?? []).filter((x) => x.id !== c.id));
      if (draft?.id === c.id) setDraft(null);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't delete the collection.");
    }
  }

  const move = (index: number, by: number) => setDraft((d) => {
    if (!d) return d;
    const ids = [...d.productIds];
    const [item] = ids.splice(index, 1);
    ids.splice(index + by, 0, item);
    return { ...d, productIds: ids };
  });

  const title = (id: string) => products.find((p) => p.id === id)?.title ?? "Deleted product";

  return (
    <>
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <Link href="/dashboard" className="text-sm text-neutral-600 underline">← Products</Link>
          <h1 className="text-2xl font-semibold">Collections</h1>
        </div>
        {!draft && <Button onClick={() => setDraft(empty)}>New collection</Button>}
      </div>
      <ErrorText>{error}</ErrorText>

      {draft && (
        <Card title={draft.id ? `Edit "${draft.title}"` : "New collection"}>
          <form onSubmit={onSave} className="grid gap-4 lg:grid-cols-2">
            <div className="flex flex-col gap-4">
              <Field label="Title"><Input required maxLength={120} value={draft.title} placeholder="Summer dresses" onChange={(e) => setDraft({ ...draft, title: e.target.value })} /></Field>
              <Field label="Description (optional)">
                <textarea className="rounded-lg border border-neutral-300 px-3 py-2" rows={3} maxLength={5000} value={draft.description}
                  onChange={(e) => setDraft({ ...draft, description: e.target.value })} />
              </Field>
              <ImagePicker storeId={storeId} label="Image (optional)" value={draft.imageUrl} onChange={(url) => setDraft({ ...draft, imageUrl: url })} />
              <label className="flex items-center gap-2 text-sm">
                <input type="checkbox" checked={draft.published} onChange={(e) => setDraft({ ...draft, published: e.target.checked })} />
                Show in the store&apos;s menu
              </label>
            </div>
            <div className="flex flex-col gap-2">
              <span className="text-sm font-medium">Products in this collection ({draft.productIds.length})</span>
              <ol className="flex flex-col gap-1">
                {draft.productIds.map((id, i) => (
                  <li key={id} className="flex items-center gap-2 rounded-lg bg-neutral-50 px-3 py-1.5 text-sm">
                    <span className="flex-1">{title(id)}</span>
                    <button type="button" disabled={i === 0} onClick={() => move(i, -1)} aria-label="Move up" className="disabled:opacity-30">↑</button>
                    <button type="button" disabled={i === draft.productIds.length - 1} onClick={() => move(i, 1)} aria-label="Move down" className="disabled:opacity-30">↓</button>
                    <button type="button" className="text-red-700" onClick={() => setDraft({ ...draft, productIds: draft.productIds.filter((x) => x !== id) })}>Remove</button>
                  </li>
                ))}
              </ol>
              <select className="rounded-lg border border-neutral-300 px-3 py-2 text-sm" value="" aria-label="Add a product"
                onChange={(e) => e.target.value && setDraft({ ...draft, productIds: [...draft.productIds, e.target.value] })}>
                <option value="">+ Add a product…</option>
                {products.filter((p) => !draft.productIds.includes(p.id)).map((p) => (
                  <option key={p.id} value={p.id}>{p.title}{p.status !== "Active" ? ` (${p.status})` : ""}</option>
                ))}
              </select>
            </div>
            <div className="flex gap-3 lg:col-span-2">
              <Button type="submit" disabled={busy}>{busy ? "Saving…" : "Save collection"}</Button>
              <Button type="button" variant="secondary" onClick={() => setDraft(null)}>Cancel</Button>
            </div>
          </form>
        </Card>
      )}

      <Card title="Your collections">
        {collections === null ? <p className="text-neutral-500">Loading…</p>
          : collections.length === 0 ? <p className="text-neutral-500">No collections yet. Shoppers can still browse &quot;All products&quot;.</p>
          : (
            <ul className="divide-y divide-neutral-200">
              {collections.map((c) => (
                <li key={c.id} className="flex items-center gap-4 py-3">
                  <div className="min-w-0 flex-1">
                    <p className="font-medium">{c.title} {!c.published && <span className="text-sm font-normal text-neutral-500">(hidden)</span>}</p>
                    <p className="text-sm text-neutral-500">{c.productIds.length} products · /collections/{c.handle}</p>
                  </div>
                  {c.published && <a className="text-sm text-emerald-700 underline" target="_blank" rel="noreferrer" href={`${storeUrl(store!.subdomain)}/collections/${c.handle}`}>View</a>}
                  <Button variant="secondary" onClick={() => edit(c)}>Edit</Button>
                  <Button variant="danger" onClick={() => onDelete(c)}>Delete</Button>
                </li>
              ))}
            </ul>
          )}
      </Card>
    </>
  );
}
