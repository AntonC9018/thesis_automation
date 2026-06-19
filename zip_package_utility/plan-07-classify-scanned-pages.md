# Plan 07: Classify scanned pages

## Goal

Run OCR classification for scanned page image documents and persist the result.

## Behavior

The application function should:

- select scanned page image documents
- skip missing files
- run the existing OCR classifier
- persist document kind, language, orientation, extracted student name, and
  extracted thesis title
- update classification timestamp/current status
- mark dependent generated documents stale if classification changes

## Document kinds

The image classification kind should distinguish at least:

- title page
- declaration
- aviz
- formular
- none/unknown

Language remains a separate field.

## Tests

Cover:

- classification persistence
- rerun without duplicate rows
- changed classification invalidates dependents
- missing image skipped
