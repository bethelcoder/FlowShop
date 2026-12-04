import CollectionsPage from "./collections";

// Dashboard pages render only after the client layout has loaded the session (cookie → API), so
// they can't be part of an instant-navigation shell. See next/dist/docs/messages/instant-unrendered-segment.md.
export const instant = false;

export default function Page() {
  return <CollectionsPage />;
}
