# FactsLib trial

The pipeline for signed scans, built on [FactsLib](https://github.com/AntonC9018/FactsLib) and tried
on the cohorts that `MockCohort` generates. It shows how well the two fit together. It is not the
app: how that is divided, its commands and its final facts and rules are still open in
[#2](https://github.com/AntonC9018/thesis_automation/issues/2),
[#3](https://github.com/AntonC9018/thesis_automation/issues/3) and
[#5](https://github.com/AntonC9018/thesis_automation/issues/5).

It imports the students, splits the scans into pages, reads the pages with Tesseract, finds the
owner of each page and thesis, and publishes `{supervisor}/{student}.zip`. Then it compares what it
found with the expected result in the cohort's `cohort.json`.

## Running it

It needs .NET 11 and `tesseract` with `ron`, `rus`, `eng` and `osd`. FactsLib isn't on NuGet.org yet,
so pack it into `output/packages` first, from a clone of it:

```sh
dotnet pack dotnet/Library/FactsLib/FactsLib.csproj -c Release -o ../thesis_automation/output/packages
```

That is also why the project isn't in the solution file: without the package it doesn't restore.

```sh
dotnet run --project MockCohort -- /tmp/cohort
dotnet run --project FactsLibTrial -- run /tmp/cohort /tmp/work
dotnet run --project FactsLibTrial -- crash /tmp/cohort /tmp/work-with-kills
```

`run` prints how many jobs of each rule ran, so a second run after changing a file shows what the
change affected. `crash` starts `run` again and again and kills it at random times until one gets to
the end. Both exit with 1 when something differs from the expected result.

## What to know when reading it

- **OCR is a rule of its own.** Its result is the raw text, and `interpret` reads the kind, name and
  title from it. Improving the reading never repeats the OCR.
- **Nothing that is undecided got an answer here.** Theses without a student are left out of the
  import. Two theses of one student make `pack` fail for that student only.
- **Text and matching** follow `zip_package_utility`. One thing differs: there, a scan in which only
  one student was recognized gives all its pages to that student. Here every page needs its own
  match. Only a form without a name goes by the students next to it in the scan.
- **Students come from `cohort.json`**, not from the workbook.
