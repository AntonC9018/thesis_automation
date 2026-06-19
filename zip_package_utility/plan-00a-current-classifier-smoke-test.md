# Plan 00A: Current classifier smoke test

## Goal

Before changing persistence or the domain model, verify that the current
proof-of-concept classifier still works for the documents currently present in
the repository.

This step establishes a known-good baseline for the existing `PackUpZips` flow.
If this fails, fix the current classifier/data-path behavior before starting the
SQLite-backed rewrite steps.

## Manual verification

Run this command from the `zip_package_utility` project directory:

```bash
dotnet run -- PackUpZips --ThesisPdfPaths data/thesis-pdfs --ScannedPdfPaths data/scanned --ScannedPngPaths output --OutputDir zip-output --ThesisExcelPath data/theses.xlsx
```

The command should complete without crashing and should produce package output
for the currently available data set.


## Tests

Do not add or run automatic tests for this preparation step. The required check
is the manual command above.
