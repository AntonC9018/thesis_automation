---
status: accepted
---

# Students have their own ids

The app gives each student an id, which is the key of the student's fact. Name and group are
ordinary properties, so fixing a typo or filling in a missing group later keeps the student, and
the corrections made by hand.

## Considered Options

- **The name as the key**, as in the old code: a corrected name makes a different student, and two
  students may share a name.
- **Name and group as the key**: some rows of this year's workbook have no group yet.

## Consequences

- An import matches each row to a current student: by name and group, then by thesis title, then by
  name ignoring diacritics. A step counts only if exactly one row and one student match. A row
  without a match is a new student, and an ambiguous one is also shown to the user.
- If some rows cannot be read, the import records the others and removes nobody.
- The import is app code, not a FactsLib job, since a job cannot read its own earlier outputs.
- A student who leaves the list and later returns gets a new id, without the old corrections.
- Text is brought to one form wherever it comes in: one encoding for "ș" and "ț", and trimmed
  spaces. FactsLib compares text exactly, so otherwise a name read by OCR may not match the list.
