import { useEffect, useRef, useState, type ReactNode, type RefObject } from "react";

// The collapsible sidebar shared by the workspace app and the platform console: beside the screen on wide screens (hideable, remembered
// per browser), a drawer over the page on handhelds (Menu opens it; Escape, the backdrop, Close or choosing an entry closes it).

/** Per-viewer conveniences only; losing them just shows the full menu. */
export function readStored<T>(key: string, fallback: T): T {
  try { const raw = localStorage.getItem(key); return raw === null ? fallback : JSON.parse(raw) as T; } catch { return fallback; }
}
export function store(key: string, value: unknown): void {
  try { localStorage.setItem(key, JSON.stringify(value)); } catch { /* a convenience only */ }
}

const NARROW = "(max-width: 760px)";
export function useNarrow(): boolean {
  const [narrow, setNarrow] = useState(() => window.matchMedia(NARROW).matches);
  useEffect(() => {
    const list = window.matchMedia(NARROW);
    const on = () => setNarrow(list.matches);
    list.addEventListener("change", on);
    return () => list.removeEventListener("change", on);
  }, []);
  return narrow;
}

export interface Sidebar {
  narrow: boolean;
  shown: boolean;
  drawer: boolean;
  expanded: boolean;
  toggle: () => void;
  closeDrawer: () => void;
  /** After choosing an entry: the drawer closes; focus moves to the new screen, not back to Menu. */
  navigated: () => void;
  toggleRef: RefObject<HTMLButtonElement | null>;
  closeRef: RefObject<HTMLButtonElement | null>;
}

export function useSidebar(storageKey = "ti.menu.sidebar"): Sidebar {
  const narrow = useNarrow();
  const [shown, setShown] = useState(() => readStored(storageKey, true));
  const [drawer, setDrawer] = useState(false);
  const toggleRef = useRef<HTMLButtonElement>(null);
  const closeRef = useRef<HTMLButtonElement>(null);
  const closeDrawer = () => { setDrawer(false); toggleRef.current?.focus(); };
  useEffect(() => { if (!narrow) setDrawer(false); }, [narrow]);
  useEffect(() => {
    if (!(narrow && drawer)) return;
    closeRef.current?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "Escape") return;
      setDrawer(false);
      toggleRef.current?.focus();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [narrow, drawer]);
  return {
    narrow, shown, drawer, expanded: narrow ? drawer : shown, closeDrawer, navigated: () => setDrawer(false), toggleRef, closeRef,
    toggle: () => {
      if (narrow) setDrawer((d) => !d);
      else setShown((v) => { store(storageKey, !v); return !v; });
    },
  };
}

/** The header button that shows or hides the sidebar (wide screens) or opens the drawer (handhelds). */
export function MenuButton({ sidebar, controls }: { sidebar: Sidebar; controls: string }) {
  return (
    <button ref={sidebar.toggleRef} type="button" className="secondary menu-toggle" aria-expanded={sidebar.expanded} aria-controls={controls}
      onClick={sidebar.toggle} title={sidebar.expanded ? "Hide the menu" : "Show the menu"}>
      <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true"><path d="M4 6h16M4 12h16M4 18h16" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" /></svg>
      Menu
    </button>
  );
}

/** The sidebar beside the page content; the content is the page's main element. */
export function SidebarLayout({ sidebar, menu, children }: { sidebar: Sidebar; menu: ReactNode; children: ReactNode }) {
  const { narrow, shown, drawer } = sidebar;
  return (
    <div className={`workspace-layout${!narrow && !shown ? " sidebar-hidden" : ""}${narrow && drawer ? " drawer-open" : ""}`}>
      <div className="sidebar">
        {narrow && <button ref={sidebar.closeRef} type="button" className="secondary sidebar-close" onClick={sidebar.closeDrawer}>Close</button>}
        {menu}
      </div>
      {narrow && drawer && <div className="sidebar-backdrop" aria-hidden="true" onClick={sidebar.closeDrawer} />}
      {children}
    </div>
  );
}
