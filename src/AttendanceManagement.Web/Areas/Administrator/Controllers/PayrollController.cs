using AttendanceManagement.Domain.Entities;
using AttendanceManagement.Infrastructure.Data;
using AttendanceManagement.Web.Services;
using AttendanceManagement.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
namespace AttendanceManagement.Web.Areas.Administrator.Controllers;
[Area("Administrator"), Authorize]
[TypeFilter(typeof(PayrollFeedbackFilter))]
public partial class PayrollController(AttendanceDbContext db) : Controller
{
 Guid Company => PayrollAccess.Company(User);
 string Actor => PayrollAccess.Actor(User);
 void Audit(int? id, string action, string reason) => db.PayrollAudits.Add(new() { CompanyId = Company, PeriodId = id, Actor = Actor, Action = action, Reason = reason });
 async Task<bool> Allowed(PayrollCapability capability) => await PayrollAccess.HasAsync(db, User, capability);
 async Task<bool> CanSee()
 {
  if (PayrollAccess.IsSetupAdmin(User)) return true;
  var grants = await db.PayrollRoleGrants.Where(g => g.CompanyId == Company).Select(g => g.Capability).Distinct().ToListAsync();
  return await AnyGranted(grants);
 }
 async Task<bool> AnyGranted(List<PayrollCapability> grants) { foreach (var g in grants.Where(g => g != PayrollCapability.ApproveOvertime)) if (await Allowed(g)) return true; return false; }
 public async Task<IActionResult> Index()
 {
  if (!await CanSee()) return Forbid();
  ViewBag.SetupAdmin = PayrollAccess.IsSetupAdmin(User);
  ViewBag.Roles = await db.Roles.Where(r => r.IsActive).OrderBy(r => r.Name).ToListAsync();
  ViewBag.Grants = await db.PayrollRoleGrants.Where(g => g.CompanyId == Company).ToListAsync();
  ViewBag.Loans = await db.PayrollLoans.Where(l => l.CompanyId == Company && l.ApprovedBy == null).ToListAsync();
  return View(await db.PayrollPeriods.Where(p => p.CompanyId == Company).OrderByDescending(p => p.Year).ThenByDescending(p => p.Month).ToListAsync());
 }
 [HttpPost] public async Task<IActionResult> Grant(int roleId, PayrollCapability capability, bool enabled)
 {
  if (!PayrollAccess.IsSetupAdmin(User)) return Forbid();
  if (!Enum.IsDefined(capability) || !await db.Roles.AnyAsync(r => r.Id == roleId && r.IsActive)) return BadRequest();
  var grant = await db.PayrollRoleGrants.FirstOrDefaultAsync(g => g.CompanyId == Company && g.RoleId == roleId && g.Capability == capability);
  if (enabled && grant == null) db.PayrollRoleGrants.Add(new() { CompanyId = Company, RoleId = roleId, Capability = capability });
  if (!enabled && grant != null) db.PayrollRoleGrants.Remove(grant);
  Audit(null, "Permission changed", $"Role {roleId}: {capability} = {enabled}"); await db.SaveChangesAsync(); return RedirectToAction(nameof(Index));
 }
 [HttpPost] public async Task<IActionResult> Create(int year, int month)
 {
  if (!await Allowed(PayrollCapability.CloseAttendance)) return Forbid();
  if (year < 2000 || year > 2100 || month < 1 || month > 12) return BadRequest("Choose a valid payroll month.");
  var dates = PayrollPeriodRules.Dates(year, month);
  if (!await db.PayrollPeriods.AnyAsync(p => p.CompanyId == Company && p.Year == year && p.Month == month)) {
   db.PayrollPeriods.Add(new() { CompanyId = Company, Year = year, Month = month, StartDate = dates.Start, EndDate = dates.End });
   Audit(null, "Period created", $"{year}-{month:D2}"); await db.SaveChangesAsync();
  }
  return RedirectToAction(nameof(Index));
 }
 public async Task<IActionResult> Details(int id, int? employeeId)
 {
  if (!await CanSee()) return Forbid();
  var period = await db.PayrollPeriods.FirstOrDefaultAsync(p => p.Id == id && p.CompanyId == Company); if (period == null) return NotFound();
  ViewBag.Employees = await db.Employees.Where(e => e.CompanyId == Company && (e.IsActive || e.ResignationDate >= period.StartDate) && (!e.JoiningDate.HasValue || e.JoiningDate <= period.EndDate) && (!e.ResignationDate.HasValue || e.ResignationDate >= period.StartDate)).OrderBy(e => e.Name).ToListAsync();
  ViewBag.Inputs = await db.PayrollInputs.Where(i => i.CompanyId == Company && i.PeriodId == id).ToListAsync();
  ViewBag.EditInput = employeeId.HasValue ? ((List<PayrollInput>)ViewBag.Inputs).FirstOrDefault(i => i.EmployeeId == employeeId) : null;
  ViewBag.Slips = await db.PayrollPayslips.Where(i => i.CompanyId == Company && i.PeriodId == id).OrderBy(i => i.EmployeeName).ToListAsync();
  ViewBag.Audit = await db.PayrollAudits.Where(a => a.CompanyId == Company && a.PeriodId == id).OrderByDescending(a => a.AtUtc).ToListAsync();
  ViewBag.Adjustments = await db.PayrollAdjustments.Where(a => a.CompanyId == Company && a.TargetPeriodId == id).ToListAsync();
  return View(period);
 }
 [HttpPost] public async Task<IActionResult> Review(PayrollInput input)
 {
  if (!await Allowed(PayrollCapability.VerifyAttendance)) return Forbid();
  if (!ModelState.IsValid) return BadRequest("Check the review fields before saving.");
  var policy = await db.PayrollPolicies.FirstOrDefaultAsync(p => p.CompanyId == Company);
  if (policy == null) return BadRequest("Configure the company payroll policy before reviewing attendance.");
  input.ProrationMethod = policy.ProrationMethod;
  var period = await db.PayrollPeriods.FirstOrDefaultAsync(p => p.Id == input.PeriodId && p.CompanyId == Company);
  if (period == null || period.Stage != PayrollStage.Open) return BadRequest("Attendance must be open.");
  if (!await db.Employees.AnyAsync(e => e.Id == input.EmployeeId && e.CompanyId == Company && (e.IsActive || e.ResignationDate >= period.StartDate))) return BadRequest();
  var reviewedEmployee = await db.Employees.FirstAsync(e => e.Id == input.EmployeeId && e.CompanyId == Company);
  if ((reviewedEmployee.JoiningDate >= period.StartDate && reviewedEmployee.JoiningDate <= period.EndDate || reviewedEmployee.ResignationDate >= period.StartDate && reviewedEmployee.ResignationDate <= period.EndDate) && !input.PayableSalaryDays.HasValue) return BadRequest("Confirm payable salary days for this joining or leaving employee before saving the review.");
  if (input.LateOccurrences < 0 || input.OpeningTaxableIncome < 0 || input.OpeningTaxWithheld < 0 || input.UnpaidDays < 0 || input.ApprovedOvertimeHours < 0 || input.OvertimeRate < 0 || input.AdditionalDeductions < 0 || input.AdditionalEarnings < 0 || string.IsNullOrWhiteSpace(input.ReviewNotes) || input.ReviewNotes.Length > 2000 || !Enum.IsDefined(input.ProrationMethod)) return BadRequest("Review amounts and supply approval references in the notes.");
  try { _ = PayrollPeriodRules.UnpaidDeduction(1, input.UnpaidDays, period.Year, period.Month, input.ProrationMethod, input.ScheduledDays); } catch (ArgumentException) { return BadRequest("Invalid proration or unpaid days."); }
  var salaryDivisor = PayrollPeriodRules.Divisor(period.Year, period.Month, input.ProrationMethod, input.ScheduledDays);
  if (input.PayableSalaryDays < 0 || input.PayableSalaryDays > salaryDivisor || input.UnpaidDays > (input.PayableSalaryDays ?? salaryDivisor)) return BadRequest("Payable salary days must be between zero and the payroll divisor, and cover the unpaid days.");
  var existing = await db.PayrollInputs.FirstOrDefaultAsync(i => i.PeriodId == period.Id && i.CompanyId == Company && i.EmployeeId == input.EmployeeId);
  if (existing == null) { existing = new() { CompanyId = Company, PeriodId = period.Id, EmployeeId = input.EmployeeId }; db.PayrollInputs.Add(existing); }
  existing.UnpaidDays = input.UnpaidDays; existing.ProrationMethod = input.ProrationMethod; existing.ScheduledDays = input.ScheduledDays;
  existing.PayableSalaryDays = input.PayableSalaryDays;
  existing.ApprovedOvertimeHours = input.ApprovedOvertimeHours; existing.OvertimeRate = input.OvertimeRate;
  existing.OvertimeApprovedBy = null;
  existing.LateOccurrences = input.LateOccurrences; existing.EobiEligible = input.EobiEligible; existing.ProvidentEligible = input.ProvidentEligible;
  existing.IncomeTaxEligible = input.IncomeTaxEligible; existing.OpeningTaxableIncome = input.OpeningTaxableIncome; existing.OpeningTaxWithheld = input.OpeningTaxWithheld; existing.OpeningTaxConfirmed = input.OpeningTaxConfirmed;
  existing.AdditionalEarnings = input.AdditionalEarnings; existing.AdditionalDeductions = input.AdditionalDeductions; existing.ReviewNotes = input.ReviewNotes; existing.ReviewedBy = Actor;
  Audit(period.Id, "Attendance review saved", JsonSerializer.Serialize(new { input.EmployeeId, input.UnpaidDays, input.ApprovedOvertimeHours, input.OvertimeRate, input.AdditionalEarnings, input.AdditionalDeductions, input.ReviewNotes }));
  await db.SaveChangesAsync(); return RedirectToAction(nameof(Details), new { id = period.Id });
 }
 public async Task<IActionResult> Salaries(int? editId)
 {
  if (!await Allowed(PayrollCapability.ConfigureSalary)) return Forbid();
  ViewBag.Employees = await db.Employees.Where(e => e.CompanyId == Company).OrderBy(e => e.Name).ToListAsync();
  ViewBag.EditComponent = editId.HasValue ? await db.SalaryComponents.AsNoTracking().FirstOrDefaultAsync(s => s.Id == editId && s.CompanyId == Company) : null;
  return View(await db.SalaryComponents.Where(s => s.CompanyId == Company).OrderBy(s => s.EmployeeId).ThenBy(s => s.Name).ToListAsync());
 }
 [HttpPost] public async Task<IActionResult> Salary(SalaryComponent model)
 {
  if (!await Allowed(PayrollCapability.ConfigureSalary)) return Forbid();
  if (!ModelState.IsValid || model.MonthlyAmount < 0 || model.EffectiveFrom.Year < 2000 || model.EffectiveTo < model.EffectiveFrom || !await db.Employees.AnyAsync(e => e.Id == model.EmployeeId && e.CompanyId == Company)) return BadRequest("Check the employee, amount and effective dates.");
  await using var salaryTransaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable) : null;
  await db.AcquirePayrollWriteLockAsync();
  var existingComponent = model.Id > 0 ? await db.SalaryComponents.FirstOrDefaultAsync(s => s.Id == model.Id && s.CompanyId == Company) : null;
  if (model.Id > 0 && existingComponent == null) return NotFound();
  model.CompanyId = Company; model.Name = model.Name.Trim();
  if (await db.SalaryComponents.AnyAsync(s => s.CompanyId == Company && s.Id != model.Id && s.EmployeeId == model.EmployeeId && s.Name == model.Name && (!s.EffectiveTo.HasValue || s.EffectiveTo >= model.EffectiveFrom) && (!model.EffectiveTo.HasValue || s.EffectiveFrom <= model.EffectiveTo))) return BadRequest("This component already exists for overlapping dates. End the earlier component before the replacement starts.");
  var before = existingComponent == null ? null : JsonSerializer.Serialize(existingComponent);
  if (existingComponent == null) db.SalaryComponents.Add(model); else db.Entry(existingComponent).CurrentValues.SetValues(model);
  Audit(null, "Salary component saved", JsonSerializer.Serialize(new { Before = before, After = model })); await db.SaveChangesAsync(); if (salaryTransaction != null) await salaryTransaction.CommitAsync(); return RedirectToAction(nameof(Salaries));
 }
 [HttpPost] public async Task<IActionResult> Transition(int id, string action, string reason)
 {
  var capability = action switch { "verifyAttendance" => PayrollCapability.VerifyAttendance, "close" => PayrollCapability.CloseAttendance, "requestReopen" or "cancelReopen" => PayrollCapability.RequestReopening, "approveReopen" or "rejectReopen" => PayrollCapability.ApproveReopening, "prepare" => PayrollCapability.PreparePayroll, "verifyPayroll" or "returnPayroll" => PayrollCapability.VerifyPayroll, "approve" => PayrollCapability.ApprovePayroll, "paid" => PayrollCapability.RecordPayment, _ => (PayrollCapability?)null };
  if (!capability.HasValue || !await Allowed(capability.Value)) return Forbid();
  if (string.IsNullOrWhiteSpace(reason) || reason.Length > 2000) return BadRequest("A reason or approval reference is required (maximum 2000 characters).");
  await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable) : null;
  await db.AcquirePayrollWriteLockAsync();
  var p = await db.PayrollPeriods.FirstOrDefaultAsync(p => p.Id == id && p.CompanyId == Company); if (p == null) return NotFound();
  switch (action)
  {
   case "verifyAttendance":
    if (p.Stage != PayrollStage.Open) return BadRequest("Attendance is not open.");
    var reviewError = await AttendanceReviewError(p); if (reviewError != null) return BadRequest(reviewError);
    var reviewed = db.PayrollInputs.Where(i => i.CompanyId == Company && i.PeriodId == id).Select(i => i.EmployeeId);
    if (await db.Employees.AnyAsync(e => e.CompanyId == Company && (e.IsActive || e.ResignationDate >= p.StartDate) && (!e.JoiningDate.HasValue || e.JoiningDate <= p.EndDate) && (!e.ResignationDate.HasValue || e.ResignationDate >= p.StartDate) && !reviewed.Contains(e.Id))) return BadRequest("Every active employee needs a documented attendance review.");
    if (await db.PayrollInputs.AnyAsync(i => i.CompanyId == Company && i.PeriodId == id && i.ApprovedOvertimeHours > 0 && i.OvertimeApprovedBy == null)) return BadRequest("Overtime must be approved by an independent supervisor before attendance verification.");
    if (await db.PayrollInputs.AnyAsync(i => i.CompanyId == Company && i.PeriodId == id && i.ReviewedBy == "")) return BadRequest("Open and save each imported employee review to confirm financial amounts and statutory eligibility.");
    if (await db.LeaveApplications.AnyAsync(l => l.CompanyId == Company && l.Status == "Pending" && l.StartDate <= p.EndDate && l.EndDate >= p.StartDate)) return BadRequest("Resolve pending leave requests before verification.");
    p.Stage = PayrollStage.AttendanceVerified; break;
   case "close":
    if (p.Stage != PayrollStage.AttendanceVerified) return BadRequest("Verify attendance first.");
    var closingError = await AttendanceReviewError(p); if (closingError != null) return BadRequest(closingError);
    var staff = await db.Employees.AsNoTracking().Where(e => e.CompanyId == Company && (e.IsActive || e.ResignationDate >= p.StartDate) && (!e.JoiningDate.HasValue || e.JoiningDate <= p.EndDate) && (!e.ResignationDate.HasValue || e.ResignationDate >= p.StartDate)).ToListAsync();
    var assignments = await db.EmployeeShiftSchedules.AsNoTracking().Where(s => s.CompanyId == Company && s.IsActive && s.EffectiveFrom <= p.EndDate).ToListAsync();
    var shifts = await db.Shifts.AsNoTracking().Include(s => s.ShiftDays).Where(s => s.CompanyId == Company).ToListAsync();
    var rosterEnds = staff.Select(e => {
        var shiftId = assignments.Where(s => s.EmployeeId == e.Id).OrderByDescending(s => s.EffectiveFrom).ThenByDescending(s => s.Id).FirstOrDefault()?.ShiftId ?? e.ShiftId;
        var day = shifts.FirstOrDefault(s => s.Id == shiftId)?.ShiftDays.FirstOrDefault(d => d.DayOfWeek == p.EndDate.DayOfWeek);
        var lastEnd = day?.IsWorking == true && day.StartTime.HasValue && day.Duration.HasValue ? p.EndDate + day.StartTime.Value + day.Duration.Value : p.EndDate.AddDays(1);
        return new { EmployeeId = e.Id, End = lastEnd };
    }).ToList();
    var closingTime = rosterEnds.Select(r => r.End).Append(p.EndDate.AddDays(1)).Max();
    if (DateTime.UtcNow.AddHours(5) <= closingTime) return BadRequest($"Close after the last covered duty ends: {closingTime:dd MMM yyyy HH:mm} Pakistan time.");
    var end = p.EndDate.AddDays(2);
    var snapshot = JsonSerializer.Serialize(new {
     ClosedAtUtc = DateTime.UtcNow,
     Policy = await db.PayrollPolicies.AsNoTracking().FirstOrDefaultAsync(policy => policy.CompanyId == Company),
     LeaveRules = await db.PayrollLeaveRules.AsNoTracking().Where(rule => rule.CompanyId == Company).ToListAsync(),
     Resolutions = await db.PayrollAttendanceResolutions.AsNoTracking().Where(r => r.CompanyId == Company && r.PeriodId == id).ToListAsync(),
     RosterEnds = rosterEnds,
     ShiftAssignments = assignments,
     ShiftDefinitions = shifts.Select(s => new { s.Id, s.Name, Days = s.ShiftDays.Select(d => new { d.DayOfWeek, d.IsWorking, d.IsSunday, d.IsHoliday, d.IsAlternate, d.IsOther, d.StartTime, d.Duration, d.LunchBreak, d.PrayerBreak, d.TeaBreak, d.IsFlexible, d.FlexiIn, d.FlexiOut }) }),
     Holidays = await db.MarkDays.AsNoTracking().Where(m => m.CompanyId == Company).ToListAsync(),
     Punches = await db.Attendances.AsNoTracking().Where(a => a.CompanyId == Company && a.PunchDateTime >= p.StartDate && a.PunchDateTime < end).ToListAsync(),
     Days = await db.EmployeeCalendarDays.AsNoTracking().Where(a => a.CompanyId == Company && a.Date >= p.StartDate && a.Date <= p.EndDate).ToListAsync(),
     Leaves = await db.LeaveApplications.AsNoTracking().Where(a => a.CompanyId == Company && a.StartDate <= p.EndDate && a.EndDate >= p.StartDate).ToListAsync(),
     Inputs = await db.PayrollInputs.AsNoTracking().Where(i => i.CompanyId == Company && i.PeriodId == id).ToListAsync()
    });
    var history = string.IsNullOrWhiteSpace(p.AttendanceSnapshot) ? new System.Text.Json.Nodes.JsonArray() : System.Text.Json.Nodes.JsonNode.Parse(p.AttendanceSnapshot) is System.Text.Json.Nodes.JsonArray array ? array : new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonNode.Parse(p.AttendanceSnapshot));
    history.Add(System.Text.Json.Nodes.JsonNode.Parse(snapshot));
    p.AttendanceSnapshot = history.ToJsonString(); p.Stage = PayrollStage.AttendanceClosed; break;
   case "requestReopen":
    if (p.Stage < PayrollStage.AttendanceClosed || p.Stage >= PayrollStage.Approved || p.ReopenRequestedBy != null) return BadRequest("Only unapproved closed payroll can be reopened; use a later adjustment after approval.");
    p.ReopenRequestedBy = Actor; p.ReopenReason = reason; break;
   case "approveReopen":
    if (p.ReopenRequestedBy == null || p.ReopenRequestedBy == Actor || p.Stage >= PayrollStage.Approved) return BadRequest("A different authorized person must approve the pending request.");
    db.PayrollPayslips.RemoveRange(await db.PayrollPayslips.Where(s => s.PeriodId == id && s.CompanyId == Company).ToListAsync());
    db.PayrollLoanRecoveries.RemoveRange(await db.PayrollLoanRecoveries.Where(s => s.PeriodId == id && s.CompanyId == Company).ToListAsync());
    p.Stage = PayrollStage.Open; p.ReopenRequestedBy = null; p.ReopenReason = null; p.PreparedBy = null; p.VerifiedBy = null; break;
   case "rejectReopen":
    if (p.ReopenRequestedBy == null || p.ReopenRequestedBy == Actor) return BadRequest("A different authorized approver must reject the request.");
    p.ReopenRequestedBy = null; p.ReopenReason = null; break;
   case "cancelReopen":
    if (p.ReopenRequestedBy != Actor) return BadRequest("Only the requester can cancel this request.");
    p.ReopenRequestedBy = null; p.ReopenReason = null; break;
   case "returnPayroll":
    if (p.Stage != PayrollStage.Prepared && p.Stage != PayrollStage.FinanceVerified) return BadRequest("Only unapproved prepared payroll can be returned for correction.");
    db.PayrollPayslips.RemoveRange(await db.PayrollPayslips.Where(s => s.PeriodId == id && s.CompanyId == Company).ToListAsync());
    db.PayrollLoanRecoveries.RemoveRange(await db.PayrollLoanRecoveries.Where(s => s.PeriodId == id && s.CompanyId == Company).ToListAsync());
    p.Stage = PayrollStage.AttendanceClosed; p.PreparedBy = null; p.VerifiedBy = null; break;
   case "prepare":
    if (p.Stage != PayrollStage.AttendanceClosed || p.ReopenRequestedBy != null) return BadRequest("Close attendance and resolve reopening requests first.");
    var payrollPolicy = await db.PayrollPolicies.AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == Company);
    if (!string.IsNullOrWhiteSpace(p.AttendanceSnapshot))
    {
        using var captured = JsonDocument.Parse(p.AttendanceSnapshot);
        var last = captured.RootElement.ValueKind == JsonValueKind.Array ? captured.RootElement.EnumerateArray().Last() : captured.RootElement;
        if (last.TryGetProperty("Policy", out var capturedPolicy) && capturedPolicy.ValueKind != JsonValueKind.Null)
            payrollPolicy = capturedPolicy.Deserialize<PayrollPolicy>();
    }
    if (payrollPolicy == null) return BadRequest("Configure the company payroll policy first.");
    if (await db.PayrollPeriods.AnyAsync(other => other.CompanyId == Company && other.EndDate > p.EndDate && other.Stage >= PayrollStage.Prepared)) return BadRequest("Prepare payroll chronologically. Use a later adjustment for an already processed older month.");
    if (await db.PayrollPeriods.AnyAsync(other => other.CompanyId == Company && other.EndDate < p.EndDate && other.Stage >= PayrollStage.Prepared && other.Stage < PayrollStage.Approved)) return BadRequest("Finalize earlier prepared payroll before calculating this period's tax and loan deductions.");
    if (await db.PayrollAdjustments.AnyAsync(a => a.CompanyId == Company && a.TargetPeriodId == id && a.ApprovedBy == null)) return BadRequest("Approve or resolve pending adjustments first.");
    var inputs = await db.PayrollInputs.Where(i => i.CompanyId == Company && i.PeriodId == id).ToListAsync();
    if (inputs.Count == 0) return BadRequest("No reviewed employees.");
    foreach (var input in inputs) {
     var employee = await db.Employees.FirstAsync(e => e.Id == input.EmployeeId && e.CompanyId == Company);
     var components = await db.SalaryComponents.Where(s => s.CompanyId == Company && s.EmployeeId == input.EmployeeId && s.EffectiveFrom <= p.EndDate && (!s.EffectiveTo.HasValue || s.EffectiveTo >= p.EndDate)).ToListAsync();
     if (!components.Any(c => !c.IsDeduction)) return BadRequest($"Salary structure missing for employee {employee.EmployeeNo}.");
     if ((employee.JoiningDate >= p.StartDate && employee.JoiningDate <= p.EndDate || employee.ResignationDate >= p.StartDate && employee.ResignationDate <= p.EndDate) && !input.PayableSalaryDays.HasValue) return BadRequest($"Reopen and confirm payable salary days for joining/leaving employee {employee.EmployeeNo}.");
     var employmentFactor = input.PayableSalaryDays.HasValue ? input.PayableSalaryDays.Value / PayrollPeriodRules.Divisor(p.Year, p.Month, payrollPolicy.ProrationMethod, input.ScheduledDays) : 1m;
     var unpaid = PayrollPeriodRules.UnpaidDeduction(components.Where(c => !c.IsDeduction && c.ProrateForUnpaidDays).Sum(c => c.MonthlyAmount), input.UnpaidDays, p.Year, p.Month, payrollPolicy.ProrationMethod, input.ScheduledDays);
     var automation = await PayrollAutomationService.CalculateAsync(db, p, input, components, payrollPolicy);
     var gross = decimal.Round(components.Where(c => !c.IsDeduction).Sum(c => decimal.Round(c.MonthlyAmount * employmentFactor, 2, MidpointRounding.AwayFromZero)) + input.ApprovedOvertimeHours * input.OvertimeRate + input.AdditionalEarnings + automation.AdjustmentEarnings, 2, MidpointRounding.AwayFromZero);
     var deductions = decimal.Round(components.Where(c => c.IsDeduction).Sum(c => c.MonthlyAmount) + unpaid + input.AdditionalDeductions + automation.IncomeTax + automation.EmployeeProvident + automation.EmployeeEobi + automation.LoanRecovery + automation.AdjustmentDeductions + automation.LateDeduction, 2, MidpointRounding.AwayFromZero);
     if (deductions > gross) return BadRequest($"Deductions exceed earnings for {employee.EmployeeNo}.");
     db.PayrollPayslips.Add(new() { CompanyId = Company, PeriodId = id, EmployeeId = employee.Id, EmployeeName = employee.Name, EmployeeNumber = employee.EmployeeNo, Gross = gross, Deductions = deductions, Net = gross - deductions, BreakdownJson = JsonSerializer.Serialize(new { Components = components, EmploymentFactor = employmentFactor, Review = input, UnpaidDeduction = unpaid, Automation = automation }) });
    }
    p.PreparedBy = Actor; p.Stage = PayrollStage.Prepared; break;
   case "verifyPayroll":
    if (p.Stage != PayrollStage.Prepared || p.PreparedBy == Actor || p.ReopenRequestedBy != null) return BadRequest("A different finance verifier must verify the prepared payroll.");
    p.VerifiedBy = Actor; p.Stage = PayrollStage.FinanceVerified; break;
   case "approve":
    if (p.Stage != PayrollStage.FinanceVerified || p.PreparedBy == Actor || p.VerifiedBy == Actor || p.ReopenRequestedBy != null) return BadRequest("Final approval requires an independent approver and finance verification.");
    p.Stage = PayrollStage.Approved; break;
   case "paid": if (p.Stage != PayrollStage.Approved) return BadRequest("Approve payroll first."); p.Stage = PayrollStage.Paid; break;
  }
  Audit(id, action, reason); await db.SaveChangesAsync(); if (transaction != null) await transaction.CommitAsync(); return RedirectToAction(nameof(Details), new { id });
 }
 public async Task<IActionResult> Payslips()
 {
  if (PayrollAccess.IsSetupAdmin(User))
  {
   ViewBag.AdministratorAccount = true;
   return View(new List<PayrollPayslip>());
  }
  var employee = await db.Employees.ForUser(User).FirstOrDefaultAsync(); if (employee == null) return Forbid();
  var periods = db.PayrollPeriods.Where(p => p.CompanyId == Company && p.Stage >= PayrollStage.Approved).Select(p => p.Id);
  return View(await db.PayrollPayslips.Where(s => s.CompanyId == Company && s.EmployeeId == employee.Id && periods.Contains(s.PeriodId)).OrderByDescending(s => s.Id).ToListAsync());
 }
 public async Task<IActionResult> Export(int id)
 {
  if (!await Allowed(PayrollCapability.PreparePayroll) && !await Allowed(PayrollCapability.VerifyPayroll) && !await Allowed(PayrollCapability.ApprovePayroll)) return Forbid();
  var period = await db.PayrollPeriods.FirstOrDefaultAsync(p => p.Id == id && p.CompanyId == Company);
  if (period == null) return NotFound();
  var slips = await db.PayrollPayslips.Where(s => s.CompanyId == Company && s.PeriodId == id).OrderBy(s => s.EmployeeNumber).ToListAsync();
  string Cell(string text) => "\"" + ((text.Length > 0 && "=+-@\t\r".Contains(text[0])) ? "'" : "") + text.Replace("\"", "\"\"") + "\"";
  var csv = new System.Text.StringBuilder("Employee number,Employee name,Gross PKR,Deductions PKR,Net PKR\r\n");
  foreach (var s in slips) csv.AppendLine(string.Join(",", Cell(s.EmployeeNumber), Cell(s.EmployeeName), s.Gross.ToString("F2", System.Globalization.CultureInfo.InvariantCulture), s.Deductions.ToString("F2", System.Globalization.CultureInfo.InvariantCulture), s.Net.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)));
  return File(System.Text.Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", $"payroll-{period.Year}-{period.Month:D2}.csv");
 }
 public async Task<IActionResult> Payslip(int id)
 {
  var slip = await db.PayrollPayslips.FirstOrDefaultAsync(s => s.CompanyId == Company && s.Id == id); if (slip == null) return NotFound();
  var employee = await db.Employees.ForUser(User).FirstOrDefaultAsync();
  var period = await db.PayrollPeriods.FirstAsync(p => p.CompanyId == Company && p.Id == slip.PeriodId);
  if (!(employee?.Id == slip.EmployeeId && period.Stage >= PayrollStage.Approved) && !await Allowed(PayrollCapability.VerifyPayroll) && !await Allowed(PayrollCapability.PreparePayroll) && !await Allowed(PayrollCapability.ApprovePayroll)) return Forbid();
  ViewBag.Period = period; return View(slip);
 }
}
