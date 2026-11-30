// AT-UI-19 (IDN-001, IDN-003, IDN-005, IDN-006, IAM-004, DEC-114): account recovery in the browser. A person who cannot use their
// authenticator signs in with a recovery code, makes new codes after re-authenticating and changes their password; a forgotten password
// is reset by the emailed link; and a platform administrator, re-authenticated and with a reason, resets the authenticator of someone who
// lost both phone and codes, who then sets up a new one. Every account is a new synthetic one (example.invalid); mail goes to the
// labelled simulator only.
import { expect, test, type Page } from "@playwright/test";
import { asOtherUser, axeViolations, base32, codeFor, login, mailArrived, mailLink, newAccount, passwordAndCode, reauthenticate } from "./support";

/** From the product page to the sign-in page. */
const openSignIn = (page: Page) => page.getByRole("banner").getByRole("button", { name: "Sign in" }).click();

test("a person signs in with a recovery code, makes new codes and changes the password", async ({ page }) => {
  test.setTimeout(300_000);
  const person = await newAccount("rcv");
  const found: string[] = [];

  // Signed in with one recovery code instead of the authenticator.
  await page.goto("/");
  await openSignIn(page);
  const form = page.getByRole("form", { name: "Sign in" });
  await form.getByLabel("Username or email").fill(person.username);
  await form.getByLabel("Password", { exact: true }).fill(person.password);
  await form.getByRole("button", { name: "Continue" }).click();
  const second = page.getByRole("form", { name: "Second factor" });
  await expect(second.getByLabel("Six-digit code")).toBeVisible();
  found.push(...(await axeViolations(page, "second factor")));
  await second.getByRole("button", { name: "I can't use my authenticator app" }).click();
  await second.getByLabel("Recovery code").fill(person.codes[0]!);
  await second.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("heading", { name: "Choose a workspace" })).toBeVisible();

  // My account: nine codes left; new codes need a fresh sign-in in the pop-up, and replace all ten.
  await page.getByRole("link", { name: "My account" }).click();
  await expect(page.getByTestId("codes-left")).toHaveText("9 of 10");
  found.push(...(await axeViolations(page, "my account")));
  const popup = page.waitForEvent("popup");
  await page.getByRole("button", { name: "Make new recovery codes" }).click();
  await reauthenticate(await popup, person.username, person.password, person.key);
  await expect(page.getByTestId("recovery-codes").getByRole("listitem")).toHaveCount(10);
  const fresh = await page.getByTestId("recovery-codes").getByRole("listitem").allInnerTexts();
  expect(fresh).not.toContain(person.codes[1]);
  await page.getByLabel("I have saved my recovery codes").check();
  await page.getByRole("button", { name: "Done" }).click();
  await expect(page.getByTestId("codes-left")).toHaveText("10 of 10");

  // A new password: the wrong current one is refused; afterwards the old password no longer signs in.
  const change = page.getByRole("form", { name: "Change password" });
  const newPassword = `${person.password} changed`;
  await change.getByLabel("Current password").fill("not the current password");
  await change.getByLabel("New password", { exact: true }).fill(newPassword);
  await change.getByLabel("Repeat the new password").fill(newPassword);
  await change.getByRole("button", { name: "Change password" }).click();
  await expect(change.getByTestId("failure")).toContainText("current password is not correct");
  await change.getByLabel("Current password").fill(person.password);
  await change.getByRole("button", { name: "Change password" }).click();
  await expect(page.getByTestId("password-changed")).toBeVisible();
  await page.getByRole("button", { name: "Sign out now" }).click();

  await openSignIn(page);
  await form.getByLabel("Username or email").fill(person.username);
  await form.getByLabel("Password", { exact: true }).fill(person.password);
  await form.getByRole("button", { name: "Continue" }).click();
  await expect(form.getByTestId("failure")).toContainText("not correct");
  await passwordAndCode(page, person.username, newPassword, person.key);
  await expect(page.getByRole("heading", { name: "Choose a workspace" })).toBeVisible();

  expect(found.join("\n"), "WCAG rule violations").toBe("");
});

test("a forgotten password is reset by the emailed link, which works once", async ({ page }) => {
  test.setTimeout(300_000);
  const person = await newAccount("fgt");
  const found: string[] = [];

  await page.goto("/");
  await openSignIn(page);
  await page.getByRole("link", { name: "Forgot your password?" }).click();
  const ask = page.getByRole("form", { name: "Reset your password" });
  await ask.getByLabel("Email address").fill(person.email);
  found.push(...(await axeViolations(page, "forgot password")));
  await ask.getByRole("button", { name: "Send the link" }).click();
  await expect(page.getByTestId("reset-requested")).toContainText(person.email);

  const link = await mailLink(person.email, "Reset your TrustedInventory password", "/reset-password");
  await page.goto(link);
  const choose = page.getByRole("form", { name: "Choose a new password" });
  const newPassword = `${person.password} reset`;
  await choose.getByLabel("New password", { exact: true }).fill(newPassword);
  await choose.getByLabel("Repeat the new password").fill(newPassword);
  found.push(...(await axeViolations(page, "choose a new password")));
  await choose.getByRole("button", { name: "Change password" }).click();
  await expect(page.getByTestId("password-reset")).toBeVisible();

  // The link works once.
  await page.goto(link);
  await choose.getByLabel("New password", { exact: true }).fill(`${newPassword} again`);
  await choose.getByLabel("Repeat the new password").fill(`${newPassword} again`);
  await choose.getByRole("button", { name: "Change password" }).click();
  await expect(page.getByTestId("failure")).toContainText("not valid or has expired");

  // The new password and the authenticator sign in.
  await page.goto("/");
  await openSignIn(page);
  await passwordAndCode(page, person.username, newPassword, person.key);
  await expect(page.getByRole("heading", { name: "Choose a workspace" })).toBeVisible();

  expect(found.join("\n"), "WCAG rule violations").toBe("");
});

test("a platform administrator resets a lost authenticator, and the person sets up a new one", async ({ page, browser }, info) => {
  test.setTimeout(300_000);
  const person = await newAccount("lost");
  const found: string[] = [];
  page.on("dialog", (d) => void d.accept()); // the reset asks first

  await page.goto("/platform");
  await login(page, "platform-admin", () => page.getByRole("button", { name: "Sign in" }).click());
  await expect(page).toHaveURL(/\/platform$/);
  await page.getByRole("tab", { name: "Users", exact: true }).click();
  await page.getByLabel("Username or email contains").fill(person.username);
  await page.getByRole("search").getByRole("button", { name: "Search" }).click();
  const card = page.getByTestId(`user-${person.username}`);
  await expect(card).toContainText("Authenticator on · 10 recovery codes left");
  found.push(...(await axeViolations(page, "platform users")));
  const reset = card.getByRole("button", { name: "Reset authenticator" });
  await expect(reset).toBeDisabled();
  await card.getByLabel("Reason (how you checked who is asking)").fill("Phone and recovery codes lost; identity checked by video call (AT-UI-19)");
  const popup = page.waitForEvent("popup");
  await reset.click();
  await reauthenticate(await popup, "platform-admin");
  await expect(page.getByText("Authenticator reset; the person has been emailed.")).toBeVisible();
  await expect(page.getByTestId(`user-${person.username}`)).toContainText("No authenticator");
  expect(await mailArrived(person.email, "Your TrustedInventory authenticator was reset")).toBe(true);

  // The person signs in with the password and is asked to set up a new authenticator.
  await asOtherUser(browser, info, person.username, async (p) => {
    await p.goto("/");
    await openSignIn(p);
    const form = p.getByRole("form", { name: "Sign in" });
    await form.getByLabel("Username or email").fill(person.username);
    await form.getByLabel("Password", { exact: true }).fill(person.password);
    await form.getByRole("button", { name: "Continue" }).click();
    const enrol = p.getByRole("form", { name: "Set up your authenticator" });
    await enrol.getByText("Can't scan it? Enter the key instead").click();
    const key = base32(await enrol.getByTestId("shared-key").innerText());
    expect(key.equals(person.key)).toBe(false);
    await enrol.getByLabel("Six-digit code").fill(await codeFor(person.username, undefined, key));
    await enrol.getByRole("button", { name: "Turn on two-step sign-in" }).click();
    await p.getByLabel("I have saved my recovery codes").check();
    await p.getByRole("main").getByRole("button", { name: "Continue" }).click();
    await expect(p.getByRole("heading", { name: "Choose a workspace" })).toBeVisible();
  }, async () => undefined);

  expect(found.join("\n"), "WCAG rule violations").toBe("");
});
