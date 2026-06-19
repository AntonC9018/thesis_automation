# Plan 08: Assign pages to theses

## Goal

Use image classification data and thesis/person data to link scanned page images
to theses.

## Behavior

The application function should:

- read image classifications
- match extracted student names against aliases
- write `document_thesis_links` for matched image documents
- use classification kind and language to reconstruct package buckets
- mark affected package documents stale when assignments change

## Package buckets

Do not persist a separate package bucket table unless reconstruction becomes
ambiguous.

Package buckets can be reconstructed from:

- document-to-thesis links
- image classification kind
- image classification language
- split page order

## Tests

Cover:

- title page assignment
- declaration assignment
- aviz/formular assignment
- ambiguous match writes no assignment
- assignment change marks package stale
