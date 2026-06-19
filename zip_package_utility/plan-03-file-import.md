# Plan 03: File import

## Goal

Import configured files and directories into SQLite-backed document state.

## Behavior

The import application function should:

- ensure base paths exist
- register discovered files
- store document type and format extension
- update file metadata
- update existence state
- not duplicate existing logical documents
- leave database rows for missing files intact

Empty base paths are valid and should remain stored.

## Inputs

The function should accept:

- all configured paths
- explicit paths
- explicit document IDs where appropriate

Path inputs should be normalized to absolute base paths plus relative document
paths.

Document type and format extension should come from the operation inputs or the
producer of a generated document. Do not infer format from the file path
extension.

## Output

The function writes current-state document rows and updates metadata.

It does not process bytes beyond metadata/existence checks.

## Tests

Cover:

- importing the same directory twice
- importing an empty directory
- registering a base path even when no files are found
- storing format independently from path extension
- file disappears after being registered
- file reappears after being marked missing
