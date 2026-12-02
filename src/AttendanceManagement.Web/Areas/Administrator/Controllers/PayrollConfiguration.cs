using AttendanceManagement.Domain.Entities;
using AttendanceManagement.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
namespace AttendanceManagement.Web.Areas.Administrator.Controllers;
public partial class PayrollController
{
 [HttpPost] public async Task<IActionResult> SetupRoles()
 {
  if(!PayrollAccess.IsSetupAdmin(User))return Forbid();
  await using var transaction=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable):null;
  await db.AcquirePayrollWriteLockAsync();
  var templates=new Dictionary<string,PayrollCapability[]> {
   ["Payroll_HR_Officer"]=[PayrollCapability.VerifyAttendance,PayrollCapability.CloseAttendance,PayrollCapability.RequestReopening],
   ["Payroll_HR_Manager"]=[PayrollCapability.VerifyAttendance,PayrollCapability.CloseAttendance,PayrollCapability.RequestReopening,PayrollCapability.ApproveReopening],
   ["Payroll_Officer"]=[PayrollCapability.PreparePayroll,PayrollCapability.ConfigureSalary],
   ["Payroll_Finance_Manager"]=[PayrollCapability.VerifyPayroll,PayrollCapability.RecordPayment],
   ["Payroll_Final_Approver"]=[PayrollCapability.ApprovePayroll],
   ["Payroll_Supervisor"]=[PayrollCapability.ApproveOvertime]
  };
  foreach(var template in templates){var role=await db.Roles.FirstOrDefaultAsync(r=>r.Name==template.Key);if(role==null){role=new(){Name=template.Key,DisplayName=template.Key.Replace('_',' '),Description="Payroll workflow role; assign staff during hospital onboarding."};db.Roles.Add(role);await db.SaveChangesAsync();}foreach(var capability in template.Value)if(!await db.PayrollRoleGrants.AnyAsync(g=>g.CompanyId==Company && g.RoleId==role.Id && g.Capability==capability))db.PayrollRoleGrants.Add(new(){CompanyId=Company,RoleId=role.Id,Capability=capability});}
  Audit(null,"Payroll role templates configured","Created or updated company payroll responsibilities; no employees assigned.");await db.SaveChangesAsync();if(transaction!=null)await transaction.CommitAsync();return RedirectToAction(nameof(Index));
 }
 public async Task<IActionResult> Overtime()
 {
  if(!await Allowed(PayrollCapability.ApproveOvertime))return Forbid();
  var employeeId=int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
  var companyWide=await Allowed(PayrollCapability.VerifyAttendance);
  var members=db.Employees.Where(e=>e.CompanyId==Company && (companyWide || e.InchargeEmployeeId==employeeId)).Select(e=>e.Id);
  var periods=db.PayrollPeriods.Where(p=>p.CompanyId==Company && p.Stage==PayrollStage.Open).Select(p=>p.Id);
  ViewBag.Employees=await db.Employees.Where(e=>members.Contains(e.Id)).ToListAsync();
  return View(await db.PayrollInputs.Where(i=>i.CompanyId==Company && periods.Contains(i.PeriodId) && members.Contains(i.EmployeeId) && i.ApprovedOvertimeHours>0 && i.OvertimeApprovedBy==null).ToListAsync());
 }
 private async Task<string?> AttendanceReviewError(PayrollPeriod period)
 {
  var policy=await db.PayrollPolicies.FirstOrDefaultAsync(p=>p.CompanyId==Company);if(policy==null)return "Configure payroll policy first.";
  var rows=await PayrollAttendanceService.BuildAsync(db,period,policy);
  var exception=rows.FirstOrDefault(r=>r.Exception!=null);if(exception!=null)return $"Resolve attendance for {exception.EmployeeNumber} on {exception.Date:dd MMM}: {exception.Exception}.";
  var inputs=await db.PayrollInputs.Where(i=>i.CompanyId==Company && i.PeriodId==period.Id).ToListAsync();
  foreach(var group in rows.GroupBy(r=>r.EmployeeId)) {
   var input=inputs.FirstOrDefault(i=>i.EmployeeId==group.Key);
   if(input==null || input.UnpaidDays!=group.Sum(r=>r.UnpaidDays) || input.LateOccurrences!=group.Sum(r=>r.LateOccurrences) || input.ScheduledDays!=group.Count(r=>r.Scheduled))return $"Attendance totals for {group.First().EmployeeNumber} differ from daily reconciliation. Import the updated totals and review again.";
  }
  return null;
 }
 public async Task<IActionResult> Configuration()
 {
  if(!await Allowed(PayrollCapability.ConfigureSalary)) return Forbid();
  ViewBag.Employees=await db.Employees.Where(e=>e.CompanyId==Company && e.IsActive).OrderBy(e=>e.Name).ToListAsync();
  ViewBag.Loans=await db.PayrollLoans.Where(l=>l.CompanyId==Company).OrderByDescending(l=>l.Id).ToListAsync();
  ViewBag.Adjustments=await db.PayrollAdjustments.Where(a=>a.CompanyId==Company).OrderByDescending(a=>a.Id).ToListAsync();
  ViewBag.LeaveRules=await db.PayrollLeaveRules.Where(a=>a.CompanyId==Company).OrderBy(a=>a.LeaveType).ToListAsync();
  return View(await db.PayrollPolicies.FirstOrDefaultAsync(p=>p.CompanyId==Company) ?? new PayrollPolicy());
 }
 [HttpPost] public async Task<IActionResult> Policy(PayrollPolicy model)
 {
  if(!await Allowed(PayrollCapability.ConfigureSalary)) return Forbid();
  if(!ModelState.IsValid || !Enum.IsDefined(model.ProrationMethod) || model.LateGraceMinutes<0 || model.LateGraceMinutes>120 || model.LateOccurrencesPerPenalty<0 || model.LatePenaltyDays<0 || model.LatePenaltyDays>1 || model.EobiWageBase<0 || new[]{model.EmployeeProvidentPercent,model.EmployerProvidentPercent,model.EmployeeEobiPercent,model.EmployerEobiPercent,model.TaxSurchargePercent}.Any(r=>r<0 || r>100)) return BadRequest("Check payroll policy values.");
  if(model.AutomaticIncomeTax) {
   if(model.TaxYear<2000 || model.TaxYear>2100 || string.IsNullOrWhiteSpace(model.StatutorySource)) return BadRequest("Tax year and official rate source are required.");
   try { var bands=JsonSerializer.Deserialize<List<PayrollTaxBand>>(model.TaxBandsJson); _=PayrollTaxCalculator.AnnualTax(1,bands ?? [],model.TaxSurchargeThreshold,model.TaxSurchargePercent); } catch(Exception ex) when(ex is JsonException or ArgumentException) { return BadRequest("Tax bands must be an ordered JSON list of LowerBound and RatePercent, starting at zero."); }
  }
  if((model.EmployeeEobiPercent>0 || model.EmployerEobiPercent>0) && (model.EobiWageBase<=0 || string.IsNullOrWhiteSpace(model.StatutorySource))) return BadRequest("Provide the applicable notified EOBI wage base and source.");
  var existing=await db.PayrollPolicies.FirstOrDefaultAsync(p=>p.CompanyId==Company);
  model.CompanyId=Company;model.UpdatedBy=Actor;model.UpdatedAtUtc=DateTime.UtcNow;
  if(existing==null){model.Id=0;db.PayrollPolicies.Add(model);}else{model.Id=existing.Id;db.Entry(existing).CurrentValues.SetValues(model);}
  Audit(null,"Payroll policy saved",JsonSerializer.Serialize(model));await db.SaveChangesAsync();return RedirectToAction(nameof(Configuration));
 }
 [HttpPost] public async Task<IActionResult> LeaveRule(string leaveType, bool isPaid)
 {
  if(!await Allowed(PayrollCapability.ConfigureSalary))return Forbid();
  if(string.IsNullOrWhiteSpace(leaveType) || leaveType.Trim().Length>50)return BadRequest("Enter an existing leave type name.");
  leaveType=leaveType.Trim();var rule=await db.PayrollLeaveRules.FirstOrDefaultAsync(r=>r.CompanyId==Company && r.LeaveType==leaveType);
  if(rule==null){rule=new(){CompanyId=Company,LeaveType=leaveType};db.PayrollLeaveRules.Add(rule);}rule.IsPaid=isPaid;
  Audit(null,"Leave payment classification",$"{leaveType}: paid={isPaid}");await db.SaveChangesAsync();return RedirectToAction(nameof(Configuration));
 }
 public async Task<IActionResult> AttendanceReview(int id, int page = 1, string? search = null, bool exceptionsOnly = false)
 {
  if(!await Allowed(PayrollCapability.VerifyAttendance) && !await Allowed(PayrollCapability.CloseAttendance))return Forbid();
  var period=await db.PayrollPeriods.FirstOrDefaultAsync(p=>p.CompanyId==Company && p.Id==id);if(period==null)return NotFound();
  if(period.Stage>=PayrollStage.AttendanceClosed)return BadRequest("Attendance is closed. Request reopening before reviewing live attendance.");
  var policy=await db.PayrollPolicies.FirstOrDefaultAsync(p=>p.CompanyId==Company);if(policy==null)return BadRequest("Configure the payroll policy first.");
  var rows=await PayrollAttendanceService.BuildAsync(db,period,policy);
  ViewBag.EmployeeCount=rows.Select(r=>r.EmployeeId).Distinct().Count();ViewBag.ExceptionCount=rows.Count(r=>r.Exception!=null);ViewBag.UnpaidTotal=rows.Sum(r=>r.UnpaidDays);
  var filtered=rows.Where(r=>(!exceptionsOnly || r.Exception!=null) && (string.IsNullOrWhiteSpace(search) || r.EmployeeNumber.Contains(search,StringComparison.OrdinalIgnoreCase) || r.EmployeeName.Contains(search,StringComparison.OrdinalIgnoreCase))).OrderByDescending(r=>r.Exception!=null).ThenBy(r=>r.EmployeeNumber).ThenByDescending(r=>r.Date).ToList();
  var pages=Math.Max(1,(int)Math.Ceiling(filtered.Count/25d));page=Math.Clamp(page,1,pages);ViewBag.Page=page;ViewBag.Pages=pages;ViewBag.Search=search;ViewBag.ExceptionsOnly=exceptionsOnly;ViewBag.TotalRows=filtered.Count;
  ViewBag.Period=period;return View(filtered.Skip((page-1)*25).Take(25).ToList());
 }
 [HttpPost] public async Task<IActionResult> ResolveDay(int periodId,int employeeId,DateTime date,string result,string reason)
 {
  if(!await Allowed(PayrollCapability.VerifyAttendance))return Forbid();
  var period=await db.PayrollPeriods.FirstOrDefaultAsync(p=>p.CompanyId==Company && p.Id==periodId && p.Stage==PayrollStage.Open);
  if(period==null || date.Date<period.StartDate || date.Date>period.EndDate || date.Date>=DateTime.UtcNow.AddHours(5).Date || !new[]{"Paid","Unpaid","Present"}.Contains(result) || string.IsNullOrWhiteSpace(reason) || reason.Length>1000 || !await db.Employees.AnyAsync(e=>e.Id==employeeId && e.CompanyId==Company))return BadRequest("Resolve a past day in an open payroll period with a reason.");
  var resolution=await db.PayrollAttendanceResolutions.FirstOrDefaultAsync(r=>r.CompanyId==Company && r.PeriodId==periodId && r.EmployeeId==employeeId && r.Date==date.Date);
  if(resolution==null){resolution=new(){CompanyId=Company,PeriodId=periodId,EmployeeId=employeeId,Date=date.Date};db.PayrollAttendanceResolutions.Add(resolution);}
  resolution.Result=result;resolution.Reason=reason;resolution.Actor=Actor;Audit(periodId,"Attendance day resolved",$"Employee {employeeId}, {date:yyyy-MM-dd}, {result}: {reason}");await db.SaveChangesAsync();return RedirectToAction(nameof(AttendanceReview),new{id=periodId});
 }
 [HttpPost] public async Task<IActionResult> ImportAttendanceReview(int id)
 {
  if(!await Allowed(PayrollCapability.VerifyAttendance))return Forbid();
  await using var transaction=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable):null;await db.AcquirePayrollWriteLockAsync();
  var period=await db.PayrollPeriods.FirstOrDefaultAsync(p=>p.CompanyId==Company && p.Id==id && p.Stage==PayrollStage.Open);if(period==null)return BadRequest("Open the period first.");
  var policy=await db.PayrollPolicies.FirstOrDefaultAsync(p=>p.CompanyId==Company);if(policy==null)return BadRequest("Configure policy first.");
  var rows=await PayrollAttendanceService.BuildAsync(db,period,policy);if(rows.Any(r=>r.Exception!=null))return BadRequest("Resolve all daily attendance exceptions before importing totals.");
  foreach(var group in rows.GroupBy(r=>r.EmployeeId)) {
   var input=await db.PayrollInputs.FirstOrDefaultAsync(i=>i.CompanyId==Company && i.PeriodId==id && i.EmployeeId==group.Key);
   if(input==null){input=new(){CompanyId=Company,PeriodId=id,EmployeeId=group.Key};db.PayrollInputs.Add(input);}
   input.UnpaidDays=group.Sum(r=>r.UnpaidDays);input.LateOccurrences=group.Sum(r=>r.LateOccurrences);input.ScheduledDays=group.Count(r=>r.Scheduled);input.ProrationMethod=policy.ProrationMethod;input.ReviewedBy="";
   input.OvertimeApprovedBy=null;input.ReviewNotes="Imported from reconciled duty roster, approved leave, punches and recorded day resolutions. Confirm statutory eligibility and overtime separately.";
  }
  Audit(id,"Attendance totals imported",$"{rows.Select(r=>r.EmployeeId).Distinct().Count()} employees");await db.SaveChangesAsync();if(transaction!=null)await transaction.CommitAsync();return RedirectToAction(nameof(Details),new{id});
 }
 [HttpPost] public async Task<IActionResult> Loan(PayrollLoan model)
 {
  if(!await Allowed(PayrollCapability.ConfigureSalary)) return Forbid();
  if(!ModelState.IsValid || model.Principal<=0 || model.MonthlyInstallment<=0 || model.FirstPayrollMonth.Year<2000 || string.IsNullOrWhiteSpace(model.Reference) || !await db.Employees.AnyAsync(e=>e.Id==model.EmployeeId && e.CompanyId==Company)) return BadRequest("Check loan employee, reference, amount and installment.");
  model.Id=0;model.CompanyId=Company;model.CreatedBy=Actor;model.ApprovedBy=null;model.FirstPayrollMonth=new(model.FirstPayrollMonth.Year,model.FirstPayrollMonth.Month,1);
  db.PayrollLoans.Add(model);Audit(null,"Loan requested",JsonSerializer.Serialize(model));await db.SaveChangesAsync();return RedirectToAction(nameof(Configuration));
 }
 [HttpPost] public async Task<IActionResult> ApproveLoan(int id)
 {
  if(!await Allowed(PayrollCapability.VerifyPayroll)) return Forbid();
  var loan=await db.PayrollLoans.FirstOrDefaultAsync(l=>l.Id==id && l.CompanyId==Company);if(loan==null)return NotFound();
  if(loan.CreatedBy==Actor || loan.ApprovedBy!=null) return BadRequest("An independent finance verifier must approve the loan once.");
  loan.ApprovedBy=Actor;Audit(null,"Loan approved",$"Loan {id}");await db.SaveChangesAsync();return RedirectToAction(nameof(Index));
 }
 [HttpPost] public async Task<IActionResult> Adjustment(PayrollAdjustment model)
 {
  if(!await Allowed(PayrollCapability.PreparePayroll)) return Forbid();
  var original=await db.PayrollPeriods.FirstOrDefaultAsync(p=>p.Id==model.OriginalPeriodId && p.CompanyId==Company && p.Stage>=PayrollStage.Approved);
  var target=await db.PayrollPeriods.FirstOrDefaultAsync(p=>p.Id==model.TargetPeriodId && p.CompanyId==Company && p.Stage<PayrollStage.Prepared);
  if(!ModelState.IsValid || model.Amount<=0 || string.IsNullOrWhiteSpace(model.Reason) || original==null || target==null || target.EndDate<=original.EndDate || !await db.PayrollPayslips.AnyAsync(s=>s.CompanyId==Company && s.PeriodId==original.Id && s.EmployeeId==model.EmployeeId)) return BadRequest("Choose an approved source payslip and a later unprepared target period, with amount and reason.");
  model.Id=0;model.CompanyId=Company;model.CreatedBy=Actor;model.ApprovedBy=null;db.PayrollAdjustments.Add(model);Audit(target.Id,"Adjustment requested",JsonSerializer.Serialize(model));await db.SaveChangesAsync();return RedirectToAction(nameof(Details),new{id=target.Id});
 }
 [HttpPost] public async Task<IActionResult> ApproveAdjustment(int id)
 {
  if(!await Allowed(PayrollCapability.VerifyPayroll))return Forbid();
  var adjustment=await db.PayrollAdjustments.FirstOrDefaultAsync(a=>a.Id==id && a.CompanyId==Company);if(adjustment==null)return NotFound();
  if(adjustment.CreatedBy==Actor || adjustment.ApprovedBy!=null || !await db.PayrollPeriods.AnyAsync(p=>p.Id==adjustment.TargetPeriodId && p.CompanyId==Company && p.Stage<PayrollStage.Prepared))return BadRequest("Independent approval is required before target payroll preparation.");
  adjustment.ApprovedBy=Actor;Audit(adjustment.TargetPeriodId,"Adjustment approved",$"Adjustment {id}");await db.SaveChangesAsync();return RedirectToAction(nameof(Details),new{id=adjustment.TargetPeriodId});
 }
 [HttpPost] public async Task<IActionResult> ApproveOvertime(int id)
 {
  if(!await Allowed(PayrollCapability.ApproveOvertime))return Forbid();
  var input=await db.PayrollInputs.FirstOrDefaultAsync(i=>i.Id==id && i.CompanyId==Company);if(input==null)return NotFound();
  var approverId=int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
  if(!await Allowed(PayrollCapability.VerifyAttendance) && !await db.Employees.AnyAsync(e=>e.Id==input.EmployeeId && e.CompanyId==Company && e.InchargeEmployeeId==approverId))return Forbid();
  if(string.IsNullOrWhiteSpace(input.ReviewedBy) || input.ReviewedBy==Actor || input.ApprovedOvertimeHours<=0 || input.OvertimeApprovedBy!=null)return BadRequest("Complete the employee review, then a separate overtime approver must approve the submitted hours.");
  input.OvertimeApprovedBy=Actor;Audit(input.PeriodId,"Overtime approved",$"Employee {input.EmployeeId}: {input.ApprovedOvertimeHours} hours at {input.OvertimeRate} PKR");await db.SaveChangesAsync();return RedirectToAction(nameof(Overtime));
 }
}
