-- 0038 (S2, DEC-117, ENT-001): a published plan version's display name is a label and can be renamed; every contracted term stays
-- frozen. Expand-only: a new catalog action and a narrower guard.
ALTER TYPE cp.catalog_action ADD VALUE IF NOT EXISTS 'PlanVersionRenamed';

-- A published row may change only display_name (with its revision); any other change, and any deletion, is still refused.
CREATE OR REPLACE FUNCTION cp.plan_version_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.published_at IS NOT NULL THEN
    IF TG_OP = 'UPDATE'
       AND NEW.id = OLD.id AND NEW.plan_code = OLD.plan_code AND NEW.version = OLD.version
       AND NEW.features = OLD.features AND NEW.quotas = OLD.quotas AND NEW.is_public = OLD.is_public
       AND NEW.published_at = OLD.published_at AND NEW.created_at = OLD.created_at AND NEW.created_by = OLD.created_by
       AND NEW.trial_days = OLD.trial_days AND NEW.revision = OLD.revision + 1
       AND NEW.display_name IS DISTINCT FROM OLD.display_name THEN
      RETURN NEW;
    END IF;
    RAISE EXCEPTION 'plan_version % is published and immutable', OLD.id USING ERRCODE = 'integrity_constraint_violation';
  END IF;
  RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
END $$;
