# Plan 09: Generate packages

## Goal

Generate zip package documents from the latest persisted domain state.

## Behavior

The application function should:

- select theses/students eligible for packaging
- query linked original thesis PDF
- query linked scanned page images
- reconstruct package buckets from image classifications
- validate required package inputs
- create or reuse the package document row
- write the zip file
- update package document metadata
- replace package members for the generated package
- mark the package clean

## Package membership

`package_members` records the documents that were used to build the current zip.
It is required to determine whether the package is still current after a source
document or classification changes.

## Tests

Cover:

- package generated from persisted state
- missing required input skips package
- package members are persisted
- rerun updates package members without duplicates
- stale package becomes clean after regeneration
