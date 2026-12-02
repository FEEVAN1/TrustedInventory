// The platform's own sign-in and account pages (DEC-114, IDN-001 to IDN-006): sign in with a password and an authenticator code or a
// recovery code, create an account and confirm its email, set up an authenticator, reset a forgotten password, and the signed-in
// account's security. The pages only call the Account steps of the API; the server decides every step and issues tokens only after
// both factors (SUI-001). Nothing secret is kept in the browser: the sign-in steps ride on the API's HttpOnly cookie.
import { useCallback, useEffect, useId, useRef, useState, type FormEvent, type ReactNode } from "react";
import qrcode from "qrcode-generator";
import { account, AccountError, authorizeReturn, currentSession, safePath, signIn, signOut } from "./auth";
import { ApiError, request, type Failure } from "./api";
import { beginBusy } from "./busy";
import { Screen, when, withReauth } from "./kit";
import { PublicFooter, PublicHeader } from "./public";
import { Brand, Logo } from "./brand";
import { FailureView, Loaded, useLoad } from "./ui";

type Step = "SignIn" | "VerifyEmail" | "EnrolAuthenticator" | "SecondFactor" | "Complete";
interface SignInState { step: Step; returnTo?: string | null }
interface AccountSession { signedIn: boolean; step: Step | null; username: string | null; displayName: string | null }
interface AuthenticatorSetup { sharedKey: string; otpauthUri: string }
interface RecoveryCodes { codes: string[]; generatedAt: string }
interface AccountSecurity {
  username: string; email: string; emailConfirmed: boolean; authenticatorEnrolled: boolean; recoveryCodesLeft: number;
  passwordChangedAt: string | null; lastSignInAt: string | null;
}

const MIN_PASSWORD = 12;

/** The page frame of every sign-in and account page: the public navbar, one card, the footer. */
function AuthPage({ title, intro, children }: { title: string; intro?: ReactNode; children: ReactNode }) {
  useEffect(() => { document.title = `${title} · TrustedInventory`; }, [title]);
  return (
    <>
      <PublicHeader />
      <main className="auth">
        <section className="auth-card" aria-labelledby="auth-title">
          <h1 id="auth-title">{title}</h1>
          {intro && <p className="muted">{intro}</p>}
          {children}
        </section>
      </main>
      <PublicFooter />
    </>
  );
}

/** A refusal from an account step, with its field messages and trace id. */
function Problem({ error }: { error: AccountError | null }) {
  if (!error) return null;
  const p = error.problem;
  return (
    <div role="alert" className={`alert ${p ? "problem" : "offline"}`} data-testid="failure">
      <p>{error.message}</p>
      {p?.errors && p.errors.length > 1 && <ul>{p.errors.map((e) => <li key={e.field + e.message}>{e.message}</li>)}</ul>}
      {p?.traceId && <p className="muted">Trace id: <code>{p.traceId}</code></p>}
    </div>
  );
}

/** The message the server gave for one field, if any. */
const fieldError = (error: AccountError | null, field: string) => error?.problem?.errors?.find((e) => e.field === field)?.message;

/** Runs one account step at a time: keeps its error, and ignores a second submit while the first is on its way. */
function useStep(): [boolean, AccountError | null, <T>(work: () => Promise<T>) => Promise<T | undefined>, () => void] {
  const [sending, setSending] = useState(false);
  const [error, setError] = useState<AccountError | null>(null);
  const busy = useRef(false);
  const run = useCallback(async <T,>(work: () => Promise<T>): Promise<T | undefined> => {
    if (busy.current) return undefined;
    busy.current = true;
    setSending(true);
    setError(null);
    try {
      return await work();
    } catch (e) {
      setError(e instanceof AccountError ? e : new AccountError({ status: 0, code: "UNKNOWN", detail: e instanceof Error ? e.message : "Something went wrong." }));
      return undefined;
    } finally {
      busy.current = false;
      setSending(false);
    }
  }, []);
  return [sending, error, run, useCallback(() => setError(null), [])];
}

/** The ids an input is described by: its hint and, when there is one, its error. */
const describedBy = (...ids: (string | undefined | false)[]) => ids.filter(Boolean).join(" ") || undefined;

function PasswordInput({ label, value, onChange, autoComplete, error, describedBy: hint }: {
  label: string; value: string; onChange: (v: string) => void; autoComplete: string; error?: string; describedBy?: string;
}) {
  const id = useId();
  const [shown, setShown] = useState(false);
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <span className="password-field">
        <input id={id} type={shown ? "text" : "password"} value={value} onChange={(e) => onChange(e.target.value)} autoComplete={autoComplete} required
          aria-invalid={error ? true : undefined} aria-describedby={describedBy(hint, error && `${id}-error`)} />
        <button type="button" className="secondary small" aria-controls={id}
          onClick={() => setShown(!shown)}>{shown ? "Hide" : "Show"}</button>
      </span>
      {error && <span id={`${id}-error`} className="field-error">{error}</span>}
    </div>
  );
}

function TextInput({ label, value, onChange, error, describedBy: hint, ...input }: {
  label: string; value: string; onChange: (v: string) => void; error?: string; type?: string; autoComplete?: string;
  inputMode?: "numeric" | "text" | "email"; maxLength?: number; autoFocus?: boolean; readOnly?: boolean; describedBy?: string;
}) {
  const id = useId();
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <input id={id} {...input} value={value} onChange={(e) => onChange(e.target.value)} required aria-invalid={error ? true : undefined}
        aria-describedby={describedBy(hint, error && `${id}-error`)} spellCheck={false} autoCapitalize="none" />
      {error && <span id={`${id}-error`} className="field-error">{error}</span>}
    </div>
  );
}

// ---------------------------------------------------------------- Sign in (IDN-001, IDN-003)

/**
 * /login: where the issuer sends the browser when it needs the password and a code (DEC-114). `return` is the issuer's authorization
 * request to resume; it is followed only when it points at the issuer's own authorization endpoint. A sign-in left half-way (code or
 * authenticator set-up) resumes after a reload.
 */
export function Login() {
  const params = new URLSearchParams(location.search);
  const back = authorizeReturn(params.get("return"));
  const hint = back ? new URL(back).searchParams.get("login_hint") ?? "" : "";
  const [step, setStep] = useState<Step | "Codes" | null>(null);
  const [login, setLogin] = useState(hint);
  const [codes, setCodes] = useState<RecoveryCodes | null>(null);

  useEffect(() => {
    let live = true;
    // Resume a sign-in in progress in this browser; a finished one still asks again, since the issuer sent the browser here for a fresh one.
    account<AccountSession>("/session").then(
      (s) => { if (live) setStep(s.step === "SecondFactor" || s.step === "EnrolAuthenticator" ? s.step : "SignIn"); },
      () => { if (live) setStep("SignIn"); },
    );
    return () => { live = false; };
  }, []);

  // Both factors given: back to the issuer, which now issues the code; without a way back, start an ordinary sign-in to the home page.
  const finish = useCallback(() => {
    if (back) {
      beginBusy("signin");
      location.assign(back);
    } else void signIn("/");
  }, [back]);

  const next = (state: SignInState) => {
    if (state.step === "Complete") finish();
    else setStep(state.step);
  };

  const title = step === "SecondFactor" ? "Enter your code" : step === "EnrolAuthenticator" ? "Set up your authenticator"
    : step === "Codes" ? "Save your recovery codes" : step === "VerifyEmail" ? "Confirm your email first" : "Sign in";
  return (
    <AuthPage title={title}>
      {step === null ? <p role="status" className="muted">Checking this browser&apos;s sign-in…</p>
        : step === "SignIn" ? <PasswordStep login={login} setLogin={setLogin} reauth={!!hint} onNext={next} />
        : step === "VerifyEmail" ? <VerifyFirst login={login} onBack={() => setStep("SignIn")} />
        : step === "SecondFactor" ? <SecondFactorStep onNext={next} onRestart={() => setStep("SignIn")} />
        : step === "EnrolAuthenticator" ? <EnrolStep onEnrolled={(c) => { setCodes(c); setStep("Codes"); }} onRestart={() => setStep("SignIn")} />
        : step === "Codes" && codes ? <RecoveryCodesView codes={codes} onDone={finish} doneLabel="Continue" />
        : <p role="status" className="muted">Signing you in…</p>}
    </AuthPage>
  );
}

function PasswordStep({ login, setLogin, reauth, onNext }: { login: string; setLogin: (v: string) => void; reauth: boolean; onNext: (s: SignInState) => void }) {
  const [password, setPassword] = useState("");
  const [sending, error, run] = useStep();
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const state = await run(() => account<SignInState>("/sign-in", { login: login.trim(), password }, "signin"));
    if (state) onNext(state);
    else setPassword("");
  };
  return (
    <form aria-label="Sign in" onSubmit={(e) => void submit(e)}>
      {reauth && <p className="notice">Confirm it is you: enter your password and a new code to sign this action.</p>}
      <TextInput label="Username or email" value={login} onChange={setLogin} autoComplete="username" autoFocus={!login} />
      <PasswordInput label="Password" value={password} onChange={setPassword} autoComplete="current-password" />
      <Problem error={error} />
      <button type="submit" className="wide" disabled={sending || !login.trim() || !password}>Continue</button>
      <p className="auth-links">
        <a href="/forgot-password">Forgot your password?</a>
        {!reauth && <a href="/register">Create an account</a>}
      </p>
    </form>
  );
}

/** The password was right but the email is not confirmed yet: send the link again. */
function VerifyFirst({ login, onBack }: { login: string; onBack: () => void }) {
  return (
    <>
      <p>Your account is waiting for its email address to be confirmed. Open the link we emailed you when you created the account, then sign in.</p>
      <ResendConfirmation initialEmail={login.includes("@") ? login : ""} />
      <p className="auth-links"><button type="button" className="link" onClick={onBack}>Back to sign in</button></p>
    </>
  );
}

function ResendConfirmation({ initialEmail }: { initialEmail: string }) {
  const [email, setEmail] = useState(initialEmail);
  const [sent, setSent] = useState(false);
  const [sending, error, run] = useStep();
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (await run(async () => { await account<unknown>("/email-confirmations/resend", { email: email.trim() }); return true; })) setSent(true);
  };
  return (
    <form aria-label="Send the confirmation email again" onSubmit={(e) => void submit(e)} className="subtle-form">
      <TextInput label="Email address" type="email" inputMode="email" autoComplete="email" value={email} onChange={(v) => { setEmail(v); setSent(false); }} />
      <Problem error={error} />
      {sent && !error && <p role="status" className="ok">If that address has an account waiting for confirmation, a new link is on its way. Check your spam folder too.</p>}
      <button type="submit" className="secondary" disabled={sending || !email.trim()}>Send the link again</button>
    </form>
  );
}

function SecondFactorStep({ onNext, onRestart }: { onNext: (s: SignInState) => void; onRestart: () => void }) {
  const [recovery, setRecovery] = useState(false);
  const [value, setValue] = useState("");
  const [sending, error, run, clear] = useStep();
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const body = recovery ? { recoveryCode: value.trim().toUpperCase() } : { code: value.trim() };
    const state = await run(() => account<SignInState>("/sign-in/second-factor", body, "signin"));
    if (state) onNext(state);
    else setValue("");
  };
  // The sign-in ended (expired, or locked after too many wrong codes): only a new sign-in helps.
  const expired = error?.problem?.code === "UNAUTHENTICATED" || error?.problem?.code === "ACCOUNT_LOCKED";
  const ready = recovery ? /^[A-Za-z0-9]{5}-?[A-Za-z0-9]{5}$/.test(value.trim()) : /^\d{6}$/.test(value.trim());
  return (
    <form aria-label="Second factor" onSubmit={(e) => void submit(e)}>
      {recovery
        ? <p>Enter one of the recovery codes you saved when you set up your authenticator. Each code works once.</p>
        : <p>Open your authenticator app and enter the six-digit code it shows for TrustedInventory.</p>}
      {recovery
        ? <TextInput label="Recovery code" value={value} onChange={setValue} autoComplete="off" maxLength={11} autoFocus />
        : <TextInput label="Six-digit code" value={value} onChange={(v) => setValue(v.replace(/\D/g, ""))} autoComplete="one-time-code" inputMode="numeric" maxLength={6} autoFocus />}
      <Problem error={error} />
      {error?.problem?.code === "INVALID_CREDENTIALS" && !recovery &&
        <p className="muted">Each code works once. If you have just used this one, wait for the next code in your app.</p>}
      {expired
        ? <button type="button" className="wide" onClick={onRestart}>Sign in again</button>
        : <button type="submit" className="wide" disabled={sending || !ready}>Sign in</button>}
      <p className="auth-links">
        <button type="button" className="link" onClick={() => { setRecovery(!recovery); setValue(""); clear(); }}>
          {recovery ? "Use a code from my authenticator app" : "I can't use my authenticator app"}</button>
        <StartAgain onRestart={onRestart} />
      </p>
      {recovery && <p className="muted">Lost your phone and your recovery codes? Ask your TrustedInventory administrator to reset your authenticator.</p>}
    </form>
  );
}

/** Ends a sign-in left half-way in this browser (a shared device), so someone else can start their own. */
function StartAgain({ onRestart }: { onRestart: () => void }) {
  const restart = () => { void account<unknown>("/sign-out", {}).catch(() => undefined).finally(onRestart); };
  return <button type="button" className="link" onClick={restart}>Not you? Start again</button>;
}

// ---------------------------------------------------------------- Authenticator set-up and recovery codes (IDN-003)

/** A QR code drawn as one SVG path from the qrcode-generator library; no image request, so the CSP stays strict. */
function QrCode({ text, label }: { text: string; label: string }) {
  const qr = qrcode(0, "M");
  qr.addData(text);
  qr.make();
  const n = qr.getModuleCount();
  const quiet = 4;
  let d = "";
  for (let r = 0; r < n; r++) for (let c = 0; c < n; c++) if (qr.isDark(r, c)) d += `M${c + quiet} ${r + quiet}h1v1h-1z`;
  return (
    <svg className="qr" viewBox={`0 0 ${n + quiet * 2} ${n + quiet * 2}`} role="img" aria-label={label} shapeRendering="crispEdges">
      <rect width={n + quiet * 2} height={n + quiet * 2} fill="#fff" />
      <path d={d} fill="#000" />
    </svg>
  );
}

function EnrolStep({ onEnrolled, onRestart }: { onEnrolled: (codes: RecoveryCodes) => void; onRestart: () => void }) {
  const [setup, setSetup] = useState<AuthenticatorSetup | null>(null);
  const [loadError, setLoadError] = useState<AccountError | null>(null);
  const [code, setCode] = useState("");
  const [sending, error, run] = useStep();
  useEffect(() => {
    let live = true;
    account<AuthenticatorSetup>("/authenticator-setup").then(
      (s) => live && setSetup(s),
      (e: unknown) => live && setLoadError(e instanceof AccountError ? e : new AccountError(null)),
    );
    return () => { live = false; };
  }, []);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const codes = await run(() => account<RecoveryCodes>("/authenticator", { code: code.trim() }, "signin"));
    if (codes) onEnrolled(codes);
    else setCode("");
  };
  if (loadError)
    return <><Problem error={loadError} /><button type="button" className="wide" onClick={onRestart}>Sign in again</button></>;
  if (!setup) return <p role="status" className="muted">Preparing your authenticator key…</p>;
  return (
    <form aria-label="Set up your authenticator" onSubmit={(e) => void submit(e)}>
      <p>Every sign-in needs a one-time code as well as your password. Use an authenticator app on your phone, such as Google Authenticator,
        Microsoft Authenticator or 1Password.</p>
      <ol className="enrol-steps">
        <li>In the app, add an account and scan this code.
          <QrCode text={setup.otpauthUri} label="QR code for your authenticator app" />
          <details>
            <summary>Can&apos;t scan it? Enter the key instead</summary>
            <p>Key (time-based, six digits): <code className="shared-key" data-testid="shared-key">{setup.sharedKey}</code></p>
          </details>
        </li>
        <li>Enter the six-digit code the app now shows for TrustedInventory.
          <TextInput label="Six-digit code" value={code} onChange={(v) => setCode(v.replace(/\D/g, ""))} autoComplete="one-time-code" inputMode="numeric" maxLength={6} />
        </li>
      </ol>
      <Problem error={error} />
      {error?.problem?.code === "INVALID_CREDENTIALS" && <p className="muted">Check that the app shows TrustedInventory and that your phone sets its time automatically.</p>}
      {error?.problem?.code === "ACCOUNT_LOCKED" || error?.problem?.code === "UNAUTHENTICATED"
        ? <button type="button" className="wide" onClick={onRestart}>Sign in again</button>
        : <button type="submit" className="wide" disabled={sending || !/^\d{6}$/.test(code)}>Turn on two-step sign-in</button>}
      <p className="auth-links"><StartAgain onRestart={onRestart} /></p>
    </form>
  );
}

/** Ten single-use recovery codes, shown once (IDN-003); the person confirms they kept them before going on. */
function RecoveryCodesView({ codes, onDone, doneLabel }: { codes: RecoveryCodes; onDone: () => void; doneLabel: string }) {
  const [kept, setKept] = useState(false);
  const [copied, setCopied] = useState(false);
  const text = `TrustedInventory recovery codes (${new Date(codes.generatedAt).toLocaleString()}). Each code works once.\n\n${codes.codes.join("\n")}\n`;
  const copy = () => { void navigator.clipboard?.writeText(text).then(() => setCopied(true), () => setCopied(false)); };
  const download = () => {
    const url = URL.createObjectURL(new Blob([text], { type: "text/plain" }));
    const a = document.createElement("a");
    a.href = url;
    a.download = "trustedinventory-recovery-codes.txt";
    a.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 1000);
  };
  return (
    <div>
      <p>If you lose your phone, each of these codes lets you sign in once instead of an authenticator code. Keep them somewhere safe, such
        as a password manager. <strong>They are shown only now.</strong></p>
      <ol className="recovery-codes" data-testid="recovery-codes">{codes.codes.map((c) => <li key={c}><code>{c}</code></li>)}</ol>
      <p className="actions">
        <button type="button" className="secondary" onClick={copy}>Copy codes</button>
        <button type="button" className="secondary" onClick={download}>Download as a text file</button>
      </p>
      {copied && <p role="status" className="ok">Copied.</p>}
      <label className="inline"><input type="checkbox" checked={kept} onChange={(e) => setKept(e.target.checked)} /> I have saved my recovery codes</label>
      <button type="button" className="wide" disabled={!kept} onClick={onDone}>{doneLabel}</button>
    </div>
  );
}

// ---------------------------------------------------------------- Create an account and confirm the email (IDN-002)

/** /register: the account form. `return` is a same-site path the confirmation link brings the person back to (for example /signup). */
export function Register() {
  const returnTo = safePath(new URLSearchParams(location.search).get("return"), "");
  const [displayName, setDisplayName] = useState("");
  const [username, setUsername] = useState("");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [sentTo, setSentTo] = useState<string | null>(null);
  const [sending, error, run] = useStep();
  const mismatch = confirm.length > 0 && confirm !== password;
  const short = password.length > 0 && password.length < MIN_PASSWORD;
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (mismatch || short) return;
    const state = await run(() => account<SignInState>("/registrations",
      { username: username.trim().toLowerCase(), email: email.trim(), displayName: displayName.trim(), password, ...(returnTo ? { returnTo } : {}) }));
    if (state) setSentTo(email.trim());
  };
  if (sentTo)
    return (
      <AuthPage title="Check your inbox">
        <p data-testid="registered">We sent a confirmation link to <strong>{sentTo}</strong>. Open it to confirm your address; it works once, for
          24 hours. Then sign in and set up an authenticator app.</p>
        <p className="muted">Nothing there after a few minutes? Check your spam or junk folder, or send the link again.</p>
        <ResendConfirmation initialEmail={sentTo} />
        <p className="auth-links"><button type="button" className="link" onClick={() => setSentTo(null)}>Use a different email address</button></p>
      </AuthPage>
    );
  const taken = error?.problem?.code === "USERNAME_TAKEN" ? error.message : undefined;
  return (
    <AuthPage title="Create your account" intro="One account works for every workspace you are invited to.">
      <form aria-label="Create your account" onSubmit={(e) => void submit(e)}>
        <TextInput label="Your name" value={displayName} onChange={setDisplayName} autoComplete="name" error={fieldError(error, "displayName")} />
        <TextInput label="Username" value={username} onChange={(v) => setUsername(v.toLowerCase())} autoComplete="username" maxLength={64}
          error={taken ?? fieldError(error, "username")} describedBy="username-help" />
        <p id="username-help" className="hint">3 to 64 lowercase letters, digits, dots, underscores or hyphens.</p>
        <TextInput label="Email address" type="email" inputMode="email" value={email} onChange={setEmail} autoComplete="email" error={fieldError(error, "email")} />
        <PasswordInput label="Password" value={password} onChange={setPassword} autoComplete="new-password" describedBy="password-help"
          error={short ? `Use at least ${MIN_PASSWORD} characters.` : fieldError(error, "password")} />
        <p id="password-help" className="hint">At least {MIN_PASSWORD} characters, and not your username or email address. A short sentence is easy to remember.</p>
        <PasswordInput label="Repeat the password" value={confirm} onChange={setConfirm} autoComplete="new-password" error={mismatch ? "The passwords do not match." : undefined} />
        {error && !taken && !error.problem?.errors?.length && <Problem error={error} />}
        <button type="submit" className="wide" disabled={sending || !displayName.trim() || !username.trim() || !email.trim() || !password || mismatch || short || !confirm}>
          Create account</button>
        <p className="auth-links"><button type="button" className="link" onClick={() => void signIn(returnTo || "/")}>I already have an account</button></p>
      </form>
    </AuthPage>
  );
}

/**
 * /verify-email: the link from the confirmation email. Confirming is a button press rather than automatic, so a mail scanner that opens
 * links cannot use up the single-use link before the person does.
 */
export function VerifyEmail() {
  const params = new URLSearchParams(location.search);
  const userId = params.get("user") ?? "";
  const token = params.get("token") ?? "";
  const returnTo = safePath(params.get("return"), "/");
  const [done, setDone] = useState(false);
  const [sending, error, run] = useStep();
  const confirm = async () => {
    if (await run(() => account<SignInState>("/email-confirmations", { userId, token }))) setDone(true);
  };
  if (done)
    return (
      <AuthPage title="Email address confirmed">
        <p className="ok" data-testid="email-confirmed">Thank you, your email address is confirmed.</p>
        <p>Next, sign in with your username and password. The first time, you set up an authenticator app for one-time codes.</p>
        <button type="button" className="wide" onClick={() => void signIn(returnTo)}>Sign in</button>
      </AuthPage>
    );
  const invalid = error?.problem?.code === "LINK_INVALID";
  return (
    <AuthPage title="Confirm your email address">
      {!userId || !token ? <p role="alert" className="alert problem">This link is incomplete. Copy the whole address from the email, or send a new link.</p>
        : <><p>Confirm this email address for your TrustedInventory account.</p>
          <button type="button" className="wide" disabled={sending || done} onClick={() => void confirm()}>Confirm email address</button></>}
      <Problem error={error} />
      {(invalid || !userId || !token) && <ResendConfirmation initialEmail="" />}
      {error?.message.includes("already confirmed") && <button type="button" className="wide" onClick={() => void signIn(returnTo)}>Sign in</button>}
    </AuthPage>
  );
}

// ---------------------------------------------------------------- Forgotten password (IDN-005)

export function ForgotPassword() {
  const [email, setEmail] = useState("");
  const [sent, setSent] = useState<string | null>(null);
  const [sending, error, run] = useStep();
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (await run(async () => { await account<unknown>("/password-reset-requests", { email: email.trim() }); return true; })) setSent(email.trim());
  };
  if (sent)
    return (
      <AuthPage title="Check your inbox">
        <p data-testid="reset-requested">If <strong>{sent}</strong> belongs to a confirmed TrustedInventory account, we have sent it a link to choose a
          new password. The link works once, for one hour.</p>
        <p className="muted">You will still need your authenticator app (or a recovery code) to sign in afterwards.</p>
        <p className="auth-links"><a href="/login">Back to sign in</a></p>
      </AuthPage>
    );
  return (
    <AuthPage title="Reset your password" intro="Enter the email address of your account and we will send you a link to choose a new password.">
      <form aria-label="Reset your password" onSubmit={(e) => void submit(e)}>
        <TextInput label="Email address" type="email" inputMode="email" autoComplete="email" value={email} onChange={setEmail} autoFocus />
        <Problem error={error} />
        <button type="submit" className="wide" disabled={sending || !email.trim()}>Send the link</button>
        <p className="auth-links"><button type="button" className="link" onClick={() => void signIn("/")}>Back to sign in</button></p>
      </form>
    </AuthPage>
  );
}

/** /reset-password: the link from the reset email. Every sign-in of the account ends; the authenticator is still needed afterwards. */
export function ResetPassword() {
  const params = new URLSearchParams(location.search);
  const userId = params.get("user") ?? "";
  const token = params.get("token") ?? "";
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [done, setDone] = useState(false);
  const [sending, error, run] = useStep();
  const mismatch = confirm.length > 0 && confirm !== password;
  const short = password.length > 0 && password.length < MIN_PASSWORD;
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (mismatch || short) return;
    if (await run(() => account<SignInState>("/password-resets", { userId, token, newPassword: password }))) setDone(true);
  };
  if (done)
    return (
      <AuthPage title="Password changed">
        <p className="ok" data-testid="password-reset">Your password is changed and every earlier sign-in has ended.</p>
        <p>Sign in with the new password and a code from your authenticator app.</p>
        <button type="button" className="wide" onClick={() => void signIn("/")}>Sign in</button>
      </AuthPage>
    );
  const invalid = error?.problem?.code === "LINK_INVALID";
  return (
    <AuthPage title="Choose a new password">
      {!userId || !token ? <p role="alert" className="alert problem">This link is incomplete. Copy the whole address from the email, or ask for a new link.</p> : (
        <form aria-label="Choose a new password" onSubmit={(e) => void submit(e)}>
          <PasswordInput label="New password" value={password} onChange={setPassword} autoComplete="new-password" describedBy="new-password-help"
            error={short ? `Use at least ${MIN_PASSWORD} characters.` : fieldError(error, "newPassword")} />
          <p id="new-password-help" className="hint">At least {MIN_PASSWORD} characters, and not your username or email address.</p>
          <PasswordInput label="Repeat the new password" value={confirm} onChange={setConfirm} autoComplete="new-password" error={mismatch ? "The passwords do not match." : undefined} />
          {error && !fieldError(error, "newPassword") && <Problem error={error} />}
          <button type="submit" className="wide" disabled={sending || !password || !confirm || mismatch || short}>Change password</button>
        </form>
      )}
      {(invalid || !userId || !token) && <p className="auth-links"><a href="/forgot-password">Send a new link</a></p>}
    </AuthPage>
  );
}

// ---------------------------------------------------------------- The signed-in account (IDN-003, IDN-004)

/** Workspace screen "My account": the security summary, a password change and new recovery codes (re-authenticated, DEC-009). */
export function MyAccount() {
  const [security, reload] = useLoad(() => request<AccountSecurity>("/account/security", { tenant: false }), []);
  return (
    <Screen id="my-account" title="My account">
      <Loaded load={security} what="your account" onRetry={reload}>
        {(s) => (
          <>
            <section className="panel" aria-labelledby="account-facts">
              <h3 id="account-facts">Sign-in and security</h3>
              <dl className="facts">
                <dt>Username</dt><dd>{s.username}</dd>
                <dt>Email</dt><dd>{s.email} {s.emailConfirmed ? <span className="badge">Confirmed</span> : <span className="badge">Not confirmed</span>}</dd>
                <dt>Authenticator app</dt><dd>{s.authenticatorEnrolled ? "On" : "Not set up"}</dd>
                <dt>Recovery codes left</dt><dd data-testid="codes-left">{s.recoveryCodesLeft} of 10</dd>
                <dt>Password changed</dt><dd>{s.passwordChangedAt ? when(s.passwordChangedAt) : "Not since the account was created"}</dd>
                <dt>Last sign-in</dt><dd>{when(s.lastSignInAt)}</dd>
              </dl>
            </section>
            <NewRecoveryCodes left={s.recoveryCodesLeft} onDone={reload} />
            <ChangePassword />
          </>
        )}
      </Loaded>
    </Screen>
  );
}

function NewRecoveryCodes({ left, onDone }: { left: number; onDone: () => void }) {
  const [codes, setCodes] = useState<RecoveryCodes | null>(null);
  const [failure, setFailure] = useState<Failure | null>(null);
  const [sending, setSending] = useState(false);
  const make = async () => {
    setSending(true);
    setFailure(null);
    try {
      setCodes(await withReauth((reauthToken) => request<RecoveryCodes>("/account/recovery-codes", { tenant: false, body: { reauthToken } })));
    } catch (e) {
      setFailure(e instanceof ApiError ? e.failure : { kind: "problem", problem: { status: 0, code: "REAUTH_CANCELLED", detail: e instanceof Error ? e.message : String(e) } });
    } finally {
      setSending(false);
    }
  };
  return (
    <section className="panel" aria-labelledby="recovery">
      <h3 id="recovery">Recovery codes</h3>
      {codes ? <RecoveryCodesView codes={codes} doneLabel="Done" onDone={() => { setCodes(null); onDone(); }} /> : (
        <>
          <p>{left <= 3 ? <strong>You have {left} recovery codes left. </strong> : null}Making new codes cancels every earlier code. You confirm it is you
            with your password and a code first.</p>
          <button type="button" className="secondary" disabled={sending} onClick={() => void make()}>Make new recovery codes</button>
          {failure && <FailureView failure={failure} />}
        </>
      )}
    </section>
  );
}

function ChangePassword() {
  const [current, setCurrent] = useState("");
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [failure, setFailure] = useState<Failure | null>(null);
  const [done, setDone] = useState(false);
  const [sending, setSending] = useState(false);
  const mismatch = confirm.length > 0 && confirm !== password;
  const short = password.length > 0 && password.length < MIN_PASSWORD;
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (mismatch || short) return;
    setSending(true);
    setFailure(null);
    try {
      await request<void>("/account/password", { tenant: false, body: { currentPassword: current, newPassword: password } });
      setDone(true);
      setCurrent(""); setPassword(""); setConfirm("");
    } catch (err) {
      setFailure(err instanceof ApiError ? err.failure : { kind: "offline" });
    } finally {
      setSending(false);
    }
  };
  const newError = failure?.kind === "problem" ? failure.problem.errors?.find((x) => x.field === "newPassword")?.message : undefined;
  return (
    <section className="panel" aria-labelledby="change-password">
      <h3 id="change-password">Change password</h3>
      {done ? (
        <>
          <p role="status" className="ok" data-testid="password-changed">Your password is changed. Every sign-in of your account has ended, so you will
            sign in with the new password next time.</p>
          <button type="button" className="secondary" onClick={signOut}>Sign out now</button>
        </>
      ) : (
        <form aria-label="Change password" onSubmit={(e) => void submit(e)} className="narrow-form">
          <PasswordInput label="Current password" value={current} onChange={setCurrent} autoComplete="current-password" />
          <PasswordInput label="New password" value={password} onChange={setPassword} autoComplete="new-password"
            error={short ? `Use at least ${MIN_PASSWORD} characters.` : newError} />
          <PasswordInput label="Repeat the new password" value={confirm} onChange={setConfirm} autoComplete="new-password" error={mismatch ? "The passwords do not match." : undefined} />
          {failure && !newError && <FailureView failure={failure} />}
          <button type="submit" disabled={sending || !current || !password || !confirm || mismatch || short}>Change password</button>
        </form>
      )}
    </section>
  );
}

/**
 * /account: "My account" outside any workspace, so someone who has no workspace yet (or is choosing one) can still manage their
 * password and recovery codes. Inside a workspace the same screen is in the menu.
 */
export function AccountHome() {
  if (!currentSession())
    return (
      <>
      <main className="signin">
        <div className="signin-card">
          <Logo size={56} />
          <h1>My account</h1>
          <p>Sign in to manage your password and recovery codes.</p>
          <button type="button" onClick={() => void signIn("/account")}>Sign in</button>
        </div>
      </main>
      <PublicFooter />
      </>
    );
  return (
    <>
      <header>
        <Brand href="/" />
        <span className="spacer" />
        <a className="button secondary" href="/">Workspaces</a>
        <button type="button" className="secondary" onClick={signOut}>Sign out</button>
      </header>
      <main><MyAccount /></main>
    </>
  );
}
