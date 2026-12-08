// AT-UI-18 (ONB-001, IAM-002, SUI-001, IDN-002, IDN-003, DEC-114): a visitor with no account creates one from the web app's own pages,
// confirms the email address through the labelled mail simulator (Mailpit, development only), signs in, sets up an authenticator from
// the shown key, keeps the ten recovery codes, and as the new owner starts a workspace that provisions to ready. Every user and address
// is synthetic (example.invalid); no real mail is sent.
import { expect, test } from "@playwright/test";
import { axeViolations, base32, codeFor, mailLink } from "./support";

test("a visitor creates an account with a confirmed email and an authenticator, then starts a workspace", async ({ page }, info) => {
  test.setTimeout(300_000);
  const run = `${info.project.name.slice(0, 1)}${Date.now().toString(36)}`.toLowerCase();
  const username = `new-${run}`;
  const email = `${username}@example.invalid`;
  const password = `Synthetic ${run} passphrase`;
  const found: string[] = [];

  // The product page offers account creation next to sign-in; the signup dialog leads with it.
  await page.goto("/");
  await expect(page.getByRole("banner").getByRole("button", { name: "Create account" })).toBeVisible();
  await page.goto("/signup");
  await expect(page.getByRole("button", { name: "I already have an account" })).toBeVisible();
  found.push(...(await axeViolations(page, "signup, signed out")));
  await page.getByRole("dialog").getByRole("button", { name: "Create account" }).click();

  // The account form, with the navbar; a short password is refused before anything is sent.
  await expect(page).toHaveURL(/\/register\?return=%2Fsignup$/);
  await expect(page.getByRole("banner").getByRole("link", { name: "Plans" })).toBeVisible();
  const form = page.getByRole("form", { name: "Create your account" });
  await form.getByLabel("Your name").fill(`Synthetic Owner ${run}`);
  await form.getByLabel("Username").fill(username);
  await form.getByLabel("Email address").fill(email);
  await form.getByLabel("Password", { exact: true }).fill("short");
  await expect(form.getByText("Use at least 12 characters.")).toBeVisible();
  await form.getByLabel("Password", { exact: true }).fill(password);
  await form.getByLabel("Repeat the password").fill(password);
  found.push(...(await axeViolations(page, "create account")));
  await form.getByRole("button", { name: "Create account" }).click();
  await expect(page.getByTestId("registered")).toContainText(email);
  found.push(...(await axeViolations(page, "check your inbox")));

  // The emailed link confirms the address with one press, and leads to sign-in with the way back to signup.
  const link = await mailLink(email, "Confirm your email for TrustedInventory", "/verify-email");
  expect(new URL(link).searchParams.get("return")).toBe("/signup");
  await page.goto(link);
  found.push(...(await axeViolations(page, "confirm email")));
  await page.getByRole("button", { name: "Confirm email address" }).click();
  await expect(page.getByTestId("email-confirmed")).toBeVisible();
  await page.getByRole("main").getByRole("button", { name: "Sign in" }).click();

  // Sign-in page: the password, then the authenticator set-up (the key the QR code carries), then the recovery codes.
  await expect(page).toHaveURL(/\/login\?return=/);
  const signIn = page.getByRole("form", { name: "Sign in" });
  await signIn.getByLabel("Username or email").fill(username);
  await signIn.getByLabel("Password", { exact: true }).fill(password);
  found.push(...(await axeViolations(page, "sign in")));
  await signIn.getByRole("button", { name: "Continue" }).click();
  const enrol = page.getByRole("form", { name: "Set up your authenticator" });
  await expect(enrol.getByRole("img", { name: "QR code for your authenticator app" })).toBeVisible();
  await enrol.getByText("Can't scan it? Enter the key instead").click();
  const key = base32(await enrol.getByTestId("shared-key").innerText());
  found.push(...(await axeViolations(page, "set up authenticator")));
  await enrol.getByLabel("Six-digit code").fill(await codeFor(username, undefined, key));
  await enrol.getByRole("button", { name: "Turn on two-step sign-in" }).click();
  await expect(page.getByTestId("recovery-codes").getByRole("listitem")).toHaveCount(10);
  await expect(page.getByTestId("recovery-codes")).toContainText(/[A-Z0-9]{5}-[A-Z0-9]{5}/);
  found.push(...(await axeViolations(page, "recovery codes")));
  const go = page.getByRole("main").getByRole("button", { name: "Continue" });
  await expect(go).toBeDisabled();
  await page.getByLabel("I have saved my recovery codes").check();
  await go.click();

  // Back on signup, signed in: the server accepts the new owner (confirmed email and MFA, ONB-001) and provisions the workspace.
  await expect(page).toHaveURL(/\/signup/);
  const business = page.getByRole("form", { name: "Business details" });
  await expect(business).toBeVisible();
  await business.getByLabel("Business name").fill(`Synthetic New Owner ${run}`);
  await business.getByLabel("Workspace address").fill(`new-${run}`);
  await business.getByLabel(/I accept the Terms of Service/).check();
  await business.getByRole("button", { name: "Create the workspace" }).click();
  await expect(page.getByTestId("provisioned")).toHaveText("Your workspace is ready.", { timeout: 60_000 });
  await page.getByRole("button", { name: "Open the workspace" }).click();
  await expect(page.getByRole("heading", { level: 2, name: `Workspace: Synthetic New Owner ${run}` })).toBeVisible();

  expect(found.join("\n"), "WCAG rule violations").toBe("");
});
