using System.ComponentModel.DataAnnotations;
namespace AttendanceManagement.Domain.Entities;
public class PayrollPolicy
{
 public int Id { get; set; }
 public Guid CompanyId { get; set; }
 public SalaryProrationMethod ProrationMethod { get; set; }
 public int LateGraceMinutes { get; set; } = 10;
 public int LateOccurrencesPerPenalty { get; set; }
 public decimal LatePenaltyDays { get; set; }
 public decimal EmployeeProvidentPercent { get; set; }
 public decimal EmployerProvidentPercent { get; set; }
 public decimal EobiWageBase { get; set; }
 public decimal EmployeeEobiPercent { get; set; }
 public decimal EmployerEobiPercent { get; set; }
 public bool AutomaticIncomeTax { get; set; }
 public int TaxYear { get; set; }
 public decimal TaxSurchargeThreshold { get; set; }
 public decimal TaxSurchargePercent { get; set; }
 [MaxLength(4000)] public string TaxBandsJson { get; set; } = "[]";
 [MaxLength(1000), DisplayFormat(ConvertEmptyStringToNull = false)] public string StatutorySource { get; set; } = "";
 public string UpdatedBy { get; set; } = "";
 public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
public record PayrollTaxBand(decimal LowerBound, decimal RatePercent);
public class PayrollLoan
{
 public int Id { get; set; }
 public Guid CompanyId { get; set; }
 public int EmployeeId { get; set; }
 [MaxLength(100)] public string Reference { get; set; } = "";
 public decimal Principal { get; set; }
 public decimal MonthlyInstallment { get; set; }
 public DateTime FirstPayrollMonth { get; set; }
 public string CreatedBy { get; set; } = "";
 public string? ApprovedBy { get; set; }
 [Timestamp] public byte[] Version { get; set; } = [];
}
public class PayrollLoanRecovery
{
 public int Id { get; set; }
 public Guid CompanyId { get; set; }
 public int LoanId { get; set; }
 public int PeriodId { get; set; }
 public decimal Amount { get; set; }
}
public class PayrollAdjustment
{
 public int Id { get; set; }
 public Guid CompanyId { get; set; }
 public int EmployeeId { get; set; }
 public int OriginalPeriodId { get; set; }
 public int TargetPeriodId { get; set; }
 public decimal Amount { get; set; }
 public bool IsDeduction { get; set; }
 [MaxLength(1000)] public string Reason { get; set; } = "";
 public string CreatedBy { get; set; } = "";
 public string? ApprovedBy { get; set; }
 [Timestamp] public byte[] Version { get; set; } = [];
}
public static class PayrollTaxCalculator
{
 public static decimal AnnualTax(decimal income, IReadOnlyList<PayrollTaxBand> bands, decimal surchargeThreshold = 0, decimal surchargePercent = 0)
 {
  if(income < 0 || bands.Count == 0 || bands[0].LowerBound != 0 || surchargePercent < 0 || surchargePercent > 100 || surchargeThreshold < 0) throw new ArgumentException("Invalid tax configuration.");
  decimal tax=0;
  for(var i=0;i<bands.Count;i++) {
   var band=bands[i];if(band.RatePercent<0 || band.RatePercent>100 || (i>0 && band.LowerBound<=bands[i-1].LowerBound)) throw new ArgumentException("Tax bands must start at zero and increase, with rates from 0 to 100.");
   var upper=i+1<bands.Count?bands[i+1].LowerBound:decimal.MaxValue;
   if(income>band.LowerBound) tax+=(Math.Min(income,upper)-band.LowerBound)*band.RatePercent/100m;
  }
  if(surchargePercent>0 && income>surchargeThreshold) tax*=1+surchargePercent/100m;
  return decimal.Round(tax,2,MidpointRounding.AwayFromZero);
 }
 public static decimal MonthlyWithholding(decimal projectedAnnualIncome, decimal alreadyWithheld, int monthsRemaining, IReadOnlyList<PayrollTaxBand> bands, decimal threshold=0, decimal surcharge=0)
 {
  if(monthsRemaining<1 || monthsRemaining>12 || alreadyWithheld<0) throw new ArgumentException("Invalid withholding inputs.");
  return decimal.Round(Math.Max(0,AnnualTax(projectedAnnualIncome,bands,threshold,surcharge)-alreadyWithheld)/monthsRemaining,2,MidpointRounding.AwayFromZero);
 }
}
