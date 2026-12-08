// AT-UI-11 (section 29, SAS-003, SAS-004, SOD-8, LFC-004, BIL-007, DEC-089): the platform consoles in the browser. The operations
// administrator sees service health, suspends a synthetic workspace for security and lifts it, places and releases a retention hold
// (each with a reason), reads provisioning jobs, alerts and the plan catalog, and is refused the billing tasks. The billing operator,
// a separate person, is refused workspaces, drafts a plan version and adds a test-currency price that customers never see, and reads
// billing tasks and webhook events. Every page passes the WCAG A and AA rules. The workspace acted on is one AT-UI-10 created.
import { expect, test, type Page } from "@playwright/test";
import { asOtherUser, axeViolations, login, platformSection } from "./support";

async function openConsole(page: Page, user: string): Promise<void> {
  await page.goto("/platform");
  await expect(page.getByRole("contentinfo")).toContainText("Trusted Solutions Ltd (RC 9963230). All rights reserved.");
  await login(page, user, () => page.getByRole("button", { name: "Sign in" }).click());
  await expect(page).toHaveURL(/\/platform$/);
  await expect(page.getByText("TrustedInventory platform")).toBeVisible();
}

const tab = (page: Page, name: string) => platformSection(page, name);

test("operations and billing staff use their consoles and are refused each other's areas", async ({ page, browser }, info) => {
  test.setTimeout(420_000);
  const run = `${info.project.name.slice(0, 1)}${Date.now().toString(36)}`.toLowerCase();
  const found: string[] = [];
  page.on("dialog", (d) => void d.accept()); // suspending asks first

  await openConsole(page, "platform-admin");
  // Health: aggregates only.
  await expect(page.getByRole("heading", { name: "Service health" })).toBeVisible();
  await expect(page.getByText("Signups in the last 24 hours")).toBeVisible();
  found.push(...(await axeViolations(page, "health")));

  // A synthetic workspace from the signup test: suspend for security, lift; place and release a retention hold.
  await tab(page, "Tenants");
  await page.getByLabel("Search name or address").fill("Synthetic Signup");
  const row = page.getByRole("row", { name: /Synthetic Signup/ }).first();
  await row.getByRole("button", { name: "Manage" }).click();
  // The details open directly under the workspace's row.
  await expect(row.getByRole("button", { name: "Close" })).toHaveAttribute("aria-expanded", "true");
  const detail = page.locator("tr.detail-row .panel");
  await expect(detail).toHaveCount(1);
  await expect(detail.getByText("Every change needs a reason")).toBeVisible();
  found.push(...(await axeViolations(page, "workspace detail")));
  await expect(detail.getByRole("button", { name: "Suspend for security" })).toBeDisabled();
  await detail.getByLabel("Reason", { exact: true }).fill(`AT-UI-11 incident drill ${run}`);
  await detail.getByRole("button", { name: "Suspend for security" }).click();
  await expect(detail.getByRole("heading", { level: 3 })).toContainText("SecuritySuspended");
  await detail.getByLabel("Reason", { exact: true }).fill(`AT-UI-11 drill over ${run}`);
  await detail.getByRole("button", { name: "Lift security suspension" }).click();
  await expect(detail.getByRole("heading", { level: 3 })).not.toContainText("SecuritySuspended");
  await detail.getByLabel("Reason", { exact: true }).fill(`AT-UI-11 hold ${run}`);
  await detail.getByLabel("Instruction reference (holds)").fill(`REF-${run}`);
  await detail.getByRole("button", { name: "Place retention hold" }).click();
  await expect(detail.getByText("Yes: deletion is blocked")).toBeVisible();
  await detail.getByLabel("Reason", { exact: true }).fill(`AT-UI-11 hold released ${run}`);
  await detail.getByRole("button", { name: "Release retention hold" }).click();
  await expect(detail.getByText("Yes: deletion is blocked")).toHaveCount(0);
  await expect(detail.getByTestId("failure")).toHaveCount(0);

  // Provisioning, alerts and the plan catalog load; billing tasks are refused to operations staff.
  for (const [name, heading] of [["Provisioning", "Provisioning"], ["Alerts", "Platform alerts"], ["Plans", "Plan catalog"]] as const) {
    await tab(page, name);
    await expect(page.getByRole("heading", { level: 2, name: heading })).toBeVisible();
    await expect(page.getByRole("status").filter({ hasText: /^Loading / })).toHaveCount(0, { timeout: 15_000 });
    await expect(page.getByTestId("failure")).toHaveCount(0);
    found.push(...(await axeViolations(page, name)));
  }
  await tab(page, "Billing tasks");
  await expect(page.getByTestId("failure")).toContainText("FORBIDDEN");

  // The billing operator: no workspaces; a draft plan version with a test-currency price that is never shown to customers.
  await asOtherUser(browser, info, "billing-operator", async (billing) => {
    await tab(billing, "Tenants");
    await expect(billing.getByTestId("failure")).toContainText("FORBIDDEN");
    await tab(billing, "Plans");
    await expect(billing).toHaveURL(/platform#plans$/);
    await billing.getByText("Draft a plan version").click();
    const draft = billing.locator("details", { has: billing.getByRole("button", { name: "Create draft" }) });
    await draft.getByLabel("Plan code").fill(`ui-${run}`);
    await draft.getByLabel("Name", { exact: true }).fill(`Synthetic draft ${run}`);
    await draft.getByLabel("Reason").fill("AT-UI-11 catalog drill");
    await draft.getByRole("button", { name: "Create draft" }).click();
    await expect(draft.getByTestId("confirmed")).toHaveText("Draft created.");
    const plan = billing.locator("ul.cards > li > .panel", { hasText: `Synthetic draft ${run}` });
    await expect(plan).toContainText("Draft");
    await plan.getByLabel("Price (major units, e.g. 25.00)").fill("25.50");
    await plan.getByLabel("Reason").fill("AT-UI-11 test price");
    await plan.getByRole("button", { name: "Add price" }).click();
    await expect(plan.getByRole("listitem").filter({ hasText: "XTS 25.50 per month" })).toContainText("Not shown");
    // Rename changes only the display name (DEC-117); the version keeps its code, features, limits and price.
    await plan.locator("summary", { hasText: "Rename" }).click();
    await plan.getByLabel("New display name").fill(`Synthetic renamed ${run}`);
    await plan.getByLabel("Why the name changes").fill("AT-UI-11 rename drill");
    found.push(...(await axeViolations(billing, "plans rename (billing)")));
    await plan.getByRole("button", { name: "Save the name" }).click();
    const renamed = billing.locator("ul.cards > li > .panel", { hasText: `Synthetic renamed ${run}` });
    await expect(renamed.getByRole("heading", { level: 3 })).toContainText(`ui-${run} v1`);
    await expect(renamed.getByRole("listitem").filter({ hasText: "XTS 25.50 per month" })).toBeVisible();
    // A draft has no Change prices; the current published Enterprise plan offers it (DEC-120). Filled in and checked, not submitted,
    // so the shared catalog keeps its prices (the API test publishes a repricing).
    await expect(renamed.locator("summary", { hasText: "Change prices" })).toHaveCount(0);
    const enterprise = billing.locator("ul.cards > li > .panel").filter({ has: billing.locator("summary", { hasText: "Change prices" }) })
      .filter({ hasText: "enterprise v" }).first();
    await enterprise.locator("summary", { hasText: "Change prices" }).click();
    const publishPrices = enterprise.getByRole("button", { name: "Publish new prices" });
    await expect(publishPrices).toBeDisabled();
    await enterprise.getByLabel("New monthly price (e.g. 25000.00)").fill("12x");
    await enterprise.getByLabel("Why the prices change").fill("AT-UI-11 reprice drill");
    await expect(publishPrices).toBeDisabled(); // not an amount
    await enterprise.getByLabel("New monthly price (e.g. 25000.00)").fill("45000.00");
    await expect(publishPrices).toBeEnabled();
    found.push(...(await axeViolations(billing, "plans change prices (billing)")));
    found.push(...(await axeViolations(billing, "plans (billing)")));
    for (const [name, heading] of [["Billing tasks", "Billing tasks"], ["Webhooks", "Billing webhook events"]] as const) {
      await tab(billing, name);
      await expect(billing.getByRole("heading", { level: 2, name: heading })).toBeVisible();
      await expect(billing.getByRole("status").filter({ hasText: /^Loading / })).toHaveCount(0, { timeout: 15_000 });
      await expect(billing.getByTestId("failure")).toHaveCount(0);
      found.push(...(await axeViolations(billing, name)));
    }
  }, openConsole);

  expect(found.join("\n"), "WCAG rule violations").toBe("");
});
