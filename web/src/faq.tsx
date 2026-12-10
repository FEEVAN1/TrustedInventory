// Frequently asked questions (public, signed in or not; DEC-127): what TrustedInventory does and how it works, by topic, with a search box
// and a link to every question. The About page (DEC-126) shows a few of the same answers. Billing, data and privacy answers repeat the Terms
// of Service and the Privacy Notice (DEC-125); a change to those texts must change the answers here too.
import { useEffect, useMemo, useState, type ReactNode } from "react";
import { PROVIDER } from "./legal-versions";
import { CONTACT_EMAIL, PublicFooter, PublicHeader, SignupLink } from "./public";

export interface Question { id: string; q: string; a: ReactNode; text: string }
interface Topic { id: string; title: string; summary: string; questions: Question[] }

const Email = () => <a href={`mailto:${CONTACT_EMAIL}`}>{CONTACT_EMAIL}</a>;

/** A question; `text` repeats the answer as plain words for the search box. */
const ask = (id: string, q: string, text: string, a?: ReactNode): Question => ({ id, q, text, a: a ?? <p>{text}</p> });

export const TOPICS: Topic[] = [
  { id: "faq-basics", title: "About TrustedInventory", summary: "What the service is and who it is for.", questions: [
    ask("what-is-it", "What is TrustedInventory?",
      "TrustedInventory is an online inventory management service for businesses that hold general or medical stock. It records every receipt, move, pick and dispatch in an append-only ledger, so the quantity on any shelf can always be traced back to the documents that changed it."),
    ask("who-is-it-for", "Who is it for?",
      "Distributors, wholesalers, pharmacies, medical suppliers and growing businesses moving off spreadsheets: anyone who needs to know exactly what is in stock, where it is and how it got there. It is a business service, not for personal or household use."),
    ask("who-provides", "Who provides TrustedInventory?",
      `TrustedInventory is provided by ${PROVIDER}, a company registered in Nigeria (RC 9963230).`),
    ask("append-only", "What does an append-only ledger mean for my business?",
      "Stock figures are never edited in place. Every change is a new entry linked to the document that caused it, such as a receipt, a dispatch or an approved adjustment. A mistake is corrected with a new, approved entry rather than by overwriting history, so you can always explain how a quantity came to be what it is."),
    ask("install", "Do I need to install anything?",
      "No. TrustedInventory runs in a web browser on a desktop, laptop, tablet or handheld computer. Screens adapt to the width of the device, so the same workspace works in the office and on the warehouse floor."),
    ask("offline", "Does it work without an internet connection?",
      "No. Changes are sent to the server as you make them, and the screen tells you when you are offline. If the connection drops while you save, it is safe to try again: the same change is never recorded twice."),
  ] },
  { id: "faq-start", title: "Getting started", summary: "Creating an account and a workspace, and getting your products in.", questions: [
    ask("create-account", "What do I need to create an account?",
      "An email address you can confirm, a password and an authenticator app on your phone for one-time codes. When you set up the authenticator you also get recovery codes: keep them somewhere safe in case you lose your phone."),
    ask("workspace", "What is a workspace?",
      "A workspace holds one business's stock, warehouses, products, team and subscription. The person who creates it is its owner. One account can belong to several workspaces and switch between them, for example if you run more than one business."),
    ask("setup-time", "How long does it take to set up?",
      "Creating the workspace takes about a minute. After that, a setup checklist in the workspace shows the steps left: add warehouses and bins, add products, invite your team and receive your first delivery."),
    ask("import", "How do I get my products in?",
      "From the Catalog screen you can import general products from a CSV file. The import is all or nothing: if any row has a problem, nothing is imported and every problem is named, so you fix the file and import it again. Medical products are added in the Catalog with their storage requirements."),
    ask("sample-data", "Can I try it with sample data first?",
      "Yes. A new workspace can load clearly labelled sample data so you can look around before entering your own. Sample data never holds real stock and is removed when you no longer want it."),
    ask("trial", "Is there a free trial?",
      "Plans may include a free trial of the length shown on the Plans page, currently 14 days. There is one trial per business. When a trial ends without a paid subscription, the workspace becomes read-only: you can still view and export your data."),
  ] },
  { id: "faq-operations", title: "Everyday warehouse work", summary: "Receiving, storing, picking and keeping counts right.", questions: [
    ask("scanner", "Can I use a barcode scanner?",
      "Yes. Scan fields accept scanners that type what they read, like a keyboard, which is the usual setting for USB and Bluetooth scanners and for handheld computers with a built-in scanner."),
    ask("receiving", "How does receiving work?",
      "Create and approve a purchase order, then receive the delivery against it by scanning products, with lot numbers, expiry dates and serial numbers recorded as you go. Received stock is then put away into bins, with suggested bins confirmed by a scan."),
    ask("allocation", "How is stock chosen for an order?",
      "Orders are allocated by first in, first out (FIFO), last in, first out (LIFO) or earliest expiry first. Stock that is on hold, quarantined, recalled, expired or being counted is never allocated. Pickers then pick with scan checks before the dispatch is posted."),
    ask("multi-warehouse", "Can I manage more than one warehouse?",
      "Yes, up to the number of warehouses your plan allows. Each warehouse has its own zones and bins and its own time zone, which is used for expiry dates. Stock moves between warehouses with transfers."),
    ask("lots-serials", "Does it track lots, expiry dates and serial numbers?",
      "Yes. Each product can be tracked by lot and expiry date, by serial number, or both. Lots and serial numbers stay linked to every movement, so you can see where they came from and where they went."),
    ask("counts", "How do stock counts work?",
      "Counts are blind: the person counting does not see the expected quantity. Bins being counted are locked from other movements, and differences go for approval before stock figures change."),
    ask("approvals", "Why does a second person have to approve some changes?",
      "Adjustments, transfers and some returns change what your records say you own, so one person asks and a different person approves. The approver confirms their password and authenticator code again before signing. This keeps stock figures trustworthy and is what auditors and inspectors look for."),
    ask("mistakes", "What if someone makes a mistake?",
      "Nothing is quietly edited. A wrong quantity is corrected with an adjustment that gives a reason and is approved by a second person, and both the mistake and the correction stay in the history."),
  ] },
  { id: "faq-medical", title: "Medical and temperature-controlled goods", summary: "Quality release, recalls and cold storage, on plans that include them.", questions: [
    ask("medical-suitable", "Is it suitable for medical goods?",
      "Plans that include medical goods add quarantine on arrival, quality release by a QA officer, recalls, lot traceability and temperature monitoring. Your organisation remains responsible for validating these controls for regulated use; TrustedInventory does not replace your own regulatory duties."),
    ask("quarantine", "What happens to medical stock when it arrives?",
      "It is held in quarantine and cannot be picked until a QA officer releases it. The QA officer can also hold stock or record a disposition, such as return to supplier or disposal."),
    ask("recalls", "How do recalls work?",
      "Raising a recall blocks the affected lots everywhere at once, so they cannot be picked or shipped. The recall shows where the stock is and which customers received it, tracks outreach to each customer, and is closed by QA."),
    ask("traceability", "Can I trace a lot to the customers who received it?",
      "Yes. The traceability report follows a lot from the supplier delivery through every movement to each customer that received it, and can be exported for an inspector or a supplier."),
    ask("temperature", "How does temperature monitoring work?",
      "Temperature devices send readings to your workspace using their own credentials, issued from the Temperature screen. A reading outside a zone's range opens an excursion that holds the affected stock until it is reviewed, and a device that stops reporting is flagged so its stock is not shipped on stale readings."),
  ] },
  { id: "faq-team", title: "Your team and security", summary: "Who can do what, and how accounts are protected.", questions: [
    ask("invite", "How do I add my team?",
      "From the Team screen, invite people by email and choose their roles. Each person creates their own account; accounts must never be shared. You can remove access at any time with a recorded reason."),
    ask("roles", "What roles are there?",
      "Roles include workspace administrator, warehouse manager, receiver, picker, dispatcher, QA officer, inventory approver, auditor and billing administrator. A role can apply to every warehouse or to one, and people see only the screens their roles allow."),
    ask("two-factor", "Why do I need an authenticator app?",
      "Every account signs in with a password and a one-time code from an authenticator app, so a stolen password alone cannot open your workspace. Approvals ask for the code again. After five wrong attempts an account is locked for a short time."),
    ask("lost-phone", "What if I lose my phone or forget my password?",
      "Use one of your recovery codes to sign in, then set up the authenticator again from My account. A forgotten password is reset from the sign-in page with a link sent to your email. If you have neither, contact us and we can reset your authenticator after checking who you are."),
    ask("audit", "Can I see who did what?",
      "Yes. The Audit screen records every action, who took it and when, in a tamper-evident history you can verify and export."),
  ] },
  { id: "faq-billing", title: "Plans and billing", summary: "Choosing a plan, paying and cancelling.", questions: [
    ask("which-plan", "Which plan should I choose?",
      "Compare the team seats, warehouses, products and features on the Plans page. If you are unsure, start small: you can change plan from Billing inside your workspace as you grow. You can also write to us for advice.",
      <p>Compare the team seats, warehouses, products and features on the <a href="/plans">Plans page</a>. If you are unsure, start small: you can change
        plan from Billing inside your workspace as you grow. You can also write to us at <Email /> for advice.</p>),
    ask("billing", "How does billing work?",
      "You choose monthly or yearly billing and pay in naira through Paystack's secure checkout. You always see and confirm the recurring amount before paying, and the subscription renews automatically until you cancel. Invoices are available in Billing."),
    ask("card-details", "Do you store my card details?",
      "No. Payments are taken on Paystack's checkout page; we never see or store your full card number."),
    ask("payment-fails", "What if a payment fails?",
      "Your workspace keeps working for a 7-day grace period while you update your payment method. After that it becomes read-only until the amount is paid: you can still view and export your data."),
    ask("limits", "What happens when I reach a plan limit?",
      "You can keep using everything you already have, but you cannot add more of what is at its limit, such as another team member or warehouse, until you change plan or free one up. The screen tells you which limit was reached."),
    ask("price-change", "Can prices change?",
      "We tell workspace owners by email at least 30 days before a new price applies, and you can cancel before then."),
    ask("cancel", "Can I change plan or cancel?",
      "Yes. The workspace owner changes plan or cancels from Billing inside the workspace. Cancelling stops the next renewal and the workspace stays available until the end of the paid period; it is not deleted. Payments for periods that have started are not refunded, except for charges made in error."),
  ] },
  { id: "faq-data", title: "Your data and privacy", summary: "Who owns the data, where it is kept and how to get it out.", questions: [
    ask("ownership", "Who owns the data in my workspace?",
      "You do. We process it only to provide the service, as described in the Terms of Service and the Privacy Notice.",
      <p>You do. We process it only to provide the service, as described in the <a href="/terms">Terms of Service</a> and the{" "}
        <a href="/privacy">Privacy Notice</a>.</p>),
    ask("separation", "Who can see my data?",
      "Each workspace is kept apart from every other one. People see only the workspaces they are members of, and only the screens their roles allow. Our platform staff manage plans and subscriptions without access to your stock records."),
    ask("export", "Can I get my data out?",
      "Yes, at any time. The Exports screen downloads movements, stock snapshots and the audit trail as files, and the traceability report can be exported from the Traceability screen."),
    ask("where-stored", "Where is my data stored?",
      "The service is hosted with Railway in the United States, with backups kept for 35 days. Email is sent through Resend, also in the United States, and payments are handled by Paystack in Nigeria. The Privacy Notice explains how these transfers are protected.",
      <p>The service is hosted with Railway in the United States, with backups kept for 35 days. Email is sent through Resend, also in the United
        States, and payments are handled by Paystack in Nigeria. The <a href="/privacy">Privacy Notice</a> explains how these transfers are protected.</p>),
    ask("close", "What happens if I close my workspace?",
      "When the owner closes a workspace, the subscription ends at the end of the paid period and your data stays available for export for 90 days after that. It is then deleted, unless the law or an open safety matter, such as a recall, requires us to keep it longer."),
  ] },
  { id: "faq-support", title: "Help and support", summary: "Getting an answer when you need one.", questions: [
    ask("contact", "How do I get help?",
      `Write to us at ${CONTACT_EMAIL} with your workspace name, what you were doing and what you saw. If a screen showed a trace id, include it: it lets us find the problem quickly. We reply by email.`,
      <p>Write to us at <Email /> with your workspace name, what you were doing and what you saw. If a screen showed a trace id, include it: it lets
        us find the problem quickly. We reply by email. The <a href="/contact">Contact page</a> lists what helps for each kind of question.</p>),
    ask("never-ask", "Will you ever ask for my password?",
      "Never. We will not ask for your password, authenticator codes, recovery codes or card number, by email or any other way. Please do not send them to anyone."),
    ask("connect-systems", "Can TrustedInventory connect to my other systems?",
      "Plans that include Service API access can connect other systems to TrustedInventory. Write to us to discuss what you want to connect.",
      <p>Plans that include Service API access can connect other systems to TrustedInventory. Write to us at <Email /> to discuss what you want to
        connect.</p>),
  ] },
];

const ALL = TOPICS.flatMap((t) => t.questions);
/** Questions by id, for the About page's short selection. */
export const question = (id: string): Question => {
  const found = ALL.find((x) => x.id === id);
  if (!found) throw new Error(`No question ${id}`);
  return found;
};

/** One question that opens in place; its own address (#id) opens it directly. */
export function FaqItem({ item, open }: { item: Question; open?: boolean }) {
  return (
    <details id={item.id} className="panel faq-item" open={open}>
      <summary>{item.q}</summary>
      <div className="faq-answer">{item.a}</div>
    </details>
  );
}

const words = (s: string) => s.toLowerCase().normalize("NFKD").replace(/[̀-ͯ]/g, "");

export function FaqPage() {
  const [query, setQuery] = useState("");
  const [target, setTarget] = useState(() => location.hash.slice(1));
  // A link to one question (/faq#scanner) opens it and scrolls to it.
  useEffect(() => {
    const on = () => setTarget(location.hash.slice(1));
    addEventListener("hashchange", on);
    return () => removeEventListener("hashchange", on);
  }, []);
  useEffect(() => {
    if (target && ALL.some((x) => x.id === target)) document.getElementById(target)?.scrollIntoView({ block: "start" });
  }, [target]);
  const terms = words(query).split(/\s+/).filter(Boolean);
  const shown = useMemo(() => TOPICS.map((t) => ({
    ...t, questions: t.questions.filter((x) => terms.every((w) => words(`${x.q} ${x.text}`).includes(w))),
  })).filter((t) => t.questions.length > 0), [terms.join(" ")]); // eslint-disable-line react-hooks/exhaustive-deps
  const count = shown.reduce((n, t) => n + t.questions.length, 0);
  return (
    <>
      <PublicHeader />
      <main className="public">
        <article aria-labelledby="faq" className="faq-page">
          <div className="plans-intro">
            <p className="eyebrow">Help</p>
            <h1 id="faq">Frequently asked questions</h1>
            <p className="lead">What TrustedInventory does, how it works day to day, and how plans, billing and your data are handled.</p>
          </div>
          <div className="faq-search">
            <label htmlFor="faq-query">Search the questions</label>
            <input id="faq-query" type="search" value={query} onChange={(e) => setQuery(e.target.value)} placeholder="For example: scanner, recall, cancel"
              aria-describedby="faq-count" autoComplete="off" />
            <p id="faq-count" role="status" className="muted">
              {terms.length === 0 ? `${ALL.length} questions in ${TOPICS.length} topics.` : count === 0 ? "No question matches. Try another word, or write to us."
                : `${count} ${count === 1 ? "question matches" : "questions match"}.`}
            </p>
          </div>
          {terms.length === 0 && (
            <nav aria-label="Topics" className="faq-topics">
              {TOPICS.map((t) => <a key={t.id} href={`#${t.id}`}><strong>{t.title}</strong><span>{t.summary}</span></a>)}
            </nav>
          )}
          {shown.map((t) => (
            <section key={t.id} aria-labelledby={t.id} className="faq-topic">
              <h2 id={t.id}>{t.title}</h2>
              <div className="faq-list">
                {t.questions.map((x) => <FaqItem key={x.id} item={x} open={terms.length > 0 || x.id === target} />)}
              </div>
            </section>
          ))}
          <div className="panel about-contact faq-more">
            <div>
              <h2>Didn&apos;t find your answer?</h2>
              <p className="muted">Write to {PROVIDER} at <Email />. We reply by email.</p>
            </div>
            <span className="faq-more-actions">
              <a className="button secondary" href="/contact">Contact us</a>
              <SignupLink className="button">Start a workspace</SignupLink>
            </span>
          </div>
        </article>
      </main>
      <PublicFooter />
    </>
  );
}
