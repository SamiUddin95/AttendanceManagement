using System.ComponentModel.DataAnnotations;
namespace AttendanceManagement.Domain.Entities;
public class PayrollLeaveRule
{
 public int Id { get; set; }
 public Guid CompanyId { get; set; }
 [MaxLength(50)] public string LeaveType { get; set; } = "";
 public bool IsPaid { get; set; }
}
public class PayrollAttendanceResolution
{
 public int Id { get; set; }
 public Guid CompanyId { get; set; }
 public int PeriodId { get; set; }
 public int EmployeeId { get; set; }
 public DateTime Date { get; set; }
 [MaxLength(20)] public string Result { get; set; } = "";
 [MaxLength(1000)] public string Reason { get; set; } = "";
 public string Actor { get; set; } = "";
}
public record PayrollDayReview(int EmployeeId, string EmployeeNumber, string EmployeeName, DateTime Date, string Status, decimal UnpaidDays, int LateOccurrences, decimal OvertimeHours, bool Scheduled, string? Exception);
