// AT-UI-10 (section 29 public pages, SAS-003, DEC-127): the FAQ page is public, reached from the navbar, the footer and the About page,
// signed out. Its topics jump to their questions, the search box narrows the questions and says how many match, a link to one question opens
// it, and the page passes the WCAG A and AA rules.
import { expect, test } from "@playwright/test";
import { axeViolations } from "./support";

const TOPICS = ["About TrustedInventory", "Getting started", "Everyday warehouse work", "Medical and temperature-controlled goods",
  "Your team and security", "Plans and billing", "Your data and privacy", "Help and support"];

test("the FAQ answers questions by topic, with search and a link to each question", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("navigation", { name: "Public" }).getByRole("link", { name: "FAQ" }).click();
  await expect(page).toHaveURL(/\/faq$/);
  await expect(page.getByRole("heading", { level: 1, name: "Frequently asked questions" })).toBeVisible();
  await expect(page.getByRole("contentinfo").getByRole("link", { name: "FAQ" })).toHaveAttribute("href", "/faq");

  // Every topic is listed and jumps to its questions.
  const topics = page.getByRole("navigation", { name: "Topics" });
  await expect(topics.getByRole("link")).toHaveCount(TOPICS.length);
  for (const t of TOPICS) await expect(page.getByRole("heading", { level: 2, name: t, exact: true })).toBeVisible();
  await topics.getByRole("link", { name: /Plans and billing/ }).click();
  await expect(page.getByRole("heading", { level: 2, name: "Plans and billing" })).toBeInViewport();

  // A question opens in place.
  await page.getByText("Do you store my card details?").click();
  await expect(page.getByText("we never see or store your full card number")).toBeVisible();
  found(await axeViolations(page, "/faq"));

  // Search narrows the questions, opens them and says how many match; a miss says what to do.
  const search = page.getByLabel("Search the questions");
  await search.fill("recall");
  await expect(page.locator("#faq-count")).toHaveText(/^\d+ questions? match/);
  await expect(page.getByRole("navigation", { name: "Topics" })).toHaveCount(0);
  await expect(page.getByText("Raising a recall blocks the affected lots everywhere at once")).toBeVisible();
  await expect(page.getByRole("heading", { level: 2, name: "Plans and billing" })).toHaveCount(0);
  await search.fill("zzzz-no-such-word");
  await expect(page.locator("#faq-count")).toHaveText("No question matches. Try another word, or write to us.");
  await search.fill("");
  await expect(page.locator("#faq-count")).toHaveText(/^\d+ questions in 8 topics\.$/);

  // A link to one question opens it.
  await page.goto("/faq#scanner");
  await expect(page.locator("details#scanner")).toHaveAttribute("open", "");
  await expect(page.locator("details#scanner")).toBeInViewport();

  // The About page shows a few of the answers and links here.
  await page.goto("/about");
  await page.getByRole("link", { name: "See all frequently asked questions" }).click();
  await expect(page).toHaveURL(/\/faq$/);
});

function found(violations: string[]) {
  expect(violations.join("\n"), "WCAG rule violations").toBe("");
}
