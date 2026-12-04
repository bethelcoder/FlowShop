"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { Card, Input } from "@/components/ui";
import { formatDate, formatRand, listOrders, type OrderStatus, type OrderSummary } from "@/lib/api";
import { useSession } from "../session";

export const statusLabel: Record<OrderStatus, string> = {
  AwaitingPayment: "Awaiting payment", Paid: "Paid · to send", Fulfilled: "Sent", Cancelled: "Cancelled",
};
export const statusStyle: Record<OrderStatus, string> = {
  AwaitingPayment: "bg-amber-50 text-amber-800", Paid: "bg-emerald-50 text-emerald-800",
  Fulfilled: "bg-neutral-100 text-neutral-700", Cancelled: "bg-red-50 text-red-700",
};
export const paymentLabel = (provider: string) => (provider === "BankTransfer" ? "EFT" : provider);

const filters: { value: OrderStatus | ""; label: string }[] = [
  { value: "", label: "All" }, { value: "Paid", label: "To send" }, { value: "AwaitingPayment", label: "Awaiting payment" },
  { value: "Fulfilled", label: "Sent" }, { value: "Cancelled", label: "Cancelled" },
];

export default function OrdersPage() {
  const { store } = useSession();
  const storeId = store!.id;
  const [orders, setOrders] = useState<OrderSummary[] | null>(null);
  const [status, setStatus] = useState<OrderStatus | "">("");
  const [query, setQuery] = useState("");

  useEffect(() => {
    let cancelled = false;
    const timer = setTimeout(() => {
      listOrders(storeId, status, query.trim()).then((o) => { if (!cancelled) setOrders(o); }).catch(() => {});
    }, query ? 250 : 0);
    return () => { cancelled = true; clearTimeout(timer); };
  }, [storeId, status, query]);

  const attention = orders?.filter((o) => o.attention).length ?? 0;

  return (
    <>
      <h1 className="text-2xl font-semibold">Orders</h1>
      {attention > 0 && (
        <p className="rounded-lg bg-red-50 px-4 py-2 text-sm text-red-800">{attention} order{attention === 1 ? " needs" : "s need"} your attention (marked ⚠).</p>
      )}

      <Card title="Orders" action={<Input type="search" placeholder="Order #, name or email" aria-label="Search orders" className="w-60" value={query} onChange={(e) => setQuery(e.target.value)} />}>
        <div className="mb-4 flex flex-wrap gap-2" role="tablist">
          {filters.map((f) => (
            <button key={f.value} role="tab" aria-selected={status === f.value} onClick={() => setStatus(f.value)}
              className={`rounded-full px-3 py-1 text-sm ${status === f.value ? "bg-neutral-900 text-white" : "bg-neutral-100 text-neutral-700 hover:bg-neutral-200"}`}>
              {f.label}
            </button>
          ))}
        </div>

        {orders === null ? <p className="text-neutral-500">Loading…</p>
          : orders.length === 0 ? <p className="text-neutral-500">{query || status ? "No orders match." : "No orders yet. Share your store link on WhatsApp and Instagram to get your first one!"}</p>
          : (
            <div className="overflow-x-auto">
              <table className="w-full text-sm">
                <thead className="text-left text-neutral-500">
                  <tr><th className="py-2 pr-3 font-medium">Order</th><th className="pr-3 font-medium">Date</th><th className="pr-3 font-medium">Customer</th>
                    <th className="pr-3 font-medium">Status</th><th className="pr-3 font-medium">Payment</th><th className="text-right font-medium">Total</th></tr>
                </thead>
                <tbody className="divide-y divide-neutral-200">
                  {orders.map((o) => (
                    <tr key={o.id} className="hover:bg-neutral-50">
                      <td className="py-3 pr-3 font-medium">
                        <Link href={`/dashboard/order?id=${o.id}`} className="underline-offset-2 hover:underline">#{o.number}</Link>
                        {o.attention && <span title={o.attention} className="ml-1 text-red-700">⚠</span>}
                      </td>
                      <td className="pr-3 text-neutral-600">{formatDate(o.createdAt)}</td>
                      <td className="pr-3">{o.customerName}<div className="text-neutral-500">{o.itemCount} item{o.itemCount === 1 ? "" : "s"}</div></td>
                      <td className="pr-3"><span className={`rounded-full px-2 py-0.5 text-xs font-medium ${statusStyle[o.status]}`}>{statusLabel[o.status]}</span></td>
                      <td className="pr-3 text-neutral-600">{paymentLabel(o.paymentProvider)}</td>
                      <td className="text-right font-medium">{formatRand(o.totalCents)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
      </Card>
    </>
  );
}
