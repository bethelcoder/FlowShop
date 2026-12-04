import type { Metadata } from "next";
import { Suspense } from "react";
import ResetPasswordForm from "./reset-form";

// The link carries a one-time code: never send it to other sites in the Referer header.
export const metadata: Metadata = { title: "Choose a new password", referrer: "no-referrer" };

export default function ResetPasswordPage() {
  return (
    <main className="mx-auto w-full max-w-md px-6 py-16">
      <h1 className="text-2xl font-semibold">Choose a new password</h1>
      <Suspense>
        <ResetPasswordForm />
      </Suspense>
    </main>
  );
}
