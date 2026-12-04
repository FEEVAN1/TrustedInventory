-- 0039 (S2, DEC-121, BIL-003): a hosted checkout link stays https, except a page on this machine (the billing simulator's development
-- checkout page served by the API). No provider is reachable at localhost, so production links are still https only.
ALTER TABLE cp.checkout_session DROP CONSTRAINT checkout_session_hosted_url_check;
ALTER TABLE cp.checkout_session ADD CONSTRAINT checkout_session_hosted_url_check
  CHECK (hosted_url IS NULL OR hosted_url ~ '^https://' OR hosted_url ~ '^http://(localhost|127\.0\.0\.1)(:[0-9]{1,5})?/');
