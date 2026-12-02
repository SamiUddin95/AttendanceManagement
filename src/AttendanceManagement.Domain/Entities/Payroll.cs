using System.ComponentModel.DataAnnotations;
namespace AttendanceManagement.Domain.Entities;

public enum PayrollStage { Open, AttendanceVerified, AttendanceClosed, Prepared, FinanceVerified, Approved, Paid }
public enum PayrollCapability { VerifyAttendance, CloseAttendance, RequestReopening, ApproveReopening, ConfigureSalary, PreparePayroll, VerifyPayroll, ApprovePayroll, RecordPayment, ApproveOvertime }
public class PayrollPeriod
{
 public int Id { get; set; }
 public Guid CompanyId { get; set; }
 public int Year { get; set; }
 public int Month { get; set; }
 public DateTime StartDate { get; set; }
 public DateTime EndDate { get; set; }
 public PayrollStage Stage { get; set; }
 public string AttendanceSnapshot { get; set; } = "";
 public string? PreparedBy { get; set; }
 public string? VerifiedBy { get; set; }
 public string? ReopenRequestedBy { get; set; }
 public string? ReopenReason { get; set; }
 [Timestamp] public byte[] Version { get; set; } = [];
}
public class PayrollRoleGrant
{
 public int Id { get; set; }
 public Guid CompanyId { get; set; }
 public int RoleId { get; set; }
 public PayrollCapability Capability { get; set; }
}
public class PayrollAudit
{
 public long Id { get; set; }
 public Guid CompanyId { get; set; }
 public int? PeriodId { get; set; }
 [MaxLength(100)] public string Actor { get; set; } = "";
 [MaxLength(100)] public string Action { get; set; } = "";
 [MaxLength(8000)] public string Reason { get; set; } = "";
 public DateTime AtUtc { get; set; } = DateTime.UtcNow;
}
public class SalaryComponent
{
 public int Id { get; set; }
 public Guid CompanyId { get; set; }
 public int EmployeeId { get; set; }
 [Required, MaxLength(100)] public string Name { get; set; } = "";
 public bool IsDeduction { get; set; }
 public bool ProrateForUnpaidDays { get; set; }
 public bool IsTaxable { get; set; } = true;
 public bool ProvidentFundBase { get; set; }
 public decimal MonthlyAmount { get; set; }
 public DateTime EffectiveFrom { get; set; }
 public DateTime? EffectiveTo { get; set; }
}
public class PayrollInput
{
 public int Id { get; set; }
 public Guid CompanyId { get; set; }
 public int PeriodId { get; set; }
 public int EmployeeId { get; set; }
 public decimal UnpaidDays { get; set; }
 public decimal? PayableSalaryDays { get; set; }
 public int ScheduledDays { get; set; }
 public SalaryProrationMethod ProrationMethod { get; set; }
 public decimal ApprovedOvertimeHours { get; set; }
 public string? OvertimeApprovedBy { get; set; }
 public int LateOccurrences { get; set; }
 public bool EobiEligible { get; set; }
 public bool ProvidentEligible { get; set; }
 public bool IncomeTaxEligible { get; set; }
 public decimal OpeningTaxableIncome { get; set; }
 public decimal OpeningTaxWithheld { get; set; }
 public bool OpeningTaxConfirmed { get; set; }
 public decimal OvertimeRate { get; set; }
 public decimal AdditionalEarnings { get; set; }
 public decimal AdditionalDeductions { get; set; }
 [MaxLength(2000)] public string ReviewNotes { get; set; } = "";
 public string ReviewedBy { get; set; } = "";
}
public class PayrollPayslip
{
 public int Id { get; set; }
 public Guid CompanyId { get; set; }
 public int PeriodId { get; set; }
 public int EmployeeId { get; set; }
 public string EmployeeName { get; set; } = "";
 public string EmployeeNumber { get; set; } = "";
 public string BreakdownJson { get; set; } = "";
 public decimal Gross { get; set; }
 public decimal Deductions { get; set; }
 public decimal Net { get; set; }
}
public class PayrollRuleException(string message) : Exception(message);
