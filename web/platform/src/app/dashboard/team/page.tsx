"use client";

import { useCallback, useEffect, useState } from "react";
import { Button, Card, ErrorText, Field, Input } from "@/components/ui";
import {
  ApiError, invite, listInvitations, listMembers, removeMember, revokeInvitation,
  type Invitation, type InvitationCreated, type Member, type StoreRole,
} from "@/lib/api";
import { canManageTeam, useSession } from "../session";

export default function TeamPage() {
  const { me, store, refresh } = useSession();
  const storeId = store!.id;
  const manager = canManageTeam(store);
  const [members, setMembers] = useState<Member[]>([]);
  const [invitations, setInvitations] = useState<Invitation[]>([]);
  const [email, setEmail] = useState("");
  const [role, setRole] = useState<StoreRole>("Staff");
  const [created, setCreated] = useState<InvitationCreated | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async () => {
    const [m, i] = await Promise.all([listMembers(storeId), manager ? listInvitations(storeId) : Promise.resolve([])]);
    setMembers(m);
    setInvitations(i);
  }, [storeId, manager]);

  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void load().catch(() => {});
  }, [load]);

  async function onInvite(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    try {
      setCreated(await invite(storeId, email, role));
      setEmail("");
      await load();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't send the invitation.");
    }
  }

  async function run(action: () => Promise<void>, leftStore = false) {
    setError(null);
    try {
      await action();
      if (leftStore) await refresh(); else await load();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "That didn't work.");
    }
  }

  return (
    <>
      <h1 className="text-2xl font-semibold">Team</h1>
      <ErrorText>{error}</ErrorText>

      {manager && (
        <Card title="Invite someone">
          <form onSubmit={onInvite} className="flex flex-wrap items-end gap-4">
            <div className="min-w-64 flex-1">
              <Field label="Email"><Input type="email" required value={email} onChange={(e) => setEmail(e.target.value)} /></Field>
            </div>
            <Field label="Role">
              <select className="rounded-lg border border-neutral-300 px-3 py-2" value={role} onChange={(e) => setRole(e.target.value as StoreRole)}>
                <option value="Staff">Staff: products and orders</option>
                {store!.role === "Owner" && <option value="Admin">Admin: also manages staff</option>}
              </select>
            </Field>
            <Button type="submit">Create invite</Button>
          </form>
          {created && (
            <div className="mt-4 rounded-lg bg-emerald-50 p-4 text-sm">
              <p>Send this link to <strong>{created.email}</strong> (valid for 7 days, works once):</p>
              <div className="mt-2 flex gap-2">
                <input readOnly className="flex-1 rounded border border-emerald-200 bg-white px-2 py-1 font-mono text-xs" value={created.inviteUrl} />
                <Button variant="secondary" type="button" onClick={() => navigator.clipboard.writeText(created.inviteUrl)}>Copy</Button>
              </div>
            </div>
          )}
        </Card>
      )}

      <Card title="Members">
        <ul className="divide-y divide-neutral-200">
          {members.map((m) => (
            <li key={m.userId} className="flex items-center justify-between py-3">
              <div>
                <p className="font-medium">{m.email}{m.userId === me.id && " (you)"}</p>
                <p className="text-sm text-neutral-500">{m.role}</p>
              </div>
              {manager && m.role !== "Owner" && (
                <Button variant="danger" onClick={() => run(() => removeMember(storeId, m.userId), m.userId === me.id)}>
                  {m.userId === me.id ? "Leave" : "Remove"}
                </Button>
              )}
            </li>
          ))}
        </ul>
      </Card>

      {manager && invitations.length > 0 && (
        <Card title="Pending invitations">
          <ul className="divide-y divide-neutral-200">
            {invitations.map((i) => (
              <li key={i.id} className="flex items-center justify-between py-3">
                <div>
                  <p className="font-medium">{i.email}</p>
                  <p className="text-sm text-neutral-500">{i.role} · expires {new Date(i.expiresAt).toLocaleDateString("en-ZA")}</p>
                </div>
                <Button variant="danger" onClick={() => run(() => revokeInvitation(storeId, i.id))}>Revoke</Button>
              </li>
            ))}
          </ul>
        </Card>
      )}
    </>
  );
}
