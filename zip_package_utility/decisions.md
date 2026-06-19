# Cross-cutting decisions and remaining questions

This document records domain contracts that cannot be reliably inferred from
the current proof-of-concept code. Later implementation steps should not invent
answers to the remaining questions silently.

## Document type taxonomy

The schema stores both `document_type` and `format_extension`.

`document_type` is semantic. `format_extension` is the byte format. Document
type is derived from the document's base path tag, except for tags that are not
specific enough to imply a type.

Document types for v1:

- `OriginalThesisDocument`: derived from `BasePathTag.ThesisPdf`; currently only
  format `pdf` is supported by the code.
- `ScannedSourceDocument`: derived from `BasePathTag.ScannedPdf`; currently only
  format `pdf` is supported by the split operation.
- `ScannedPageImage`: derived from the scanned image output base path tag.
  Conceptually this tag is `ScannedImage`; existing code may still call it
  `ScannedPng` until the enum is renamed. Current generated files may be `png`,
  but the type also allows future image formats such as `jpg` or `jpeg`.
- `Aviz`: derived from `BasePathTag.Aviz`; a thesis review document.
- `Formular`: derived from `BasePathTag.Formular`; a form filled in after the
  antiplagiarism report.
- `AntiplagiarismReport`: derived from `BasePathTag.AntiplagiatReports`.
- `Temp`: derived from `BasePathTag.Temp` when temporary documents need to be
  registered.
- `ZipPackage`: derived from `BasePathTag.ZipPackage`.

`BasePathTag.Mixed` does not imply automatic import of child documents because
the system cannot infer a single document type for files under it.

`BasePathTag.Service` is not a normal source/output document category for this
iteration.

The thesis workbook is not a document type for this iteration. It is imported
as data through an application function.

Invalid type/format combinations must not be produced by normal code. If they
are found while reading the database, treat the database file as tampered with
or corrupt: report the invalid row and ignore it instead of letting it enter the
domain model.

## Natural keys

Persistence needs stable logical keys for reruns.

V1 decisions:

- Student natural key: student name, after the configured name remapping.
- Teacher natural key: teacher name, after the configured name remapping.
- Thesis natural key: student ID.
- Name remap natural key: teacher ID plus target teacher name.
- Student aliases link to the student/person they belong to.

Names should use the existing ScheduleLib name model. Persist names as one
merged string representation. When loading from persistence, parse the stored
value back with `NameHelper.Parse`.

For this iteration the key should use the simple name value currently used by
the parsed thesis data. Future versions may include group in the student key.

Assume one SQLite database per year. A student should not have multiple theses
in one database. If duplicate theses are imported anyway, treat that as bad
input and use the latest imported/current row for v1. Log this with
`ILogger<>`; do not add an `ErrorSink` error for v1.

A teacher should not map to multiple people. Different wording/display forms in
the thesis data are acceptable for this iteration and should be handled through
name remapping and aliases.

## Configured roots

Base paths store filesystem roots and tags. A separate configuration table
should track the currently selected root values.

V1 decisions:

- There may be multiple base paths for the same category.
- Every configured root should be persisted, even if it is empty or later
  deleted from disk.
- Empty and deleted roots are valid state and should remain visible to callers.
- Friendly names for configured roots are not needed in v1, but should remain a
  future option.
- Document type and format are assigned from the base path tag and operation
  input/producer, not inferred from file path extension.
- A physical path cannot be reused with multiple specific tags. If that is
  needed, use `BasePathTag.Mixed`; files under a mixed path are not
  automatically reimported in v1 because their document type is ambiguous.

Remaining questions:

- What should the configuration table be named, and should it store only
  selected roots or also historical/unselected roots?

## File metadata

The database should store enough metadata to report existence and detect basic
changes.

Candidate v1 metadata:

- `exists_on_disk`
- `last_seen_utc`
- `last_checked_utc`
- `file_size_bytes`
- `modified_utc`

V1 decisions:

- Normal flow assumes source files do not change after registration.
- If a source file size or modified timestamp change is detected, mark the
  dependent chain dirty.
- Generated documents do not need separate producer information in v1. Producer
  is implied by dependencies.

Deferred metadata:

- content hash
- producer version
- source operation run ID

Remaining questions:

- Should size/mtime changes be checked on every operation, or only by an
  explicit refresh/import operation?

## Staleness rules

Generated documents may be marked stale when source documents or workflow facts
change.

V1 decisions:

- Split images are not made stale by name-remap or classification changes.
- If a source document size/mtime change is detected, mark the whole dependent
  chain dirty.
- OCR text changing is not itself the important event; the important event is
  whether classification or thesis assignment changes.
- If a classification change causes a different package composition or a
  different thesis assignment, the package is invalid.
- If a source file is missing and an output was already generated, the existing
  output document can remain. If the source file is missing before the output
  exists, refuse to create the output document.
- Stale state becomes clean when the document is proven to be up to date by the
  operation that owns it.

Name-remap changes can change which student a page or thesis maps to. The
complete invalidation rules for remap changes are intentionally deferred until
the relevant matching and package-generation code is being implemented.

Remaining questions:

- For name-remap changes, which existing assignments/packages should be marked
  dirty without over-invalidating everything?
- Should stale/dirty be one flag in v1, or should there be separate states for
  "stale but buildable" and "dirty/unbuildable"?

## Dependency tables and relation model

Persist `document_dependents`. Do not persist generic `document_relations` in
SQLite for v1.

`RelatedDocuments` should be reconstructed as a read-only domain projection from
persisted state, including dependencies and typed workflow tables.

`DocumentDependencies` is the new mutable abstraction for recording dependency
relationships.

V1 decisions:

- `document_dependents` is explicitly persisted.
- Document staleness is computed from `document_dependents`.
- Packages should have explicit dependency rows for the documents they depend
  on. `package_members` records the exact inputs used for the last generation,
  but staleness should not rely on package members alone.
- `split_pages`, `document_thesis_links`, `image_classifications`, and
  `package_members` are workflow data, not documents.
- `document_dependents` should relate documents to generated documents. It
  should not point to workflow fact rows.

Workflow facts can still cause document staleness. Example: if an
`image_classifications` row changes and that changes assignment/package
composition, the operation should mark affected package documents dirty through
`document_dependents`.

Remaining questions:

- When an owner operation recomputes its outputs, should it delete and rewrite
  all dependency rows it owns, or should it update only the changed rows?

## Package composition

Package generation must be deterministic from persisted state.

Things to define during package implementation:

- required package inputs
- optional package inputs
- exact ordering of pages inside generated PDFs
- deterministic implementation of "latest" when multiple pages match the same
  bucket
- skip reason records

V1 decisions:

- A package is a generated document.
- If a package is invalidated by changed classification/assignment, it must be
  regenerated before it is considered current.
- `package_members` records the document set used for the last successful
  generation.
- If multiple aviz/formular/declaration pages are assigned to a thesis, use the
  latest one for v1.
- Regenerated packages overwrite the same zip path.
- Skipped packages do not get package document rows.

Remaining questions:

- If the package implementation needs persisted timestamps to define "latest",
  which table should own that timestamp: classification rows,
  document-to-thesis links, or both?

## Page image generation

Splitting scanned PDFs creates scanned page image documents.

Things to define during split implementation:

- output path naming
- whether reruns reuse the same image document rows
- whether stale output files are overwritten
- whether old generated files remain on disk
- how changing output image format affects existing image documents

V1 decisions:

- For a given generated image format, page image identity is source PDF document
  plus source page number.
- Changing the generated image format creates a new document.
- Generated image paths are implementation details. Reruns may reuse the same
  path or write a fresh path, including GUID-based directories, as long as the
  persisted document row is updated to point at the current file.
- No domain or workflow code should infer source PDF, page number, generated
  format, or page order from the generated image path.
- The logical uniqueness key for split outputs is source PDF document, source
  page number, and generated image format. The path is not part of that logical
  identity.

## Classification and manual classification

Automatic OCR classification writes `image_classifications`.

Manual classification must also be supported. For v1, provide a CLI adapter
that lets the user classify or correct a scanned page image manually, but keep
the actual operation in a reusable application function.

V1 decisions:

- Manual classification uses the same UI/logic separation as all other
  operations.
- Manual classification must be able to update classification data for specific
  image document IDs or paths.
- Manual classification changes should trigger the same dirtying/invalidation
  behavior as automatic classification changes.
- `image_classifications` should store classification source, at least OCR vs
  manual, and a timestamp.
- OCR classification is timestamped.
- OCR should not rerun automatically unless source changes require it.
- If the source document changes and OCR is rerun because of that source change,
  the OCR result may overwrite a manual classification.
- If OCR is explicitly rerun manually, that OCR result overwrites the existing
  classification, including a manual classification.

## Matching policy

Matching currently exists in code, but persistence needs explicit behavior.

V1 decisions:

- Use the existing matching thresholds unless a step explicitly changes them.
- Aliases and name remaps participate before matching writes links.
- Old links may be replaced when the latest import/match produces a different
  current result.
- Manual links/classifications should be considered during the manual
  classification/linking step.

Remaining questions:

- Should ambiguous matches be persisted as failed match facts, or only emitted
  in operation results/errors?
- Should manual document-to-thesis links be protected from automatic reruns?

## Operation result and error model

Application functions should use `ErrorSink` for errors and return successful
per-document results for documents that did not fail.

Error sinks must be passed explicitly as parameters. They must not come from DI.
This is required because callers may pass different sink implementations or
wrappers later.

Use the existing pattern from `aviz_gen` and `ThesisReview`:

- create an `ErrorSink` at the batch/application boundary
- pass it explicitly into services
- let services add errors with document IDs, student IDs, or other context
- process only results for documents that did not fail
- at the end of the operation sequence, report errors through `ErrorPresenter`

Recommended workflow:

1. Pass documents and an explicit sink to the service.
2. Get back results for documents that did not fail.
3. By construction, only continue with successful documents.
4. At the end of all operations, present all errors.

When running an operation for all documents:

1. Find documents matching the operation criteria.
2. Filter out documents that already have errors in the sink.
3. Run the operation for the remaining document IDs.

Add an `IDocumentError` interface with a `DocumentId` property if it reduces
duplication when filtering failed documents. Existing errors with document
context should be updated to implement it when useful.

All current errors are critical for their associated document. If an output
document has an error, it should not be emitted as a successful result.

Use wrapped error sinks for services that can only produce a small set of error
types. Prefer small `readonly record struct` wrappers around `ErrorSink` with
typed `Add` methods.

If multiple error types share a context with more than one parameter, wrap that
context in a helper. The wrapped sink can expose a method returning the helper,
and the helper fills the shared context when adding errors.

`ErrorScope` is not expected to be needed for this iteration.

Use `ILogger<>` for progress and diagnostic logging that is not an operation
error. Configure Microsoft logging to output to console in the CLI host.

Remaining questions:

- Should skip reasons be represented as errors, structured non-error results,
  or both?
- Should operation summaries be returned separately from `ErrorSink`, or derived
  from results plus errors?

## Error policy

The codebase favors assertions for invariants, not defensive programming.

V1 decisions:

- Invalid persisted rows caused by database tampering should be reported and
  ignored on database read.
- Missing files are expected runtime conditions and should produce per-document
  errors or skipped results, not corrupt the registry.
- A single missing/corrupt document should not necessarily abort an all-document
  batch. It should fail that document and allow the batch to continue when the
  operation can safely continue.

Remaining questions:

- Which IO failures are per-document failures and which abort the whole
  operation?
- Should corrupt PDFs be represented by a dedicated error type per operation or
  a shared document-read error?

## Persistence boundary

The domain should not expose persistence implementation details.

V1 decisions:

- Try EF Core for v1.
- EF Core must remain an implementation detail of
  `ThesisReview.DataAccess.Sqlite`.
- EF-generated types stay inside the SQLite project.
- Domain code talks to repositories/loaders from
  `ThesisReview.DataAccess.Abstractions`, not EF entities.
- Schema changes are represented as versioned SQL migrations. EF migrations are
  not the source of truth for v1 because the intended flow is database-first EF
  with rescaffolding after schema changes.
- Application startup should be able to migrate an older local SQLite database
  using the bundled SQL migrations before normal repositories/loaders run.
- Migration scripts should not rely on the latest scaffolded EF model being
  valid for the old database shape being migrated.
- Raw SQL is allowed inside `ThesisReview.DataAccess.Sqlite` for migrations,
  queries, and schema operations that EF makes awkward. Keep it behind the data
  access abstraction boundary.

## Current-state vs future-history compatibility

V1 stores current state. Later, the database should store append-only history
and read the latest addition by document ID or logical key.

V1 requirements:

- hide current-state queries behind repositories/loaders
- keep EF entities internal if EF is used
- do not expose assumptions that every logical fact has one physical row forever
- keep operation code working against projected current state

Remaining questions:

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
- error-sink filtering and reporting tests
- manual classification tests

Remaining questions:

- Should tests use real SQLite files, in-memory SQLite, or both?
- What fixture strategy should be used for PDFs, page images, and workbook
  files?

## Transactions, concurrency, and progress

V1 defers full unit-of-work design and concurrent command execution.

Still required in v1:

- individual operation reruns are idempotent
- uniqueness constraints prevent accidental duplicate current-state rows
- operation results expose partial failures clearly
- operations may leave partially updated state if interrupted; a later rerun
  should repair the affected current-state rows
- normal successful operations should avoid marking generated documents clean
  before their current metadata, dependencies, and package members have been
  written
- long-running operations should log progress as they go

Deferred:

- Detailed transaction boundaries are deferred.
- Partial-progress persistence for long-running operations is deferred.
