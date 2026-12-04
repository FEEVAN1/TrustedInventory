// AT-UI-10 (section 29 public pages, SOP-006): the Contact page is reached from the public navbar and the footer, signed out, and every
// way to write goes to the one business address. The page passes the WCAG A and AA rules.
import { expect, test } from "@playwright/test";
import { api, axeViolations } from "./support";

const ADDRESS = "hello@trusted.com.ng";

test("the contact page gives the business address from the navbar and the footer", async ({ page }) => {
  await page.goto("/");
  // The footer of every public page names the address and links to the page.
  const footer = page.getByRole("contentinfo");
  await expect(footer.getByRole("link", { name: ADDRESS })).toHaveAttribute("href", `mailto:${ADDRESS}`);
  await expect(footer.getByRole("link", { name: "Contact us" })).toHaveAttribute("href", "/contact");

  await page.getByRole("navigation", { name: "Public" }).getByRole("link", { name: "Contact" }).click();
  await expect(page).toHaveURL(/\/contact$/);
  await expect(page.getByRole("heading", { level: 1, name: "Talk to us" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Write an email" })).toHaveAttribute("href", `mailto:${ADDRESS}`);
  // Each topic writes to the same address with its own subject.
  for (const [topic, subject] of [["plans and pricing", "Plans and pricing"], ["help with your workspace", "Help with my workspace"],
    ["billing and payments", "Billing question"]] as const)
    await expect(page.getByRole("link", { name: `Email about ${topic}` })).toHaveAttribute("href", `mailto:${ADDRESS}?subject=${encodeURIComponent(subject)}`);
  await expect(page.getByRole("note")).toContainText("never ask for your password");
  expect((await axeViolations(page, "contact")).join("\n"), "WCAG rule violations").toBe("");

  // The API's public service status names the same address.
  const status = await (await page.request.get(`${api}/api/v1/service-status`)).json() as { support: { contact: string } };
  expect(status.support.contact).toBe(ADDRESS);
});
