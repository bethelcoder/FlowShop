"use client";

import { QRCodeSVG } from "qrcode.react";
import { useEffect, useState } from "react";
import { Button, Card, ErrorText, Field, Input } from "@/components/ui";
import { ApiError, changePassword, disableTwoFactor, enableTwoFactor, twoFactorStatus, type TwoFactorInfo } from "@/lib/api";
import { useSession } from "../session";

function authenticatorUri(email: string, sharedKey: string) {
  const label = encodeURIComponent(`Flowshop:${email}`);
  return `otpauth://totp/${label}?secret=${sharedKey}&issuer=Flowshop&digits=6`;
}

export default function SecurityPage() {
  const { me, refresh } = useSession();
  const [info, setInfo] = useState<TwoFactorInfo | null>(null);
  const [code, setCode] = useState("");
  const [recoveryCodes, setRecoveryCodes] = useState<string[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let current = true;
    // The first status call creates the user's authenticator key. Two calls at once (two tabs, or React's
    // dev double-run) race on that insert and one fails, so retry once: by then the key exists.
    twoFactorStatus()
      .catch(() => twoFactorStatus())
      .then((result) => { if (current) setInfo(result); })
      .catch(() => { if (current) setError("Couldn't load your security settings."); });
    return () => { current = false; };
  }, []);

  async function onEnable(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    try {
      const result = await enableTwoFactor(code.replace(/\s/g, ""));
      setInfo(result);
      setRecoveryCodes(result.recoveryCodes);
      setCode("");
      await refresh();
    } catch {
      setError("That code didn't match. Check your phone's time and try the newest code.");
    }
  }

  async function onDisable() {
    if (!confirm("Turn off two-step sign-in? Your account will only be protected by your password.")) return;
    setError(null);
    try {
      setInfo(await disableTwoFactor());
      setRecoveryCodes(null);
      await refresh();
    } catch {
      setError("Couldn't turn off two-step sign-in.");
    }
  }

  return (
    <>
      <h1 className="text-2xl font-semibold">Security</h1>
      <ErrorText>{error}</ErrorText>

      <Card title="Two-step sign-in">
        {!info ? <p className="text-neutral-500">Loading…</p>
          : info.isTwoFactorEnabled ? (
            <div className="flex flex-col gap-4">
              <p className="text-emerald-700">On. You&apos;ll enter a code from your authenticator app when you sign in.</p>
              <p className="text-sm text-neutral-600">Recovery codes left: {info.recoveryCodesLeft}</p>
              {recoveryCodes && (
                <div className="rounded-lg bg-amber-50 p-4">
                  <p className="font-medium">Save these recovery codes somewhere safe. Each works once if you lose your phone. They won&apos;t be shown again.</p>
                  <ul className="mt-2 grid grid-cols-2 gap-1 font-mono text-sm">{recoveryCodes.map((c) => <li key={c}>{c}</li>)}</ul>
                </div>
              )}
              <div><Button variant="danger" onClick={onDisable}>Turn off</Button></div>
            </div>
          ) : (
            <form onSubmit={onEnable} className="flex flex-col gap-4">
              <p>Scan this with Google Authenticator, Microsoft Authenticator or similar, then enter the 6-digit code.</p>
              <div className="flex flex-wrap items-center gap-6">
                <QRCodeSVG value={authenticatorUri(me.email, info.sharedKey)} size={160} />
                <p className="text-sm text-neutral-600">Can&apos;t scan? Enter this key:<br /><code className="font-mono">{info.sharedKey}</code></p>
              </div>
              <div className="flex items-end gap-3">
                <Field label="Code">
                  <Input required inputMode="numeric" autoComplete="one-time-code" value={code} onChange={(e) => setCode(e.target.value)} className="w-40" />
                </Field>
                <Button type="submit">Turn on</Button>
              </div>
            </form>
          )}
      </Card>

      <ChangePassword />
    </>
  );
}

function ChangePassword() {
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [repeat, setRepeat] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function onSubmit(e: React.FormEvent) {
    e.preventDefault();
    setMessage(null);
    if (next !== repeat) return setError("The two new passwords don't match.");
    setBusy(true);
    setError(null);
    try {
      await changePassword(current, next);
      setCurrent(""); setNext(""); setRepeat("");
      setMessage("Password changed. Your other devices will be signed out within a few minutes.");
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn't change your password.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card title="Password">
      <form onSubmit={onSubmit} className="grid gap-4 sm:grid-cols-3">
        <Field label="Current password"><Input type="password" required autoComplete="current-password" value={current} onChange={(e) => setCurrent(e.target.value)} /></Field>
        <Field label="New password"><Input type="password" required minLength={10} autoComplete="new-password" value={next} onChange={(e) => setNext(e.target.value)} /></Field>
        <Field label="New password again"><Input type="password" required minLength={10} autoComplete="new-password" value={repeat} onChange={(e) => setRepeat(e.target.value)} /></Field>
        <div className="flex flex-wrap items-center gap-3 sm:col-span-3">
          <Button type="submit" disabled={busy}>{busy ? "Saving…" : "Change password"}</Button>
          {message && <span className="text-sm text-emerald-700">{message}</span>}
          <ErrorText>{error}</ErrorText>
        </div>
      </form>
    </Card>
  );
}
