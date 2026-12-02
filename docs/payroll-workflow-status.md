# Payroll workflow: implementation and deployment status

## Implemented

- Attendance cycles run from the previous month's 25th through the payroll month's 24th. Actual-calendar-day proration uses the payroll month throughout (December: 31), with fixed-30 and scheduled-working-day alternatives configured company-wide.
- Company-scoped payroll permissions and unassigned standard role templates. General module View permission does not grant payroll approvals. Overtime-only supervisors cannot open the financial workspace.
- Roster-based attendance reconciliation, paginated daily exceptions, reasoned resolutions, paid/unpaid leave classification, unpaid-day and late-arrival totals, and independent supervisor approval of overtime.
- Effective-dated editable salary components, taxable and provident-fund bases, explicit joining/leaving payable-day review, configurable late penalties, employee/employer contributions, and a configurable progressive income-tax forecast with opening balances.
- Independently approved loans and installment recovery, including the remaining-principal cap; linked, independently approved adjustments to a later cycle.
- Attendance verification and transactional closing after the final scheduled duty ends. Closing retains source, roster, policy and review snapshots; reopening retains snapshot history.
- Closed-period punch, calendar and leave protection, including original dates when moving records and overnight duty boundaries. Source edits carry old/new audit values and invalidate attendance verification.
- Reasoned reopening requests with independent approval, rejection and cancellation; finance return-for-rework; separate preparer, finance verifier and final approver. Approved payroll cannot be regenerated or reopened.
- Payslip breakdowns, employee access to their own finalized payslips, payroll register CSV, payment-reference recording and audit records. Payment recording does not transfer funds.
- Friendly validation and permission-error screens.

## Setup and monthly operation

1. Company Admin opens Payroll and creates standard role templates, then assigns employees using Role Assignment. Templates do not assign staff automatically. Preparation, finance verification and final approval require three distinct employees.
2. Authorized payroll staff configure the company policy, approved statutory rates/source and tax year, paid/unpaid leave types, and effective salary components. No statutory rates or wage bases are supplied as deployment defaults.
3. HR creates the payroll month, reviews daily attendance exceptions and records reasoned corrections. Import the reconciled totals, then save each employee review, including eligibility, opening balances and any joining/leaving payable days.
4. Supervisors approve overtime. HR verifies attendance and closes it after the final duty has ended.
5. Payroll prepares salaries; finance verifies; an independent final approver approves. Finance records the payment reference. Employees can then view their finalized payslips.
6. Before approval, use the reasoned reopening/rework workflow for corrections. After approval, record an approved adjustment in a later payroll cycle.

## Database deployment

Three migrations are supplied: `20261202102135_AddPayrollWorkflow`, `20261202110709_AddPayrollAutomation`, and `20261202112629_AddPayrollEmploymentProration`. The SQL script is at `artifacts/payroll-workflow-migration.sql`, starting after `20261116122000_MakeMarkDayGroupOptional`. The prior model snapshot's inconsistent AssignGroup/MarkDay nullability was repaired before scaffolding.

Back up the target database, review the script and stop the application before applying schema changes. From `D:\Personal\AttendanceManagement\Project`, use this single line:

```powershell
dotnet ef database update 20261202112629_AddPayrollEmploymentProration --project src/AttendanceManagement.Infrastructure --startup-project src/AttendanceManagement.Web --configuration Debug -- --environment Development
```

Choose the actual deployment environment deliberately: Development may point to a hosted database. No database update or publication was performed during this implementation.

## Validation and remaining deployment work

63 automated tests passed. Coverage includes period rules, rounding, closed-period mutations, overnight boundaries, company isolation, approval separation, employee payslip access, progressive calculation behavior, contribution separation, loan limits, leave/punch reconciliation, partial employment and overtime-only access restrictions. These tests use EF InMemory and do not prove SQL Server transaction or locking behavior. The migration script generated successfully and EF reported no pending model changes. The disposable browser preview verified payroll screens, review saving and reasoned attendance resolution; it did not use the real database.

Before hospital rollout:

- Test the migration, recovery, simultaneous closing/editing and import throughput against a disposable SQL Server database. The global SQL application lock currently serializes application writes for correctness; load-test it. External/bulk SQL writes bypass these guards.
- Have hospital HR/finance validate independently calculated sample payrolls, roster and overnight policies, statutory rates, eligibility, exemptions and opening balances. The configurable tax forecast is not a comprehensive implementation of every statutory exemption or credit.
- Salary components are selected at cycle end; mid-cycle changes to salary rates are not automatically weighted. Joining/leaving payable days require explicit review.
- HR payroll permissions are company-wide; a distinct department-manager sign-off stage is not implemented. Supervisor overtime approval is team-scoped unless the supervisor also holds HR verification authority.
- Later-cycle adjustments are supported; there is no separate supplementary-run type.
- Resolve the existing NU1902/NU1903 dependency warnings for System.Security.Cryptography.Pkcs 9.0.4 before production.
- Complete hospital acceptance, mobile/accessibility and production configuration checks. A passing build is not deployment acceptance.
