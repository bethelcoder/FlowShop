"use client";

import { useState } from "react";
import { ApiError, uploadImage } from "@/lib/api";

/** Uploads an image to the store's media storage and reports the public URL. */
export function ImagePicker({ storeId, value, onChange, label = "Image" }: {
  storeId: string; value: string; onChange: (url: string) => void; label?: string;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function onFile(file: File | undefined) {
    if (!file) return;
    if (file.size > 5 * 1024 * 1024) { setError("Images must be under 5 MB."); return; }
    setBusy(true);
    setError(null);
    try {
      onChange((await uploadImage(storeId, file)).url);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Upload failed.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="flex flex-col gap-1.5">
      <span className="text-sm font-medium">{label}</span>
      <div className="flex items-center gap-4">
        {value
          // eslint-disable-next-line @next/next/no-img-element -- user uploads on our own storage/CDN; next/image would need every CDN host configured
          ? <img src={value} alt="" className="h-16 w-16 rounded-lg border border-neutral-200 object-cover" />
          : <div className="h-16 w-16 rounded-lg border border-dashed border-neutral-300 bg-neutral-50" aria-hidden />}
        <label className="cursor-pointer rounded-lg border border-neutral-300 px-3 py-2 text-sm font-medium hover:bg-neutral-100">
          {busy ? "Uploading…" : value ? "Replace" : "Upload"}
          <input type="file" accept="image/jpeg,image/png,image/webp" className="sr-only" disabled={busy}
            onChange={(e) => { void onFile(e.target.files?.[0]); e.target.value = ""; }} />
        </label>
        {value && <button type="button" className="text-sm text-neutral-600 underline" onClick={() => onChange("")}>Remove</button>}
      </div>
      {error && <p role="alert" className="text-sm text-red-600">{error}</p>}
    </div>
  );
}
