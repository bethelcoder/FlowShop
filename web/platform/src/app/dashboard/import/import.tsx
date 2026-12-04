"use client";

import Link from "next/link";
import { useState } from "react";
import { Button, Card, ErrorText } from "@/components/ui";
import { ApiError, importProducts, type ImportProductRow, type ImportReport } from "@/lib/api";
import { useSession } from "../session";

const outcomeLabel: Record<ImportProductRow["outcome"], string> = { Create: "Will be added", AlreadyExists: "Already in your store", Invalid: "Can't import" };
const outcomeStyle: Record<ImportProductRow["outcome"], string> = {
  Create: "bg-emerald-50 text-emerald-800", AlreadyExists: "bg-neutral-100 text-neutral-700", Invalid: "bg-red-50 text-red-800",
};

export default function ImportPage() {
  const { store } = useSession();
  const storeId = store!.id;
  const [file, setFile] = useState<File | null>(null);
  const [preview, setPreview] = useState<ImportReport | null>(null);
  const [result, setResult] = useState<ImportReport | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [showAll, setShowAll] = useState(false);

  if (store!.role === "Staff") return <p>Only store owners and admins can import products.</p>;

  async function run(chosen: File, save: boolean) {
    setBusy(true);
    setError(null);
    try {
      const report = await importProducts(storeId, chosen, save);
      if (save) setResult(report); else setPreview(report);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't read that file. Please try again.");
    } finally {
      setBusy(false);
    }
  }

  function choose(chosen: File | null) {
    setFile(chosen);
    setPreview(null);
    setResult(null);
    setShowAll(false);
    if (chosen) void run(chosen, false);
  }

  if (result) {
    return (
      <>
        <h1 className="text-2xl font-semibold">Import products</h1>
        <Card title="Done">
          <p>Added <strong>{result.created}</strong> product{result.created === 1 ? "" : "s"} from {result.format}.
            {result.newCollections.length > 0 && <> Created {result.newCollections.length} collection{result.newCollections.length === 1 ? "" : "s"}.</>}
          </p>
          {result.photosQueued > 0 && (
            <p className="mt-2 text-sm text-neutral-600">
              {result.photosQueued} photo{result.photosQueued === 1 ? " is" : "s are"} being copied from your old store in the background.
              They&apos;ll appear on your products over the next few minutes. Any that can&apos;t be fetched you can upload by hand.
            </p>
          )}
          <p className="mt-2 text-sm text-neutral-600">Check prices, stock and descriptions before you open your store. Products that were drafts in your old store are drafts here too.</p>
          <div className="mt-4 flex gap-3">
            <Link href="/dashboard" className="rounded-lg bg-emerald-700 px-4 py-2 font-medium text-white hover:bg-emerald-800">See your products</Link>
            <Button variant="secondary" onClick={() => choose(null)}>Import another file</Button>
          </div>
        </Card>
      </>
    );
  }

  const rows = preview ? (showAll ? preview.products : preview.products.slice(0, 50)) : [];

  return (
    <>
      <div>
        <Link href="/dashboard" className="text-sm text-neutral-600 underline">← Products</Link>
        <h1 className="text-2xl font-semibold">Import products</h1>
        <p className="mt-1 text-neutral-600">Bring your products over from Shopify or WooCommerce: titles, descriptions, options, prices, stock, photos and collections.</p>
      </div>

      <Card title="1. Export from your old store">
        <div className="grid gap-4 text-sm sm:grid-cols-2">
          <div>
            <p className="font-medium">Shopify</p>
            <p className="text-neutral-600">Products → <em>Export</em> → &quot;All products&quot; → &quot;CSV for Excel, Numbers, or other spreadsheet programs&quot;.</p>
          </div>
          <div>
            <p className="font-medium">WooCommerce</p>
            <p className="text-neutral-600">Products → <em>Export</em> → leave every column and product type selected → <em>Generate CSV</em>.</p>
          </div>
        </div>
      </Card>

      <Card title="2. Upload the file">
        <label className="flex flex-wrap items-center gap-3">
          <input type="file" accept=".csv,text/csv" disabled={busy} onChange={(e) => choose(e.target.files?.[0] ?? null)}
            className="text-sm file:mr-3 file:rounded-lg file:border file:border-neutral-300 file:bg-white file:px-4 file:py-2 file:font-medium hover:file:bg-neutral-100" />
          {busy && !preview && <span className="text-sm text-neutral-500">Reading {file?.name}…</span>}
        </label>
        <p className="mt-2 text-xs text-neutral-500">CSV, up to 10 MB and 5,000 products. Nothing is saved until you confirm.</p>
        <div className="mt-2"><ErrorText>{error}</ErrorText></div>
      </Card>

      {preview && (
        <Card title={`3. Check and import (${preview.format} file)`}>
          <ul className="grid gap-1 text-sm">
            <li><strong>{preview.created}</strong> product{preview.created === 1 ? "" : "s"} will be added{preview.photosQueued > 0 && <>, with {preview.photosQueued} photo{preview.photosQueued === 1 ? "" : "s"}</>}.</li>
            {preview.alreadyExist > 0 && <li><strong>{preview.alreadyExist}</strong> already in your store will be left as they are.</li>}
            {preview.invalid > 0 && <li className="text-red-700"><strong>{preview.invalid}</strong> can&apos;t be imported (see below). Fix them in the file, or add them by hand.</li>}
            {preview.newCollections.length > 0 && <li>New collections: {preview.newCollections.join(", ")}.</li>}
          </ul>

          {preview.warnings.length > 0 && (
            <details className="mt-4 rounded-lg bg-amber-50 p-3 text-sm text-amber-900">
              <summary className="cursor-pointer font-medium">{preview.warnings.length} thing{preview.warnings.length === 1 ? "" : "s"} to know</summary>
              <ul className="mt-2 grid gap-1">
                {preview.warnings.map((w, i) => <li key={i}>{w.row > 0 && <>Row {w.row} · </>}{w.product && <strong>{w.product}: </strong>}{w.message}</li>)}
              </ul>
            </details>
          )}

          <div className="mt-4 overflow-x-auto">
            <table className="w-full text-left text-sm">
              <thead className="text-neutral-500">
                <tr><th className="py-2 pr-3 font-medium">Row</th><th className="pr-3 font-medium">Product</th><th className="pr-3 font-medium">Variants</th><th className="pr-3 font-medium">Photos</th><th className="font-medium">Result</th></tr>
              </thead>
              <tbody className="divide-y divide-neutral-200">
                {rows.map((r) => (
                  <tr key={r.row} className="align-top">
                    <td className="py-2 pr-3 text-neutral-500">{r.row}</td>
                    <td className="pr-3"><span className="font-medium">{r.title}</span>{r.status !== "Active" && <span className="ml-2 text-xs text-neutral-500">({r.status.toLowerCase()})</span>}
                      <div className="text-xs text-neutral-500">/products/{r.handle}</div></td>
                    <td className="pr-3">{r.variants}</td>
                    <td className="pr-3">{r.photos}</td>
                    <td><span className={`rounded-full px-2 py-0.5 text-xs font-medium ${outcomeStyle[r.outcome]}`}>{outcomeLabel[r.outcome]}</span>
                      {r.problem && <div className="mt-1 text-xs text-neutral-600">{r.problem}</div>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            {!showAll && preview.products.length > rows.length && (
              <button className="mt-2 text-sm text-emerald-700 underline" onClick={() => setShowAll(true)}>Show all {preview.products.length}</button>
            )}
          </div>

          <div className="mt-6 flex flex-wrap items-center gap-3">
            <Button disabled={busy || preview.created === 0} onClick={() => file && run(file, true)}>
              {busy ? "Importing…" : preview.created === 0 ? "Nothing new to import" : `Import ${preview.created} product${preview.created === 1 ? "" : "s"}`}
            </Button>
            <Button variant="secondary" disabled={busy} onClick={() => choose(null)}>Choose a different file</Button>
          </div>
        </Card>
      )}
    </>
  );
}
