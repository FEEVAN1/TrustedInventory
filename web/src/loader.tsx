// Inventory loader (DEC-112): boxes drop onto a pallet, a scanner beam passes over them and a tick confirms the stack. Shown as a modal
// over the page while the app waits for the server (BusyOverlay), or in place for long-running work such as workspace setup. The
// styles live in public/loader.css, which index.html also uses for the first-load screen before this code runs.
import { useEffect, useRef, useState } from "react";
import { subscribeBusy, type BusyKind } from "./busy";

const TITLE: Record<BusyKind, string> = {
  load: "Loading",
  download: "Preparing your download",
  save: "Saving your changes",
  upload: "Uploading your file",
  signup: "Creating your workspace",
  signin: "Opening secure sign-in",
};

/** Light-hearted progress lines, decorative only (hidden from screen readers, which hear the title). */
const HINTS = ["Counting boxes", "Checking the shelves", "Scanning barcodes", "Balancing the ledger", "Tidying the bins", "Matching lot numbers"];

/** Wait this long before showing the loader, so fast answers do not flash it. */
const SHOW_AFTER_MS = 150;
/** Once shown, keep it this long, so it does not blink off the moment it appears. */
const MIN_VISIBLE_MS = 450;

/** The animated stack. Purely visual (aria-hidden); the text next to it carries the meaning. */
export function InventoryArt() {
  return (
    <svg className="ti-loader-art" viewBox="0 0 160 120" aria-hidden="true" focusable="false">
      <ellipse className="ti-loader-shadow" cx="80" cy="110" rx="56" ry="5" />
      <g className="ti-loader-pallet">
        <rect x="26" y="96" width="108" height="7" rx="2" />
        <rect x="32" y="103" width="12" height="5" rx="1" />
        <rect x="74" y="103" width="12" height="5" rx="1" />
        <rect x="116" y="103" width="12" height="5" rx="1" />
      </g>
      {([["ti-loader-box1", 38, 68], ["ti-loader-box2", 86, 68], ["ti-loader-box3", 62, 40]] as const).map(([cls, x, y]) => (
        <g key={cls} className={`ti-loader-box ${cls}`}>
          <rect className="ti-loader-carton" x={x} y={y} width="36" height="28" rx="3" />
          <rect className="ti-loader-tape" x={x + 15} y={y} width="6" height="28" />
          <rect className="ti-loader-label" x={x + 4} y={y + 15} width="10" height="9" rx="1" />
          <path className="ti-loader-code" d={`M${x + 5.5} ${y + 17}v5M${x + 7.5} ${y + 17}v5M${x + 9} ${y + 17}v5M${x + 11.5} ${y + 17}v5`} />
        </g>
      ))}
      <g className="ti-loader-beam">
        <rect x="22" y="36" width="116" height="3" rx="1.5" />
        <rect className="ti-loader-glow" x="22" y="30" width="116" height="9" rx="4" />
      </g>
      <g className="ti-loader-tick">
        <circle cx="128" cy="34" r="11" />
        <path d="m122.5 34 3.8 3.8 7.2-7.4" />
      </g>
    </svg>
  );
}

/** The loader in place (not modal), for work the screen itself tracks, such as workspace setup or payment confirmation. */
export function InventoryLoader({ title, detail }: { title: string; detail?: string | null }) {
  return (
    <div className="ti-loader inline">
      <InventoryArt />
      <p className="ti-loader-title">{title}</p>
      {detail && <p className="ti-loader-hint">{detail}</p>}
      <span className="ti-loader-bar" aria-hidden="true" />
    </div>
  );
}

/**
 * The app-wide busy flag as a full-screen layer over the page: a manual popover, so it sits in the top layer above everything (an open
 * dialog included) and takes every click until the work ends. It does not take the focus or make the page inert: something typed
 * while it shows lands in the field as before instead of being lost. Escape does not dismiss it.
 */
export function BusyOverlay() {
  const [busy, setBusy] = useState<BusyKind | null>(null);
  const [shown, setShown] = useState<BusyKind | null>(null);
  const [hint, setHint] = useState(0);
  const shownAt = useRef(0);
  const ref = useRef<HTMLDivElement>(null);

  useEffect(() => subscribeBusy(setBusy), []);

  // Delay before showing, minimum time once shown; a change of kind while shown just updates the title.
  useEffect(() => {
    if (busy) {
      if (shown) { setShown(busy); return; }
      const timer = window.setTimeout(() => { shownAt.current = Date.now(); setShown(busy); }, SHOW_AFTER_MS);
      return () => window.clearTimeout(timer);
    }
    if (!shown) return;
    const timer = window.setTimeout(() => setShown(null), Math.max(0, MIN_VISIBLE_MS - (Date.now() - shownAt.current)));
    return () => window.clearTimeout(timer);
  }, [busy, shown]);

  useEffect(() => {
    const layer = ref.current;
    if (!layer) return;
    const open = layer.matches(":popover-open");
    if (shown && !open) layer.showPopover();
    if (!shown && open) layer.hidePopover();
  }, [shown]);

  const visible = shown !== null;
  useEffect(() => {
    if (!visible) return;
    setHint(Math.floor(Math.random() * HINTS.length));
    const timer = window.setInterval(() => setHint((h) => (h + 1) % HINTS.length), 1600);
    return () => window.clearInterval(timer);
  }, [visible]);

  return (
    <div ref={ref} popover="manual" className="ti-busy">
      {shown && (
        <div className="ti-loader">
          <InventoryArt />
          <p id="ti-busy-title" className="ti-loader-title" role="status">{TITLE[shown]}…</p>
          <p className="ti-loader-hint" aria-hidden="true">{HINTS[hint]}</p>
          <span className="ti-loader-bar" aria-hidden="true" />
        </div>
      )}
    </div>
  );
}
