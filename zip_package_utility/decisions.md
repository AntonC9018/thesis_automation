# Cross-cutting decisions and open questions

This document records domain contracts that cannot be reliably inferred from
the current proof-of-concept code. Later implementation steps should not invent
answers to these questions silently.

## Document type taxonomy

The schema stores both `document_type` and `format_extension`.

`document_type` is semantic. `format_extension` is the byte format.

Things to define before schema implementation:

- exact `DocumentType` enum names
- which types can be source inputs
- which types can be generated outputs
- which formats are valid for each type
- whether invalid type/format combinations are assertions or validation errors

Open questions:

- Should `original thesis document` be one type that can have format `pdf`, or
  should `original thesis PDF` be a distinct type?
- Should `aviz` and `formular` mean source office documents, scanned images,
  package buckets, or separate document types for each role?
- Should `thesis workbook` be a document type even if it is also configuration
  input?

## Natural keys

Persistence needs stable logical keys for reruns.

Things to define:

- student natural key
- teacher natural key
- thesis natural key
- alias natural key
- name remap natural key

Open questions:

- Is a student identified by normalized name, workbook row identity, group plus
  name, or something else?
- Is a thesis identified by student, title, workbook row, or student plus
  thesis type/year?
- Can one student have multiple theses in the same database?
- Can one teacher name map to multiple display forms or qualifications?

## Configured roots

Base paths store filesystem roots and tags. The current code passes roots as CLI
arguments, but persistent commands need a stable model.

Things to define:

- whether configured roots are stored only as `base_paths` or in a separate
  configuration table
- whether a configured root has a friendly name
- how document type and format are assigned for files discovered under a root
- whether empty roots are expected and should remain visible in UI/results

Open questions:

- Should all import roots be persisted in the database, or only roots that have
  produced documents?
- Can one physical path be reused with different tags?

## File metadata

The database should store enough metadata to report existence and detect basic
changes.

Candidate v1 metadata:

- `exists_on_disk`
- `last_seen_utc`
- `last_checked_utc`
- `file_size_bytes`
- `modified_utc`

Deferred metadata:

- content hash
- producer version
- source operation run ID

Open questions:

- In v1, does a size/mtime change make a source document stale?
- Should generated documents store producer information even before full
  history exists?

## Staleness rules

Generated documents may be marked stale when source documents or workflow facts
change.

Things to define:

- which source changes mark split images stale
- which OCR classification changes mark packages stale
- which thesis assignment changes mark packages stale
- whether missing source files mark dependents stale or just unbuildable
- when stale state becomes clean

Open questions:

- If a source file's size/mtime changes, should every dependent generated file
  be marked stale immediately?
- If classification changes from one known type to another, should the package
  be regenerated automatically or only marked stale?

## Dependency tables and relation tables

The system will use multiple relationship concepts:

- generic `document_relations`
- generic `base_path_relations`
- typed workflow tables such as `split_pages`
- `document_thesis_links`
- `package_members`
- `document_dependents`

Write rules to define:

- which operation writes each relation/table
- whether generic relations are always written alongside typed facts
- whether `document_dependents` is derived from other tables or explicitly
  persisted
- how stale dependents are discovered

Open questions:

- Should `document_dependents` include only generated documents, or can it also
  include workflow facts that need recomputation?
- Should package staleness be computed from `package_members` only, or should
  packages also have explicit `document_dependents` rows?

## Package composition

Package generation must be deterministic from persisted state.

Things to define:

- required package inputs
- optional package inputs
- exact ordering of pages inside generated PDFs
- how to pick one page when multiple pages match the same bucket
- skip reason strings or structured skip reason enum
- whether package output path is stable across reruns

Open questions:

- If multiple aviz/formular/declaration pages are assigned to a thesis, should
  the package use the first by split page order, all pages, or treat it as an
  ambiguity?
- If a package is regenerated, should the existing zip file path be overwritten
  or should a new generated document/path be created?
- Should a package row exist for skipped packages, or only for successfully
  written zip files?

## Page image generation

Splitting scanned PDFs creates scanned page image documents.

Things to define:

- output path naming
- whether reruns reuse the same image document rows
- whether stale output files are overwritten
- whether old generated files remain on disk
- how page number maps to document identity
- how changing output image format affects existing image documents

Open questions:

- Should image document identity be based on source PDF plus page number, output
  path, or generated document ID only?
- If the image format changes from `png` to `jpg`, is that a new document or the
  same semantic document with updated `format_extension` and path?

## Matching policy

Matching currently exists in code, but persistence needs explicit behavior.

Things to define:

- score thresholds
- ambiguity threshold
- how aliases and name remaps participate
- whether old links are replaced when a better match appears
- how conflicts are reported
- whether manual links override automatic matching

Open questions:

- Should ambiguous matches be persisted as failed match facts, or only emitted
  in operation results?
- Should manual document-to-thesis links be protected from automatic reruns?

## Operation result model

Application functions should return structured results rather than only writing
to console.

Things to define:

- summary counters
- per-document result rows
- skip reasons
- validation errors
- warnings
- generated document IDs

Open questions:

- Should operation results be persisted, returned only to callers, or both?
- Should skip reasons be strings for now or typed enums?

## Error policy

The codebase favors assertions for invariants, not defensive programming.

Things to define:

- invariant violations that should assert/fail fast
- expected runtime conditions that should return skipped results
- user input validation failures
- IO failures that should abort the operation

Open questions:

- Should one missing file abort an all-documents operation, or only skip that
  document?
- Should a corrupt PDF abort the whole operation or produce a per-document
  failure result?

## Persistence boundary

The domain should not expose persistence implementation details.

Things to define:

- whether EF Core is the chosen v1 data-access implementation
- whether raw SQL is allowed inside `ThesisReview.DataAccess.Sqlite`
- how schema initialization is performed
- where EF-generated types live if EF database-first is used
- repository/service interfaces exposed by `ThesisReview.DataAccess.Abstractions`

Open questions:

- Is EF Core definitely preferred for v1, or should the first implementation
  use direct SQLite access and add EF only if useful?
- Should schema changes be represented as SQL scripts, EF migrations, or both?

## Current-state vs future-history compatibility

V1 stores current state. Later, the database should store append-only history
and read the latest addition by document ID or logical key.

V1 requirements:

- hide current-state queries behind repositories/loaders
- keep EF entities internal if EF is used
- do not expose assumptions that every logical fact has one physical row forever
- keep operation code working against projected current state

Open questions:

- Should v1 table names already leave room for future history tables, or should
  history be added with separate parallel tables later?
- Should current-state rows include timestamps/source operation IDs now to make
  migration to history easier?

## Test policy

New persistence-backed behavior should add automated tests.

Required categories:

- persistence mapping tests
- `DocumentDb` projection tests
- application function tests for every operation exposed by the CLI
- CLI adapter tests for argument parsing and wiring
- idempotent rerun tests
- missing-file tests
- validation tests for explicit document IDs and paths
- staleness/regeneration tests

Open questions:

- Should tests use real SQLite files, in-memory SQLite, or both?
- What fixture strategy should be used for PDFs, page images, and workbook
  files?

## Transactions and concurrency

V1 defers unit-of-work design and concurrent command execution.

Still required in v1:

- individual operation reruns are idempotent
- uniqueness constraints prevent accidental duplicate current-state rows
- operation results expose partial failures clearly

Open questions:

- Should each top-level operation use one transaction even before full
  unit-of-work design?
- Should long-running operations such as OCR write partial progress, or only
  write at the end?

