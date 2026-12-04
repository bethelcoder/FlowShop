"use client";

import { useEffect, useState } from "react";
import { Button, Card, ErrorText, Field, Input } from "@/components/ui";
import {
  ApiError, addDomain, checkDomain, listDomains, makeDomainPrimary, removeDomain, storeUrl, type StoreDomain,
} from "@/lib/api";
import { canManageTeam, useSession } from "../session";

function status(d: StoreDomain): { label: string; style: string } {
  if (d.live && d.isPrimary) return { label: "Live · store address", style: "bg-emerald-100 text-emerald-800" };
  if (d.live) return { label: "Live", style: "bg-emerald-100 text-emerald-800" };
  if (d.verified) return { label: "Verified · not pointing here", style: "bg-amber-100 text-amber-800" };
  return { label: "Waiting for DNS", style: "bg-neutral-100 text-neutral-700" };
}

/** Lets merchants connect domains they own. HTTPS certificates are issued automatically once DNS points at us. */
export function Domains() {
  const { store, refresh } = useSession();
  const storeId = store!.id;
  const canEdit = canManageTeam(store);
  const subdomainUrl = storeUrl(store!.subdomain);
  const [domains, setDomains] = useState<StoreDomain[] | null>(null);
  const [hostname, setHostname] = useState("");
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    listDomains(storeId).then((d) => { if (!cancelled) setDomains(d); }).catch(() => { if (!cancelled) setDomains([]); });
    return () => { cancelled = true; };
  }, [storeId]);

  async function run(key: string, action: () => Promise<void>) {
    setBusy(key);
    setError(null);
    try {
      await action();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Something went wrong. Try again.");
    } finally {
      setBusy(null);
    }
  }

  const replace = (d: StoreDomain) => setDomains((list) => (list ?? []).map((x) => (x.id === d.id ? d : x)));
  // The primary domain affects every domain's flags and the store's address: reload both.
  const reload = async () => { setDomains(await listDomains(storeId)); await refresh(); };

  const onAdd = (e: React.FormEvent) => {
    e.preventDefault();
    void run("add", async () => {
      const d = await addDomain(storeId, hostname);
      setDomains((list) => [...(list ?? []), d]);
      setHostname("");
    });
  };

  return (
    <Card title="Domains">
      <p className="mb-4 text-sm text-neutral-600">
        Your store is always reachable at <a className="text-emerald-700 underline" href={subdomainUrl} target="_blank" rel="noreferrer">{subdomainUrl.replace(/^https?:\/\//, "")}</a>.
        Connect a domain you own (like www.mystore.co.za) by adding the DNS records shown below at your domain provider.
        We check automatically and switch on HTTPS once they&apos;re in place; DNS changes can take a few hours.
      </p>

      {domains === null ? <p className="text-sm text-neutral-500">Loading…</p> : (
        <ul className="mb-4 space-y-4">
          {domains.map((d) => {
            const s = status(d);
            return (
              <li key={d.id} className="rounded-lg border border-neutral-200 p-4">
                <div className="flex flex-wrap items-center gap-3">
                  <span className="font-medium">{d.hostname}</span>
                  <span className={`rounded-full px-2 py-0.5 text-xs font-medium ${s.style}`}>{s.label}</span>
                  {canEdit && (
                    <div className="ml-auto flex gap-2">
                      <Button variant="secondary" disabled={busy !== null} onClick={() => run(`check-${d.id}`, async () => {
                        try { replace(await checkDomain(storeId, d.id)); } finally { await reload(); }
                      })}>{busy === `check-${d.id}` ? "Checking…" : "Check now"}</Button>
                      {d.verified && !d.isPrimary && (
                        <Button variant="secondary" disabled={busy !== null} onClick={() => run(`primary-${d.id}`, async () => {
                          await makeDomainPrimary(storeId, d.id);
                          await reload();
                        })}>Make store address</Button>
                      )}
                      <Button variant="danger" disabled={busy !== null} onClick={() => {
                        if (!confirm(`Disconnect ${d.hostname}?`)) return;
                        void run(`remove-${d.id}`, async () => { await removeDomain(storeId, d.id); await reload(); });
                      }}>Remove</Button>
                    </div>
                  )}
                </div>
                {d.problem && !d.live && <p className="mt-2 text-sm text-amber-800">{d.problem}</p>}
                {!d.live && (
                  <div className="mt-3 overflow-x-auto">
                    <table className="w-full text-left text-sm">
                      <thead className="text-neutral-500">
                        <tr><th className="pr-4 font-medium">Type</th><th className="pr-4 font-medium">Name / host</th><th className="pr-4 font-medium">Value</th><th className="font-medium">Found</th></tr>
                      </thead>
                      <tbody>
                        {d.records.map((r) => (
                          <tr key={`${r.type}-${r.name}-${r.value}`} className="border-t border-neutral-100 align-top">
                            <td className="py-2 pr-4 font-mono">{r.type}</td>
                            <td className="py-2 pr-4 font-mono break-all">{r.name}</td>
                            <td className="py-2 pr-4 font-mono break-all">{r.value}<div className="font-sans text-xs text-neutral-500">{r.purpose}</div></td>
                            <td className="py-2">{r.found ? "✓" : "—"}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                    {d.lastCheckedAt && <p className="mt-2 text-xs text-neutral-500">Last checked {new Date(d.lastCheckedAt).toLocaleString("en-ZA")}</p>}
                  </div>
                )}
              </li>
            );
          })}
        </ul>
      )}

      {canEdit ? (
        <form onSubmit={onAdd} className="flex flex-wrap items-end gap-3">
          <div className="min-w-64 flex-1">
            <Field label="Add a domain"><Input value={hostname} onChange={(e) => setHostname(e.target.value)} placeholder="www.mystore.co.za" required maxLength={253} /></Field>
          </div>
          <Button type="submit" disabled={busy !== null || !hostname.trim()}>{busy === "add" ? "Adding…" : "Add domain"}</Button>
        </form>
      ) : <p className="text-sm text-neutral-500">Only owners and admins can connect domains.</p>}
      <div className="mt-3"><ErrorText>{error}</ErrorText></div>
    </Card>
  );
}
