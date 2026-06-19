# Plan 06: Split scanned PDFs

## Goal

Split scanned PDF documents into registered scanned page image documents.

## Behavior

The application function should:

- select scanned PDF documents
- skip missing files
- ensure scanned image output base path exists
- generate page images
- register each image document
- store the generated image format in the document row
- persist `split_pages`
- persist dependencies between source PDF and generated images
- add base path relations between source and output roots

Page image identity is source PDF document plus source page number. Changing the
generated image format creates a new document.

## Page numbers

Persist source page numbers. They are the stable mapping between a source PDF
and generated images.

Do not rely only on generated filenames or document IDs to infer page order.

## Rerun behavior

For a source PDF, determine whether clean split outputs already exist. If not,
regenerate the missing or stale outputs.

## Tests

Cover:

- one PDF split into multiple images
- generated image format persisted independently from path extension
- changed image format creates a new document
- page number persistence
- rerun without duplicate image rows
- missing source PDF skipped
- stale output regenerated
