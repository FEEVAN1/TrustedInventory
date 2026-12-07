-- 0039 (S2, DEC-122, BIL-004, SUI-001): a paid checkout's record can also arrive in the inbox when the customer returns from the hosted page,
-- fetched by the server from the provider's authenticated API. Same row, same (provider, event_id) dedupe and same processor as the webhook.
ALTER TABLE cp.webhook_inbox DROP CONSTRAINT webhook_inbox_received_via_check;
ALTER TABLE cp.webhook_inbox ADD CONSTRAINT webhook_inbox_received_via_check
  CHECK (received_via IN ('Webhook','Reconciliation','CheckoutReturn'));
