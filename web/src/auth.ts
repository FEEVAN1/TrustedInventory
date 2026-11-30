import { beginBusy, withBusy, type BusyKind } from "./busy";
// OIDC authorization code flow with PKCE for the public PWA client (IAM-002, DEC-082) against the platform's own issuer (DEC-114).
// Tokens live only in sessionStorage of this tab; nothing about entitlements or access is ever decided or cached in the browser (SUI-001).

export const config = {
  apiUrl: import.meta.env.VITE_API_URL ?? "http://localhost:8081",
  /** The in-house issuer (the API, DEC-114). */
  authority: (import.meta.env.VITE_OIDC_AUTHORITY ?? import.meta.env.VITE_API_URL ?? "http://localhost:8081").replace(/\/+$/, ""),
  clientId: import.meta.env.VITE_OIDC_CLIENT_ID ?? "trustedinventory-pwa",
};

const TOKEN = "ti.token";
const VERIFIER = "ti.pkce";
const STATE = "ti.state";
const RETURN = "ti.return";

export interface Session {
  accessToken: string;
  idToken: string;
  expiresAt: number;
  subject: string;
}

function base64Url(bytes: Uint8Array): string {
  let text = "";
  for (const b of bytes) text += String.fromCharCode(b);
  return btoa(text).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function random(length = 32): string {
  return base64Url(crypto.getRandomValues(new Uint8Array(length)));
}

async function challenge(verifier: string): Promise<string> {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier));
  return base64Url(new Uint8Array(digest));
}

function claims(jwt: string): Record<string, unknown> {
  const part = jwt.split(".")[1] ?? "";
  const json = atob(part.replace(/-/g, "+").replace(/_/g, "/"));
  return JSON.parse(json) as Record<string, unknown>;
}

/** A same-site path to resume at: only paths starting with a single "/", so a return can never leave this site. */
export function safePath(value: string | null | undefined, fallback = "/"): string {
  return value && /^\/(?!\/)/.test(value) ? value : fallback;
}

/**
 * The way back the issuer gave the sign-in page (DEC-114): only its own authorization endpoint is followed, so the sign-in page can never
 * be used to send someone to another address after they sign in.
 */
export function authorizeReturn(value: string | null): string | null {
  if (!value) return null;
  try {
    const url = new URL(value);
    const endpoint = new URL(`${config.authority}/connect/authorize`);
    return url.origin === endpoint.origin && url.pathname === endpoint.pathname && !url.username && !url.password ? url.href : null;
  } catch {
    return null;
  }
}

async function authorizeUrl(extra: Record<string, string>, redirect: string): Promise<{ url: string; verifier: string; state: string }> {
  const verifier = random(48);
  const state = random(16);
  const params = new URLSearchParams({
    client_id: config.clientId,
    response_type: "code",
    scope: "openid",
    redirect_uri: redirect,
    code_challenge: await challenge(verifier),
    code_challenge_method: "S256",
    state,
    ...extra,
  });
  return { url: `${config.authority}/connect/authorize?${params}`, verifier, state };
}

async function exchange(code: string, verifier: string, redirect: string): Promise<{ access_token: string; id_token: string; expires_in: number }> {
  const response = await fetch(`${config.authority}/connect/token`, {
    method: "POST",
    headers: { "Content-Type": "application/x-www-form-urlencoded" },
    body: new URLSearchParams({ grant_type: "authorization_code", code, code_verifier: verifier, client_id: config.clientId, redirect_uri: redirect }),
  });
  if (!response.ok) throw new Error("Sign-in could not be completed. Try again.");
  return (await response.json()) as { access_token: string; id_token: string; expires_in: number };
}

export function currentSession(): Session | null {
  const raw = sessionStorage.getItem(TOKEN);
  if (!raw) return null;
  const session = JSON.parse(raw) as Session;
  return session.expiresAt > Date.now() + 10_000 ? session : null;
}

/**
 * Starts sign-in. `returnTo` is a same-origin path to resume at (for example "/signup" or "/platform"); by default the current
 * path and hash. The issuer sends the browser to this app's /login page when it needs the password and code.
 */
export async function signIn(returnTo?: string): Promise<void> {
  // The loader stays up until the browser leaves for the issuer (DEC-112), so the end is never reported.
  beginBusy("signin");
  const redirect = `${location.origin}/callback`;
  const { url, verifier, state } = await authorizeUrl({}, redirect);
  sessionStorage.setItem(VERIFIER, verifier);
  sessionStorage.setItem(STATE, state);
  sessionStorage.setItem(RETURN, safePath(returnTo ?? `${location.pathname}${location.search}${location.hash || "#/"}`, "/#/"));
  location.assign(url);
}

/** Opens this app's account creation page (DEC-114); after the emailed confirmation the new account signs in and comes back to `returnTo`. */
export function createAccount(returnTo?: string): void {
  location.assign(returnTo ? `/register?return=${encodeURIComponent(safePath(returnTo))}` : "/register");
}

/** Completes the redirect back from the issuer; returns the same-origin path to resume at. */
export async function completeSignIn(): Promise<string> {
  const params = new URLSearchParams(location.search);
  const code = params.get("code");
  if (!code || params.get("state") !== sessionStorage.getItem(STATE)) throw new Error("The sign-in response did not match this browser tab.");
  const tokens = await exchange(code, sessionStorage.getItem(VERIFIER) ?? "", `${location.origin}/callback`);
  sessionStorage.removeItem(VERIFIER);
  sessionStorage.removeItem(STATE);
  const back = safePath(sessionStorage.getItem(RETURN), "/#/");
  // The issuer gives tokens only after the password and a second factor (DEC-114), so there is no step to repeat here; the API alone
  // decides whether a token shows MFA (SUI-001, IAM-002).
  const subject = String(claims(tokens.access_token).sub ?? "");
  const session: Session = { accessToken: tokens.access_token, idToken: tokens.id_token, expiresAt: Date.now() + tokens.expires_in * 1000, subject };
  sessionStorage.setItem(TOKEN, JSON.stringify(session));
  return back;
}

/** Ends the issuer's sign-in session and this tab's tokens, then returns to the product page. */
export function signOut(): void {
  const raw = sessionStorage.getItem(TOKEN);
  const idToken = raw ? (JSON.parse(raw) as Session).idToken : null;
  sessionStorage.clear();
  const params = new URLSearchParams({ client_id: config.clientId, post_logout_redirect_uri: `${location.origin}/` });
  if (idToken) params.set("id_token_hint", idToken);
  location.assign(`${config.authority}/connect/endsession?${params}`);
}

/**
 * Fresh re-authentication for signatures (DEC-009, IAM-004): a popup asks the issuer to authenticate again (prompt=login, max_age=0),
 * which shows this app's sign-in page for the password and a code, and returns the new ID token. The API verifies it (auth_time within
 * five minutes, MFA, the same person).
 */
export async function reauthenticate(): Promise<string> {
  const redirect = `${location.origin}/reauth.html`;
  // The username of this tab's sign-in, so the page asks for the same person (the API checks that the subject matches).
  const session = currentSession();
  const username = session ? claims(session.idToken).preferred_username : undefined;
  const hint = typeof username === "string" ? username : undefined;
  const { url, verifier, state } = await authorizeUrl({ prompt: "login", max_age: "0", ...(hint ? { login_hint: hint } : {}) }, redirect);
  const popup = window.open(url, "ti-reauth", "width=480,height=720");
  if (!popup) throw new Error("Allow pop-ups for this site to sign approvals.");
  const code = await new Promise<string>((resolve, reject) => {
    const timer = window.setInterval(() => {
      if (popup.closed) {
        window.clearInterval(timer);
        reject(new Error("Re-authentication was cancelled."));
      }
    }, 500);
    window.addEventListener("message", function onMessage(event: MessageEvent<{ code?: string; state?: string }>) {
      if (event.origin !== location.origin || event.data.state !== state || !event.data.code) return;
      window.removeEventListener("message", onMessage);
      window.clearInterval(timer);
      popup.close();
      resolve(event.data.code);
    });
  });
  return (await exchange(code, verifier, redirect)).id_token;
}

// ---------------------------------------------------------------- Account steps (contract tag Account, DEC-114)

export interface AccountProblem { status: number; code: string; detail?: string; title?: string; traceId?: string; errors?: { field: string; code: string; message: string }[] }

/** A refused account step, with the server's problem (or `offline`). */
export class AccountError extends Error {
  constructor(public readonly problem: AccountProblem | null) {
    super(problem ? problem.detail ?? problem.title ?? problem.code : "You are offline. Nothing was sent; reconnect and try again.");
  }
}

/**
 * Calls an account step on the API. The steps of one sign-in are tied to the API's HttpOnly sign-in cookie, so the call carries
 * credentials, and the X-Requested-With header the API requires from this web app (IDN-004). Never carries a token.
 */
export async function account<T>(path: string, body?: unknown, busy: BusyKind | null = body === undefined ? "load" : "save"): Promise<T> {
  const run = async () => {
    let response: Response;
    try {
      response = await fetch(`${config.apiUrl}/api/v1/account${path}`, {
        method: body === undefined ? "GET" : "POST",
        credentials: "include",
        headers: { Accept: "application/json", "X-Requested-With": "TrustedInventory", ...(body === undefined ? {} : { "Content-Type": "application/json" }) },
        body: body === undefined ? undefined : JSON.stringify(body),
      });
    } catch {
      throw new AccountError(null);
    }
    const parsed = (await response.json().catch(() => null)) as unknown;
    if (response.ok) return parsed as T;
    throw new AccountError((parsed ?? { status: response.status, code: "UNKNOWN" }) as AccountProblem);
  };
  return busy ? withBusy(busy, run) : run();
}
