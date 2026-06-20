# Plan 11: Future history model

This is explicitly not part of the first implementation.

## Goal

Store the entire history of document and workflow-state changes, not just the
current state.

## Intended model

Instead of replacing current rows, append history rows. Queries should select
the latest addition for a document ID or logical key.

Examples:

- latest document metadata for a document ID
- latest classification for an image document
- latest thesis link for a document
- latest package member set for a zip package

## Design pressure on v1

The v1 design should avoid exposing assumptions that make this difficult:

- do not expose EF entities as domain models
- do not require physical table rows to be unique forever for all logical facts
- keep current-state reads behind repositories/loaders
- keep domain code focused on projected current state

## Later questions

- whether history rows need explicit superseded markers
- how to query latest package member sets efficiently
- whether generated document versions should keep separate file paths
- whether old generated files should remain on disk

