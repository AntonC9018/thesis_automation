# Mock cohort

Generates a made-up cohort for tests: the list of theses, the thesis PDFs, the scanned forms, and
the result a pipeline should reach. All names, titles and grades are invented, so the files are
safe to share.

```bash
dotnet run --project MockCohort -- output/mock-cohort
dotnet run --project MockCohort -- output/big-cohort --students 300 --seed 2
```

The same seed and number of students give the same files, byte for byte on the same computer.

| File | Content |
| --- | --- |
| `cohort.json` | Everything below as text, and the expected result |
| `2026/theses.xlsx` | The list in this year's layout |
| `2026/theses-json/` | The same list as the website exports it, one file for each supervisor |
| `2026/theses/` | Thesis PDFs with real text: a Romanian and a Russian title page, two more pages |
| `2026/scans/` | Scanned forms, images only, 200 dpi |
| `2025/theses.xlsx` | Another list, in last year's layout, without documents |

Year theses are only in the lists. One of them has no student yet.

## Cases

`case` in `cohort.json` says what each scan is for:

| Case | Expected result |
| --- | --- |
| `plain`, `russian` | One student, all pages |
| `rotated`, `noisy` | The same, with pages turned by 90, 180 and 270 degrees, or dirty |
| `severalStudents` | Three students, three pages without a name and a blank one |
| `ambiguousName` | No owner: the name fits two students, and neither has another declaration |
| `missingPage` | The formular is missing |
| `duplicatePage` | The aviz was scanned twice, and both pages belong to the student |

One more student has no thesis PDF.

The pages without a name have one possible owner each, if a student hands in one page of each kind
and their pages are next to each other. Taking the student of the page before is not enough.

## Tests

`dotnet test MockCohort.Tests` needs `tesseract` with the models `ron`, `rus`, `eng` and `osd`.
