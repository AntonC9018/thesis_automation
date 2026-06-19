# Plan 00A: Current classifier smoke test and build baseline

## Goal

Before changing persistence or the domain model, establish a known-good baseline
for the current proof-of-concept `PackUpZips` flow against the local documents
currently present under `zip_package_utility/data`.
All documents must pass the full pipeline and have zips produced for them.

Do not start the SQLite rewrite, do not reshape the domain model.

If this step fails after the build fixes below, fix the current
classifier/data-path behavior before starting step 00B or any SQLite-backed
workflow steps.

## Local preconditions

Dependencies are present already, assume the run command will work.

`PackUpZips` currently uses `clean: false` for both generated image and package
output base paths. Therefore, filesystem contents may include stale files from
earlier runs. Use the console summary as the authoritative acceptance signal.

## Verification

```bash
dotnet run -- PackUpZips --ThesisPdfPaths data/thesis-pdfs --ScannedPdfPaths data/scanned --ScannedPngPaths output --OutputDir zip-output --ThesisExcelPath data/theses.xlsx
```

Make sure each included thesis is matched with a scan if the corresponding scan is present.
I'm 99% sure they are all present in the sources. 
Report back if you won't find it.


Known accepted skips for this local subset include:

- many workbook students skipped with `no matched original thesis PDF`, because
  the local thesis PDF directory is only a subset of the workbook;
- some matched thesis students skipped for missing scanned-package requirements
  such as declaration or aviz pages.


- `Prenume NumeNou` unmatched in the workbook matcher. She has a thesis in the source (she changed last name to NumeNou from NumeVechi)

## Tests

The required validation is the build plus the manual `PackUpZips` smoke command above.
