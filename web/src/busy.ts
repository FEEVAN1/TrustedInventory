// Busy flag (DEC-112): what the app is waiting for right now. Requests, uploads, downloads and sign-in redirects register here; the
// loader (loader.tsx) shows the most important one. It only reports work in progress: it decides nothing and blocks nothing on its own.

/** What is being waited for. When several run at once the loader names the most important: sign-in, then writes, then reads. */
export type BusyKind = "load" | "download" | "save" | "upload" | "signup" | "signin";

const PRIORITY: Record<BusyKind, number> = { load: 0, download: 1, save: 2, upload: 2, signup: 3, signin: 4 };

const active = new Map<number, BusyKind>();
const listeners = new Set<(kind: BusyKind | null) => void>();
let next = 0;

function current(): BusyKind | null {
  let best: BusyKind | null = null;
  for (const kind of active.values()) if (best === null || PRIORITY[kind] > PRIORITY[best]) best = kind;
  return best;
}

function emit(): void {
  const kind = current();
  for (const listener of listeners) listener(kind);
}

/** Marks work as started; call the returned function once it ends (calling it again does nothing). */
export function beginBusy(kind: BusyKind): () => void {
  const id = ++next;
  active.set(id, kind);
  emit();
  let ended = false;
  return () => {
    if (ended) return;
    ended = true;
    active.delete(id);
    emit();
  };
}

/** Runs `work` with the busy flag raised for its whole duration, success or failure. */
export async function withBusy<T>(kind: BusyKind, work: () => Promise<T>): Promise<T> {
  const end = beginBusy(kind);
  try {
    return await work();
  } finally {
    end();
  }
}

export function subscribeBusy(listener: (kind: BusyKind | null) => void): () => void {
  listeners.add(listener);
  listener(current());
  return () => { listeners.delete(listener); };
}

/**
 * True while the person is typing in a text field. Lookups started then (search-as-you-type, scanner lookups) run quietly: a modal
 * loader would take the focus and drop the next keystrokes or scans. Saves always show the loader.
 */
export function typingInField(): boolean {
  const el = document.activeElement;
  if (el instanceof HTMLTextAreaElement) return true;
  if (el instanceof HTMLInputElement) return !["checkbox", "radio", "button", "submit", "reset", "file", "range", "color", "image"].includes(el.type);
  return el instanceof HTMLElement && el.isContentEditable;
}

// Coming back to a page from the browser's back-forward cache restores it as it was left, loader included; nothing is running then.
addEventListener("pageshow", (event) => {
  if (event.persisted && active.size > 0) {
    active.clear();
    emit();
  }
});
