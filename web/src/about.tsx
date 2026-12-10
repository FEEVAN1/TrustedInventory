// About and help (public, signed in or not; DEC-126): what TrustedInventory does, area by area in the same groups as the app's menu, the
// published plans side by side and answers to common questions. Plans, limits and prices come from the server's public plan list; nothing
// here states a price or a limit of its own, and the billing answers repeat the Terms of Service (DEC-125).
import { Icon } from "./brand";
import { Empty, FailureView } from "./ui";
import { PROVIDER } from "./legal-versions";
import { FaqItem, question } from "./faq";
import {
  CONTACT_EMAIL, FEATURE_TEXT, LIMIT_ORDER, LIMIT_TEXT, limitValue, money, planSize, PublicFooter, PublicHeader, SignupLink, usePlans, type PublicPlan,
} from "./public";

type IconName = Parameters<typeof Icon>[0]["name"];

/** The app's menu groups, in menu order, with what each screen is for. */
const AREAS: { group: string; icon: IconName; summary: string; screens: [string, string][] }[] = [
  { group: "Operate", icon: "scan", summary: "The daily work of the warehouse floor, from the order you place with a supplier to the goods leaving the door.", screens: [
    ["Dashboard", "Stock totals, quality holds, expiry, warehouses, movement per day and the most active products at a glance."],
    ["Stock", "On-hand, reserved and available quantities by product, lot, serial number and bin, each traced to the documents that changed it."],
    ["Purchase orders", "Draft, approve, short-close or cancel orders to suppliers, so deliveries can be received against them."],
    ["Receive", "Scan deliveries in against a purchase order, with lots, expiry dates and serial numbers checked as you go."],
    ["Putaway", "Suggested bins for received stock, confirmed with a scan of the lot and the bin."],
    ["Orders", "Allocate customer orders by FIFO, LIFO or earliest expiry, pick with scan checks and post the dispatch."],
    ["Transfers", "Move stock between warehouses, with a second person approving the transfer."],
    ["Counts", "Blind cycle counts: counters see no expected quantity, and differences go for approval."],
  ] },
  { group: "Exceptions", icon: "approve", summary: "The things that go wrong, handled with a reason and a second pair of eyes instead of a quiet edit.", screens: [
    ["Adjustments", "Correct stock with a reason; a second person approves before anything is posted."],
    ["Returns", "Receive customer returns and decide whether stock goes back on the shelf or is held."],
    ["Tasks", "Open exception, rework and putaway tasks, each linked to the document that raised it."],
  ] },
  { group: "Quality", icon: "shield", summary: "Controls for medical and temperature-sensitive goods, on plans that include them.", screens: [
    ["Approvals", "Sign the approvals waiting for you, after confirming your password and authenticator code again."],
    ["Recalls", "Block a recalled lot everywhere at once, see where it went and track outreach to customers until QA closes it."],
    ["Traceability", "Follow a lot from the supplier delivery to every customer that received it, and export the report."],
    ["Alerts", "Approaching expiry, temperature excursions, silent devices and putaway problems, to acknowledge and close."],
    ["Temperature", "Temperature devices, their readings and excursions, which hold the affected stock until it is reviewed."],
  ] },
  { group: "Setup", icon: "ledger", summary: "Products, places and people: set once, then kept up to date.", screens: [
    ["Catalog", "Products, units and storage requirements; import them from a CSV file or start from sample data."],
    ["Locations", "Warehouses, zones with their temperature range, and bins, with the time zone each warehouse works in for expiry."],
    ["Team", "Invite people, give them roles and remove access with a recorded reason."],
    ["Settings", "How long reserved stock is held and the minimum shelf life to ship, saved as a new version with a reason."],
  ] },
  { group: "Oversight", icon: "recall", summary: "Evidence for managers, auditors and inspectors.", screens: [
    ["Audit", "Every action, who took it and when, in a tamper-evident history you can verify."],
    ["Exports", "Download movements, stock snapshots and the audit trail as files."],
    ["Job failures", "Background work that did not finish, with the reason and a way to retry."],
  ] },
  { group: "Account", icon: "phone", summary: "Your subscription and your own sign-in.", screens: [
    ["Billing", "Your plan, invoices and payments; change plan or cancel the subscription (owner only)."],
    ["Workspace", "Workspace details, and closing the workspace when you no longer need it."],
    ["My account", "Your password, authenticator app and recovery codes."],
  ] },
];

/** A short selection; the FAQ page (DEC-127) has the rest. */
const QUESTIONS = ["install", "create-account", "scanner", "approvals", "medical-suitable", "billing", "cancel", "separation"].map(question);

export function AboutPage() {
  return (
    <>
      <PublicHeader />
      <main className="public">
        <article aria-labelledby="about" className="about-page">
          <div className="plans-intro">
            <p className="eyebrow">About and help</p>
            <h1 id="about">About TrustedInventory</h1>
            <p className="lead">Inventory control for businesses that hold general or medical stock. Every receipt, move, pick and dispatch is recorded in an
              append-only ledger, so the quantity on any shelf can be traced back to the documents that changed it.</p>
            <nav aria-label="On this page" className="about-jump">
              <a href="#about-features">Features</a><a href="#about-plans">Plans</a><a href="#about-help">Help</a>
            </nav>
          </div>

          <section aria-labelledby="about-who" className="about-section">
            <h2 id="about-who">Who it is for</h2>
            <ul className="about-who">
              <li className="panel"><h3>Distributors and wholesalers</h3><p>Several warehouses, many products and a team that scans goods in and out every day.</p></li>
              <li className="panel"><h3>Pharmacies and medical suppliers</h3><p>Lots, expiry dates, quality release, recalls and cold storage that must be shown, not just done.</p></li>
              <li className="panel"><h3>Growing businesses</h3><p>Moving off spreadsheets: start small with one warehouse and a few people, and change plan as you grow.</p></li>
            </ul>
          </section>

          <section aria-labelledby="about-features" className="about-section">
            <h2 id="about-features">Features</h2>
            <p className="about-section-lead muted">Grouped as they appear in the menu inside your workspace. People see only the screens their role allows.</p>
            <div className="about-areas">
              {AREAS.map((a) => (
                <section key={a.group} aria-labelledby={`area-${a.group}`} className="panel about-area">
                  <div className="about-area-head">
                    <Icon name={a.icon} />
                    <div><h3 id={`area-${a.group}`}>{a.group}</h3><p className="muted">{a.summary}</p></div>
                  </div>
                  <dl className="about-screens">
                    {a.screens.map(([name, text]) => <div key={name}><dt>{name}</dt><dd>{text}</dd></div>)}
                  </dl>
                </section>
              ))}
            </div>
          </section>

          <section aria-labelledby="about-plans" className="about-section">
            <h2 id="about-plans">Plans</h2>
            <p className="about-section-lead muted">The plans published today, side by side. Prices are in the currency shown and confirmed again before any payment.</p>
            <PlanComparison />
            <p className="cta about-cta"><a className="button large" href="/plans">See the plans</a> <SignupLink className="button secondary large">Start a workspace</SignupLink></p>
          </section>

          <section aria-labelledby="about-help" className="about-section">
            <h2 id="about-help">Help and common questions</h2>
            <div className="about-faq">
              {QUESTIONS.map((x) => <FaqItem key={x.id} item={x} />)}
            </div>
            <p className="cta about-cta"><a className="button secondary" href="/faq">See all frequently asked questions</a></p>
            <div className="panel about-contact">
              <div>
                <h3>Still have a question?</h3>
                <p className="muted">Write to {PROVIDER} at <a href={`mailto:${CONTACT_EMAIL}`}>{CONTACT_EMAIL}</a>. We reply by email.</p>
              </div>
              <a className="button secondary" href="/contact">Contact us</a>
            </div>
          </section>
        </article>
      </main>
      <PublicFooter />
    </>
  );
}

/** The published plans as one table: a column per plan, a row per feature, limit and price. Scrolls sideways on a phone. */
function PlanComparison() {
  const [plans, failure, reload] = usePlans();
  if (failure) return <FailureView failure={failure} onRetry={reload} />;
  if (!plans) return <p role="status" className="muted center">Loading plans…</p>;
  if (plans.length === 0) return <Empty>No plan is published yet.</Empty>;
  const sorted = [...plans].sort((a, b) => planSize(a) - planSize(b));
  const name = (p: PublicPlan) => p.name.replace(/\s*\(fixture\)$/i, "");
  const features = [...Object.keys(FEATURE_TEXT), ...sorted.flatMap((p) => p.features).filter((f) => !(f in FEATURE_TEXT))]
    .filter((f, i, all) => all.indexOf(f) === i && sorted.some((p) => p.features.includes(f)));
  const rank = (k: string) => { const i = LIMIT_ORDER.indexOf(k); return i < 0 ? LIMIT_ORDER.length : i; };
  const limits = [...new Set(sorted.flatMap((p) => Object.keys(p.limits)))].sort((a, b) => rank(a) - rank(b));
  const intervals = [...new Set(sorted.flatMap((p) => p.prices.filter((x) => x.displayApproved).map((x) => x.interval)))];
  return (
    <div className="about-table-wrap" tabIndex={0} role="region" aria-label="Plan comparison">
      <table className="about-table">
        <caption className="sr-only">Plans compared by feature, limit and price</caption>
        <thead><tr><td />{sorted.map((p) => <th key={p.id} scope="col">{name(p)}</th>)}</tr></thead>
        <tbody>
          <tr className="group"><th scope="rowgroup" colSpan={sorted.length + 1}><span>What&apos;s included</span></th></tr>
          {features.map((f) => (
            <tr key={f}><th scope="row">{FEATURE_TEXT[f] ?? f}</th>
              {sorted.map((p) => <td key={p.id}>{p.features.includes(f) ? <span className="yes">Included</span> : <span className="no">Not included</span>}</td>)}</tr>
          ))}
          <tr className="group"><th scope="rowgroup" colSpan={sorted.length + 1}><span>Limits</span></th></tr>
          {limits.map((k) => (
            <tr key={k}><th scope="row">{LIMIT_TEXT[k] ?? k}</th>
              {sorted.map((p) => <td key={p.id}>{k in p.limits ? limitValue(k, p.limits[k] ?? 0) : "Not included"}</td>)}</tr>
          ))}
          <tr className="group"><th scope="rowgroup" colSpan={sorted.length + 1}><span>Price</span></th></tr>
          {intervals.length === 0
            ? <tr><th scope="row">Price</th>{sorted.map((p) => <td key={p.id} className="muted">Not published yet</td>)}</tr>
            : intervals.map((iv) => (
              <tr key={iv}><th scope="row">Per {iv.toLowerCase()}</th>
                {sorted.map((p) => { const price = p.prices.find((x) => x.displayApproved && x.interval === iv);
                  return <td key={p.id}>{price ? money(price.amount) : <span className="muted">Not published yet</span>}</td>; })}</tr>
            ))}
          <tr><th scope="row">Free trial</th>{sorted.map((p) => <td key={p.id}>{p.trialDays > 0 ? `${p.trialDays} days` : "None"}</td>)}</tr>
        </tbody>
      </table>
    </div>
  );
}
