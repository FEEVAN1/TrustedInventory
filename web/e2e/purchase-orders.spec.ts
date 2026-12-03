// AT-UI-20 (INB-001, UI-SCREENS): purchase orders in the browser. The workspace owner (alice) drafts a purchase order for a partner that is
// both supplier and customer (partners of type Supplier are offered too) and
// a warehouse, with a line in a product's alternate unit (a box of 10), edits the draft's lines, approves it, follows it to Receive and
// receives the goods; the order then shows them received. Master data is arranged through the API; every purchase order step goes
// through the screens. Each page passes the WCAG A and AA rules.
import { expect, test } from "@playwright/test";
import { axeViolations, call, retireLeftoverWarehouses, scan, signInAs, syntheticGtin, token } from "./support";

test("an owner drafts, edits, approves and receives a purchase order from the screens", async ({ page }, info) => {
  test.setTimeout(300_000);
  const run = `${info.project.name.slice(0, 1)}${Date.now().toString(36)}`.toUpperCase();
  const found: string[] = [];
  page.on("dialog", (d) => void d.accept()); // approving asks first
  const alice = await token("alice");
  await retireLeftoverWarehouses(alice, /^WPO[DH][0-9A-Z]+$/);

  const created = async (path: string, body: unknown) => call<{ id: string; version: number }>(alice, path, body);
  const warehouse = await created("/warehouses", { code: `WPO${run}`.slice(0, 20), name: `Purchasing ${run}`, timeZone: "UTC" });
  const zone = await created("/zones", { warehouseId: warehouse.id, code: "AMB", name: "Ambient" });
  await created("/bins", { zoneId: zone.id, code: `IN-${run}`, kind: "Staging" });
  await created("/bins", { zoneId: zone.id, code: `A-${run}`, kind: "Storage" });
  const each = await created("/units", { code: `EA${run}`.slice(0, 20), name: "Each" });
  const box = await created("/units", { code: `BX${run}`.slice(0, 20), name: "Box of 10" });
  const sku = `PO-${run}`;
  const product = await created("/products", { sku, name: "Synthetic purchased item", handlingProfile: "General", trackingMode: "Quantity",
    baseUomId: each.id, basePrecision: 0, rotationRule: "FIFO" });
  await call(alice, `/products/${product.id}/conversions`, { alternateUomId: box.id, factorToBase: "10" });
  const gtin = syntheticGtin();
  await call(alice, `/products/${product.id}/barcodes`, { gtin });
  const supplierCode = `SPO${run}`.slice(0, 20);
  await created("/partners", { code: supplierCode, name: "Synthetic supplier", type: "Supplier" });
  // A partner that is both supplier and customer can be ordered from too.
  const bothCode = `BPO${run}`.slice(0, 20);
  await created("/partners", { code: bothCode, name: "Synthetic trader", type: "Both" });
  const reference = `PO-${run}`;

  await signInAs(page, "alice");
  await page.goto("/#/purchase-orders");
  await expect(page.getByRole("heading", { level: 2, name: "Purchase orders" })).toBeVisible();
  found.push(...(await axeViolations(page, "purchase orders")));

  // Draft: supplier, warehouse, reference and a line of 2 boxes.
  await page.getByRole("button", { name: "New purchase order" }).click();
  const form = page.getByRole("form", { name: "New purchase order" });
  const supplierList = form.getByLabel("Supplier");
  await expect(supplierList.locator("option", { hasText: `${supplierCode} · Synthetic supplier` })).toHaveCount(1);
  await supplierList.selectOption({ label: `${bothCode} · Synthetic trader (supplier and customer)` });
  await form.getByLabel("Warehouse").selectOption({ label: `${`WPO${run}`.slice(0, 20)} · Purchasing ${run}` });
  await form.getByLabel("Order reference").fill(reference);
  await expect(form.getByRole("button", { name: "Create draft" })).toBeDisabled(); // no line yet
  await form.getByRole("textbox", { name: "Product", exact: true }).fill(sku);
  await form.getByRole("button", { name: `${sku} · Synthetic purchased item` }).click();
  await form.getByLabel("Quantity").fill("2");
  await form.getByLabel("Unit").selectOption(box.id);
  await form.getByRole("button", { name: "Add line" }).click();
  await expect(form.getByRole("row", { name: new RegExp(sku) })).toContainText(`BX${run}`.slice(0, 20));
  found.push(...(await axeViolations(page, "new purchase order")));
  await form.getByRole("button", { name: "Create draft" }).click();

  // The draft opens: 2 boxes are 20 in the base unit, nothing received yet.
  const detail = page.locator(".panel", { has: page.getByRole("heading", { level: 3, name: new RegExp(reference) }) });
  await expect(detail.getByRole("heading", { level: 3 })).toContainText("Draft");
  await expect(detail.getByRole("row", { name: /^1 / })).toContainText("20");

  // Edit the draft: replace the line with 15 in the base unit.
  await detail.getByRole("button", { name: "Edit lines" }).click();
  const edit = page.getByRole("form", { name: "Edit purchase order lines" });
  await edit.getByRole("button", { name: "Remove" }).click();
  await edit.getByRole("textbox", { name: "Product", exact: true }).fill(sku);
  await edit.getByRole("button", { name: `${sku} · Synthetic purchased item` }).click();
  await edit.getByLabel("Quantity").fill("15");
  await edit.getByLabel("Unit").selectOption(each.id);
  await edit.getByRole("button", { name: "Add line" }).click();
  await edit.getByRole("button", { name: "Save lines" }).click();
  await expect(detail.getByRole("row", { name: /^1 / })).toContainText("15");
  found.push(...(await axeViolations(page, "purchase order draft")));

  // Approve: it is now waiting for receipt.
  await detail.getByRole("button", { name: "Approve purchase order" }).click();
  await expect(detail.getByRole("heading", { level: 3 })).toContainText("Approved");
  found.push(...(await axeViolations(page, "approved purchase order")));

  // Receive against it, from its own link.
  await detail.getByRole("link", { name: "Receive against this order" }).click();
  await expect(page).toHaveURL(/#\/receive$/);
  await page.getByTestId(`po-${reference}`).click();
  await expect(page.getByTestId("qty")).toHaveValue("15");
  await page.getByTestId("target-bin").selectOption({ label: `IN-${run}` });
  await scan(page, "scan-barcode", `(01)${gtin}`);
  await page.getByRole("button", { name: "Post receipt" }).click();
  await expect(page.getByTestId("confirmed")).toHaveText(/Receipt posted/);

  // Back on Purchase orders: received in full, nothing left to receive or cancel.
  await page.goto("/#/purchase-orders");
  await page.getByLabel("Reference", { exact: true }).fill(reference);
  const row = page.getByRole("row", { name: new RegExp(reference) });
  await expect(row).toContainText("Received");
  await row.getByRole("button", { name: "Open" }).click();
  const received = page.locator(".panel", { has: page.getByRole("heading", { level: 3, name: new RegExp(reference) }) });
  await expect(received.getByRole("row", { name: /^1 / })).toContainText("15");
  await expect(received.getByRole("button", { name: "Cancel purchase order" })).toHaveCount(0);
  await expect(received.getByRole("button", { name: "Short-close" })).toHaveCount(0);

  expect(found.join("\n"), "WCAG rule violations").toBe("");
});
