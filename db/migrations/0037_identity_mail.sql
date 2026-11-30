-- Identity email outbox (DEC-114 stage 3, IDN-002, IDN-005, IDN-006). Confirmation, reset and notice emails are queued in the same
-- request that creates them and sent by the API's mail service with retries; the content (which may hold a single-use link) is
-- encrypted with Data Protection and cleared once sent. Column shapes follow the EF entity IdentityEmail.
CREATE TABLE idp.email_outbox (
    id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    kind character varying(32) NOT NULL CHECK (kind IN ('ConfirmEmail', 'AlreadyRegistered', 'ResetPassword', 'AuthenticatorReset')),
    recipient character varying(254) NOT NULL,
    user_id uuid,
    protected_content text,
    attempts integer NOT NULL CHECK (attempts >= 0),
    next_attempt_at timestamp with time zone NOT NULL,
    sent_at timestamp with time zone,
    last_error character varying(500),
    CONSTRAINT pk_email_outbox PRIMARY KEY (id),
    -- A sent message keeps no content.
    CONSTRAINT email_outbox_sent_has_no_content CHECK (sent_at IS NULL OR protected_content IS NULL)
);
CREATE INDEX ix_email_outbox_sent_at_next_attempt_at ON idp.email_outbox (sent_at, next_attempt_at);

-- No DELETE: the queue is also the record of what was sent and when.
GRANT SELECT, INSERT, UPDATE ON idp.email_outbox TO ti_identity;
