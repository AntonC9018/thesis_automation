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
- write the zip file, overwriting the existing package path on regeneration
- update package document metadata
- replace package members for the generated package
- mark the package clean

Detailed transaction boundaries are deferred for v1. Still, the normal
successful write order should not mark a package clean before its current file,
metadata, dependency rows, and package members have been written. If the process
is interrupted and leaves partial state, a later rerun should repair the
package/member/dependency state.

## Package membership

`package_members` records the documents that were used to build the current zip.
It is required to determine whether the package is still current after a source
document or classification changes.

Skipped packages do not get package document rows. If multiple
aviz/formular/declaration pages are assigned to a thesis, use the latest one for
v1.

## Tests

Cover:

- package generated from persisted state
- missing required input skips package
- skipped package does not create a package row
- package members are persisted
- rerun updates package members without duplicates
- rerun overwrites the same zip path
- stale package becomes clean after regeneration
