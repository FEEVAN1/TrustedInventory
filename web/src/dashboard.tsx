// Dashboard (section 17 "Dashboard / stock explorer", UI-DASHBOARD, DEC-121): what is in stock now and how stock moved, from one
// server summary (getStockSummary). The server counts; the browser only draws. Quantities of different products are never added
// together: charts count stock lines, lots and ledger movements, and per-product quantities stay in the product's own unit.
import { useEffect, useRef, useState, type KeyboardEvent, type ReactNode, type RefObject } from "react";
import { request } from "./api";
import { Choice } from "./kit";
import { FailureView, Loading, useLoad } from "./ui";

interface Summary {
  asOf: string; days: number; from: string; timeZone: string; warehouseId: string | null;
  totals: { productsInStock: number; stockLines: number; lotsInStock: number; onHoldLines: number; reservedLines: number; expiringLots: number; expiredLots: number };
  quality: { qualityStatus: string; lines: number }[];
  warehouses: { warehouseId: string; code: string; name: string; products: number; lines: number }[];
  expiry: { band: string; lots: number }[];
  movementsByDay: { date: string; inbound: number; outbound: number; internal: number }[];
  movementTypes: { type: string; movements: number }[];
  topProducts: { productId: string; sku: string; name: string; unitCode: string; movements: number; inQuantity: string; outQuantity: string }[];
}
interface Warehouse { id: string; code: string; name: string }

/** The three movement directions, in a fixed order and colour (validated categorical slots 1-3; legend and table carry identity). */
const SERIES = [
  { key: "inbound", label: "Into stock", color: "var(--viz-1)" },
  { key: "internal", label: "Moved within", color: "var(--viz-3)" },
  { key: "outbound", label: "Out of stock", color: "var(--viz-2)" },
] as const;
type SeriesKey = (typeof SERIES)[number]["key"];

const PERIODS = [7, 30, 90] as const;
const BAND_LABEL: Record<string, string> = {
  Expired: "Expired", Within30Days: "Within 30 days", Within90Days: "In 31-90 days", Later: "Later", NoExpiry: "No expiry date",
};
const TYPE_LABEL: Record<string, string> = {
  Receipt: "Receipts", Putaway: "Putaway", BinTransfer: "Bin moves", Pick: "Picks", Unpick: "Unpicks", Dispatch: "Dispatches",
  TransferDispatch: "Transfers sent", TransferReceipt: "Transfers received", TransitDisposition: "Transit write-offs", QualityChange: "Quality changes",
  AdjustmentIncrease: "Adjustments up", AdjustmentDecrease: "Adjustments down", ReturnReceipt: "Returns received", Disposal: "Disposals",
  SupplierReturn: "Supplier returns", Reversal: "Reversals",
};

const fmt = new Intl.NumberFormat("en");
const n = (v: number) => fmt.format(v);
const browserZone = (() => { try { return Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC"; } catch { return "UTC"; } })();
const dayLabel = (iso: string, long = false) =>
  new Date(`${iso}T12:00:00Z`).toLocaleDateString("en-GB", long ? { weekday: "short", day: "numeric", month: "short", year: "numeric", timeZone: "UTC" }
    : { day: "numeric", month: "short", timeZone: "UTC" });

export function Dashboard() {
  const [warehouse, setWarehouse] = useState("");
  const [days, setDays] = useState<number>(30);
  const path = `/stock/summary?days=${days}&timeZone=${encodeURIComponent(browserZone)}${warehouse ? `&warehouseId=${warehouse}` : ""}`;
  const [load, reload] = useLoad(() => request<Summary>(path), [path]);
  // Refetch keeps the frame: a filter change dims the previous figures instead of blanking the page.
  const last = useRef<Summary | null>(null);
  if (load.state === "ready") last.current = load.data;
  const data = load.state === "ready" ? load.data : last.current;
  const stale = load.state !== "ready" && data !== null;
  return (
    <section aria-labelledby="dash" className="dashboard">
      <div className="title-row">
        <h2 id="dash">Dashboard</h2>
        {data && <p className="muted small-print">Updated {new Date(data.asOf).toLocaleTimeString("en-GB", { hour: "2-digit", minute: "2-digit" })} · <button type="button" className="link" onClick={reload}>Refresh</button></p>}
      </div>
      <div className="filters dash-filters">
        <label>Period
          <select value={days} onChange={(e) => setDays(Number(e.target.value))}>
            {PERIODS.map((p) => <option key={p} value={p}>Last {p} days</option>)}
          </select>
        </label>
        <Choice<Warehouse> label="Warehouse" path="/warehouses" show={(w) => `${w.code} · ${w.name}`} value={warehouse} onChange={setWarehouse} optional="All warehouses" />
      </div>
      {load.state === "failed" && <FailureView failure={load.failure} onRetry={reload} />}
      {!data && load.state === "loading" && <Loading what="the dashboard" />}
      {data && (
        <div className={stale ? "dash-body refetching" : "dash-body"} aria-busy={stale}>
          <Tiles s={data} />
          <div className="panel">
            <h3>Stock movement</h3>
            <p className="muted chart-note">Ledger movements per day over the last {data.days} days ({data.timeZone}). Each movement counts once, whatever its quantity.</p>
            <MovementChart days={data.movementsByDay} />
          </div>
          <div className="dash-grid">
            <BarPanel title="Movements by type" note={`Last ${data.days} days`} empty="No stock moved in this period."
              rows={data.movementTypes.map((t) => ({ key: t.type, label: TYPE_LABEL[t.type] ?? t.type, value: t.movements }))} unit="movement" />
            <BarPanel title="Stock lines by quality" note="On hand now" empty="Nothing is in stock."
              rows={data.quality.map((q) => ({ key: q.qualityStatus, label: q.qualityStatus, value: q.lines, href: `#/stock?quality=${q.qualityStatus}` }))}
              unit="line" hideZero={data.totals.stockLines === 0} />
            <BarPanel title="Lots by expiry" note="Lots in stock, in each warehouse's own date" empty="No lot-tracked stock."
              rows={data.expiry.map((e) => ({ key: e.band, label: BAND_LABEL[e.band] ?? e.band, value: e.lots, status: e.band === "Expired" && e.lots > 0 ? "critical" : e.band === "Within30Days" && e.lots > 0 ? "warning" : undefined }))}
              unit="lot" hideZero={data.totals.lotsInStock === 0} />
            <BarPanel title="Stock lines by warehouse" note="On hand now" empty="No warehouse holds stock."
              rows={foldOther(data.warehouses.map((w) => ({ key: w.warehouseId, label: `${w.code} · ${w.name}`, value: w.lines, href: `#/stock?warehouse=${w.warehouseId}`, detail: `${n(w.products)} product${w.products === 1 ? "" : "s"}` })), 7, "warehouse")}
              unit="line" />
          </div>
          <TopProducts s={data} />
        </div>
      )}
    </section>
  );
}

function Tiles({ s }: { s: Summary }) {
  const t = s.totals;
  const tiles: { label: string; value: number; href?: string; note?: string; status?: "warning" | "critical" }[] = [
    { label: "Products in stock", value: t.productsInStock, href: "#/stock" },
    { label: "Stock lines", value: t.stockLines, href: "#/stock", note: `${n(t.reservedLines)} with reservations` },
    { label: "Lots in stock", value: t.lotsInStock },
    { label: "Lines not available", value: t.onHoldLines, note: "Quarantine, hold, recalled or damaged", status: t.onHoldLines > 0 ? "warning" : undefined },
    { label: "Lots expiring in 30 days", value: t.expiringLots, status: t.expiringLots > 0 ? "warning" : undefined },
    { label: "Expired lots in stock", value: t.expiredLots, status: t.expiredLots > 0 ? "critical" : undefined },
  ];
  return (
    <ul className="tiles" aria-label="Stock totals">
      {tiles.map((x) => {
        const body = (
          <>
            <span className="tile-label">{x.label}</span>
            <span className="tile-value">{n(x.value)}</span>
            {x.status && <span className={`tile-status ${x.status}`}><StatusIcon status={x.status} />{x.status === "critical" ? "Needs action" : "Check soon"}</span>}
            {x.note && <span className="tile-note">{x.note}</span>}
          </>
        );
        return <li key={x.label} className="tile">{x.href ? <a href={x.href}>{body}</a> : body}</li>;
      })}
    </ul>
  );
}

function StatusIcon({ status }: { status: "warning" | "critical" }) {
  return (
    <svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true">
      {status === "critical"
        ? <><circle cx="8" cy="8" r="7" fill="var(--status-critical)" /><path d="M8 4v5M8 11.2v.6" stroke="#fff" strokeWidth="1.8" strokeLinecap="round" /></>
        : <><path d="M8 1.5 15 14H1z" fill="var(--status-warning)" /><path d="M8 6v4M8 11.8v.4" stroke="#0b0b0b" strokeWidth="1.6" strokeLinecap="round" /></>}
    </svg>
  );
}

/** Width of an element, following resizes (charts draw in real pixels so text stays readable at every width). */
function useWidth<T extends HTMLElement>(): [RefObject<T | null>, number] {
  const ref = useRef<T>(null);
  const [width, setWidth] = useState(0);
  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    setWidth(el.clientWidth);
    const ro = new ResizeObserver(() => setWidth(el.clientWidth));
    ro.observe(el);
    return () => ro.disconnect();
  }, []);
  return [ref, width];
}

function niceMax(v: number): { max: number; step: number } {
  if (v <= 4) return { max: 4, step: 1 };
  const raw = v / 4;
  const mag = 10 ** Math.floor(Math.log10(raw));
  const step = [1, 2, 2.5, 5, 10].map((m) => m * mag).find((s) => s >= raw)!;
  return { max: step * Math.ceil(v / step), step };
}

/** Stacked columns, one per day: into stock, moved within, out of stock. Hover, focus and arrow keys show a day's readout. */
function MovementChart({ days }: { days: Summary["movementsByDay"] }) {
  const [box, width] = useWidth<HTMLDivElement>();
  const [active, setActive] = useState<number | null>(null);
  const total = (d: Summary["movementsByDay"][number]) => d.inbound + d.outbound + d.internal;
  const peak = Math.max(0, ...days.map(total));
  const { max, step } = niceMax(peak);
  const height = 240;
  const pad = { top: 12, right: 8, bottom: 28, left: 40 };
  const plotW = Math.max(0, width - pad.left - pad.right);
  const plotH = height - pad.top - pad.bottom;
  const band = days.length > 0 ? plotW / days.length : 0;
  const barW = Math.max(2, Math.min(24, band * 0.7));
  const y = (v: number) => pad.top + plotH - (v / max) * plotH;
  const ticks = Array.from({ length: Math.round(max / step) + 1 }, (_, i) => i * step);
  const labelEvery = Math.max(1, Math.ceil(56 / Math.max(band, 1)));
  const shown = active ?? null;
  const current = shown === null ? undefined : days[shown];

  const onKey = (e: KeyboardEvent) => {
    if (days.length === 0) return;
    const at = active ?? days.length - 1;
    if (e.key === "ArrowLeft") { setActive(Math.max(0, at - 1)); e.preventDefault(); }
    else if (e.key === "ArrowRight") { setActive(Math.min(days.length - 1, at + 1)); e.preventDefault(); }
    else if (e.key === "Home") { setActive(0); e.preventDefault(); }
    else if (e.key === "End") { setActive(days.length - 1); e.preventDefault(); }
    else if (e.key === "Escape") setActive(null);
  };

  const totalMoves = days.reduce((a, d) => a + total(d), 0);
  return (
    <div className="viz">
      <ul className="legend" aria-label="Legend">
        {SERIES.map((s) => <li key={s.key}><span className="swatch" style={{ background: s.color }} />{s.label}</li>)}
      </ul>
      {totalMoves === 0 && <p className="empty">No stock moved in this period.</p>}
      <div ref={box} className="chart-box">
        {width > 0 && (
          <svg width={width} height={height} role="img" tabIndex={0} onKeyDown={onKey} onBlur={() => setActive(null)}
            aria-label={`Stock movements per day, ${n(totalMoves)} in total. Use the left and right arrow keys to read each day; the table below lists every value.`}
            onPointerLeave={() => setActive(null)}>
            {ticks.map((t) => (
              <g key={t}>
                <line x1={pad.left} x2={width - pad.right} y1={y(t)} y2={y(t)} className={t === 0 ? "axis" : "grid"} />
                <text x={pad.left - 6} y={y(t)} dy="0.32em" textAnchor="end" className="tick">{n(t)}</text>
              </g>
            ))}
            {days.map((d, i) => {
              const cx = pad.left + band * i + band / 2;
              let base = 0;
              const segments = SERIES.map((s) => ({ s, v: d[s.key as SeriesKey] })).filter((x) => x.v > 0);
              return (
                <g key={d.date} className={shown === i ? "col on" : shown !== null ? "col dim" : "col"}>
                  {segments.map((seg, k) => {
                    const top = y(base + seg.v);
                    const bottom = y(base);
                    base += seg.v;
                    const h = Math.max(0, bottom - top - (k > 0 ? 2 : 0)); // 2px surface gap between stacked segments
                    const last = k === segments.length - 1;
                    return last
                      ? <path key={seg.s.key} d={roundedTop(cx - barW / 2, top, barW, h, Math.min(4, barW / 2, h))} fill={seg.s.color} />
                      : <rect key={seg.s.key} x={cx - barW / 2} y={top} width={barW} height={h} fill={seg.s.color} />;
                  })}
                  {i % labelEvery === (days.length - 1) % labelEvery && (
                    <text x={cx} y={height - pad.bottom + 16} textAnchor="middle" className="tick">{dayLabel(d.date)}</text>
                  )}
                  <rect x={pad.left + band * i} y={pad.top} width={band} height={plotH} fill="transparent"
                    onPointerEnter={() => setActive(i)} onPointerMove={() => setActive(i)} onClick={() => setActive(i)} />
                </g>
              );
            })}
          </svg>
        )}
        {shown !== null && current && width > 0 && (
          <div className="viz-tip" role="status" style={{ left: Math.min(Math.max(pad.left + band * shown + band / 2, 90), width - 90) }}>
            <strong className="tip-title">{dayLabel(current.date, true)}</strong>
            {[...SERIES].reverse().map((s) => (
              <span key={s.key} className="tip-row"><span className="tip-key" style={{ background: s.color }} /><b>{n(current[s.key as SeriesKey])}</b> {s.label.toLowerCase()}</span>
            ))}
            <span className="tip-row total"><b>{n(total(current))}</b> in all</span>
          </div>
        )}
      </div>
      <details className="table-view">
        <summary>Show the figures as a table</summary>
        <div className="table-scroll" tabIndex={0} role="region" aria-label="Stock movements per day, table">
          <table>
            <caption className="sr-only">Stock movements per day</caption>
            <thead><tr><th scope="col">Day</th>{SERIES.map((s) => <th key={s.key} scope="col">{s.label}</th>)}<th scope="col">All</th></tr></thead>
            <tbody>{[...days].reverse().map((d) => (
              <tr key={d.date}><th scope="row">{dayLabel(d.date, true)}</th><td>{n(d.inbound)}</td><td>{n(d.internal)}</td><td>{n(d.outbound)}</td><td>{n(total(d))}</td></tr>
            ))}</tbody>
          </table>
        </div>
      </details>
    </div>
  );
}

/** A column with a 4px rounded data end and a square base. */
function roundedTop(x: number, top: number, w: number, h: number, r: number): string {
  if (h <= 0) return "";
  const rr = Math.max(0, Math.min(r, h));
  return `M${x},${top + h}V${top + rr}Q${x},${top} ${x + rr},${top}H${x + w - rr}Q${x + w},${top} ${x + w},${top + rr}V${top + h}Z`;
}

interface BarRow { key: string; label: string; value: number; href?: string; detail?: string; status?: "warning" | "critical" }

/** A ranked list of horizontal bars (one series, values at the tip): small enough to read without a tooltip. */
function BarPanel({ title, note, rows, unit, empty, hideZero }: { title: string; note: string; rows: BarRow[]; unit: string; empty: string; hideZero?: boolean }) {
  const peak = Math.max(1, ...rows.map((r) => r.value));
  const nothing = rows.length === 0 || rows.every((r) => r.value === 0) || hideZero;
  // Long labels (warehouse names) get their own line above the bar instead of being squeezed into a narrow column.
  const stacked = rows.some((r) => r.label.length + (r.detail?.length ?? 0) > 22);
  return (
    <div className="panel bar-panel">
      <h3>{title}</h3>
      <p className="muted chart-note">{note}</p>
      {nothing ? <p className="empty">{empty}</p> : (
        <ul className={stacked ? "hbars stacked" : "hbars"}>
          {rows.map((r) => {
            const label: ReactNode = r.href && r.value > 0 ? <a href={r.href}>{r.label}</a> : r.label;
            return (
              <li key={r.key}>
                <span className="hbar-label">{r.status && <StatusIcon status={r.status} />}{label}{r.detail && <span className="muted"> · {r.detail}</span>}</span>
                <span className="hbar-track" aria-hidden="true">
                  <span className={`hbar ${r.status ?? ""}`} style={{ width: r.value === 0 ? 0 : `max(4px, ${(r.value / peak) * 100}%)` }} />
                </span>
                <span className="hbar-value">{n(r.value)}<span className="sr-only"> {unit}{r.value === 1 ? "" : "s"}</span></span>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}

function TopProducts({ s }: { s: Summary }) {
  const peak = Math.max(1, ...s.topProducts.map((p) => p.movements));
  return (
    <div className="panel">
      <h3>Most active products</h3>
      <p className="muted chart-note">Last {s.days} days. Quantities are in each product's base unit.</p>
      {s.topProducts.length === 0 ? <p className="empty">No stock moved in this period.</p> : (
        <div className="table-scroll" tabIndex={0} role="region" aria-label="Most active products, table">
          <table className="top-products">
            <thead><tr><th scope="col">Product</th><th scope="col">Movements</th><th scope="col">Into stock</th><th scope="col">Out of stock</th></tr></thead>
            <tbody>{s.topProducts.map((p) => (
              <tr key={p.productId}>
                <th scope="row"><a href={`#/stock?product=${p.productId}`}>{p.sku}</a> <span className="muted">{p.name}</span></th>
                <td><span className="cell-label">Movements </span><span className="inline-bar"><span className="hbar" style={{ width: `${(p.movements / peak) * 100}%` }} /></span>{n(p.movements)}</td>
                <td><span className="cell-label">Into stock </span>{p.inQuantity} <span className="muted">{p.unitCode}</span></td>
                <td><span className="cell-label">Out of stock </span>{p.outQuantity} <span className="muted">{p.unitCode}</span></td>
              </tr>
            ))}</tbody>
          </table>
        </div>
      )}
    </div>
  );
}

/** Keeps the first `keep` rows (already ranked) and folds the rest into one "Other" row, so a long list never swamps the page. */
function foldOther(rows: BarRow[], keep: number, noun: string): BarRow[] {
  if (rows.length <= keep + 1) return rows;
  const rest = rows.slice(keep);
  return [...rows.slice(0, keep), {
    key: "other", label: `Other ${n(rest.length)} ${noun}s`, value: rest.reduce((a, r) => a + r.value, 0), href: "#/stock", detail: "see the stock list",
  }];
}
