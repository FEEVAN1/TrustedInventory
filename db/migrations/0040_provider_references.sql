-- 0040 (S2, DEC-123, BIL-002, BIL-004, ENT-001): customer and price references are kept per provider. A billing account or price first
-- linked to one provider (the simulator) gets its own row for another (Paystack) instead of reusing a reference that provider never issued.
-- Rows are append-only: a reference is never re-pointed to another tenant or price.
CREATE TABLE cp.provider_customer (
  billing_account_id    uuid NOT NULL REFERENCES cp.billing_account(id),
  tenant_id             uuid NOT NULL REFERENCES ti.tenant(id),
  provider              cp.provider_code NOT NULL,
  provider_customer_id  cp.provider_ref NOT NULL,
  created_at            timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (billing_account_id, provider),
  UNIQUE (provider, provider_customer_id),
  FOREIGN KEY (tenant_id, billing_account_id) REFERENCES cp.billing_account (tenant_id, id)
);

CREATE TABLE cp.provider_price (
  price_version_id    uuid NOT NULL REFERENCES cp.price_version(id),
  provider            cp.provider_code NOT NULL,
  provider_price_ref  cp.provider_ref NOT NULL,
  created_at          timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (price_version_id, provider),
  UNIQUE (provider, provider_price_ref)
);

-- Copy the existing references. FORCE RLS hides every row from ti_owner too (no owner policy), so, as in 0004, the backfill lifts FORCE
-- on the source tables inside this migration's transaction and restores it before commit; the new tables get RLS after the copy.
ALTER TABLE cp.billing_account NO FORCE ROW LEVEL SECURITY;
ALTER TABLE cp.price_version NO FORCE ROW LEVEL SECURITY;
INSERT INTO cp.provider_customer (billing_account_id, tenant_id, provider, provider_customer_id, created_at)
SELECT id, tenant_id, provider, provider_customer_id, updated_at FROM cp.billing_account WHERE provider_customer_id IS NOT NULL;
INSERT INTO cp.provider_price (price_version_id, provider, provider_price_ref, created_at)
SELECT id, provider, provider_price_ref, created_at FROM cp.price_version WHERE provider_price_ref IS NOT NULL;
-- Fail the migration rather than drop references that were not copied.
DO $$
BEGIN
  IF (SELECT count(*) FROM cp.billing_account WHERE provider_customer_id IS NOT NULL) <> (SELECT count(*) FROM cp.provider_customer)
     OR (SELECT count(*) FROM cp.price_version WHERE provider_price_ref IS NOT NULL) <> (SELECT count(*) FROM cp.provider_price) THEN
    RAISE EXCEPTION 'provider references were not all copied';
  END IF;
END $$;
ALTER TABLE cp.billing_account FORCE ROW LEVEL SECURITY;
ALTER TABLE cp.price_version FORCE ROW LEVEL SECURITY;

-- Control plane only, append-only (same RLS pattern as every cp table, 0004).
ALTER TABLE cp.provider_customer ENABLE ROW LEVEL SECURITY;
ALTER TABLE cp.provider_customer FORCE ROW LEVEL SECURITY;
CREATE POLICY control_plane ON cp.provider_customer TO ti_control USING (true) WITH CHECK (true);
GRANT SELECT, INSERT ON cp.provider_customer TO ti_control;
ALTER TABLE cp.provider_price ENABLE ROW LEVEL SECURITY;
ALTER TABLE cp.provider_price FORCE ROW LEVEL SECURITY;
CREATE POLICY control_plane ON cp.provider_price TO ti_control USING (true) WITH CHECK (true);
GRANT SELECT, INSERT ON cp.provider_price TO ti_control;

-- The price guard no longer needs the provider columns: every commercial term of a referenced price stays immutable (ENT-001).
CREATE OR REPLACE FUNCTION cp.price_version_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF EXISTS (SELECT 1 FROM cp.subscription WHERE price_version_id = OLD.id)
     OR EXISTS (SELECT 1 FROM cp.checkout_session WHERE price_version_id = OLD.id)
     OR EXISTS (SELECT 1 FROM cp.subscription_change WHERE target_price_version_id = OLD.id) THEN
    IF TG_OP = 'DELETE' THEN
      RAISE EXCEPTION 'price_version % is referenced and cannot be deleted', OLD.id USING ERRCODE = 'integrity_constraint_violation';
    END IF;
    IF (NEW.plan_version_id, NEW.currency, NEW.minor_unit_amount, NEW.exponent, NEW.billing_interval, NEW.active_from)
       IS DISTINCT FROM
       (OLD.plan_version_id, OLD.currency, OLD.minor_unit_amount, OLD.exponent, OLD.billing_interval, OLD.active_from) THEN
      RAISE EXCEPTION 'price_version % is referenced and immutable', OLD.id USING ERRCODE = 'integrity_constraint_violation';
    END IF;
  END IF;
  RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
END $$;

ALTER TABLE cp.billing_account DROP COLUMN provider, DROP COLUMN provider_customer_id;
ALTER TABLE cp.price_version DROP COLUMN provider, DROP COLUMN provider_price_ref;
