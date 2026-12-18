---
status: accepted
---

# Rewrite the app on FactsLib

The app is rewritten from scratch on [FactsLib](https://github.com/AntonC9018/FactsLib), which
records what each step read and decides what must run again. The old code does not build, and is
only a reference for OCR classification, name matching and page assembly.

## Considered Options

- **Our own SQLite registry of documents, with dirty flags and dependency tables**: planned in
  detail and never built. A flag on a document cannot say which step is out of date, so changes
  spread too far, and each step has to mark what depends on it by hand.
- **The facts engine started in `zip_package_utility/Facts`**: ties the engine to one app and
  tries to translate C# rules to SQL.

## Consequences

- A correction made by hand survives a rerun of OCR, which the old plan let overwrite it.
- Each year is one FactsLib partition instead of one database.
