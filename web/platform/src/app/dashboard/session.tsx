"use client";

import { createContext, useContext } from "react";
import type { Me, MyStore } from "@/lib/api";

export type Session = {
  me: Me;
  stores: MyStore[];
  store: MyStore | null; // the store the dashboard is working in
  selectStore: (id: string) => void;
  refresh: () => Promise<void>;
};

export const SessionContext = createContext<Session | null>(null);

export function useSession(): Session {
  const session = useContext(SessionContext);
  if (!session) throw new Error("useSession must be used inside the dashboard layout");
  return session;
}

export const canManageTeam = (store: MyStore | null) => store?.role === "Owner" || store?.role === "Admin";
