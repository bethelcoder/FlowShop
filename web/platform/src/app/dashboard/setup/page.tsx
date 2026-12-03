import SetupWizard from "./setup";

// Rendered after the client layout has loaded the session, so not part of an instant-navigation shell.
// See next/dist/docs/messages/instant-unrendered-segment.md.
export const instant = false;

export default function Page() {
  return <SetupWizard />;
}
