// Purchase orders (INB-001, section 17 Receiving): draft an order for a supplier and warehouse, approve it so Receive can take it, and
// short-close or cancel it with a reason. Ordered, received and outstanding quantities, statuses and every rule come from the server.
import { useCallback, useState } from "react";
import { request } from "./api";
import { Act, Choice, Field, list, Name, PagedList, Pick, Screen, SearchPicker, usePaged, when, type ProductRow } from "./kit";
import { Empty, FailureView, Loaded, useLoad } from "./ui";

interface Warehouse { id: string; code: string; name: string }
interface Partner { id: string; code: string; name: string; type: string }
interface Unit { id: string; code: string; name: string }
interface Conversion { id: string; alternateUomId: string; factorToBase: string; active: boolean }
interface PurchaseOrderLine {
  id: string; lineNumber: number; productId: string; uomId: string; quantity: string; factorToBase: string; orderedBaseQuantity: string;
  receivedBaseQuantity: string; outstandingBaseQuantity: string;
}
interface PurchaseOrder {
  id: string; version: number; supplierId: string; warehouseId: string; reference: string; status: string; createdAt: string; createdBy?: string;
  approvedAt?: string | null; approvedBy?: string | null; shortCloseReason?: string | null; lines: PurchaseOrderLine[];
}
interface DraftLine { product: ProductRow; quantity: string; uomId: string; uomLabel: string }

const STATUSES = ["", "Draft", "Approved", "PartReceived", "Received", "ShortClosed", "Cancelled"];
const warehouseLabel = (w: Warehouse) => `${w.code} · ${w.name}`;
const partnerLabel = (p: Partner) => `${p.code} · ${p.name}`;

export function PurchaseOrders() {
  const [status, setStatus] = useState("");
  const [reference, setReference] = useState("");
  const [open, setOpen] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const paged = usePaged<PurchaseOrder>(`/purchase-orders?limit=50${status ? `&status=${status}` : ""}${reference.trim() ? `&reference=${encodeURIComponent(reference.trim())}` : ""}`);
  return (
    <Screen id="purchase-orders" title="Purchase orders"
      tools={<button type="button" onClick={() => { setCreating(true); setOpen(null); }}>New purchase order</button>}>
      <p className="muted">A draft is approved before goods can be received against it on Receive; receipts never exceed what is outstanding.</p>
      <div className="row">
        <Pick label="Status" value={status} onChange={setStatus} options={STATUSES} />
        <Field label="Reference" value={reference} onChange={setReference} />
      </div>
      {creating && <NewPurchaseOrder onDone={(id) => { setCreating(false); setOpen(id); paged.reload(); }} onCancel={() => setCreating(false)} />}
      <PagedList paged={paged} what="purchase orders" empty="No purchase order matches. Create one with New purchase order.">
        {(rows) => (
          <table>
            <thead><tr><th>Reference</th><th>Supplier</th><th>Warehouse</th><th>Status</th><th>Lines</th><th>Created</th><th /></tr></thead>
            <tbody>{rows.map((o) => (
              <tr key={o.id}><td>{o.reference}</td><td><Name kind="partners" id={o.supplierId} /></td><td><Name kind="warehouses" id={o.warehouseId} /></td>
                <td><span className="badge">{o.status}</span></td><td>{o.lines.length}</td><td>{when(o.createdAt)}</td>
                <td><button type="button" className="secondary small" aria-expanded={open === o.id} onClick={() => setOpen(open === o.id ? null : o.id)}>
                  {open === o.id ? "Close" : "Open"}</button></td></tr>
            ))}</tbody>
          </table>
        )}
      </PagedList>
      {open && <PurchaseOrderDetail key={open} id={open} onChanged={paged.reload} />}
    </Screen>
  );
}

/** Lines for a draft: product, quantity and one of the product's units (its base unit or an active conversion). */
function LinesEditor({ lines, onChange }: { lines: DraftLine[]; onChange: (lines: DraftLine[]) => void }) {
  const [product, setProduct] = useState<ProductRow | null>(null);
  const [quantity, setQuantity] = useState("");
  const [uomId, setUomId] = useState("");
  const [units] = useLoad(async () => {
    if (!product) return [] as { id: string; label: string }[];
    const [base, conversions] = await Promise.all([
      request<Unit>(`/units/${product.baseUomId}`),
      list<Conversion>(`/products/${product.id}/conversions?limit=100`),
    ]);
    const alternates = await Promise.all(conversions.filter((c) => c.active).map(async (c) => {
      const unit = await request<Unit>(`/units/${c.alternateUomId}`);
      return { id: unit.id, label: `${unit.code} (${c.factorToBase} × ${base.code})` };
    }));
    return [{ id: base.id, label: `${base.code} (base unit)` }, ...alternates];
  }, [product?.id]);
  const unitOptions = units.state === "ready" ? units.data : [];
  const chosen = uomId || unitOptions[0]?.id || "";
  const add = () => {
    const unit = unitOptions.find((u) => u.id === chosen);
    if (!product || !unit) return;
    onChange([...lines, { product, quantity: quantity.trim(), uomId: unit.id, uomLabel: unit.label }]);
    setProduct(null); setQuantity(""); setUomId("");
  };
  return (
    <>
      <h4>Lines</h4>
      {lines.length === 0 ? <Empty>Add at least one line.</Empty> : (
        <table>
          <thead><tr><th>Product</th><th>Quantity</th><th>Unit</th><th /></tr></thead>
          <tbody>{lines.map((l, i) => (
            <tr key={i}><td>{l.product.sku} · {l.product.name}</td><td>{l.quantity}</td><td>{l.uomLabel}</td>
              <td><button type="button" className="link" onClick={() => onChange(lines.filter((_, j) => j !== i))}>Remove</button></td></tr>
          ))}</tbody>
        </table>
      )}
      <div className="row">
        <SearchPicker<ProductRow> label="Product" path="/products?active=true" show={(p) => `${p.sku} · ${p.name}`} value={product}
          onPick={(p) => { setProduct(p); setUomId(""); }} />
        <Field label="Quantity" value={quantity} onChange={setQuantity} inputMode="decimal" />
        <label>Unit
          <select value={chosen} onChange={(e) => setUomId(e.target.value)} disabled={!product || units.state !== "ready"}>
            {!product && <option value="">Choose a product first</option>}
            {unitOptions.map((u) => <option key={u.id} value={u.id}>{u.label}</option>)}
          </select>
        </label>
        <button type="button" className="secondary" disabled={!product || !/^\d+(\.\d+)?$/.test(quantity.trim()) || Number(quantity) <= 0 || !chosen}
          onClick={add}>Add line</button>
      </div>
    </>
  );
}

/** Active partners a purchase order can name: type Supplier or Both (the server accepts exactly these). */
function SupplierChoice({ value, onChange }: { value: string; onChange: (id: string) => void }) {
  const [rows, reload] = useLoad(async () => {
    const [suppliers, both] = await Promise.all([
      list<Partner>("/partners?active=true&type=Supplier&limit=200"),
      list<Partner>("/partners?active=true&type=Both&limit=200"),
    ]);
    return [...suppliers, ...both].sort((a, b) => a.code.localeCompare(b.code));
  }, []);
  return (
    <label>Supplier
      <select value={value} onChange={(e) => onChange(e.target.value)} disabled={rows.state !== "ready"}>
        <option value="">{rows.state === "loading" ? "Loading…" : "Choose…"}</option>
        {rows.state === "ready" && rows.data.map((p) => <option key={p.id} value={p.id}>{partnerLabel(p)}{p.type === "Both" ? " (supplier and customer)" : ""}</option>)}
      </select>
      {rows.state === "failed" && <FailureView failure={rows.failure} onRetry={reload} />}
    </label>
  );
}

function NewPurchaseOrder({ onDone, onCancel }: { onDone: (id: string) => void; onCancel: () => void }) {
  const [supplier, setSupplier] = useState("");
  const [warehouse, setWarehouse] = useState("");
  const [reference, setReference] = useState("");
  const [lines, setLines] = useState<DraftLine[]>([]);
  const run = useCallback(() => request<PurchaseOrder>("/purchase-orders", {
    body: {
      supplierId: supplier, warehouseId: warehouse, reference: reference.trim(),
      lines: lines.map((l) => ({ productId: l.product.id, quantity: l.quantity, uomId: l.uomId })),
    },
  }), [supplier, warehouse, reference, lines]);
  return (
    <div className="panel" role="form" aria-label="New purchase order">
      <h3>New purchase order</h3>
      <div className="grid">
        <SupplierChoice value={supplier} onChange={setSupplier} />
        <Choice<Warehouse> label="Warehouse" path="/warehouses?active=true" show={warehouseLabel} value={warehouse} onChange={setWarehouse} />
        <Field label="Order reference" value={reference} onChange={setReference} placeholder="e.g. PO-2026-001" />
      </div>
      <p className="muted">No supplier listed? Add one under Catalog → Partners with the type Supplier or Both.</p>
      <LinesEditor lines={lines} onChange={setLines} />
      <div className="row">
        <Act label="Create draft" run={run} onDone={(o) => onDone(o.id)} okText="Draft created."
          disabled={!supplier || !warehouse || !reference.trim() || lines.length === 0} />
        <button type="button" className="secondary" onClick={onCancel}>Cancel</button>
      </div>
    </div>
  );
}

function PurchaseOrderDetail({ id, onChanged }: { id: string; onChanged: () => void }) {
  const [order, reload] = useLoad(() => request<PurchaseOrder>(`/purchase-orders/${id}`), [id]);
  const refresh = useCallback(() => { reload(); onChanged(); }, [reload, onChanged]);
  return (
    <div className="panel">
      <Loaded load={order} what="the purchase order" onRetry={reload}>
        {(o) => <PurchaseOrderView key={o.version} order={o} onDone={refresh} />}
      </Loaded>
    </div>
  );
}

function PurchaseOrderView({ order: o, onDone }: { order: PurchaseOrder; onDone: () => void }) {
  const [editing, setEditing] = useState(false);
  const [closeReason, setCloseReason] = useState("");
  const [cancelReason, setCancelReason] = useState("");
  const receivable = o.status === "Approved" || o.status === "PartReceived";
  return (
    <>
      <h3>{o.reference} <span className="badge">{o.status}</span></h3>
      <p><Name kind="partners" id={o.supplierId} /> → <Name kind="warehouses" id={o.warehouseId} /> · version {o.version}
        {o.approvedAt && <> · approved {when(o.approvedAt)}</>}</p>
      {o.shortCloseReason && <p className="muted">Short-closed: {o.shortCloseReason}</p>}
      <table>
        <thead><tr><th>#</th><th>Product</th><th>Ordered</th><th>Unit</th><th>Ordered (base)</th><th>Received (base)</th><th>Outstanding (base)</th></tr></thead>
        <tbody>{o.lines.map((l) => (
          <tr key={l.id}><td>{l.lineNumber}</td><td><Name kind="products" id={l.productId} /></td><td>{l.quantity}</td><td><Name kind="units" id={l.uomId} /></td>
            <td>{l.orderedBaseQuantity}</td><td>{l.receivedBaseQuantity}</td><td>{l.outstandingBaseQuantity}</td></tr>
        ))}</tbody>
      </table>
      {o.status === "Draft" && (
        <>
          {editing ? <EditLines order={o} onDone={() => { setEditing(false); onDone(); }} onCancel={() => setEditing(false)} /> : (
            <div className="row">
              <Act label="Approve purchase order" confirm={`Approve ${o.reference}? It can then be received and its lines no longer change.`}
                run={() => request(`/purchase-orders/${o.id}/approve`, { ifMatch: o.version })} onDone={onDone} okText="Approved: it is now on Receive." />
              <button type="button" className="secondary" onClick={() => setEditing(true)}>Edit lines</button>
            </div>
          )}
        </>
      )}
      {receivable && (
        <>
          <p><a className="button" href="#/receive">Receive against this order</a></p>
          <div className="row">
            <Field label="Reason to short-close" value={closeReason} onChange={setCloseReason} />
            <Act label="Short-close" secondary disabled={!closeReason.trim()}
              confirm={`Short-close ${o.reference}? Nothing more can be received against it.`}
              run={() => request(`/purchase-orders/${o.id}/short-close`, { ifMatch: o.version, body: { reason: closeReason } })} onDone={onDone} okText="Short-closed." />
          </div>
        </>
      )}
      {(o.status === "Draft" || o.status === "Approved") && (
        <div className="row">
          <Field label="Reason to cancel" value={cancelReason} onChange={setCancelReason} />
          <Act label="Cancel purchase order" secondary disabled={!cancelReason.trim()} confirm={`Cancel ${o.reference}?`}
            run={() => request(`/purchase-orders/${o.id}/cancel`, { ifMatch: o.version, body: { reason: cancelReason } })} onDone={onDone} okText="Cancelled." />
        </div>
      )}
    </>
  );
}

/** A draft's lines are replaced as a whole (UpdatePurchaseOrderRequest); the products and units are named again from the server. */
function EditLines({ order, onDone, onCancel }: { order: PurchaseOrder; onDone: () => void; onCancel: () => void }) {
  const [lines, reloadLines] = useLoad(async () => Promise.all(order.lines.map(async (l) => {
    const [product, unit] = await Promise.all([request<ProductRow>(`/products/${l.productId}`), request<Unit>(`/units/${l.uomId}`)]);
    return { product, quantity: l.quantity, uomId: l.uomId, uomLabel: unit.code };
  })), [order.id, order.version]);
  return (
    <Loaded load={lines} what="the lines" onRetry={reloadLines}>
      {(initial) => <EditLinesForm order={order} initial={initial} onDone={onDone} onCancel={onCancel} />}
    </Loaded>
  );
}

function EditLinesForm({ order, initial, onDone, onCancel }: { order: PurchaseOrder; initial: DraftLine[]; onDone: () => void; onCancel: () => void }) {
  const [lines, setLines] = useState<DraftLine[]>(initial);
  return (
    <div className="panel" role="form" aria-label="Edit purchase order lines">
      <LinesEditor lines={lines} onChange={setLines} />
      <div className="row">
        <Act label="Save lines" disabled={lines.length === 0}
          run={() => request(`/purchase-orders/${order.id}`, { method: "PATCH", ifMatch: order.version,
            body: { lines: lines.map((l) => ({ productId: l.product.id, quantity: l.quantity, uomId: l.uomId })) } })}
          onDone={onDone} okText="Lines saved." />
        <button type="button" className="secondary" onClick={onCancel}>Cancel</button>
      </div>
    </div>
  );
}
