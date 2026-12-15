# Date parameter boundary acceptance

**Open backlog item.** No product defect has been observed. This follow-up does not block merging. Only a comparison against known DEV rows can close live acceptance.

## Completed evidence

- Live DEV testing confirmed the SSRS defaults `beginDate = 9/1/2026 12:00:00 AM` and `endDate = 9/30/2026 11:59:59 PM` arrive as `2026-09-01T00:00:00` and `2026-09-30T23:59:59`.
- Synthetic regression coverage exercises the accepted date forms and SOAP parameter transport. The reconstructed fixture is not a new live capture.
- The [workspace reference](behavior/report-workspace.md#parameter-state-dependencies-and-dates) documents the current parsing and transport behavior.

These checks establish parameter transport. Report filtering still requires a known-record comparison.

## Remaining verification

- Identify a read-only DEV report and trusted data set with known rows precisely at, immediately before, and immediately after the start and end date-time boundaries. If suitable records are unavailable, label any isolated fixture synthetic and leave live acceptance open.
- Compare the stock SSRS portal and this portal with identical date ranges and other report parameters. Check that seconds survive default rendering, edits, refresh, and submission, and that there is no unexpected timezone conversion or truncation.
- Confirm the report's inclusive or exclusive filtering at midnight and `23:59:59`, separating report/query behavior from the parameter values transmitted by the portal.
- Add repeatable regression coverage where feasible without sensitive production data or changes to a live report.
- Record the report, inputs, expected rows, actual rows, and remaining limitations. Track any confirmed report/query discrepancy separately.

## Acceptance

Record the known DEV rows and expected and actual results for both portals. Close only when the comparison verifies the report’s boundary behavior. [Live gates](operations/README.md#live-gate-checklist)
