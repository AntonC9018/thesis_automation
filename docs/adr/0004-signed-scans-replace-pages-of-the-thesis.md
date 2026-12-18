---
status: proposed
---

# Signed scans replace pages of the thesis, and only complete ZIPs are built

A student's ZIP holds `aviz.pdf`, `formular.pdf` and `teza.pdf`. The signed pages exist only as
scans, so `teza.pdf` is the student's PDF with its title pages and declaration replaced by the
scanned ones. Without every required page there is no ZIP, and the app reports what is missing.

This is what the old code does. Required are the Romanian title page, both scanned and in the PDF,
and the scanned declaration, aviz and formular. A scanned Russian title page is added if there is
one.

If a page was scanned more than once, the later one wins, since a rescan usually fixes the earlier
page. The old code takes the first.
