// Shared helpers for the browser tests (AT-UI-01, DEC-082, DEC-085, DEC-114): synthetic users from .env, one-time codes, API setup
// calls and the platform's own sign-in pages. Every user and every value is synthetic; nothing here reaches a customer.
import AxeBuilder from "@axe-core/playwright";
import { createHash, createHmac, randomBytes } from "node:crypto";
import { readFileSync } from "node:fs";
import { type Browser, type Page, type TestInfo } from "@playwright/test";

export const env = Object.fromEntries(
  readFileSync(new URL("../../.env", import.meta.url), "utf8").split(/\r?\n/).filter((l) => l && !l.startsWith("#") && l.includes("="))
    .map((l) => [l.slice(0, l.indexOf("=")), l.slice(l.indexOf("=") + 1)]),
) as Record<string, string>;
export const api = process.env.TI_API_URL ?? "http://localhost:8081";
const web = process.env.TI_WEB_URL ?? "http://localhost:5173";
export const tenantA = "10000000-0000-4000-8000-00000000000a";

/** RFC 6238 TOTP (SHA-1, 30 s, 6 digits) over the synthetic seed's bytes. */
export function totp(seed: string, at = Date.now()): string {
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(at / 30_000)));
  const h = createHmac("sha1", Buffer.from(seed, "utf8")).update(counter).digest();
  const o = h[h.length - 1]! & 0xf;
  return String((h.readUInt32BE(o) & 0x7fffffff) % 1_000_000).padStart(6, "0");
}

/** A unique GTIN-14 in the restricted-circulation range (02...), never a real trade item, with its GS1 mod-10 check digit. */
export function syntheticGtin(): string {
  const body = `002${Date.now().toString().slice(-10)}`;
  const sum = [...body].reverse().reduce((s, d, i) => s + Number(d) * (i % 2 === 0 ? 3 : 1), 0);
  return body + ((10 - (sum % 10)) % 10);
}

/** Wait for the next 30-second one-time-code window. */
export async function nextWindow(): Promise<void> {
  await new Promise((r) => setTimeout(r, 30_000 - (Date.now() % 30_000) + 500));
}

/** The window each account last spent a code in: the API refuses an account's last accepted code again (IDN-003). */
const spent = new Map<string, number>();

/** A code for a synthetic user that this account has not just used: waits for the next window when needed. */
export async function codeFor(user: string, seed = env.TI_DEV_OTP_SECRET!, key?: Buffer): Promise<string> {
  if (spent.get(user) === Math.floor(Date.now() / 30_000)) await nextWindow();
  spent.set(user, Math.floor(Date.now() / 30_000));
  return key ? totpKey(key) : totp(seed);
}

/** RFC 6238 TOTP over raw key bytes (an authenticator enrolled in a test from its shared key). */
export function totpKey(key: Buffer, at = Date.now()): string {
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(at / 30_000)));
  const h = createHmac("sha1", key).update(counter).digest();
  const o = h[h.length - 1]! & 0xf;
  return String((h.readUInt32BE(o) & 0x7fffffff) % 1_000_000).padStart(6, "0");
}

/** RFC 4648 base32, as the set-up page shows the authenticator key (groups of four, spaces ignored). */
export function base32(text: string): Buffer {
  const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
  let bits = "";
  for (const c of text.replace(/[\s=]/g, "").toUpperCase()) bits += alphabet.indexOf(c).toString(2).padStart(5, "0");
  const bytes: number[] = [];
  for (let i = 0; i + 8 <= bits.length; i += 8) bytes.push(parseInt(bits.slice(i, i + 8), 2));
  return Buffer.from(bytes);
}

const browserHeaders = { "Content-Type": "application/json", "X-Requested-With": "TrustedInventory" };
const cookieOf = (r: Response) => r.headers.getSetCookie().find((c) => c.startsWith("ti_signin="))?.split(";")[0] ?? "";

/** Signs a synthetic user in through the Account steps (password, then a code), as the sign-in page does; returns the sign-in cookie. */
async function accountSignIn(user: string): Promise<string> {
  const first = await fetch(`${api}/api/v1/account/sign-in`, { method: "POST", headers: browserHeaders,
    body: JSON.stringify({ login: user, password: env.TI_DEV_USER_PASSWORD! }) });
  if (!first.ok) throw new Error(`Sign-in for ${user}: ${first.status} ${await first.text()}`);
  const pending = cookieOf(first);
  const second = async () => fetch(`${api}/api/v1/account/sign-in/second-factor`, { method: "POST", headers: { ...browserHeaders, Cookie: pending },
    body: JSON.stringify({ code: await codeFor(user) }) });
  let done = await second();
  if (done.status === 401) {
    // The code was spent outside this run (a run that ended a moment ago): one more try in the next window.
    await nextWindow();
    done = await second();
  }
  if (!done.ok) throw new Error(`Second factor for ${user}: ${done.status} ${await done.text()}`);
  return cookieOf(done);
}

/** Authorization code with PKCE on a complete sign-in, as the web app does; null when the sign-in is no longer usable. */
async function authorize(cookie: string): Promise<string | null> {
  const verifier = randomBytes(32).toString("base64url");
  const params = new URLSearchParams({ client_id: "trustedinventory-pwa", response_type: "code", scope: "openid", redirect_uri: `${web}/callback`,
    code_challenge: createHash("sha256").update(verifier).digest("base64url"), code_challenge_method: "S256", state: "browser-test" });
  const answer = await fetch(`${api}/connect/authorize?${params}`, { headers: { Cookie: cookie }, redirect: "manual" });
  const code = new URL(answer.headers.get("location") ?? "about:blank").searchParams.get("code");
  if (!code) return null;
  const tokens = await fetch(`${api}/connect/token`, { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" },
    body: new URLSearchParams({ grant_type: "authorization_code", code, code_verifier: verifier, client_id: "trustedinventory-pwa", redirect_uri: `${web}/callback` }) });
  if (!tokens.ok) throw new Error(`Token exchange: ${tokens.status} ${await tokens.text()}`);
  return ((await tokens.json()) as { access_token: string }).access_token;
}

const mailpit = process.env.TI_MAIL_URL ?? "http://localhost:8025";

/**
 * The link to `path` in the newest email with `subject` to `email` in the labelled mail simulator (Mailpit, development only). The API
 * must be on Mailpit for the browser tests: every address is synthetic (example.invalid).
 */
export async function mailLink(email: string, subject: string, path: string): Promise<string> {
  for (let attempt = 0; attempt < 60; attempt++) {
    const query = encodeURIComponent(`to:"${email}" subject:"${subject}"`);
    const found = (await (await fetch(`${mailpit}/api/v1/search?query=${query}`)).json()) as { messages?: { ID: string }[] };
    const id = found.messages?.[0]?.ID;
    if (id) {
      const message = (await (await fetch(`${mailpit}/api/v1/message/${id}`)).json()) as { Text: string };
      const link = new RegExp(`https?://\\S+${path.replace(/[.*+?^${}()|[\]\\/]/g, "\\$&")}\\?\\S+`).exec(message.Text)?.[0];
      if (link) return link;
    }
    await new Promise((r) => setTimeout(r, 500)); // the API sends its outbox every few seconds
  }
  throw new Error(`No "${subject}" email with a ${path} link reached the simulated inbox for ${email}.`);
}

/** Whether an email with `subject` reached `email` in the simulated inbox (waits up to 30 seconds). */
export async function mailArrived(email: string, subject: string): Promise<boolean> {
  for (let attempt = 0; attempt < 60; attempt++) {
    const query = encodeURIComponent(`to:"${email}" subject:"${subject}"`);
    const found = (await (await fetch(`${mailpit}/api/v1/search?query=${query}`)).json()) as { messages?: unknown[] };
    if ((found.messages?.length ?? 0) > 0) return true;
    await new Promise((r) => setTimeout(r, 500));
  }
  return false;
}

export interface NewAccount { username: string; email: string; password: string; key: Buffer; codes: string[] }

/**
 * A new synthetic account made through the Account steps without a browser: registered, confirmed by its emailed link, signed in once
 * and enrolled with an authenticator whose key the test keeps. It belongs to no workspace.
 */
export async function newAccount(prefix: string): Promise<NewAccount> {
  const username = `${prefix}-${Date.now().toString(36)}${randomBytes(2).toString("hex")}`;
  const email = `${username}@example.invalid`;
  const password = `Synthetic ${username} passphrase`;
  const post = (path: string, body: unknown, cookie = "") => fetch(`${api}/api/v1/account${path}`, { method: "POST",
    headers: { ...browserHeaders, ...(cookie ? { Cookie: cookie } : {}) }, body: JSON.stringify(body) });
  const registered = await post("/registrations", { username, email, displayName: `Synthetic ${prefix}`, password });
  if (registered.status !== 202) throw new Error(`Registration: ${registered.status} ${await registered.text()}`);
  const link = new URL(await mailLink(email, "Confirm your email for TrustedInventory", "/verify-email"));
  const confirmed = await post("/email-confirmations", { userId: link.searchParams.get("user"), token: link.searchParams.get("token") });
  if (!confirmed.ok) throw new Error(`Confirmation: ${confirmed.status} ${await confirmed.text()}`);
  const signIn = await post("/sign-in", { login: username, password });
  const cookie = cookieOf(signIn);
  const setup = await fetch(`${api}/api/v1/account/authenticator-setup`, { headers: { ...browserHeaders, Cookie: cookie } });
  const key = base32(((await setup.json()) as { sharedKey: string }).sharedKey);
  const enrolled = await post("/authenticator", { code: await codeFor(username, undefined, key) }, cookie);
  if (!enrolled.ok) throw new Error(`Enrolment: ${enrolled.status} ${await enrolled.text()}`);
  return { username, email, password, key, codes: ((await enrolled.json()) as { codes: string[] }).codes };
}

const signedIn = new Map<string, string>();

/**
 * An access token for API setup (DEC-114): the same sign-in and code flow as the browser, without a browser, so the server needs no
 * extra grant for tests. One sign-in per user is kept for the run; a new one is made when it ends (password change, reset).
 */
export async function token(user: string): Promise<string> {
  const kept = signedIn.get(user);
  const fromKept = kept ? await authorize(kept) : null;
  if (fromKept) return fromKept;
  const cookie = await accountSignIn(user);
  signedIn.set(user, cookie);
  const fresh = await authorize(cookie);
  if (!fresh) throw new Error(`No authorization code for ${user} after signing in.`);
  return fresh;
}

export async function call<T>(bearer: string, path: string, body?: unknown, ifMatch?: number | string): Promise<T> {
  const headers: Record<string, string> = { Authorization: `Bearer ${bearer}`, "X-Tenant-Id": tenantA, "Idempotency-Key": crypto.randomUUID() };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  if (ifMatch !== undefined) headers["If-Match"] = `"${ifMatch}"`;
  const response = await fetch(`${api}/api/v1${path}`, { method: body === undefined && ifMatch === undefined ? "GET" : "POST", headers,
    body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await response.text();
  if (!response.ok && response.status !== 409) {
    // A refusal for missing MFA has happened rarely in development (DEC-085, DEC-087); name what the token claimed, never the token.
    const claims = JSON.parse(Buffer.from(bearer.split(".")[1] ?? "", "base64url").toString() || "{}") as { amr?: unknown; acr?: unknown; iat?: number };
    throw new Error(`${path}: ${response.status} ${text} (token amr ${JSON.stringify(claims.amr)}, acr ${JSON.stringify(claims.acr)}, iat ${claims.iat})`);
  }
  return (text ? JSON.parse(text) : undefined) as T;
}

/**
 * Retires the active warehouses earlier runs of a test created (codes matching `pattern`), so repeated runs stay within the plan's
 * active-warehouse quota. Only synthetic test warehouses match; retiring keeps their history.
 */
export async function retireLeftoverWarehouses(bearer: string, pattern: RegExp): Promise<void> {
  const page = await call<{ items: { id: string; code: string; version: number }[] }>(bearer, "/warehouses?active=true&limit=200");
  for (const w of page.items.filter((x) => pattern.test(x.code))) await call(bearer, `/warehouses/${w.id}/retire`, undefined, w.version);
}

/** Signs in through the web app's sign-in page and opens Synthetic Tenant A. */
export async function signInAs(page: Page, user: string): Promise<void> {
  await page.goto("/");
  await login(page, user, () => page.getByRole("banner").getByRole("button", { name: "Sign in" }).click());
  await page.getByTestId("workspace-Synthetic Tenant A").click();
}

/** Opens a platform console area from its sidebar; on a handheld the sidebar is a drawer behind the Menu button. */
export async function platformSection(page: Page, name: string): Promise<void> {
  const link = page.locator("#platform-menu").getByRole("link", { name, exact: true });
  if (!(await link.isVisible())) await page.getByRole("button", { name: "Menu" }).click();
  await link.click();
}

/** Completes the sign-in page (password, then a one-time code) after `start` sends the browser there (DEC-114). */
export async function login(page: Page, user: string, start: () => Promise<void>): Promise<void> {
  await start();
  await passwordAndCode(page, user);
}

/**
 * The two steps of the sign-in page: username and password, then a code this account has not just used. `key` is the authenticator
 * key of an account a test enrolled itself; the synthetic users share the development seed.
 */
export async function passwordAndCode(page: Page, user: string, password = env.TI_DEV_USER_PASSWORD!, key?: Buffer): Promise<void> {
  const form = page.getByRole("form", { name: "Sign in" });
  await form.getByLabel("Username or email").fill(user);
  await form.getByLabel("Password", { exact: true }).fill(password);
  await form.getByRole("button", { name: "Continue" }).click();
  const second = page.getByRole("form", { name: "Second factor" });
  await second.getByLabel("Six-digit code").fill(await codeFor(user, undefined, key));
  await second.getByRole("button", { name: "Sign in" }).click();
  // A code this account spent in another test process a moment ago is refused (IDN-003): one more try in the next window.
  const refused = await Promise.race([
    second.getByTestId("failure").waitFor({ timeout: 30_000 }).then(() => true, () => false),
    second.waitFor({ state: "detached", timeout: 30_000 }).then(() => false, () => false),
  ]);
  if (refused) {
    await nextWindow();
    await second.getByLabel("Six-digit code").fill(await codeFor(user, undefined, key));
    await second.getByRole("button", { name: "Sign in" }).click();
  }
}

/** A keyboard-wedge scan: the scanner types the code and presses Enter. */
export async function scan(page: Page, testId: string, code: string): Promise<void> {
  const field = page.getByTestId(testId).first();
  await field.click();
  await page.keyboard.type(code, { delay: 5 });
  await page.keyboard.press("Enter");
}

export const aliceSubject = "00000000-0000-4000-8000-000000000002";
export const quinnSubject = "00000000-0000-4000-8000-000000000003";

/**
 * Gives a synthetic member of tenant A a role through the API, so each test sets up what it needs whatever ran before it. Only the
 * "already granted" refusal is accepted; any other refusal, such as granting yourself QA signing (APPROVAL_SELF), fails the test
 * (DEC-087: `call` lets every 409 through, which once hid that refusal).
 */
export async function grantRole(bearer: string, subject: string, role: string, reason: string): Promise<void> {
  const memberships = await call<{ items: { id: string; userSubject: string }[] }>(bearer, "/memberships?limit=200");
  const member = memberships.items.find((m) => m.userSubject === subject)!;
  const answer = await call<{ code?: string; detail?: string } | undefined>(bearer, `/memberships/${member.id}/role-grants`, { role, reason });
  if (answer?.code && !(answer.code === "INVALID_STATE" && /already granted/.test(answer.detail ?? "")))
    throw new Error(`Granting ${role} to ${subject} was refused: ${answer.code} ${answer.detail}`);
}

/** Revokes every active grant of `role` from a synthetic member of tenant A, so a test starts from the roles it expects. */
export async function revokeRole(bearer: string, subject: string, role: string, reason: string): Promise<void> {
  const memberships = await call<{ items: { id: string; userSubject: string }[] }>(bearer, "/memberships?limit=200");
  const member = memberships.items.find((m) => m.userSubject === subject)!;
  const grants = await call<{ items: { id: string; role: string; version: number }[] }>(bearer, `/memberships/${member.id}/role-grants?active=true&limit=200`);
  for (const g of grants.items.filter((x) => x.role === role)) {
    const answer = await call<{ code?: string; detail?: string } | undefined>(bearer, `/role-grants/${g.id}/revoke`, { reason }, g.version);
    if (answer?.code) throw new Error(`Revoking ${role} from ${subject} was refused: ${answer.code} ${answer.detail}`);
  }
}

export const grantQuinn =(bearer: string, role: string, reason: string) => grantRole(bearer, quinnSubject, role, reason);

/** Re-authentication in the pop-up a Sign button opens (prompt=login, max_age=0): password, then a code not used a moment ago. */
export async function reauthenticate(popup: Page, user: string, password?: string, key?: Buffer): Promise<void> {
  await passwordAndCode(popup, user, password, key);
}

/** Signs one approval in the approval inbox of a signed-in page; the approval is found by its request reason. */
export async function signApproval(page: Page, requestReason: string, signReason: string, user: string): Promise<void> {
  await page.goto("/#/approvals");
  const card = page.locator(".panel", { hasText: requestReason });
  await card.getByLabel("Reason").fill(signReason);
  const popup = page.waitForEvent("popup");
  await card.getByRole("button", { name: "Sign" }).click();
  await reauthenticate(await popup, user);
  // A signed approval leaves the inbox; a refusal would stay on the card with its code.
  await card.waitFor({ state: "detached", timeout: 30_000 });
}

export interface Stocked { warehouseId: string; zoneId: string; inBinId: string; storageBinId: string; unitId: string; productId: string; sku: string }

/**
 * A synthetic warehouse (code `${prefix}${run}`) with a staging bin IN-run, a storage bin A-run and `quantity` units of a new
 * product put away in A-run, all through the API. With `lot` the product is lot-tracked and the units arrive as that lot. With
 * `putAway` false the units stay in IN-run with an open putaway task.
 */
export async function stockedWarehouse(bearer: string, prefix: string, run: string, quantity: string,
  lot?: { lotNumber: string; expirationDate: string }, putAway = true): Promise<Stocked> {
  for (const role of ["Receiver"]) await grantRole(bearer, aliceSubject, role, "browser test setup: receive and put away");
  const created = async (path: string, body: unknown) => (await call<{ id: string; version: number }>(bearer, path, body));
  const warehouse = await created("/warehouses", { code: `${prefix}${run}`, name: `Synthetic ${prefix}${run}`, timeZone: "UTC" });
  const zone = await created("/zones", { warehouseId: warehouse.id, code: "AMB", name: "Ambient" });
  const inBin = await created("/bins", { zoneId: zone.id, code: `IN-${prefix}${run}`, kind: "Staging" });
  const storage = await created("/bins", { zoneId: zone.id, code: `A-${prefix}${run}`, kind: "Storage" });
  const unit = await created("/units", { code: `E${prefix}${run}`.slice(0, 20), name: "Each" });
  const sku = `SKU-${prefix}${run}`;
  const product = await created("/products", { sku, name: "Synthetic stocked item", handlingProfile: "General",
    trackingMode: lot ? "Lot" : "Quantity", baseUomId: unit.id, basePrecision: 0, rotationRule: lot ? "FEFO" : "FIFO" });
  const supplier = await created("/partners", { code: `S${prefix}${run}`.slice(0, 20), name: "Synthetic supplier", type: "Supplier" });
  const po = await created("/purchase-orders", { supplierId: supplier.id, warehouseId: warehouse.id, reference: `P${prefix}-${run}`,
    lines: [{ productId: product.id, quantity, uomId: unit.id }] });
  await call(bearer, `/purchase-orders/${po.id}/approve`, undefined, 1);
  const order = await call<{ lines: { id: string }[] }>(bearer, `/purchase-orders/${po.id}`);
  await call(bearer, "/inventory/receive", { warehouseId: warehouse.id, purchaseOrderId: po.id, items: [{ purchaseOrderLineId: order.lines[0]!.id,
    productId: product.id, uomId: unit.id, quantity, targetBinId: inBin.id, lotNumber: lot?.lotNumber ?? null, expirationDate: lot?.expirationDate ?? null }] });
  if (putAway) {
    const tasks = await call<{ items: { productId: string; sourceLineId: string; sourceBinId: string }[] }>(bearer, "/putaway/tasks?status=Open&limit=200");
    const task = tasks.items.find((t) => t.productId === product.id)!;
    await call(bearer, "/putaway/confirm", { receiptLineId: task.sourceLineId, sourceBinId: task.sourceBinId, targetBinId: storage.id, quantity,
      scannedProductId: product.id, scannedLotNumber: lot?.lotNumber });
  }
  return { warehouseId: warehouse.id, zoneId: zone.id, inBinId: inBin.id, storageBinId: storage.id, unitId: unit.id, productId: product.id, sku };
}

/**
 * Ships `quantity` of a stocked product to a customer through the API: order, confirm, allocate, pick to the staging bin and dispatch
 * with reference `dispatchReference`. Needs the Picker and Dispatcher roles, which it grants to alice.
 */
export async function shipOrder(bearer: string, stock: Stocked, customerId: string, quantity: string, dispatchReference: string): Promise<string> {
  for (const role of ["Picker", "Dispatcher"]) await grantRole(bearer, aliceSubject, role, "browser test setup: pick and dispatch");
  const order = await call<{ id: string }>(bearer, "/orders", { customerId, warehouseId: stock.warehouseId, reference: `O-${dispatchReference}`,
    plannedDispatchDate: new Date(Date.now() + 86_400_000).toISOString().slice(0, 10), lines: [{ productId: stock.productId, quantity }] });
  await call(bearer, `/orders/${order.id}/confirm`, undefined, 1);
  const version = async () => (await call<{ version: number }>(bearer, `/orders/${order.id}`)).version;
  await call(bearer, `/orders/${order.id}/allocate`, { allowPartial: false }, await version());
  const picks = await call<{ items: { id: string; version: number; remainingQuantity: string; sourceBinId: string; lotNumber: string | null }[] }>(
    bearer, `/picks?orderId=${order.id}`);
  for (const p of picks.items)
    await call(bearer, `/picks/${p.id}/confirm`, { quantity: p.remainingQuantity, scannedBinId: p.sourceBinId, scannedProductId: stock.productId,
      scannedLotNumber: p.lotNumber, stagingBinId: stock.inBinId }, p.version);
  await call(bearer, `/orders/${order.id}/dispatch`, { pickIds: picks.items.map((p) => p.id), allowPartial: false, dispatchReference }, await version());
  return order.id;
}

/** On-hand quantity per bin code for one product. */
export async function onHand(bearer: string, productId: string): Promise<Record<string, string>> {
  const stock = await call<{ items: { binCode: string; onHand: string }[] }>(bearer, `/stock?productId=${productId}&limit=200`);
  return Object.fromEntries(stock.items.map((b) => [b.binCode, b.onHand]));
}

/** Runs `work` as another synthetic user in a separate browser context at the same width; screenshots its pages if it fails. */
export async function asOtherUser(browser: Browser, info: TestInfo, user: string, work: (page: Page) => Promise<void>,
  login: (page: Page, user: string) => Promise<void> = signInAs): Promise<void> {
  const context = await browser.newContext({ ...info.project.use });
  try {
    const page = await context.newPage();
    await login(page, user);
    await work(page);
  } catch (e) {
    for (const [i, p] of context.pages().entries()) await p.screenshot({ path: info.outputPath(`${user}-${i}.png`) }).catch(() => undefined);
    throw e;
  } finally {
    await context.close();
  }
}

/** WCAG 2.0, 2.1 and 2.2 A and AA rules (axe-core): one readable line per violation and element (AT-UI-03, DEC-086). */
/**
 * Waits until the busy loader (DEC-112) is closed, so the rules check the screen rather than the loader over it. A full-page
 * translucent layer also makes the contrast rule very slow: it has to work out what lies under every piece of text.
 */
export async function loaderClosed(page: Page): Promise<void> {
  await page.locator(".ti-busy .ti-loader").waitFor({ state: "detached", timeout: 30_000 });
}

export async function axeViolations(page: Page, where: string): Promise<string[]> {
  await loaderClosed(page);
  const result = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22a", "wcag22aa"]).analyze();
  return result.violations.flatMap((v) => v.nodes.map((n) => `${where}: ${v.id} (${v.impact}) ${n.target.join(" ")} — ${v.help}`));
}
