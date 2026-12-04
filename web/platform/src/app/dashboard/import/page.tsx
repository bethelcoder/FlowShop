import ImportPage from "./import";

// Dashboard pages render only after the client layout has loaded the session (see collections/page.tsx).
export const instant = false;

export default function Page() {
  return <ImportPage />;
}
