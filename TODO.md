# TODO

The source repository contained real thesis automation inputs and document
templates. They were intentionally removed from this repository and from its
git history.

Create fake, non-confidential replacements before adding tests or sample
workflows for these areas:

- Fake thesis workbook replacing `zip_package_utility/data/theses.xlsx`.
- Fake DOCX templates replacing the removed `ThesisReview/data/*.docx` files.
- Fake thesis PDFs for title-page extraction and packaging flows.
- Fake scanned PDFs and scanned page images for split/classification flows.
- Fake antiplagiat/originality report PDFs for parser tests.
- Fake aviz, formular, and declaration examples for package generation tests.

Do not commit real student PDFs, antiplagiat reports, scanned pages, thesis
examples, aviz examples, formular/declaration examples, or production template
documents.
