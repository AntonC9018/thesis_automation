# Plan 00B: Prepare domain model migration

## Goal

Prepare the current codebase for the better specified domain model before
adding SQLite persistence.

This step should reduce friction for the later persistence work without trying
to finish the database implementation. It may adjust names, document concepts,
service boundaries, or small domain APIs so the code is closer to the contracts
defined in [domain.md](domain.md) and [decisions.md](decisions.md).

## Behavior

The changes should keep the current `PackUpZips` flow runnable.

Prefer small, mechanical preparation work that makes later steps easier, such
as:

- aligning the scanned page image concept with the domain model
- making document type and file format concepts easier to separate later
- moving logic out of CLI command bodies when that is low-risk
- preserving current classifier behavior while reshaping nearby APIs

Do not start the SQLite implementation in this step.

## Manual verification

Run this command from the `zip_package_utility` project directory after the
preparation changes:

```bash
dotnet run -- PackUpZips --ThesisPdfPaths data/thesis-pdfs --ScannedPdfPaths data/scanned --ScannedPngPaths output --OutputDir zip-output --ThesisExcelPath data/theses.xlsx
```

The command should complete without crashing and should produce a zip for each of the input theses.

## Tests

Unit tests will be added in later persistence steps, and the database implementation is expected to break
or replace some current code paths.
