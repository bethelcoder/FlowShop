import { Suspense } from "react";
import OrderDetail from "./order-detail";

// Dashboard pages render only after the client layout has loaded the session (cookie → API), so
// they can't be part of an instant-navigation shell. See next/dist/docs/messages/instant-unrendered-segment.md.
export const instant = false;

export default function Page() {
  // Reads ?id= (useSearchParams), so it sits in its own Suspense boundary.
  return (
    <Suspense fallback={<p className="text-neutral-500">Loading…</p>}>
      <OrderDetail />
    </Suspense>
  );
}
