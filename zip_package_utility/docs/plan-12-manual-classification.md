# Plan 12: Manual classification

## Goal

Allow the user to manually classify or correct scanned page image
classifications.

## Behavior

The CLI should be only an adapter. It should parse document IDs or paths and
classification values, then call a reusable application function.

The application function should:

- validate that supplied documents are scanned page images
- accept explicit classification data
- write/update `image_classifications`
- mark classification as manual
- store classification timestamp
- trigger the same dirtying/invalidation behavior as automatic classification
  changes
- return successful per-document results and add failures to the explicit
  `ErrorSink`

## Open decisions

- Should manual classification include thesis assignment directly, or only page
  type/language/name/title data?

## Tests

Cover:

- manual classification by document ID
- manual classification by path
- manual classification records source and timestamp
- invalid document type rejected
- manual update invalidates dependent packages
- source-change OCR overwrites manual classification
- explicit manual OCR rerun overwrites existing classification
- errors are added to the explicit sink and failed documents are absent from
  successful results
