// AT-UI-10 (section 29 public pages, ONB-002, DEC-125): the Terms of Service and the Privacy Notice are public pages reached from the footer of
// every public page, signed out. Each shows the provider, the version the sign-up form records and a working contents list, and passes the
// WCAG A and AA rules.
import { expect, test } from "@playwright/test";
import { axeViolations } from "./support";

const VERSION = "2026-12-08";
const PROVIDER = "Trusted Solutions Ltd (RC 9963230)";

for (const doc of [
  { link: "Terms of Service", path: "/terms", sections: 20, firstSection: "1. Who we are and this agreement", jump: "Cancellation and refunds" },
  { link: "Privacy Notice", path: "/privacy", sections: 11, firstSection: "1. Who is responsible", jump: "Your rights" },
]) {
  test(`the ${doc.link} is public, versioned and reachable from the footer`, async ({ page }) => {
    await page.goto("/");
    const footer = page.getByRole("contentinfo");
    await expect(footer).toContainText(`${PROVIDER}. All rights reserved.`);
    await footer.getByRole("link", { name: doc.link }).click();
    await expect(page).toHaveURL(new RegExp(`${doc.path}$`));

    await expect(page.getByRole("heading", { level: 1, name: doc.link })).toBeVisible();
    await expect(page.getByText(`Version ${VERSION} · Effective 8 December 2026 · ${PROVIDER}`)).toBeVisible();
    await expect(page.getByText(/draft/i)).toHaveCount(0);
    await expect(page.getByRole("heading", { level: 2, name: doc.firstSection })).toBeVisible();

    // The contents list names every section and jumps to it.
    const contents = page.getByRole("navigation", { name: `${doc.link} contents` });
    await expect(contents.getByRole("listitem")).toHaveCount(doc.sections);
    await contents.getByRole("link", { name: doc.jump }).click();
    await expect(page).toHaveURL(new RegExp(`${doc.path}#`));
    await expect(page.getByRole("heading", { level: 2, name: new RegExp(doc.jump) })).toBeInViewport();

    // Each page links to the other.
    const other = doc.path === "/terms" ? "/privacy" : "/terms";
    await expect(page.getByRole("main").locator(`a[href="${other}"]`).first()).toBeVisible();
    expect((await axeViolations(page, doc.path)).join("\n"), "WCAG rule violations").toBe("");
  });
}
