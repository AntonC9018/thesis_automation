# Plan 05: Thesis PDF registration and matching

## Goal

Register original thesis PDFs, extract title-page data, and link PDFs to theses.

## Behavior

The application function should:

- select thesis PDF documents
- skip missing files
- parse Romanian/Russian title pages
- persist extracted title-page data
- match parsed author names against thesis workbook data and aliases
- write `document_thesis_links`
- write dependency rows for generated documents affected by the thesis PDF link
  when needed

## Rerun behavior

Rerunning should update extracted title-page data and current links without
duplicating logical state.

If a link changes, dependent generated documents should be marked stale.

## Tests

Cover:

- missing PDF is skipped but remains registered
- title page data is persisted
- successful match writes a link
- ambiguous match does not write a link
- changed match marks dependents stale
