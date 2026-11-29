// Typed API client (DEC-082). Every command carries an Idempotency-Key chosen once per user action and reused on every retry, so a
// timeout never leaves the operator guessing: the retry returns the original outcome (UI-001, STK-007).
import { config, currentSession, signIn } from "./auth";
import { beginBusy, typingInField, type BusyKind } from "./busy";

export interface FieldError { field: string; code: string; message: string }

export interface Problem {
  status: number;
  code: string;
  title?: string;
  detail?: string;
  traceId?: string;
  errors?: FieldError[];
  [extra: string]: unknown;
}

export type Failure =
  | { kind: "offline" }
  | { kind: "timeout" }
  | { kind: "unauthorized"; problem?: Problem }
  | { kind: "problem"; problem: Problem };

export class ApiError extends Error {
  constructor(public readonly failure: Failure) {
    super(failure.kind === "problem" ? failure.problem.detail ?? failure.problem.code : failure.kind);
  }
}

export interface Page<T> { items: T[]; nextCursor: string | null }

let tenantId: string | null = sessionStorage.getItem("ti.tenant");

export function selectTenant(id: string | null): void {
  tenantId = id;
  if (id) sessionStorage.setItem("ti.tenant", id);
  else sessionStorage.removeItem("ti.tenant");
}

export function currentTenant(): string | null {
  return tenantId;
}

export function newCommandKey(): string {
  return crypto.randomUUID();
}

interface Options {
  method?: string;
  body?: unknown;
  idempotencyKey?: string;
  ifMatch?: string | number;
  tenant?: boolean;
  timeoutMs?: number;
  basePath?: string;
  /** Runs without the loader: polls and other requests the screen shows progress for itself (DEC-112). */
  background?: boolean;
  /** What the loader says while this request runs; by default "load" for reads and "save" for writes. */
  busy?: BusyKind;
}

/** A command without a body (retire, approve, start, post) is still a POST: any body, If-Match or Idempotency-Key means a write. */
function methodOf(options: Options): string {
  if (options.method) return options.method;
  return options.body !== undefined || options.ifMatch !== undefined || options.idempotencyKey ? "POST" : "GET";
}

/**
 * A request refused for the rate budget (429) waits for the server's Retry-After (at most 10 seconds) and tries once more, so a
 * screen that resolves many names at once does not fail on a short burst (DEC-092). The rate limiter refuses before any handler runs,
 * so a 429 means nothing happened and one retry cannot act twice; writes also keep their Idempotency-Key.
 */
export async function request<T>(path: string, options: Options = {}): Promise<T> {
  // The busy flag (DEC-112) covers the whole request, the rate-budget retry included. Reads started while someone types (search as you
  // type, scanner lookups) stay quiet so the loader never takes the focus from the field; writes always show it.
  const read = methodOf(options) === "GET";
  const end = options.background || (read && typingInField()) ? null : beginBusy(options.busy ?? (read ? "load" : "save"));
  try {
    return await send<T>(path, options);
  } catch (e) {
    if (!(e instanceof ApiError) || e.failure.kind !== "problem" || e.failure.problem.status !== 429) throw e;
    const retryAfter = Number(e.failure.problem.retryAfterSeconds ?? 1);
    await new Promise((resolve) => window.setTimeout(resolve, Math.min(Math.max(retryAfter, 1), 10) * 1000));
    return send<T>(path, options);
  } finally {
    end?.();
  }
}

async function send<T>(path: string, options: Options): Promise<T> {
  const session = currentSession();
  if (!session) {
    await signIn();
    throw new ApiError({ kind: "unauthorized" });
  }
  if (!navigator.onLine) throw new ApiError({ kind: "offline" });
  const headers: Record<string, string> = { Authorization: `Bearer ${session.accessToken}`, Accept: "application/json" };
  if (options.tenant !== false && tenantId) headers["X-Tenant-Id"] = tenantId;
  const method = methodOf(options);
  // PATCH routes take JSON merge patch (contract); everything else is plain JSON.
  if (options.body !== undefined) headers["Content-Type"] = method === "PATCH" ? "application/merge-patch+json" : "application/json";
  if (options.idempotencyKey) headers["Idempotency-Key"] = options.idempotencyKey;
  if (options.ifMatch !== undefined) headers["If-Match"] = `"${options.ifMatch}"`;
  const controller = new AbortController();
  const timer = window.setTimeout(() => controller.abort(), options.timeoutMs ?? 15_000);
  let response: Response;
  try {
    response = await fetch(`${config.apiUrl}${options.basePath ?? "/api/v1"}${path}`, {
      method,
      headers,
      body: options.body === undefined ? undefined : JSON.stringify(options.body),
      signal: controller.signal,
    });
  } catch (e) {
    throw new ApiError(e instanceof DOMException && e.name === "AbortError" ? { kind: "timeout" } : { kind: "offline" });
  } finally {
    window.clearTimeout(timer);
  }
  if (response.status === 204) return undefined as T;
  const body = (await response.json().catch(() => null)) as unknown;
  if (response.ok) return body as T;
  const problem = (body ?? { status: response.status, code: "UNKNOWN" }) as Problem;
  if (response.status === 401) throw new ApiError({ kind: "unauthorized", problem });
  if (response.status === 429) problem.retryAfterSeconds = Number(response.headers.get("Retry-After") ?? 1);
  throw new ApiError({ kind: "problem", problem });
}

/** The human message for any failure; validation details are rendered per field by the form. */
export function describe(failure: Failure): string {
  switch (failure.kind) {
    case "offline":
      return "You are offline. Nothing was sent; reconnect and try again.";
    case "timeout":
      return "The server did not answer in time. Check the result before trying again: a retry returns the original outcome.";
    case "unauthorized":
      return "Your session has ended. Sign in again.";
    case "problem":
      return failure.problem.detail ?? failure.problem.title ?? failure.problem.code;
  }
}
