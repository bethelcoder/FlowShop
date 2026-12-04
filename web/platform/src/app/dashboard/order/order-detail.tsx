"use client";

import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { useEffect, useState } from "react";
import { Button, Card, ErrorText, Field, Input } from "@/components/ui";
import {
  ApiError, cancelOrder, clearOrderAttention, formatDate, formatRand, fulfilOrder, getOrder, markOrderPaid, openInvoice, storeUrl,
  whatsAppLink, type Order,
} from "@/lib/api";
import { useSession } from "../session";
import { paymentLabel, statusLabel, statusStyle } from "../orders/orders";

export default function OrderDetail() {
  const { store } = useSession();
  const storeId = store!.id;
  const canManage = store!.role !== "Staff";
  const id = useSearchParams().get("id") ?? "";
  const [order, setOrder] = useState<Order | null>(null);
  const [trackingNumber, setTrackingNumber] = useState("");
  const [trackingUrl, setTrackingUrl] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    getOrder(storeId, id).then((o) => { if (!cancelled) setOrder(o); }).catch(() => setError("Couldn't load this order."));
    return () => { cancelled = true; };
  }, [storeId, id]);

  async function run(action: () => Promise<Order | void>) {
    setBusy(true);
    setError(null);
    try {
      const result = await action();
      setOrder(result ?? (await getOrder(storeId, id)));
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "That didn't work. Please try again.");
    } finally {
      setBusy(false);
    }
  }

  if (!order) return error ? <ErrorText>{error}</ErrorText> : <p className="text-neutral-500">Loading…</p>;

  const orderPage = `${storeUrl(store!.subdomain)}/orders/${order.accessToken}`;
  const greeting = `Hi ${order.firstName}, this is ${store!.name} about your order #${order.number}.`;
  const whatsApp = whatsAppLink(order.phone, order.status === "Fulfilled" && order.trackingNumber
    ? `${greeting} It's on its way! Tracking number: ${order.trackingNumber}${order.trackingUrl ? ` (${order.trackingUrl})` : ""}`
    : order.status === "AwaitingPayment" && order.paymentProvider === "BankTransfer"
      ? `${greeting} Just a reminder to pay ${formatRand(order.totalCents)} by EFT with reference "Order ${order.number}". Details: ${orderPage}`
      : greeting);
  const a = order.shippingAddress;

  return (
    <>
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <Link href="/dashboard/orders" className="text-sm text-neutral-600 underline">← Orders</Link>
          <h1 className="flex items-center gap-3 text-2xl font-semibold">
            Order #{order.number}
            <span className={`rounded-full px-2 py-0.5 text-sm font-medium ${statusStyle[order.status]}`}>{statusLabel[order.status]}</span>
            {order.paymentTestMode && <span className="rounded bg-amber-200 px-1.5 py-0.5 text-xs font-semibold uppercase text-amber-900">Test</span>}
          </h1>
          <p className="text-sm text-neutral-500">Placed {formatDate(order.createdAt)}</p>
        </div>
        <div className="flex flex-wrap gap-3">
          {whatsApp && <a href={whatsApp} target="_blank" rel="noreferrer" className="rounded-lg border border-neutral-300 px-4 py-2 font-medium hover:bg-neutral-100">WhatsApp {order.firstName}</a>}
          <Button variant="secondary" onClick={() => openInvoice(storeId, order.id).catch(() => setError("Couldn't open the invoice."))}>Invoice</Button>
        </div>
      </div>

      {order.attention && (
        <div className="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800">
          <span>⚠ {order.attention}</span>
          <Button variant="secondary" disabled={busy} onClick={() => run(() => clearOrderAttention(storeId, order.id))}>Mark as handled</Button>
        </div>
      )}
      <ErrorText>{error}</ErrorText>

      <div className="grid gap-6 lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
        <div className="flex flex-col gap-6">
          <Card title={`Items (${order.itemCount})`}>
            <ul className="divide-y divide-neutral-200">
              {order.lines.map((l) => (
                <li key={l.variantId} className="flex items-center gap-4 py-3">
                  {l.imageUrl
                    // eslint-disable-next-line @next/next/no-img-element -- merchant uploads on our storage/CDN
                    ? <img src={l.imageUrl} alt="" className="h-12 w-12 rounded-lg object-cover" />
                    : <div className="h-12 w-12 rounded-lg bg-neutral-100" aria-hidden />}
                  <div className="flex-1">
                    <p className="font-medium">{l.title}</p>
                    <p className="text-sm text-neutral-500">{[l.variantTitle, l.sku && `SKU ${l.sku}`].filter(Boolean).join(" · ")}</p>
                  </div>
                  <span className="text-sm text-neutral-600">{formatRand(l.unitPriceCents)} × {l.quantity}</span>
                  <span className="w-24 text-right font-medium">{formatRand(l.totalCents)}</span>
                </li>
              ))}
            </ul>
            <dl className="mt-4 grid grid-cols-[1fr_auto] gap-1 text-sm">
              <dt className="text-neutral-600">Subtotal</dt><dd className="text-right">{formatRand(order.subtotalCents)}</dd>
              <dt className="text-neutral-600">Delivery ({order.deliveryName})</dt><dd className="text-right">{order.shippingCents === 0 ? "Free" : formatRand(order.shippingCents)}</dd>
              <dt className="font-semibold">Total</dt><dd className="text-right font-semibold">{formatRand(order.totalCents)}</dd>
              {order.vatCents > 0 && <><dt className="text-neutral-500">VAT included</dt><dd className="text-right text-neutral-500">{formatRand(order.vatCents)}</dd></>}
            </dl>
          </Card>

          {canManage && order.status === "AwaitingPayment" && order.paymentProvider === "BankTransfer" && (
            <Card title="Waiting for the EFT">
              <p className="mb-4 text-sm text-neutral-600">
                Check your bank account for {formatRand(order.totalCents)} with reference &quot;Order {order.number}&quot;
                {order.paymentDueAt && <> before {formatDate(order.paymentDueAt)} (the order cancels itself after that)</>}.
                Only mark it paid once the money has cleared: proof-of-payment screenshots can be faked.
              </p>
              <Button disabled={busy} onClick={() => confirm(`Has ${formatRand(order.totalCents)} cleared in your account?`) && run(() => markOrderPaid(storeId, order.id))}>
                Mark as paid
              </Button>
            </Card>
          )}

          {order.status === "Paid" && (
            <Card title="Send the order">
              <form className="grid gap-4 sm:grid-cols-2" onSubmit={(e) => { e.preventDefault(); void run(() => fulfilOrder(storeId, order.id, trackingNumber.trim(), trackingUrl.trim())); }}>
                <Field label="Tracking number (optional)"><Input maxLength={100} value={trackingNumber} onChange={(e) => setTrackingNumber(e.target.value)} placeholder="e.g. TCG123456" /></Field>
                <Field label="Tracking link (optional)"><Input type="url" value={trackingUrl} onChange={(e) => setTrackingUrl(e.target.value)} placeholder="https://…" /></Field>
                <div className="sm:col-span-2">
                  <Button type="submit" disabled={busy}>{order.deliveryType === "Collection" ? "Mark as collected" : "Mark as sent"}</Button>
                  <span className="ml-3 text-sm text-neutral-500">We&apos;ll email {order.firstName} that it&apos;s on its way.</span>
                </div>
              </form>
            </Card>
          )}

          {order.status === "Fulfilled" && (
            <Card title="Sent">
              <p className="text-sm">Sent {order.fulfilledAt && formatDate(order.fulfilledAt)}.
                {order.trackingNumber && <> Tracking: <strong>{order.trackingNumber}</strong></>}
                {order.trackingUrl && <> · <a className="text-emerald-700 underline" href={order.trackingUrl} target="_blank" rel="noreferrer">Track</a></>}
              </p>
            </Card>
          )}

          {canManage && (order.status === "AwaitingPayment" || order.status === "Paid") && (
            <details className="rounded-xl border border-neutral-200 bg-white p-6">
              <summary className="cursor-pointer font-medium text-red-700">Cancel this order</summary>
              <form className="mt-4 flex flex-wrap items-end gap-3" onSubmit={(e) => {
                e.preventDefault();
                const reason = String(new FormData(e.currentTarget).get("reason") ?? "");
                void run(() => cancelOrder(storeId, order.id, reason));
              }}>
                <Field label="Reason (the shopper sees this)"><Input name="reason" maxLength={300} placeholder="Out of stock" /></Field>
                <Button type="submit" variant="danger" disabled={busy}>Cancel order and restock</Button>
              </form>
              {order.status === "Paid" && <p className="mt-3 text-sm text-neutral-600">The shopper already paid: refund them from your {paymentLabel(order.paymentProvider)} account too.</p>}
            </details>
          )}
          {order.status === "Cancelled" && (
            <Card title="Cancelled"><p className="text-sm">{order.cancelledAt && formatDate(order.cancelledAt)}: {order.cancelReason}</p></Card>
          )}
        </div>

        <div className="flex flex-col gap-6">
          <Card title="Customer">
            <p className="font-medium">{order.customerName}</p>
            <p className="text-sm"><a className="text-emerald-700 underline" href={`mailto:${order.email}`}>{order.email}</a></p>
            <p className="text-sm"><a className="text-emerald-700 underline" href={`tel:${order.phone}`}>{order.phone}</a></p>
            {order.note && <p className="mt-3 rounded-lg bg-neutral-50 p-3 text-sm">“{order.note}”</p>}
          </Card>
          <Card title="Delivery">
            <p className="font-medium">{order.deliveryName}</p>
            {order.deliveryEstimate && <p className="text-sm text-neutral-500">{order.deliveryEstimate}</p>}
            {a && <p className="mt-2 text-sm">{[a.line1, a.line2, a.suburb, a.city, a.province, a.postalCode].filter(Boolean).map((x, i) => <span key={i}>{x}<br /></span>)}</p>}
            {order.pickupDetails && <p className="mt-2 text-sm">{order.pickupDetails}</p>}
          </Card>
          <Card title="Payment">
            <p className="text-sm">{paymentLabel(order.paymentProvider)}{order.paymentTestMode && " (test mode)"}</p>
            {order.paymentReference && <p className="text-sm text-neutral-500">Ref {order.paymentReference}</p>}
            {order.paidAt && <p className="text-sm text-neutral-500">Paid {formatDate(order.paidAt)}</p>}
          </Card>
        </div>
      </div>
    </>
  );
}
