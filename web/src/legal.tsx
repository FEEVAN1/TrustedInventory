// Terms of Service and Privacy Notice (DEC-125): the texts a person accepts when starting a workspace. The version recorded with each
// acceptance (ONB-002) is the version shown on these pages, so a change to either text must change its version and date here.
import type { ReactNode } from "react";
import { LEGAL_EFFECTIVE as EFFECTIVE, PRIVACY_VERSION, PROVIDER, PROVIDER_REGISTRATION, TERMS_VERSION } from "./legal-versions";
import { CONTACT_EMAIL, PublicFooter, PublicHeader } from "./public";

const SERVICE = "TrustedInventory";

const Email = () => <a href={`mailto:${CONTACT_EMAIL}`}>{CONTACT_EMAIL}</a>;

function LegalPage({ id, eyebrow, title, version, intro, sections }: {
  id: string; eyebrow: string; title: string; version: string; intro: ReactNode; sections: { id: string; title: string; body: ReactNode }[];
}) {
  return (
    <>
      <PublicHeader />
      <main className="public">
        <article aria-labelledby={id} className="legal-page">
          <header className="legal-intro">
            <p className="eyebrow">{eyebrow}</p>
            <h1 id={id}>{title}</h1>
            <p className="legal-meta">Version {version} · Effective {EFFECTIVE} · {PROVIDER} ({PROVIDER_REGISTRATION})</p>
            {intro}
          </header>
          <nav aria-label={`${title} contents`} className="panel legal-toc">
            <h2>Contents</h2>
            <ol>{sections.map((s) => <li key={s.id}><a href={`#${s.id}`}>{s.title}</a></li>)}</ol>
          </nav>
          {sections.map((s, i) => (
            <section key={s.id} aria-labelledby={s.id} className="legal-section">
              <h2 id={s.id}>{i + 1}. {s.title}</h2>
              {s.body}
            </section>
          ))}
        </article>
      </main>
      <PublicFooter />
    </>
  );
}

/** The Terms of Service between Trusted Solutions Ltd and the business that uses TrustedInventory. */
export function TermsPage() {
  return (
    <LegalPage id="terms" eyebrow="Legal" title="Terms of Service" version={TERMS_VERSION}
      intro={<p className="lead">These terms are the agreement between {PROVIDER} and the business that uses {SERVICE}. Please read them before you
        start a workspace. If anything is unclear, write to us at <Email />.</p>}
      sections={[
        { id: "terms-agreement", title: "Who we are and this agreement", body: <>
          <p>{SERVICE} is an online inventory management service provided by {PROVIDER}, a company registered in Nigeria under registration
            number {PROVIDER_REGISTRATION} (&ldquo;we&rdquo;, &ldquo;us&rdquo;, &ldquo;our&rdquo;).</p>
          <p>These terms apply to the business, organisation or other entity that starts or uses a workspace (&ldquo;you&rdquo;, the
            &ldquo;customer&rdquo;). The person who accepts them confirms that they are at least 18 years old and have authority to bind that
            business. By creating a workspace, or by using {SERVICE} after a change to these terms takes effect, you accept these terms and our{" "}
            <a href="/privacy">Privacy Notice</a>.</p>
          <p>{SERVICE} is a business service. It is not intended for personal, family or household use.</p>
        </> },
        { id: "terms-accounts", title: "Accounts and security", body: <>
          <p>Each person who uses {SERVICE} needs their own account with a confirmed email address, a password and an authenticator app. Accounts
            must not be shared.</p>
          <p>You are responsible for the people you invite to your workspace, the roles you give them, and everything done through their accounts.
            Keep passwords, authenticator codes and recovery codes secret. Tell us at <Email /> straight away if you believe an account has been
            used without permission. We will never ask for your password, authenticator codes, recovery codes or card number.</p>
          <p>The person who starts a workspace is its owner. Only the owner can cancel the subscription or close the workspace.</p>
        </> },
        { id: "terms-plans", title: "Workspaces, plans and trials", body: <>
          <p>Each workspace has one plan. A plan sets the features available and limits such as the number of active users, warehouses, products,
            devices and stored files. The current plans, prices and limits are shown on our <a href="/plans">Plans</a> page and before you pay.</p>
          <p>A new workspace may start with a free trial of the length shown for its plan (currently 14 days). Free trials are limited to one per
            business. When a trial ends without a paid subscription, the workspace becomes read-only: you can still view and export your data, but
            not record new activity, until you subscribe.</p>
          <p>You can change plan from the Billing screen. A change takes effect from the end of your current billing period, and the new
            plan&rsquo;s limits must fit what the workspace already uses.</p>
        </> },
        { id: "terms-payment", title: "Fees and payment", body: <>
          <p>Prices are in Nigerian Naira and are shown before you pay. Subscriptions are billed in advance for each monthly or yearly period.
            Where value added tax or another tax applies, it is shown or added as the law requires.</p>
          <p>Payments are processed by Paystack Payments Limited. You pay on Paystack&rsquo;s secure page; we never see or store your full card
            number or security code. By subscribing you authorise Paystack to charge the payment method you choose at the start of each billing
            period until you cancel.</p>
          <p>If a renewal payment fails, your workspace keeps working normally for a grace period of 7 days while you update your payment method.
            If payment is still not made by the end of the grace period, the workspace becomes read-only until the outstanding amount is paid.</p>
          <p>We may change our prices. A new price applies to new subscriptions straight away. For an existing subscription we will tell you by
            email at least 30 days before a new price applies; you can cancel before then.</p>
          <p>An invoice is issued for each payment and is available on the Billing screen.</p>
        </> },
        { id: "terms-cancel", title: "Cancellation and refunds", body: <>
          <p>The workspace owner can cancel the subscription at any time from the Billing screen. Cancelling stops the next renewal; the
            workspace keeps full access until the end of the period already paid for, and can be resumed before then.</p>
          <p>Payments are not refundable for periods that have started, including partly used periods, and unused trial days have no cash value. If
            you were charged twice for the same period or charged in error, write to <Email /> and we will refund the amount wrongly charged.
            Nothing in this section limits any right to a refund that you have under Nigerian law.</p>
        </> },
        { id: "terms-data", title: "Your data", body: <>
          <p>You own the data you and your users put into {SERVICE} (&ldquo;your data&rdquo;). You give us permission to host, copy, process and
            display your data only as needed to provide, secure and support the service for you, and as our <a href="/privacy">Privacy Notice</a>{" "}
            describes. We do not sell your data, and we do not use it to advertise to you or to anyone else.</p>
          <p>Where your data includes personal data about other people, such as your staff, suppliers or customers, you decide why and how it is
            processed and we process it only on your instructions, given through your use of the service. You are responsible for having a lawful
            basis for that data and for informing those people. We keep it confidential, protect it with the measures described in the Privacy
            Notice, use only the service providers listed there, and help you respond to their requests.</p>
          <p>You can export your data at any time. When the owner closes a workspace, the subscription ends at the end of the paid period and your
            data remains available for export for 90 days after that. After those 90 days, or sooner if the owner asks us to delete it, we delete
            the workspace&rsquo;s data. We keep only what the law requires us to keep, such as invoices and payment records, and a short record that
            the deletion happened. Deleted data disappears from our backups within 35 days. Deletion can be held back while products under recall,
            quality hold or temperature excursion still need to be resolved, so that safety records are not lost.</p>
        </> },
        { id: "terms-use", title: "Acceptable use", body: <>
          <p>You must use {SERVICE} lawfully and only for your own business. You must not, and must not let anyone else:</p>
          <ul>
            <li>record goods or activity you know to be false, or use the service to hide theft, fraud, smuggling or other illegal trade;</li>
            <li>try to reach another customer&rsquo;s workspace or data, test our security without our written permission, or get around limits,
              access controls or audit records;</li>
            <li>upload malware, or material that infringes someone else&rsquo;s rights or that you have no right to share;</li>
            <li>overload the service, for example with automated requests beyond reasonable use, or copy or resell it; or</li>
            <li>use the service to send unsolicited messages or to process personal data unlawfully.</li>
          </ul>
        </> },
        { id: "terms-regulated", title: "Medical and other regulated goods", body: <>
          <p>{SERVICE} includes tools for lot and expiry tracking, quality holds, recalls and temperature monitoring. These tools help you run your
            processes, but they do not replace your own obligations. You remain responsible for complying with the laws and regulators that apply
            to your goods, including the National Agency for Food and Drug Administration and Control (NAFDAC) and the Pharmacists Council of
            Nigeria where relevant, and for validating that the service suits your regulated activities before relying on it. We do not give
            medical, regulatory or legal advice, and the service has not been approved or certified by any regulator.</p>
        </> },
        { id: "terms-service", title: "Availability, changes and support", body: <>
          <p>We work to keep {SERVICE} available and secure, but we do not promise that it will be uninterrupted or error-free. We may need to
            carry out maintenance, and we try to do so at quiet times.</p>
          <p>We improve the service over time and may change or remove features. If a change materially reduces what your plan includes, we will
            tell you at least 30 days in advance, and you may cancel before it takes effect.</p>
          <p>Support is provided by email at <Email />.</p>
        </> },
        { id: "terms-third", title: "Third-party services", body: <>
          <p>Some parts of the service rely on other providers, such as Paystack for payments. Their own terms apply to your use of them. We are not
            responsible for a third party&rsquo;s acts or omissions, but we choose these providers with care.</p>
        </> },
        { id: "terms-ip", title: "Our service and intellectual property", body: <>
          <p>We and our licensors own {SERVICE}, its software, design and content, and the {SERVICE} name. These terms give you a right to use the
            service while your subscription or trial is active; they do not transfer any ownership. If you send us suggestions, we may use them
            without obligation to you.</p>
        </> },
        { id: "terms-confidential", title: "Confidentiality", body: <>
          <p>Each of us will keep the other&rsquo;s non-public information confidential and use it only for this agreement, except where the
            information is already public, was independently obtained, or must be disclosed by law. Your data is your confidential information.</p>
        </> },
        { id: "terms-warranty", title: "Disclaimer", body: <>
          <p>Except as these terms expressly state, the service is provided &ldquo;as is&rdquo; and &ldquo;as available&rdquo;. To the extent the law
            allows, we exclude all other warranties and conditions, including fitness for a particular purpose. You are responsible for checking
            the records you rely on for stock, financial, tax and regulatory decisions.</p>
        </> },
        { id: "terms-liability", title: "Limitation of liability", body: <>
          <p>To the extent the law allows:</p>
          <ul>
            <li>neither of us is liable for loss of profits, revenue, business or goodwill, or for any indirect or consequential loss; and</li>
            <li>our total liability arising out of or in connection with these terms in any 12 months is limited to the fees you paid us for the
              service in the 12 months before the event giving rise to the claim.</li>
          </ul>
          <p>Nothing in these terms limits liability for fraud, for death or personal injury caused by negligence, or for anything else that cannot
            be limited by law.</p>
        </> },
        { id: "terms-indemnity", title: "Your responsibility for claims", body: <>
          <p>You will compensate us for losses, costs and reasonable legal fees arising from a third-party claim that your data or your use of the
            service, in breach of these terms or the law, infringes that party&rsquo;s rights.</p>
        </> },
        { id: "terms-suspension", title: "Suspension and termination", body: <>
          <p>We may restrict or suspend a workspace or an account, with notice where practicable, if payment is overdue beyond the grace period, if
            these terms are seriously breached, or if we must do so to protect the service, other customers or the public, or to comply with the
            law. We will restore access once the reason is resolved.</p>
          <p>We may end this agreement with 30 days&rsquo; notice by email, or immediately for a serious breach that is not remedied within 14
            days of notice. If we end it without cause, we will refund the unused part of any prepaid period. You may end it at any time by
            cancelling and closing your workspace. On termination, the export and deletion arrangements in section 6 apply.</p>
        </> },
        { id: "terms-changes", title: "Changes to these terms", body: <>
          <p>We may update these terms. The version and date at the top of this page show which version applies. For a material change we will
            notify workspace owners by email or in the service at least 30 days before it takes effect. If you do not agree, you may cancel before
            then; continuing to use the service after that date means you accept the new terms.</p>
        </> },
        { id: "terms-law", title: "Governing law and disputes", body: <>
          <p>These terms are governed by the laws of the Federal Republic of Nigeria. If a dispute arises, please write to us at <Email /> first;
            both of us will try in good faith to resolve it within 30 days. If it is not resolved, either of us may refer it to the courts of
            Nigeria, which have exclusive jurisdiction.</p>
        </> },
        { id: "terms-general", title: "General", body: <>
          <p>These terms, together with the Privacy Notice and the plan and price shown when you subscribed, are the whole agreement between us
            about the service. If any part is found unenforceable, the rest remains in effect. A failure to enforce a right is not a waiver of it.
            You may not transfer this agreement without our consent; we may transfer it to a company that takes over the service, and will tell
            you if we do. Neither of us is liable for a delay caused by events beyond our reasonable control. We send notices to the email address
            of the workspace owner or billing contact; you can send notices to <Email />.</p>
        </> },
        { id: "terms-contact", title: "Contact", body: <>
          <p>{PROVIDER} ({PROVIDER_REGISTRATION}), Nigeria. Email: <Email />.</p>
        </> },
      ]} />
  );
}

/** The Privacy Notice for TrustedInventory, written for the Nigeria Data Protection Act 2023. */
export function PrivacyPage() {
  return (
    <LegalPage id="privacy" eyebrow="Legal" title="Privacy Notice" version={PRIVACY_VERSION}
      intro={<p className="lead">This notice explains what personal data {PROVIDER} collects when you use {SERVICE}, why, who receives it, how long
        we keep it and the rights you have under the Nigeria Data Protection Act 2023. Questions go to <Email />.</p>}
      sections={[
        { id: "privacy-who", title: "Who is responsible", body: <>
          <p>{PROVIDER} ({PROVIDER_REGISTRATION}), a company registered in Nigeria, is the data controller for the personal data described in this
            notice: data about the people who have accounts, the businesses that subscribe, and how the service is used. Contact: <Email />.</p>
          <p>The inventory data a business records in its workspace (for example its staff, suppliers, customers and delivery contacts) belongs
            to that business. For that data the business is the data controller and we process it on its behalf, under our{" "}
            <a href="/terms">Terms of Service</a>. If your details are in a business&rsquo;s workspace and you have a question about them, please
            contact that business; we will help it respond.</p>
        </> },
        { id: "privacy-collect", title: "What we collect", body: <>
          <ul>
            <li><strong>Account details:</strong> your name, username and email address; your password, stored only as a one-way hash; your
              authenticator key, stored encrypted; and your recovery codes, stored only as hashes.</li>
            <li><strong>Sign-in and security records:</strong> the type and time of security events on your account (such as sign-ins, failed
              attempts, lockouts, password and authenticator changes) and, for actions an administrator takes on your account, who did it and
              why.</li>
            <li><strong>Business and billing details:</strong> the business name, country, workspace address and billing contact email, the plan,
              subscription and invoices, and, if you give it, a tax reference.</li>
            <li><strong>Payment details:</strong> payments are made on Paystack&rsquo;s page. We receive the amount, status, date and Paystack&rsquo;s
              references for the payment, customer and subscription. Paystack&rsquo;s notifications to us are stored encrypted. We never receive
              or store full card numbers or security codes.</li>
            <li><strong>Activity in a workspace:</strong> who did what and when (for example who received, moved, approved or dispatched stock),
              kept in a tamper-evident audit record that the business relies on.</li>
            <li><strong>Workspace content:</strong> what users enter or upload, including any personal data the business records, attachments,
              and readings from temperature devices it connects.</li>
            <li><strong>Technical data:</strong> when you use the service, our hosting provider receives your IP address and basic request
              details, which are used to deliver the service, limit abuse and investigate problems.</li>
            <li><strong>Messages:</strong> what you write to us by email.</li>
          </ul>
          <p>We do not collect special categories of data such as health or religious information about you, and we ask businesses not to
            record such data about individuals in {SERVICE}.</p>
        </> },
        { id: "privacy-use", title: "Why we use it and our lawful basis", body: <>
          <div className="legal-table-wrap" role="region" aria-label="Purposes and lawful bases" tabIndex={0}>
            <table className="legal-table">
            <thead><tr><th scope="col">Purpose</th><th scope="col">Lawful basis (NDPA section 25)</th></tr></thead>
            <tbody>
              <tr><td>Creating and securing your account, signing you in with two factors, confirming your email and recovering access</td>
                <td>Performance of a contract with you or the business you work for</td></tr>
              <tr><td>Providing workspaces, plans and the features you use; processing workspace content on the business&rsquo;s instructions</td>
                <td>Performance of a contract</td></tr>
              <tr><td>Taking payments, issuing invoices and keeping financial records</td>
                <td>Performance of a contract; compliance with legal obligations</td></tr>
              <tr><td>Sending service emails (email confirmation, password resets, security alerts, billing notices)</td>
                <td>Performance of a contract; legitimate interests in keeping accounts secure</td></tr>
              <tr><td>Keeping the service secure, preventing fraud and abuse, and keeping audit records</td>
                <td>Legitimate interests; compliance with legal obligations</td></tr>
              <tr><td>Answering your questions and support requests</td><td>Legitimate interests; performance of a contract</td></tr>
              <tr><td>Responding to lawful requests from authorities, and establishing or defending legal claims</td>
                <td>Compliance with legal obligations; legitimate interests</td></tr>
            </tbody>
          </table>
          </div>
          <p>We do not send marketing messages unless you have agreed to receive them, and you can withdraw that agreement at any time. We do not
            sell personal data, show advertising, or make decisions about you based solely on automated processing that have legal or similarly
            significant effects.</p>
        </> },
        { id: "privacy-share", title: "Who receives it", body: <>
          <p>We share personal data only with these service providers, who process it for us under contract and only to provide their service:</p>
          <div className="legal-table-wrap" role="region" aria-label="Service providers" tabIndex={0}>
            <table className="legal-table">
            <thead><tr><th scope="col">Provider</th><th scope="col">What they do</th><th scope="col">Where</th></tr></thead>
            <tbody>
              <tr><td>Railway Corporation</td><td>Hosts the application, database and file storage, and keeps short-term request logs</td>
                <td>United States</td></tr>
              <tr><td>Resend (Plus Five Five, Inc.)</td><td>Delivers service emails such as email confirmation and password resets</td>
                <td>United States</td></tr>
              <tr><td>Paystack Payments Limited</td><td>Processes subscription payments</td><td>Nigeria</td></tr>
            </tbody>
          </table>
          </div>
          <p>We may also disclose personal data where the law requires it, to a regulator, court or law enforcement authority acting lawfully; to
            professional advisers under a duty of confidentiality; or to a company that takes over the service, which must keep protecting it as
            this notice describes. Within a workspace, the business and the users it authorises can see the workspace&rsquo;s data, including
            the audit record of who did what.</p>
        </> },
        { id: "privacy-transfer", title: "Transfers outside Nigeria", body: <>
          <p>Our hosting and email providers store and process data in the United States. When we transfer personal data outside Nigeria we do so
            in line with Part VIII of the Nigeria Data Protection Act 2023: we rely on our providers&rsquo; contractual commitments to protect it
            to a standard comparable to Nigerian law, and on the transfer being necessary to provide the service you have asked for. You can ask
            us at <Email /> for more information about these safeguards.</p>
        </> },
        { id: "privacy-keep", title: "How long we keep it", body: <>
          <ul>
            <li><strong>Accounts:</strong> while the account is open. If you ask us to delete your account, we delete it unless you are the owner
              of an active workspace; in that case the workspace must be closed first, or contact us and we will help.</li>
            <li><strong>Workspace data:</strong> while the subscription is active, and for 90 days after it ends following a closure so the
              business can export it. It is then deleted, or earlier if the owner asks. Deletion can be held back while products under recall,
              quality hold or temperature excursion still need to be resolved.</li>
            <li><strong>Audit records:</strong> for the life of the workspace, and afterwards only as long as the law or an approved retention
              schedule requires.</li>
            <li><strong>Invoices and payment records:</strong> for as long as Nigerian tax and accounting law requires.</li>
            <li><strong>Backups:</strong> deleted data is removed from our backups within 35 days.</li>
            <li><strong>Security records</strong> and emails we exchange with you: for as long as needed to keep the service secure and to handle
              your request, and in any case no longer than necessary.</li>
          </ul>
          <p>When a workspace is deleted we keep a short record that the deletion happened, so that the data is never restored from a backup.</p>
        </> },
        { id: "privacy-security", title: "How we protect it", body: <>
          <p>All connections to {SERVICE} are encrypted. Every account must use a password and an authenticator app; passwords and recovery codes
            are stored only as hashes and authenticator keys are encrypted. Each business&rsquo;s data is separated from every other
            business&rsquo;s by access rules in the database itself, staff access is limited to what their role needs, files are stored privately
            and downloaded only through short-lived links, and important actions are recorded in a tamper-evident audit record.</p>
          <p>If a personal data breach is likely to put people&rsquo;s rights and freedoms at risk, we will notify the Nigeria Data Protection
            Commission within 72 hours of becoming aware of it and, where the risk is high, tell the people affected without undue delay. Where
            the data belongs to a business&rsquo;s workspace, we will tell that business promptly so it can meet its own obligations.</p>
        </> },
        { id: "privacy-rights", title: "Your rights", body: <>
          <p>Under the Nigeria Data Protection Act 2023 you have the right to:</p>
          <ul>
            <li>be informed about how your personal data is used, and get a copy of it;</li>
            <li>have inaccurate or incomplete data corrected;</li>
            <li>have your data deleted, or its use restricted, where the law allows;</li>
            <li>object to processing based on our legitimate interests;</li>
            <li>receive your data in a common, machine-readable format and have it sent to another controller;</li>
            <li>withdraw consent at any time, where we rely on consent; and</li>
            <li>not be subject to a decision based solely on automated processing that significantly affects you.</li>
          </ul>
          <p>You can change your password and recovery codes yourself under My account. For anything else, write to{" "}
            <Email />. We may need to confirm your identity first. We will reply within one month; if a request is complex we may extend this,
            and will tell you why.</p>
          <p>If you are not satisfied with our response, you can complain to the Nigeria Data Protection Commission
            (<a href="https://ndpc.gov.ng" rel="noopener noreferrer" target="_blank">ndpc.gov.ng</a>).</p>
        </> },
        { id: "privacy-cookies", title: "Cookies and browser storage", body: <>
          <p>We use one cookie, which is strictly necessary: it keeps you signed in while you complete the sign-in steps, is sent only to our
            service, and cannot be read by scripts. While you use the app, your browser tab also keeps your session and the workspace you chose
            in its own session storage, which is cleared when the tab is closed. We do not use advertising, analytics or tracking cookies, so there
            is nothing to opt out of.</p>
        </> },
        { id: "privacy-children", title: "Children", body: <>
          <p>{SERVICE} is a service for businesses and is not intended for anyone under 18. We do not knowingly collect personal data from
            children.</p>
        </> },
        { id: "privacy-changes", title: "Changes to this notice", body: <>
          <p>We may update this notice. The version and date at the top show which version applies. If we make a material change we will tell
            workspace owners by email or in the service before it takes effect.</p>
        </> },
      ]} />
  );
}
