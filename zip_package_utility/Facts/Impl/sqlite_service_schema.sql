PRAGMA foreign_keys = ON;


-- ============================================================
-- Application runs and operations
-- ============================================================

CREATE TABLE run (
    id              INTEGER PRIMARY KEY,
    started_at      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    completed_at    TEXT
);


CREATE TABLE operation (
    id              INTEGER PRIMARY KEY,
    run_id          INTEGER NOT NULL,
    operation_type  TEXT NOT NULL,
    started_at      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    completed_at    TEXT,

    FOREIGN KEY (run_id)
        REFERENCES run (id)
);


CREATE INDEX ix_operation_run
    ON operation (run_id);


-- ============================================================
-- Fact types and field definitions
-- ============================================================

CREATE TABLE fact_type (
    id      INTEGER PRIMARY KEY,
    name    TEXT NOT NULL UNIQUE
);

CREATE TABLE fact_field (
    id              INTEGER PRIMARY KEY,
    fact_type_id    INTEGER NOT NULL,
    field_path      TEXT NOT NULL,

    FOREIGN KEY (fact_type_id)
        REFERENCES fact_type (id),

    UNIQUE (
        fact_type_id,
        field_path
    )
);


CREATE INDEX ix_fact_field_type
    ON fact_field (fact_type_id);


-- ============================================================
-- Natural-key definitions
-- ============================================================

CREATE TABLE natural_key_type (
    id                  INTEGER PRIMARY KEY,
    name                TEXT NOT NULL UNIQUE,
    encoding_version    INTEGER NOT NULL
);


CREATE TABLE key_component_type (
    id                  INTEGER PRIMARY KEY,
    name                TEXT NOT NULL UNIQUE,
    encoding_version    INTEGER NOT NULL
);


-- Canonical encoded value of one natural-key component.
CREATE TABLE key_component (
    id                      INTEGER PRIMARY KEY,
    key_component_type_id   INTEGER NOT NULL,
    encoded_value           BLOB NOT NULL,

    FOREIGN KEY (key_component_type_id)
        REFERENCES key_component_type (id),

    UNIQUE (
        key_component_type_id,
        encoded_value
    )
);


CREATE INDEX ix_key_component_type
    ON key_component (key_component_type_id);


-- The encoded_key column is the canonical binary-array representation
-- of the entire natural key.
CREATE TABLE natural_key (
    id                      INTEGER PRIMARY KEY,
    natural_key_type_id     INTEGER NOT NULL,
    encoded_key             BLOB NOT NULL,

    FOREIGN KEY (natural_key_type_id)
        REFERENCES natural_key_type (id),

    UNIQUE (
        natural_key_type_id,
        encoded_key
    )
);


CREATE INDEX ix_natural_key_type
    ON natural_key (natural_key_type_id);


-- Exploded representation used for component-level lookup and
-- retirement/suspension propagation.
CREATE TABLE natural_key_member (
    id                  INTEGER PRIMARY KEY,
    natural_key_id      INTEGER NOT NULL,
    position            INTEGER NOT NULL,
    key_component_id    INTEGER NOT NULL,

    FOREIGN KEY (natural_key_id)
        REFERENCES natural_key (id)
        ON DELETE CASCADE,

    FOREIGN KEY (key_component_id)
        REFERENCES key_component (id),

    CHECK (position >= 0),

    UNIQUE (
        natural_key_id,
        position
    )
);


CREATE INDEX ix_natural_key_member_component
    ON natural_key_member (key_component_id);


-- ============================================================
-- Facts
-- ============================================================

CREATE TABLE fact (
    id                  INTEGER PRIMARY KEY,
    fact_type_id        INTEGER NOT NULL,
    natural_key_id      INTEGER NOT NULL,
    payload             BLOB,
    created_at          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,

    FOREIGN KEY (fact_type_id)
        REFERENCES fact_type (id),

    FOREIGN KEY (natural_key_id)
        REFERENCES natural_key (id)
);


CREATE INDEX ix_fact_type
    ON fact (fact_type_id);


CREATE INDEX ix_fact_natural_key
    ON fact (natural_key_id);


-- ============================================================
-- Selection-key definitions
-- ============================================================

-- Describes how a selection key is encoded and compared.
CREATE TABLE selection_key_type (
    id                  INTEGER PRIMARY KEY,
    name                TEXT NOT NULL UNIQUE,
    encoding_version    INTEGER NOT NULL
);


-- A selection describes the overall provider/consumer mechanism.
CREATE TABLE selection (
    id                      INTEGER PRIMARY KEY,
    name                    TEXT NOT NULL UNIQUE,
    selection_key_type_id   INTEGER NOT NULL,

    FOREIGN KEY (selection_key_type_id)
        REFERENCES selection_key_type (id)
);


-- ============================================================
-- Selection slots
-- ============================================================

-- A slot is one instance of a selection key.
--
-- selected_fact_id is the fact currently selected for the slot.
-- It may be NULL when no provider currently supplies a fact.
CREATE TABLE selection_slot (
    id                  INTEGER PRIMARY KEY,
    selection_id        INTEGER NOT NULL,
    selection_key       BLOB NOT NULL,
    selected_fact_id    INTEGER,

    FOREIGN KEY (selection_id)
        REFERENCES selection (id),

    FOREIGN KEY (selected_fact_id)
        REFERENCES fact (id),

    UNIQUE (
        selection_id,
        selection_key
    )
);


CREATE INDEX ix_selection_slot_selected_fact
    ON selection_slot (selected_fact_id);


-- ============================================================
-- Selection providers
-- ============================================================

-- A provider is:
--
--     selection slot + provider fact type
--
-- The selected fact on the slot must have one of the registered
-- provider types. This cross-table rule is application-enforced.
CREATE TABLE selection_provider (
    id                  INTEGER PRIMARY KEY,
    selection_slot_id   INTEGER NOT NULL,
    provider_type_id    INTEGER NOT NULL,

    FOREIGN KEY (selection_slot_id)
        REFERENCES selection_slot (id)
        ON DELETE CASCADE,

    FOREIGN KEY (provider_type_id)
        REFERENCES fact_type (id),

    UNIQUE (
        selection_slot_id,
        provider_type_id
    )
);


CREATE INDEX ix_selection_provider_type
    ON selection_provider (provider_type_id);


-- ============================================================
-- Selection consumers
-- ============================================================

-- A consumer definition is:
--
--     consumer fact type + selection field
--
-- selection_field_id identifies the optional fact-id field that
-- receives the selected provider fact ID at runtime.
CREATE TABLE selection_consumer (
    id                  INTEGER PRIMARY KEY,
    selection_id        INTEGER NOT NULL,
    consumer_type_id    INTEGER NOT NULL,
    selection_field_id  INTEGER NOT NULL,

    FOREIGN KEY (selection_id)
        REFERENCES selection (id),

    FOREIGN KEY (consumer_type_id)
        REFERENCES fact_type (id),

    FOREIGN KEY (selection_field_id)
        REFERENCES fact_field (id),

    UNIQUE (
        selection_id,
        consumer_type_id,
        selection_field_id
    )
);


CREATE INDEX ix_selection_consumer_type
    ON selection_consumer (consumer_type_id);


-- ============================================================
-- Binding definitions
-- ============================================================

-- A binding definition describes the type-level relationship between:
--
--     selection consumer + provider fact type
--
-- The invalidation policy belongs here because it is known from
-- the provider/consumer types and does not vary between instances.
CREATE TABLE binding_definition (
    id                      INTEGER PRIMARY KEY,
    selection_consumer_id   INTEGER NOT NULL,
    provider_type_id        INTEGER NOT NULL,

    invalidation_policy     TEXT NOT NULL
        CHECK (
            invalidation_policy IN (
                'ALWAYS',
                'ON_PROVIDER_FIELDS'
            )
        ),

    FOREIGN KEY (selection_consumer_id)
        REFERENCES selection_consumer (id),

    FOREIGN KEY (provider_type_id)
        REFERENCES fact_type (id),

    UNIQUE (
        selection_consumer_id,
        provider_type_id
    )
);


CREATE INDEX ix_binding_definition_provider_type
    ON binding_definition (provider_type_id);


-- Lists provider fields compared when the invalidation policy is
-- ON_PROVIDER_FIELDS.
--
-- For ALWAYS definitions, this table should contain no rows.
-- For ON_PROVIDER_FIELDS definitions, it should contain at least one row.
--
-- Those cardinality rules are application-enforced.
CREATE TABLE binding_definition_observed_provider_field (
    id                      INTEGER PRIMARY KEY,
    binding_definition_id   INTEGER NOT NULL,
    provider_field_id       INTEGER NOT NULL,

    FOREIGN KEY (binding_definition_id)
        REFERENCES binding_definition (id)
        ON DELETE CASCADE,

    FOREIGN KEY (provider_field_id)
        REFERENCES fact_field (id),

    UNIQUE (
        binding_definition_id,
        provider_field_id
    )
);


CREATE INDEX ix_binding_observed_field_definition
    ON binding_definition_observed_provider_field (
        binding_definition_id
    );


-- ============================================================
-- Runtime bindings
-- ============================================================

-- A binding describes one concrete provider-consumer pair.
--
-- consumer_id is the concrete fact that owns the selection field.
--
-- The fact ID currently received by the field is obtained from:
--
--     binding
--       -> selection_provider
--       -> selection_slot
--       -> selected_fact_id
--
-- There is no binding row when the consumer value was set manually.
CREATE TABLE binding (
    id                      INTEGER PRIMARY KEY,
    binding_definition_id   INTEGER NOT NULL,
    selection_provider_id   INTEGER NOT NULL,
    consumer_id             INTEGER NOT NULL,
    created_at              TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,

    FOREIGN KEY (binding_definition_id)
        REFERENCES binding_definition (id),

    FOREIGN KEY (selection_provider_id)
        REFERENCES selection_provider (id),

    FOREIGN KEY (consumer_id)
        REFERENCES fact (id),

    UNIQUE (
        consumer_id,
        binding_definition_id
    )
);


CREATE INDEX ix_binding_consumer
    ON binding (consumer_id);


CREATE INDEX ix_binding_provider
    ON binding (selection_provider_id);


-- ============================================================
-- Base events
-- ============================================================

-- Event type is determined by the event subtype table.
CREATE TABLE domain_event (
    id              INTEGER PRIMARY KEY,
    operation_id    INTEGER NOT NULL,
    reason          TEXT,
    occurred_at     TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,

    FOREIGN KEY (operation_id)
        REFERENCES operation (id)
);


CREATE INDEX ix_domain_event_operation
    ON domain_event (operation_id);


-- ============================================================
-- Event subtype: fact added
-- ============================================================

CREATE TABLE fact_added_event (
    event_id    INTEGER PRIMARY KEY,
    fact_id     INTEGER NOT NULL UNIQUE,

    FOREIGN KEY (event_id)
        REFERENCES domain_event (id)
        ON DELETE CASCADE,

    FOREIGN KEY (fact_id)
        REFERENCES fact (id)
);


-- ============================================================
-- Event subtype: direct fact availability change
-- ============================================================

-- RESTORED does not create a restored status effect.
-- It normally resolves one or more existing availability effects.
CREATE TABLE fact_availability_change_event (
    event_id            INTEGER PRIMARY KEY,
    fact_id             INTEGER NOT NULL,

    availability_change TEXT NOT NULL
        CHECK (
            availability_change IN (
                'RETIRED',
                'SUSPENDED',
                'RESTORED'
            )
        ),

    FOREIGN KEY (event_id)
        REFERENCES domain_event (id)
        ON DELETE CASCADE,

    FOREIGN KEY (fact_id)
        REFERENCES fact (id)
);


CREATE INDEX ix_fact_availability_event_fact
    ON fact_availability_change_event (fact_id);


-- ============================================================
-- Event subtype: manual staleness request
-- ============================================================

CREATE TABLE fact_staleness_requested_event (
    event_id    INTEGER PRIMARY KEY,
    fact_id     INTEGER NOT NULL,

    FOREIGN KEY (event_id)
        REFERENCES domain_event (id)
        ON DELETE CASCADE,

    FOREIGN KEY (fact_id)
        REFERENCES fact (id)
);


CREATE INDEX ix_fact_staleness_requested_fact
    ON fact_staleness_requested_event (fact_id);


-- ============================================================
-- Event subtype: key-component availability change
-- ============================================================

CREATE TABLE key_component_availability_change_event (
    event_id            INTEGER PRIMARY KEY,
    key_component_id    INTEGER NOT NULL,

    availability_change TEXT NOT NULL
        CHECK (
            availability_change IN (
                'RETIRED',
                'SUSPENDED',
                'RESTORED'
            )
        ),

    FOREIGN KEY (event_id)
        REFERENCES domain_event (id)
        ON DELETE CASCADE,

    FOREIGN KEY (key_component_id)
        REFERENCES key_component (id)
);


CREATE INDEX ix_key_component_availability_event_component
    ON key_component_availability_change_event (key_component_id);


-- ============================================================
-- Event subtype: whole natural-key availability change
-- ============================================================

CREATE TABLE natural_key_availability_change_event (
    event_id            INTEGER PRIMARY KEY,
    natural_key_id      INTEGER NOT NULL,

    availability_change TEXT NOT NULL
        CHECK (
            availability_change IN (
                'RETIRED',
                'SUSPENDED',
                'RESTORED'
            )
        ),

    FOREIGN KEY (event_id)
        REFERENCES domain_event (id)
        ON DELETE CASCADE,

    FOREIGN KEY (natural_key_id)
        REFERENCES natural_key (id)
);


CREATE INDEX ix_natural_key_availability_event_key
    ON natural_key_availability_change_event (natural_key_id);


-- ============================================================
-- Base effects
-- ============================================================

-- Effect type is determined by the effect subtype table.
CREATE TABLE effect (
    id                  INTEGER PRIMARY KEY,
    cause_event_id      INTEGER NOT NULL,
    target_fact_id      INTEGER NOT NULL,

    -- Present when this effect was propagated from another effect.
    parent_effect_id    INTEGER,

    -- Present when this effect affected the target through a
    -- particular runtime binding.
    through_binding_id  INTEGER,

    created_at          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,

    FOREIGN KEY (cause_event_id)
        REFERENCES domain_event (id),

    FOREIGN KEY (target_fact_id)
        REFERENCES fact (id),

    FOREIGN KEY (parent_effect_id)
        REFERENCES effect (id),

    FOREIGN KEY (through_binding_id)
        REFERENCES binding (id),

    CHECK (
        parent_effect_id IS NULL
        OR parent_effect_id <> id
    )
);


CREATE INDEX ix_effect_cause_event
    ON effect (cause_event_id);


CREATE INDEX ix_effect_target_fact
    ON effect (target_fact_id);


CREATE INDEX ix_effect_parent
    ON effect (parent_effect_id);


CREATE INDEX ix_effect_binding
    ON effect (through_binding_id);


-- ============================================================
-- Effect subtype: supersession
-- ============================================================

-- effect.target_fact_id is the superseded fact.
CREATE TABLE supersession_effect (
    effect_id              INTEGER PRIMARY KEY,
    replacement_fact_id    INTEGER NOT NULL,

    FOREIGN KEY (effect_id)
        REFERENCES effect (id)
        ON DELETE CASCADE,

    FOREIGN KEY (replacement_fact_id)
        REFERENCES fact (id)
);


CREATE INDEX ix_supersession_effect_replacement
    ON supersession_effect (replacement_fact_id);


-- ============================================================
-- Effect subtype: automatic binding rebind
-- ============================================================

-- effect.target_fact_id is the consumer fact.
-- effect.through_binding_id identifies the binding being rerouted.
CREATE TABLE binding_rebind_effect (
    effect_id              INTEGER PRIMARY KEY,
    superseded_fact_id     INTEGER NOT NULL,
    replacement_fact_id    INTEGER NOT NULL,

    FOREIGN KEY (effect_id)
        REFERENCES effect (id)
        ON DELETE CASCADE,

    FOREIGN KEY (superseded_fact_id)
        REFERENCES fact (id),

    FOREIGN KEY (replacement_fact_id)
        REFERENCES fact (id),

    CHECK (
        superseded_fact_id <> replacement_fact_id
    )
);


CREATE INDEX ix_binding_rebind_superseded_fact
    ON binding_rebind_effect (superseded_fact_id);


CREATE INDEX ix_binding_rebind_replacement_fact
    ON binding_rebind_effect (replacement_fact_id);


-- ============================================================
-- Effect subtype: availability
-- ============================================================

CREATE TABLE availability_effect (
    effect_id       INTEGER PRIMARY KEY,

    availability    TEXT NOT NULL
        CHECK (
            availability IN (
                'RETIRED',
                'SUSPENDED'
            )
        ),

    FOREIGN KEY (effect_id)
        REFERENCES effect (id)
        ON DELETE CASCADE
);


CREATE INDEX ix_availability_effect_value
    ON availability_effect (availability);


-- ============================================================
-- Effect subtype: staleness
-- ============================================================

-- No additional payload is currently required.
CREATE TABLE staleness_effect (
    effect_id    INTEGER PRIMARY KEY,

    FOREIGN KEY (effect_id)
        REFERENCES effect (id)
        ON DELETE CASCADE
);


-- ============================================================
-- Effect supersession
-- ============================================================

-- Used when a later historical transition makes an earlier
-- transition no longer current.
--
-- Example:
--     rebind A1 -> A2
--     rebind A2 -> A3
--
-- The second rebind supersedes the first rebind effect.
-- The first effect remains historically true.
CREATE TABLE effect_supersession (
    id                      INTEGER PRIMARY KEY,
    superseded_effect_id    INTEGER NOT NULL UNIQUE,
    superseding_effect_id   INTEGER NOT NULL,
    created_at              TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,

    FOREIGN KEY (superseded_effect_id)
        REFERENCES effect (id),

    FOREIGN KEY (superseding_effect_id)
        REFERENCES effect (id),

    CHECK (
        superseded_effect_id <> superseding_effect_id
    )
);


CREATE INDEX ix_effect_supersession_successor
    ON effect_supersession (superseding_effect_id);


-- ============================================================
-- Effect resolutions
-- ============================================================

-- Used for effects that represent continuing conditions:
--
--     availability effects
--     staleness effects
--
-- resolution_event_id identifies the root event that caused the
-- resolution.
--
-- resolution_effect_id optionally identifies the specific effect
-- that performed the resolution, such as an equivalent rebind.
CREATE TABLE effect_resolution (
    id                      INTEGER PRIMARY KEY,
    resolved_effect_id      INTEGER NOT NULL UNIQUE,
    resolution_event_id     INTEGER NOT NULL,
    resolution_effect_id    INTEGER,
    resolved_at             TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,

    FOREIGN KEY (resolved_effect_id)
        REFERENCES effect (id),

    FOREIGN KEY (resolution_event_id)
        REFERENCES domain_event (id),

    FOREIGN KEY (resolution_effect_id)
        REFERENCES effect (id),

    CHECK (
        resolution_effect_id IS NULL
        OR resolution_effect_id <> resolved_effect_id
    )
);


CREATE INDEX ix_effect_resolution_event
    ON effect_resolution (resolution_event_id);


CREATE INDEX ix_effect_resolution_effect
    ON effect_resolution (resolution_effect_id);
