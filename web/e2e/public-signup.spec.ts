// AT-UI-10 (section 29, SAS-003, ONB-001, ONB-002, ONB-007, SUI-001, DEC-088): the public product page and plans load without signing in
// and show no unapproved price; signup asks for sign-in, takes business details and terms acceptance, shows provisioning progress from
// the server and opens the new, empty workspace. Every page passes the WCAG A and AA rules. Signs up as the synthetic user bob.
import { expect, test } from "@playwright/test";
import { axeViolations, login } from "./support";

test("a visitor reads the product and plans, signs in and starts a workspace that provisions to ready", async ({ page }, info) => {
  test.setTimeout(300_000);
  const run = `${info.project.name.slice(0, 1)}${Date.now().toString(36)}`.toLowerCase();
  const found: string[] = [];

  // Product page and plans, signed out.
  await page.goto("/");
  await expect(page.getByRole("heading", { level: 1, name: "Stock you can account for" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Medical goods" })).toBeVisible();
  // Every public page ends with the company footer.
  await expect(page.getByRole("contentinfo")).toContainText("Trusted Solutions Ltd (RC 9963230). All rights reserved.");
  found.push(...(await axeViolations(page, "product page")));
  await page.getByRole("link", { name: "Plans", exact: true }).click();
  await expect(page.getByRole("heading", { level: 1, name: "Plans" })).toBeVisible();
  await expect(page.getByRole("contentinfo")).toContainText("Trusted Solutions Ltd (RC 9963230). All rights reserved.");
  const plans = page.locator("div.cards > .panel");
  await expect(plans.first()).toBeVisible();
  // Each card ends with its button, then its price (or that none is published yet), small, at the foot of the card.
  await expect(plans.first().locator(".plan-price")).toContainText(/Per (month|year)|Pricing is not published yet\./);
  const afterButton = await plans.evaluateAll((cards) => cards.every((c) => c.lastElementChild?.classList.contains("plan-price")
    && c.lastElementChild.previousElementSibling?.matches("a.button")));
  expect(afterButton, "price follows the Start button on every card").toBe(true);
  found.push(...(await axeViolations(page, "plans")));

  // Signup: sign in first, then return to the signup page.
  await plans.first().getByRole("link", { name: /^Start with / }).click();
  await expect(page).toHaveURL(/\/signup\?plan=/);
  await login(page, "bob", () => page.getByRole("button", { name: "I already have an account" }).click());
  await expect(page).toHaveURL(/\/signup/);
  const form = page.getByRole("form", { name: "Business details" });
  await expect(form).toBeVisible();
  found.push(...(await axeViolations(page, "signup form")));
  // A disabled button always says what is missing; the address follows the business name until edited, and a bad address says why.
  await expect(form.getByText("Still needed: a business name, a valid workspace address and acceptance of the terms.")).toBeVisible();
  await form.getByLabel("Business name").fill(`Synthetic Signup ${run}`);
  await expect(form.getByLabel("Workspace address")).toHaveValue(`synthetic-signup-${run}`.toLowerCase());
  await form.getByLabel("Workspace address").fill(`ui ${run}`);
  await expect(form.getByText("Use only lowercase letters, digits and hyphens: no spaces, dots or other characters.")).toBeVisible();
  await expect(form.getByLabel("Workspace address")).toHaveAttribute("aria-invalid", "true");
  found.push(...(await axeViolations(page, "signup form with an invalid address")));
  await form.getByLabel("Workspace address").fill(`ui-${run}`);
  await expect(form.getByLabel("Billing country (ISO code)")).toHaveValue("NG");
  await expect(form.getByRole("button", { name: "Create the workspace" })).toBeDisabled(); // terms not accepted yet
  await expect(form.getByText("Still needed: acceptance of the terms.")).toBeVisible();
  // The acceptance names the texts it records and links to them (DEC-125).
  await expect(form.getByRole("link", { name: "Terms of Service" })).toHaveAttribute("href", "/terms");
  await expect(form.getByRole("link", { name: "Privacy Notice" })).toHaveAttribute("href", "/privacy");
  // One sentence, with the versions it records described on the checkbox.
  await expect(form.getByLabel("I accept the Terms of Service and the Privacy Notice of Trusted Solutions Ltd."))
    .toHaveAccessibleDescription("Both version 2026-12-08 · each opens in a new tab");
  await form.getByLabel(/I accept the Terms of Service/).check();
  await form.getByRole("button", { name: "Create the workspace" }).click();

  // Provisioning progress from the server, then the new workspace opens empty.
  await expect(page.getByTestId("provisioned")).toHaveText("Your workspace is ready.", { timeout: 60_000 });
  found.push(...(await axeViolations(page, "provisioned")));
  await page.getByRole("button", { name: "Open the workspace" }).click();
  await expect(page.getByRole("heading", { level: 2, name: `Workspace: Synthetic Signup ${run}` })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Setup checklist" })).toBeVisible();
  await expect(page.getByText(/required steps done/)).toBeVisible();

  // The workspace chooser offers another workspace.
  await page.getByRole("button", { name: "Switch workspace" }).click();
  await expect(page.getByRole("link", { name: "Create another workspace" })).toBeVisible();
  await expect(page.getByTestId(`workspace-Synthetic Signup ${run}`)).toBeVisible();

  expect(found.join("\n"), "WCAG rule violations").toBe("");
});
