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
- update classification source, timestamp, and current status
- mark dependent generated documents dirty if classification changes package
  composition or thesis assignment

OCR classification is timestamped. OCR should not rerun automatically unless a
source document change requires it. If OCR is rerun because the source document
changed, it may overwrite a manual classification. If OCR is explicitly rerun
manually, it overwrites the existing classification.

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
- OCR timestamp/source persistence
- rerun without duplicate rows
- source-change OCR can overwrite manual classification
- explicit manual OCR rerun overwrites existing classification
- changed classification invalidates dependents
- missing image skipped
