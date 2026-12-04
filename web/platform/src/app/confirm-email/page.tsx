import type { Metadata } from "next";
import { Suspense } from "react";
import ConfirmEmail from "./confirm";

export const metadata: Metadata = { title: "Confirm your email", referrer: "no-referrer" };

export default function ConfirmEmailPage() {
  return (
    <main className="mx-auto w-full max-w-md px-6 py-16">
      <h1 className="text-2xl font-semibold">Confirm your email</h1>
      <Suspense fallback={<p className="mt-6 text-neutral-500">Confirming…</p>}>
        <ConfirmEmail />
      </Suspense>
    </main>
  );
}
