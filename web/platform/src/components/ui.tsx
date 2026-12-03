import type { ComponentProps, ReactNode } from "react";

export function Field({ label, hint, children }: { label: string; hint?: ReactNode; children: ReactNode }) {
  return (
    <label className="flex flex-col gap-1.5">
      <span className="text-sm font-medium">{label}</span>
      {children}
      {hint}
    </label>
  );
}

export function Input(props: ComponentProps<"input">) {
  return <input {...props} className={`rounded-lg border border-neutral-300 px-3 py-2 outline-none focus:border-emerald-700 ${props.className ?? ""}`} />;
}

export function Button({ variant = "primary", ...props }: ComponentProps<"button"> & { variant?: "primary" | "secondary" | "danger" }) {
  const styles = {
    primary: "bg-emerald-700 text-white hover:bg-emerald-800",
    secondary: "border border-neutral-300 hover:bg-neutral-100",
    danger: "text-red-700 hover:bg-red-50",
  }[variant];
  return <button {...props} className={`rounded-lg px-4 py-2 font-medium disabled:opacity-50 ${styles} ${props.className ?? ""}`} />;
}

export function ErrorText({ children }: { children: ReactNode }) {
  return children ? <p role="alert" className="text-sm text-red-600">{children}</p> : null;
}

export function Card({ title, children, action }: { title: string; children: ReactNode; action?: ReactNode }) {
  return (
    <section className="rounded-xl border border-neutral-200 bg-white p-6">
      <div className="mb-4 flex items-center justify-between gap-4">
        <h2 className="text-lg font-semibold">{title}</h2>
        {action}
      </div>
      {children}
    </section>
  );
}
