# Plan 04: Thesis workbook import

## Goal

Parse the thesis workbook and persist students, teachers, theses, aliases, and
name remaps.

## Behavior

The application function should:

- read the workbook as input data; do not register the workbook as a document in
  v1
- parse thesis rows
- upsert students
- upsert teachers
- upsert theses
- persist aliases used by matching
- persist name remaps used by the thesis parser

Aliases and remaps are required before matching operations run.

## Questions to settle during implementation

- how to represent Romanian/Russian/English thesis names

## Decisions

- Persist ScheduleLib names as merged strings.
- Parse persisted names back with `NameHelper.Parse`.
- If duplicate thesis rows are imported, log with `ILogger<>` and let the latest
  row win for v1.
- Configure Microsoft logging to output to console.

## Tests

Cover:

- parsing a small workbook fixture
- rerunning import without duplicates
- updating an existing thesis row
- alias/remap projection into the name matcher
