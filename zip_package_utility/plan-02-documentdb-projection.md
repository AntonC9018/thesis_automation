# Plan 02: DocumentDb projection

## Goal

Load SQLite current state into the in-memory domain model used by the existing
pipeline.

## Domain structures

Projection should populate:

- `DocumentDb`
- `UniquePathDocumentDb`
- read-only `RelatedDocuments` reconstructed from typed workflow facts and
  dependencies
- `RelatedPaths`
- image classification lookup
- thesis/student/package lookup data needed by later operations

## ID rules

For this iteration, document IDs are loaded so the `DocumentDb` array position
matches the document ID.

This is an implementation detail. Public APIs should not require IDs to be
dense or sequential.

Document this future direction in code comments or tests: sparse storage may be
introduced later.

## Missing rows and assertions

Use assertions for invariants. Do not add defensive fallback behavior for
corrupted rows.

Examples:

- document references an existing base path ID
- persisted relation/dependency endpoints reference known documents
- typed workflow rows reference documents with expected document types
- document format extensions map to domain file format values
- invalid persisted rows are reported and ignored instead of entering the
  domain model

## Tests

Add tests that construct a small SQLite database and verify the projected domain
state:

- base paths
- documents
- document type and file format mapping
- reconstructed document groups/`RelatedDocuments`
- base path relations
- split pages
- classifications
- document-to-thesis links
- package members
