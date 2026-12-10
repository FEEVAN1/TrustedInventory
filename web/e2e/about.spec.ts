// AT-UI-10 (section 29 public pages, SAS-003, DEC-126): the About and help page is public, reached from the navbar and the footer, signed
// out. It lists the features by menu group, compares the published plans from the server in one table, answers common questions in place
// and passes the WCAG A and AA rules.
import { expect, test } from "@playwright/test";
import { axeViolations } from "./support";

test("the About and help page describes the features, compares the plans and answers questions", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("navigation", { name: "Public" }).getByRole("link", { name: "About" }).click();
  await expect(page).toHaveURL(/\/about$/);
  await expect(page.getByRole("heading", { level: 1, name: "About TrustedInventory" })).toBeVisible();

  // Features in the same groups as the workspace menu.
  for (const group of ["Operate", "Exceptions", "Quality", "Setup", "Oversight", "Account"]) {
    await expect(page.getByRole("heading", { level: 3, name: group, exact: true })).toBeVisible();
  }
  await expect(page.getByText("Blind cycle counts", { exact: false })).toBeVisible();

  // The published plans, side by side, from the server: one column per plan card on the Plans page.
  const table = page.getByRole("table", { name: "Plans compared by feature, limit and price" });
  await expect(table).toBeVisible();
  const columns = await table.locator("thead th").count();
  expect(columns).toBeGreaterThan(0);
  await expect(table.getByRole("rowheader", { name: "Team seats" })).toBeVisible();
  await expect(table.getByRole("rowheader", { name: "Free trial" })).toBeVisible();

  // Questions open in place.
  const question = page.getByText("Can I use a barcode scanner?");
  await question.click();
  await expect(page.getByText(/Scan fields accept scanners that type what they read/)).toBeVisible();

  // The jump links reach each part, and the footer links back to this page.
  await page.getByRole("navigation", { name: "On this page" }).getByRole("link", { name: "Help" }).click();
  await expect(page.getByRole("heading", { level: 2, name: "Help and common questions" })).toBeInViewport();
  await expect(page.getByRole("contentinfo").getByRole("link", { name: "About and help" })).toHaveAttribute("href", "/about");
  expect((await axeViolations(page, "/about")).join("\n"), "WCAG rule violations").toBe("");

  await page.goto("/plans");
  await expect(page.locator("div.cards > .panel")).toHaveCount(columns);
});
