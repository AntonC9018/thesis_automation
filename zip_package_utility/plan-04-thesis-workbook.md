# Plan 04: Thesis workbook import

## Goal

Parse the thesis workbook and persist students, teachers, theses, aliases, and
name remaps.

## Behavior

The application function should:

- register the workbook as a document if needed
- parse thesis rows
- upsert students
- upsert teachers
- upsert theses
- persist aliases used by matching
- persist name remaps used by the thesis parser

Aliases and remaps are required before matching operations run.

## Questions to settle during implementation

- exact natural key for a student
- exact natural key for a teacher
- whether thesis identity is student-based, title-based, or workbook-row-based
- how to represent Romanian/Russian/English thesis names

## Tests

Cover:

- parsing a small workbook fixture
- rerunning import without duplicates
- updating an existing thesis row
- alias/remap projection into the name matcher
