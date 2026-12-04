// AT-UI-21 (UI-DASHBOARD, DEC-121): the dashboard is the workspace's home screen. For a warehouse with known movements (a receipt, a
// putaway, a pick and a dispatch, arranged through the API) it shows the stock totals, the day's movements by direction in the chart, its
// tooltip (keyboard) and table view, movements by type and the most active product in its own unit, and links through to the stock list.
// Each state passes the WCAG A and AA rules.
import { expect, test } from "@playwright/test";
import { axeViolations, call, retireLeftoverWarehouses, shipOrder, signInAs, stockedWarehouse, token } from "./support";

test("the dashboard summarises stock and its movement, and links to the stock list", async ({ page }, info) => {
  test.setTimeout(240_000);
  const run = `${info.project.name.slice(0, 1)}${Date.now().toString(36)}`.toUpperCase();
  const found: string[] = [];
  const alice = await token("alice");
  await retireLeftoverWarehouses(alice, /^DS[DH][0-9A-Z]+$/);
  // 10 received and put away, then 3 picked and dispatched: four movements today, one in, two within, one out; 7 left in one line.
  const stock = await stockedWarehouse(alice, "DS", run, "10");
  const customer = await call<{ id: string }>(alice, "/partners", { code: `CDS${run}`.slice(0, 20), name: "Synthetic customer", type: "Customer" });
  await shipOrder(alice, stock, customer.id, "3", `DS-${run}`);

  await signInAs(page, "alice");
  await page.goto("/#/");
  await expect(page.getByRole("heading", { level: 2, name: "Dashboard" })).toBeVisible();
  await page.getByLabel("Warehouse").selectOption({ label: `DS${run} · Synthetic DS${run}` });
  await page.getByLabel("Period").selectOption("7");

  const totals = page.getByRole("list", { name: "Stock totals" });
  await expect(totals.getByRole("listitem").filter({ hasText: "Products in stock" }).locator(".tile-value")).toHaveText("1");
  await expect(totals.getByRole("listitem").filter({ hasText: "Stock lines" }).locator(".tile-value")).toHaveText("1");
  const chart = page.getByRole("img", { name: /Stock movements per day, 4 in total/ });
  await expect(chart).toBeVisible();
  await expect(page.getByRole("list", { name: "Legend" })).toContainText("Into stock");
  found.push(...(await axeViolations(page, "dashboard")));

  // Keyboard: the chart takes focus and End reads today's column.
  await chart.focus();
  await page.keyboard.press("End");
  const tip = page.locator(".viz-tip");
  await expect(tip).toContainText("1 into stock");
  await expect(tip).toContainText("2 moved within");
  await expect(tip).toContainText("1 out of stock");
  await expect(tip).toContainText("4 in all");
  found.push(...(await axeViolations(page, "dashboard: chart readout")));

  // The same figures without the chart: the table view, newest day first.
  await page.getByText("Show the figures as a table").click();
  const today = page.locator(".table-view tbody tr").first();
  await expect(today.getByRole("cell")).toHaveText(["1", "2", "1", "4"]);
  const types = page.locator(".panel", { has: page.getByRole("heading", { name: "Movements by type" }) });
  for (const t of ["Receipts", "Putaway", "Picks", "Dispatches"]) await expect(types.getByRole("listitem").filter({ hasText: t })).toContainText("1");
  const top = page.locator(".panel", { has: page.getByRole("heading", { name: "Most active products" }) });
  const row = top.getByRole("row", { name: new RegExp(stock.sku) });
  await expect(row.getByRole("cell").nth(0)).toContainText("4"); // movements of this product
  await expect(row.getByRole("cell").nth(1)).toContainText("10"); // into stock, in its own unit
  await expect(row.getByRole("cell").nth(2)).toContainText("3");
  found.push(...(await axeViolations(page, "dashboard: table view")));

  // Through to the stock list, filtered to that product: 7 left in the storage bin.
  await row.getByRole("link", { name: stock.sku }).click();
  await expect(page.getByRole("heading", { level: 2, name: "Stock" })).toBeVisible();
  await expect(page.getByRole("row", { name: new RegExp(`^A-DS${run}`) })).toContainText("7");

  expect(found.join("\n"), "WCAG rule violations").toBe("");
});
