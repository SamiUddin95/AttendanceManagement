# Hospital payroll implementation specification

Status: confirmed policy recorded; implementation pending the decisions listed below. No production payroll or statutory calculation is enabled by this document.

## Confirmed policy

- Company-specific payroll periods run from the previous month's 25th through the payroll month's 24th, inclusive, in Asia/Karachi.
- Attendance follows employee-specific effective-dated rosters, including overnight shifts, rotating weekly offs, holidays and approved leave.
- Closing occurs after the final covered shift finishes and attendance imports are reconciled, not automatically at midnight on the 24th.
- Default proration is actual calendar days. Fixed 30-day and scheduled-working-day methods must also be supported as effective-dated company policies.
- Earnings are configurable: basic, fixed allowances, shift/night duty, overtime, incentive/bonus and on-call allowances.
- Deductions are configurable: unpaid absence, late penalties, unpaid leave, loans/advances, tax, provident fund and EOBI.
- Paid leave does not reduce salary. Overtime requires approval. Missing punches must not silently become unpaid absence.

## Workflow and access

Attendance: Open -> Submitted for verification -> Verified -> Closed.

Reopening: HR requests reopening with a reason -> a separately authorized approver accepts/rejects -> accepted request reopens the period and invalidates dependent unapproved payroll drafts.

Payroll: Draft -> Prepared -> Finance verified -> Final approved -> Paid.

Rejected submissions return to the appropriate preparer with a reason. Final-approved payroll is immutable. Corrections produce an adjustment linked to the original period, processed in a supplementary or subsequent payroll.

Explicit company-scoped capabilities govern attendance verification, closing, requesting reopening, approving reopening, preparing payroll, finance verification and final approval. General module View access does not confer these powers. No employee numbers or privileges are hardcoded. Roles can be created unassigned until personnel are confirmed. Preparers cannot approve their own submissions.

## Data and implementation sequence

1. Payroll policy and period entities; explicit permissions; append-only audit events; concurrency control and valid state transitions.
2. Attendance exception review and department verification; approved overtime records; explicit paid/unpaid leave classification.
3. Attendance snapshot and close operation in one transaction. Freeze roster, holiday, leave, punch interpretation and daily totals. Include shifts by their starting duty date and retain next-day closing punches.
4. Protect all attendance mutation paths, including imports, manual changes, leave decisions and recalculation. Queue late device records for correction review. Check both original and replacement dates when moving a record. Shared shift/holiday changes must not rewrite frozen snapshots. Closing and concurrent writes must serialize safely.
5. Effective-dated salary structures, component eligibility, proration bases, loans/installments, deduction rules and statutory rate tables. Use decimal currency and explicit rounding rules.
6. Generate versioned payroll drafts exclusively from a closed attendance snapshot and a captured salary/rule version. Prevent duplicate period runs and loan deductions. Explain each line's quantity, rate, basis and source.
7. Finance verification, final approval, payroll register, employee-only payslips and payment tracking. Subsequent amendments use linked adjustment entries.

## Unresolved decisions

- Confirmed: use the payroll month's calendar-day denominator throughout the entire attendance cycle.
- No employee assignments are required during development. Workflow responsibilities must be configurable through roles and left unassigned until hospital onboarding.
- Exact late grace/penalty rules, overtime eligibility/rate/base, paid versus unpaid leave mapping, deductible salary components, joining/leaving treatment and rounding.
- Effective-date-specific Pakistan tax and EOBI applicability, rates, caps, exemptions and statutory bases require official-source verification and organization approval before activation. Provident-fund contribution policy also needs configuration.

## Required validation

- Period boundaries: January rollover, February/leap years and 24th/25th overnight duties.
- Employee and company isolation; each privilege allowed/denied; no self-approval.
- Closing with unresolved attendance, pending overtime/leave and concurrent writes.
- Every attendance mutation path rejected for closed periods; reopening reason, separate approval and audit captured.
- Paid leave, weekly offs and holidays do not become unpaid absence; no duplicate absence/leave penalties.
- Effective-dated salaries, each proration method, loan balance limits, repeat generation, rounding and independent payroll calculation fixtures.
- Final-approved results and payslips remain unchanged after roster, salary, holiday or attendance corrections.

## Current code findings

- Attendance stores raw timestamped punches; daily calendar overrides and effective-dated employee shift schedules already exist.
- No payroll domain or salary component model exists yet.
- LeaveDetail does not currently distinguish paid and unpaid leave.
- ModuleAccessFilter grants create/update through View; payroll workflow authorization must be implemented separately.

Migrations should be generated and reviewed with deployment instructions; do not apply them to the hospital database automatically. UI, migration and calculation validation must complete before claiming production readiness.
