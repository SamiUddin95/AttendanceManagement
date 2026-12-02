using AttendanceManagement.Domain.Entities;
using AttendanceManagement.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
namespace AttendanceManagement.Web.Services;
public record PayrollAutomationResult(decimal IncomeTax, decimal TaxableIncome, decimal EmployeeProvident, decimal EmployerProvident, decimal EmployeeEobi, decimal EmployerEobi, decimal LoanRecovery, decimal AdjustmentEarnings, decimal AdjustmentDeductions, decimal LateDeduction, PayrollPolicy Policy);
public static class PayrollAutomationService
{
 public static async Task<PayrollAutomationResult> CalculateAsync(AttendanceDbContext db, PayrollPeriod period, PayrollInput input, List<SalaryComponent> components, PayrollPolicy policy)
 {
  decimal Round(decimal value)=>decimal.Round(value,2,MidpointRounding.AwayFromZero);
  var earningBase=components.Where(c=>!c.IsDeduction && c.ProrateForUnpaidDays).Sum(c=>c.MonthlyAmount);
  var lateDays=policy.LateOccurrencesPerPenalty>0 ? input.LateOccurrences/policy.LateOccurrencesPerPenalty*policy.LatePenaltyDays:0;
  var divisor=PayrollPeriodRules.Divisor(period.Year,period.Month,policy.ProrationMethod,input.ScheduledDays);
  var salaryFactor = input.PayableSalaryDays.HasValue ? input.PayableSalaryDays.Value / divisor : 1m;
  if(salaryFactor<0 || salaryFactor>1 || input.UnpaidDays>(input.PayableSalaryDays ?? divisor)) throw new PayrollRuleException("Check payable salary days and unpaid days.");
  lateDays=Math.Min(lateDays,Math.Max(0,divisor-input.UnpaidDays));
  var late=PayrollPeriodRules.UnpaidDeduction(earningBase,lateDays,period.Year,period.Month,policy.ProrationMethod,input.ScheduledDays);
  var pfBase=components.Where(c=>!c.IsDeduction && c.ProvidentFundBase).Sum(c=>c.MonthlyAmount)*salaryFactor;
  if(input.ProvidentEligible && (pfBase<=0 || policy.EmployeeProvidentPercent+policy.EmployerProvidentPercent<=0)) throw new PayrollRuleException("Configure provident-fund base components and contribution rates for eligible employees.");
  var epf=input.ProvidentEligible?Round(pfBase*policy.EmployeeProvidentPercent/100):0;
  var rpf=input.ProvidentEligible?Round(pfBase*policy.EmployerProvidentPercent/100):0;
  if(input.EobiEligible && (policy.EobiWageBase<=0 || policy.EmployeeEobiPercent<=0 || policy.EmployerEobiPercent<=0)) throw new PayrollRuleException("Configure the applicable EOBI wage base and both contribution rates before preparing eligible employees.");
  var eeobi=input.EobiEligible?Round(policy.EobiWageBase*policy.EmployeeEobiPercent/100):0;
  var reobi=input.EobiEligible?Round(policy.EobiWageBase*policy.EmployerEobiPercent/100):0;
  var adjustments=await db.PayrollAdjustments.Where(a=>a.CompanyId==period.CompanyId && a.TargetPeriodId==period.Id && a.EmployeeId==input.EmployeeId && a.ApprovedBy!=null).ToListAsync();
  var earnings=adjustments.Where(a=>!a.IsDeduction).Sum(a=>a.Amount);var deductions=adjustments.Where(a=>a.IsDeduction).Sum(a=>a.Amount);
  decimal loanRecovery=0;
  var loans=await db.PayrollLoans.Where(l=>l.CompanyId==period.CompanyId && l.EmployeeId==input.EmployeeId && l.ApprovedBy!=null && l.FirstPayrollMonth<=new DateTime(period.Year,period.Month,1)).ToListAsync();
  foreach(var loan in loans) {
   if(db.PayrollLoanRecoveries.Local.Any(r=>r.LoanId==loan.Id && r.PeriodId==period.Id) || await db.PayrollLoanRecoveries.AnyAsync(r=>r.CompanyId==period.CompanyId && r.LoanId==loan.Id && r.PeriodId==period.Id)) throw new PayrollRuleException("This loan already has an installment reserved for this payroll period.");
   var recovered=await db.PayrollLoanRecoveries.Where(r=>r.CompanyId==period.CompanyId && r.LoanId==loan.Id).SumAsync(r=>(decimal?)r.Amount) ?? 0;
   var installment=Round(Math.Min(loan.MonthlyInstallment,Math.Max(0,loan.Principal-recovered)));
   if(installment>0){ db.PayrollLoanRecoveries.Add(new(){CompanyId=period.CompanyId,LoanId=loan.Id,PeriodId=period.Id,Amount=installment});loanRecovery+=installment; }
  }
  var taxableBase=components.Where(c=>!c.IsDeduction && c.IsTaxable).Sum(c=>c.MonthlyAmount)*salaryFactor;
  var taxableUnpaidBase=components.Where(c=>!c.IsDeduction && c.IsTaxable && c.ProrateForUnpaidDays).Sum(c=>c.MonthlyAmount);
  var taxableReduction=PayrollPeriodRules.UnpaidDeduction(taxableUnpaidBase,input.UnpaidDays+lateDays,period.Year,period.Month,policy.ProrationMethod,input.ScheduledDays);
  var taxable=Round(Math.Max(0,taxableBase-taxableReduction+input.ApprovedOvertimeHours*input.OvertimeRate+input.AdditionalEarnings+earnings));
  decimal tax=0;
  if(input.IncomeTaxEligible) {
   if(!components.Any(c=>!c.IsDeduction && c.IsTaxable)) throw new PayrollRuleException("Mark the taxable salary components before calculating income tax.");
   if(!policy.AutomaticIncomeTax || !input.OpeningTaxConfirmed) throw new PayrollRuleException("Configure approved tax bands and confirm opening taxable-income/withholding balances before payroll.");
   var taxYear=period.Month>=7?period.Year+1:period.Year;
   if(policy.TaxYear!=taxYear)throw new PayrollRuleException("Configured income-tax rates do not cover this payroll tax year.");
   var periods=await db.PayrollPeriods.Where(p=>p.CompanyId==period.CompanyId && p.Stage>=PayrollStage.Approved && ((p.Year==taxYear-1 && p.Month>=7)||(p.Year==taxYear && p.Month<=6)) && (p.Year<period.Year || (p.Year==period.Year && p.Month<period.Month))).Select(p=>p.Id).ToListAsync();
   var prior=await db.PayrollPayslips.Where(s=>s.CompanyId==period.CompanyId && s.EmployeeId==input.EmployeeId && periods.Contains(s.PeriodId)).Select(s=>s.BreakdownJson).ToListAsync();
   decimal incomeYtd=input.OpeningTaxableIncome,taxYtd=input.OpeningTaxWithheld;
   foreach(var json in prior){using var doc=JsonDocument.Parse(json);if(!doc.RootElement.TryGetProperty("Automation",out var a))throw new PayrollRuleException("Earlier payslip has no tax breakdown; reconcile legacy payroll before automatic tax.");incomeYtd+=a.GetProperty("TaxableIncome").GetDecimal();taxYtd+=a.GetProperty("IncomeTax").GetDecimal();}
   var remaining=period.Month>=7?19-period.Month:7-period.Month;
   var bands=JsonSerializer.Deserialize<List<PayrollTaxBand>>(policy.TaxBandsJson) ?? [];
   tax=PayrollTaxCalculator.MonthlyWithholding(incomeYtd+taxable*remaining,taxYtd,remaining,bands,policy.TaxSurchargeThreshold,policy.TaxSurchargePercent);
  }
  return new(tax,taxable,epf,rpf,eeobi,reobi,loanRecovery,earnings,deductions,late,policy);
 }
}
