# Plan 01: Data access and schema

## Goal

Create the SQLite persistence layer and v1 schema for the document registry and
workflow state.

## Projects

Add data access in separate projects:

- `ThesisReview.DataAccess.Abstractions`
- `ThesisReview.DataAccess.Sqlite`

The domain code should depend on abstractions, not EF-generated entities.

## EF Core decision

Try EF Core for v1. EF Core must remain an implementation detail of
`ThesisReview.DataAccess.Sqlite`.

Generated/scaffolded types should stay inside the SQLite project. Domain code
should use task-oriented repositories/loaders and domain projection APIs.

If using database-first EF Core, customize the T4 templates so generated output
matches the codebase style. The default templates should not define the public
domain model.

Schema changes are owned by versioned SQL migration scripts, not EF migrations.
The application startup path should migrate an older local SQLite database using
those scripts before normal data access runs. EF scaffolded types may be
regenerated from the updated database schema during development, but migration
scripts must not depend on the latest scaffolded model being valid for an older
database shape.

Raw SQL is allowed inside `ThesisReview.DataAccess.Sqlite` for migrations,
queries, and schema operations that EF makes awkward. Keep it behind the data
access abstraction boundary.

## Schema v1

Use application-assigned integer IDs.

Suggested current-state tables:

- `base_paths`
- `documents`
- `base_path_relations`
- configured roots/current config table
- `students`
- `teachers`
- `theses`
- `student_aliases`
- `name_remaps`
- `document_thesis_links`
- `split_pages`
- `image_classifications`
- `package_members`
- `document_dependents`

Do not persist generic `document_relations` as a standalone table in v1.
Reconstruct domain `RelatedDocuments` from typed workflow facts and
`document_dependents`.

Persist ScheduleLib names as merged strings and parse them back with
`NameHelper.Parse`.

## Document table

`documents` should store:

- `id`
- `base_path_id`
- `relative_path`
- `document_type`
- `format_extension`
- file metadata fields
- existence/staleness fields

`document_type` stores the semantic role of the document. `format_extension`
stores the byte format as a normalized string extension without a leading dot,
such as `pdf`, `png`, `jpg`, `jpeg`, `docx`, or `zip`.

Do not infer format from the file path extension.

## Constraints

Add uniqueness constraints for logical current-state rows. Examples:

- `base_paths.path`
- `(documents.base_path_id, documents.relative_path)`
- `split_pages.image_document_id`
- logical split output key: source document, source page number, and generated
  image format
- `image_classifications.image_document_id`
- `(package_members.zip_document_id, package_members.document_id)`

These constraints are needed even without concurrent commands because operation
reruns must be idempotent.

## Tests

Add database tests for:

- explicit insertion of ID `0`
- loading rows with application-assigned IDs
- persistence mappings between SQLite rows and domain types
- format stored independently from path extension
- uniqueness constraints
- migrating an older SQLite schema version with SQL migrations
- upsert/ensure behavior
- missing file rows remaining valid
- invalid persisted type/format rows are reported and ignored during projection
