import Link from "next/link";

const features = [
  { title: "Local payments built in", body: "Card, instant EFT and PayShap through South African gateways. No add-ons to hunt for." },
  { title: "Delivery that fits SA", body: "Door-to-door couriers plus pickup points and lockers, priced at checkout." },
  { title: "Priced in rand", body: "One monthly plan in ZAR with VAT included. No platform fee on your sales." },
  { title: "Light on data", body: "Fast pages on budget phones and prepaid data, so more shoppers finish checkout." },
];

export default function Home() {
  return (
    <main className="mx-auto flex w-full max-w-5xl flex-1 flex-col gap-16 px-6 py-16">
      <section className="flex flex-col gap-6">
        <h1 className="text-4xl font-semibold tracking-tight sm:text-5xl">
          Your online store, built for South Africa.
        </h1>
        <p className="max-w-2xl text-lg text-neutral-600">
          Open a shop in minutes, take local payments, and deliver anywhere in the country.
        </p>
        <div className="flex items-center gap-6">
          <Link
            href="/signup"
            className="inline-block rounded-lg bg-emerald-700 px-6 py-3 font-medium text-white hover:bg-emerald-800"
          >
            Start your Flowshop store
          </Link>
          <Link href="/login" className="font-medium text-emerald-700 underline">Sign in</Link>
        </div>
      </section>

      <section className="grid gap-6 sm:grid-cols-2">
        {features.map((f) => (
          <div key={f.title} className="rounded-xl border border-neutral-200 p-6">
            <h2 className="font-semibold">{f.title}</h2>
            <p className="mt-2 text-neutral-600">{f.body}</p>
          </div>
        ))}
      </section>
    </main>
  );
}
