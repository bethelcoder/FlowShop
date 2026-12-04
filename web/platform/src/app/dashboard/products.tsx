"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { Card, Input } from "@/components/ui";
import { formatRand, listProducts, type ProductSummary } from "@/lib/api";
import { useSession } from "./session";

const statusStyle = { Active: "bg-emerald-50 text-emerald-800", Draft: "bg-neutral-100 text-neutral-700", Archived: "bg-amber-50 text-amber-800" };

export default function ProductsPage() {
  const { store } = useSession();
  const storeId = store!.id;
  const [products, setProducts] = useState<ProductSummary[] | null>(null);
  const [query, setQuery] = useState("");

  useEffect(() => {
    let cancelled = false;
    const timer = setTimeout(() => {
      listProducts(storeId, query.trim() || undefined).then((p) => { if (!cancelled) setProducts(p); }).catch(() => {});
    }, query ? 250 : 0);
    return () => { cancelled = true; clearTimeout(timer); };
  }, [storeId, query]);

  return (
    <>
      <div className="flex flex-wrap items-center justify-between gap-4">
        <h1 className="text-2xl font-semibold">Products</h1>
        <div className="flex gap-3">
          {store!.role !== "Staff" && <Link href="/dashboard/import" className="rounded-lg border border-neutral-300 px-4 py-2 font-medium hover:bg-neutral-100">Import</Link>}
          <Link href="/dashboard/collections" className="rounded-lg border border-neutral-300 px-4 py-2 font-medium hover:bg-neutral-100">Collections</Link>
          <Link href="/dashboard/product" className="rounded-lg bg-emerald-700 px-4 py-2 font-medium text-white hover:bg-emerald-800">Add product</Link>
        </div>
      </div>

      <Card title={`All products${products ? ` (${products.length})` : ""}`}
        action={<Input type="search" placeholder="Search products" aria-label="Search products" value={query} onChange={(e) => setQuery(e.target.value)} className="w-56" />}>
        {products === null ? <p className="text-neutral-500">Loading…</p>
          : products.length === 0 ? (
            <p className="text-neutral-500">{query ? "No products match." : <>No products yet. <Link className="text-emerald-700 underline" href="/dashboard/product">Add your first product</Link>{store!.role !== "Staff" && <>, or <Link className="text-emerald-700 underline" href="/dashboard/import">import them from Shopify or WooCommerce</Link></>}.</>}</p>
          ) : (
            <ul className="divide-y divide-neutral-200">
              {products.map((p) => (
                <li key={p.id}>
                  <Link href={`/dashboard/product?id=${p.id}`} className="flex items-center gap-4 py-3 hover:bg-neutral-50">
                    {p.imageUrl
                      // eslint-disable-next-line @next/next/no-img-element -- merchant uploads on our storage/CDN
                      ? <img src={p.imageUrl} alt="" className="h-12 w-12 shrink-0 rounded-lg object-cover" />
                      : <div className="h-12 w-12 shrink-0 rounded-lg bg-neutral-100" aria-hidden />}
                    <div className="min-w-0 flex-1">
                      <p className="font-medium">{p.title}</p>
                      <p className="text-sm text-neutral-500">
                        {p.variantCount > 1 ? `${p.variantCount} variants · ` : ""}
                        {p.inventory === null ? "Stock not tracked" : p.inventory === 0 ? <span className="text-red-700">Sold out</span> : `${p.inventory} in stock`}
                      </p>
                    </div>
                    <span className={`rounded-full px-2 py-0.5 text-xs font-medium ${statusStyle[p.status]}`}>{p.status}</span>
                    <span className="w-28 text-right font-medium">{p.variantCount > 1 ? "from " : ""}{formatRand(p.priceCents)}</span>
                  </Link>
                </li>
              ))}
            </ul>
          )}
      </Card>
    </>
  );
}
