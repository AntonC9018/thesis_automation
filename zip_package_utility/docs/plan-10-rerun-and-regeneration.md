# Plan 10: Rerun and regeneration

## Goal

Support targeted reruns and dependent document regeneration.

## Behavior

Application functions should accept explicit document IDs or paths where useful.

Each function must validate that supplied documents have the expected type.

When a workflow fact changes, the system should use dependency data to find
affected generated documents.

Examples:

- changed image classification marks related package zip stale
- changed thesis PDF match marks related package zip stale
- changed page assignment marks related package zip stale

## Dependency table

`document_dependents` should record source document to generated document
relationships needed for invalidation.

The minimal relation is source document to dependent generated document. A
reason/kind field is not needed for v1.

Detailed transaction boundaries and partial-progress persistence are deferred
for v1. This means interrupted operations may leave partially updated state.
Reruns must be idempotent and should repair current-state rows for the targeted
documents. Long-running operations should log progress as they go.

For packages, `package_members` provides the exact input set used during the
last generation.

Domain `RelatedDocuments` should be reconstructed from workflow facts and
dependencies. Generic document relations are not persisted directly in v1.

## Tests

Cover:

- rerun classification for one image
- rerun split for one scanned PDF
- rerun package generation for one student/thesis
- invalid document type rejected
- dependent package marked stale
- failed documents are filtered using explicit `ErrorSink` context
