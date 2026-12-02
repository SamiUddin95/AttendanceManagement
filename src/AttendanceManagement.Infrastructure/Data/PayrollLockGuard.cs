using AttendanceManagement.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
namespace AttendanceManagement.Infrastructure.Data;

internal static class PayrollLockGuard
{
    internal static async Task CheckAsync(AttendanceDbContext db, CancellationToken cancellationToken)
    {
        var entries = db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        foreach (var entry in entries)
        {
            if (entry.Entity is PayrollAudit && entry.State != EntityState.Added)
                throw new PayrollRuleException("Audit records cannot be changed or deleted.");
            if (entry.Entity is PayrollAdjustment adjustment && await db.PayrollPeriods.AnyAsync(p => p.Id == adjustment.TargetPeriodId && p.Stage >= PayrollStage.Prepared, cancellationToken))
                throw new PayrollRuleException("Adjustments cannot change after payroll preparation. Reopen or use a later period.");
            if (entry.Entity is PayrollLoanRecovery recovery && await db.PayrollPeriods.AnyAsync(p => p.Id == recovery.PeriodId && p.Stage >= PayrollStage.Approved, cancellationToken))
                throw new PayrollRuleException("Approved loan deductions cannot be changed.");
            if (entry.Entity is PayrollPayslip slip && await db.PayrollPeriods.AnyAsync(p => p.Id == slip.PeriodId && p.Stage >= PayrollStage.Approved, cancellationToken))
                throw new PayrollRuleException("Approved payslips are immutable. Use a later payroll adjustment.");
            if (entry.Entity is PayrollInput input && await db.PayrollPeriods.AnyAsync(p => p.Id == input.PeriodId && p.Stage != PayrollStage.Open, cancellationToken))
                throw new PayrollRuleException("Attendance review is locked. Request reopening first.");
            if (entry.Entity is PayrollAttendanceResolution resolution && await db.PayrollPeriods.AnyAsync(p => p.Id == resolution.PeriodId && p.Stage != PayrollStage.Open, cancellationToken))
                throw new PayrollRuleException("Daily resolutions require an open attendance period.");
            if (entry.Entity is not Attendance && entry.Entity is not EmployeeCalendarDay && entry.Entity is not LeaveApplication) continue;
            foreach (var values in new[] { entry.CurrentValues, entry.OriginalValues })
            {
                var company = (Guid)values["CompanyId"]!;
                DateTime start, end;
                if (entry.Entity is Attendance) { start = ((DateTime)values["PunchDateTime"]!).Date; end = start; }
                else if (entry.Entity is EmployeeCalendarDay) { start = (DateTime)values["Date"]!; end = start; }
                else { start = (DateTime)values["StartDate"]!; end = (DateTime)values["EndDate"]!; }
                var punch = entry.Entity is Attendance;
                var periods = await db.PayrollPeriods.Where(p => p.CompanyId == company && p.Stage >= PayrollStage.AttendanceClosed && p.StartDate <= end && (punch ? p.EndDate.AddDays(1) : p.EndDate) >= start).ToListAsync(cancellationToken);
                var blocked = periods.Any(p => start <= p.EndDate);
                if (punch && !blocked)
                {
                    var employeeId = (int)values["EmployeeId"]!;
                    var timestamp = (DateTime)values["PunchDateTime"]!;
                    blocked = periods.Any(p => IsOvernightPunchLocked(p, employeeId, timestamp));
                }
                if (blocked)
                    throw new PayrollRuleException("This attendance period is closed. HR must approve reopening before attendance or leave can change.");
                var verified = await db.PayrollPeriods.Where(p => p.CompanyId == company && p.Stage == PayrollStage.AttendanceVerified && p.StartDate <= end && (punch ? p.EndDate.AddDays(1) : p.EndDate) >= start).ToListAsync(cancellationToken);
                foreach (var period in verified.Where(p => p.Stage == PayrollStage.AttendanceVerified))
                {
                    period.Stage = PayrollStage.Open;
                    db.PayrollAudits.Add(new() { CompanyId = company, PeriodId = period.Id, Actor = db.AuditActor, Action = "Verification invalidated", Reason = "Attendance or leave changed after verification; verify the period again." });
                }
            }
            var companyId = (Guid)entry.CurrentValues["CompanyId"]!;
            var before = entry.OriginalValues.Properties.ToDictionary(p => p.Name, p => entry.OriginalValues[p.Name]);
            var after = entry.CurrentValues.Properties.ToDictionary(p => p.Name, p => entry.CurrentValues[p.Name]);
            db.PayrollAudits.Add(new PayrollAudit { CompanyId = companyId, Actor = db.AuditActor,
                Action = $"{entry.State} {entry.Metadata.ClrType.Name}", Reason = JsonSerializer.Serialize(new { Before = before, After = after }) });
        }
    }

    private static bool IsOvernightPunchLocked(PayrollPeriod period, int employeeId, DateTime timestamp)
    {
        // Older snapshots without roster boundaries remain conservative until reopened and reclosed.
        if (string.IsNullOrEmpty(period.AttendanceSnapshot)) return true;
        using var document = JsonDocument.Parse(period.AttendanceSnapshot);
        var snapshot = document.RootElement;
        if (snapshot.ValueKind == JsonValueKind.Array) snapshot = snapshot.EnumerateArray().Last();
        if (!snapshot.TryGetProperty("RosterEnds", out var ends)) return true;
        return ends.EnumerateArray().Any(e => e.GetProperty("EmployeeId").GetInt32() == employeeId && timestamp <= e.GetProperty("End").GetDateTime());
    }
}
