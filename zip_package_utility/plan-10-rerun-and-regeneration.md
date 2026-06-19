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

For packages, `package_members` provides the exact input set used during the
last generation.

## Tests

Cover:

- rerun classification for one image
- rerun split for one scanned PDF
- rerun package generation for one student/thesis
- invalid document type rejected
- dependent package marked stale
