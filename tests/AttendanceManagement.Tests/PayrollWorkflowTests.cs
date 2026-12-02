using System.Security.Claims;
using AttendanceManagement.Domain.Entities;
using AttendanceManagement.Infrastructure.Data;
using AttendanceManagement.Web.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;
public class PayrollWorkflowTests
{
 [Fact] public async Task CompanyAdminCanOpenPermissionSetupWithoutPayrollGrants()
 {
  await using var db=Db();var company=new Company{Name="Hospital"};db.Add(company);await db.SaveChangesAsync();
  var http=new Microsoft.AspNetCore.Http.DefaultHttpContext();
  http.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("CompanyId",company.Id.ToString()),new Claim(ClaimTypes.Role,"SuperUser"),new Claim(ClaimTypes.NameIdentifier,"1")},"Test"));
  var controller=new AttendanceManagement.Web.Areas.Administrator.Controllers.PayrollController(db){ControllerContext=new Microsoft.AspNetCore.Mvc.ControllerContext{HttpContext=http}};
  Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index());
  Assert.True((bool)controller.ViewBag.SetupAdmin);
  Assert.True(await PayrollAccess.HasAsync(db,http.User,PayrollCapability.ConfigureSalary));
  Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Configuration());
  Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Salaries(null));
  var payslips=Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Payslips());
  Assert.Empty(Assert.IsType<List<PayrollPayslip>>(payslips.Model));
  Assert.True((bool)controller.ViewBag.AdministratorAccount);
  Assert.False(await PayrollAccess.HasAsync(db,http.User,PayrollCapability.VerifyPayroll));
  Assert.False(await PayrollAccess.HasAsync(db,http.User,PayrollCapability.ApprovePayroll));
 }
 AttendanceDbContext Db() => new(new DbContextOptionsBuilder<AttendanceDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
 [Theory]
 [InlineData(24, true)] [InlineData(25, true)] [InlineData(26, false)]
 public async Task ClosedPeriodProtectsDutyAndOvernightPunches(int day, bool blocked)
 {
  await using var db=Db(); var company=Guid.NewGuid();
  db.PayrollPeriods.Add(new(){CompanyId=company,Year=2026,Month=11,StartDate=new(2026,10,25),EndDate=new(2026,11,24),Stage=PayrollStage.AttendanceClosed}); await db.SaveChangesAsync();
  db.Attendances.Add(new(){CompanyId=company,EmployeeId=1,PunchDateTime=new(2026,11,day,8,0,0),PunchType="In"});
  if(blocked) await Assert.ThrowsAsync<PayrollRuleException>(()=>db.SaveChangesAsync()); else await db.SaveChangesAsync();
 }
 [Fact] public async Task AnotherCompanyIsNotLocked()
 {
  await using var db=Db(); db.PayrollPeriods.Add(new(){CompanyId=Guid.NewGuid(),StartDate=new(2026,10,25),EndDate=new(2026,11,24),Stage=PayrollStage.AttendanceClosed}); await db.SaveChangesAsync();
  db.Attendances.Add(new(){CompanyId=Guid.NewGuid(),EmployeeId=1,PunchDateTime=new(2026,11,20),PunchType="In"}); await db.SaveChangesAsync();
 }
 [Fact] public async Task MovingAnExistingPunchOutOfLockedPeriodIsRejected()
 {
  await using var db=Db(); var company=Guid.NewGuid(); var punch=new Attendance{CompanyId=company,EmployeeId=1,PunchDateTime=new(2026,11,20),PunchType="In"}; db.Attendances.Add(punch); await db.SaveChangesAsync();
  db.PayrollPeriods.Add(new(){CompanyId=company,StartDate=new(2026,10,25),EndDate=new(2026,11,24),Stage=PayrollStage.AttendanceClosed}); await db.SaveChangesAsync();
  punch.PunchDateTime=new(2026,12,20); await Assert.ThrowsAsync<PayrollRuleException>(()=>db.SaveChangesAsync());
 }
 [Fact] public async Task ApprovedPayslipsAndAuditCannotBeModified()
 {
  await using var db=Db();var company=Guid.NewGuid(); var period=new PayrollPeriod{CompanyId=company};db.PayrollPeriods.Add(period);await db.SaveChangesAsync();
  var slip=new PayrollPayslip{CompanyId=company,PeriodId=period.Id,EmployeeId=1,Net=100};db.PayrollPayslips.Add(slip);await db.SaveChangesAsync();period.Stage=PayrollStage.Approved;await db.SaveChangesAsync();slip.Net=200;await Assert.ThrowsAsync<PayrollRuleException>(()=>db.SaveChangesAsync());
 }
 [Fact] public async Task GeneralViewDoesNotGrantPayrollApproval()
 {
  await using var db=Db();var company=new Company{Name="Hospital"};var employee=new Employee{Company=company,EmployeeNo="TEST",Name="Test"};var role=new Role{Name="Admin"};db.AddRange(employee,role);await db.SaveChangesAsync();
  db.RoleAssignments.Add(new(){CompanyId=company.Id,RoleId=role.Id,EmployeeId=employee.Id,AssignmentType="Individual"});await db.SaveChangesAsync();
  var user=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("CompanyId",company.Id.ToString()),new Claim("IsEmployee","true"),new Claim(ClaimTypes.NameIdentifier,employee.Id.ToString())},"Test"));
  Assert.False(await PayrollAccess.HasAsync(db,user,PayrollCapability.ApprovePayroll));
  db.PayrollRoleGrants.Add(new(){CompanyId=company.Id,RoleId=role.Id,Capability=PayrollCapability.ApprovePayroll});await db.SaveChangesAsync();
  Assert.True(await PayrollAccess.HasAsync(db,user,PayrollCapability.ApprovePayroll));
  Assert.False(await PayrollAccess.HasAsync(db,user,PayrollCapability.CloseAttendance));
 }

 [Fact] public async Task PayrollNeedsIndependentVerificationAndApprovalAndProtectsPayslipAccess()
 {
  await using var db=Db();var company=new Company{Name="Hospital"};var role=new Role{Name="Payroll"};
  var employees=Enumerable.Range(1,3).Select(n=>new Employee{Company=company,EmployeeNo="P"+n,Name="Payroll "+n}).ToList();db.Add(company);db.Add(role);db.AddRange(employees);await db.SaveChangesAsync();
  foreach(var employee in employees) db.RoleAssignments.Add(new(){CompanyId=company.Id,RoleId=role.Id,EmployeeId=employee.Id,AssignmentType="Individual"});
  foreach(var capability in new[]{PayrollCapability.PreparePayroll,PayrollCapability.VerifyPayroll,PayrollCapability.ApprovePayroll}) db.PayrollRoleGrants.Add(new(){CompanyId=company.Id,RoleId=role.Id,Capability=capability});
  var period=new PayrollPeriod{CompanyId=company.Id,Year=2026,Month=12,StartDate=new(2026,11,25),EndDate=new(2026,12,24)};db.PayrollPeriods.Add(period);await db.SaveChangesAsync();
  db.PayrollInputs.Add(new(){CompanyId=company.Id,PeriodId=period.Id,EmployeeId=employees[0].Id,UnpaidDays=2,ReviewNotes="Verified"});
  db.SalaryComponents.Add(new(){CompanyId=company.Id,EmployeeId=employees[0].Id,Name="Basic",MonthlyAmount=60000,ProrateForUnpaidDays=true,EffectiveFrom=new(2026,1,1)});await db.SaveChangesAsync();period.Stage=PayrollStage.AttendanceClosed;await db.SaveChangesAsync();
  db.PayrollPolicies.Add(new(){CompanyId=company.Id});await db.SaveChangesAsync();
  var controller=new AttendanceManagement.Web.Areas.Administrator.Controllers.PayrollController(db);
  void Login(Employee employee) { var http=new Microsoft.AspNetCore.Http.DefaultHttpContext();http.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("CompanyId",company.Id.ToString()),new Claim("IsEmployee","true"),new Claim(ClaimTypes.NameIdentifier,employee.Id.ToString())},"Test"));controller.ControllerContext=new Microsoft.AspNetCore.Mvc.ControllerContext{HttpContext=http}; }
  Login(employees[0]);Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(await controller.Transition(period.Id,"prepare","Reviewed"));
  var slip=await db.PayrollPayslips.SingleAsync();Assert.Equal(56129.03m,slip.Net);
  Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(await controller.Transition(period.Id,"verifyPayroll","Self"));
  Login(employees[1]);Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(await controller.Transition(period.Id,"verifyPayroll","Finance checked"));
  Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(await controller.Transition(period.Id,"approve","Self"));
  Login(employees[2]);Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(await controller.Transition(period.Id,"approve","Approved"));Assert.Equal(PayrollStage.Approved,period.Stage);
  Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(await controller.Transition(period.Id,"prepare","Again"));
  db.PayrollRoleGrants.RemoveRange(await db.PayrollRoleGrants.ToListAsync());await db.SaveChangesAsync();
  Login(employees[1]);Assert.IsType<Microsoft.AspNetCore.Mvc.ForbidResult>(await controller.Payslip(slip.Id));
  Login(employees[0]);Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Payslip(slip.Id));
 }

 [Fact] public async Task NextCyclePunchAfterOvernightEndIsAllowed()
 {
  await using var db=Db();var company=Guid.NewGuid();
  var snapshot=System.Text.Json.JsonSerializer.Serialize(new[]{new{RosterEnds=new[]{new{EmployeeId=1,End=new DateTime(2026,11,25,6,0,0)}}}});
  db.PayrollPeriods.Add(new(){CompanyId=company,StartDate=new(2026,10,25),EndDate=new(2026,11,24),Stage=PayrollStage.AttendanceClosed,AttendanceSnapshot=snapshot});await db.SaveChangesAsync();
  db.Attendances.Add(new(){CompanyId=company,EmployeeId=1,PunchDateTime=new(2026,11,25,14,0,0),PunchType="In"});await db.SaveChangesAsync();
  db.Attendances.Add(new(){CompanyId=company,EmployeeId=1,PunchDateTime=new(2026,11,25,6,0,0),PunchType="Out"});await Assert.ThrowsAsync<PayrollRuleException>(()=>db.SaveChangesAsync());
 }
 [Fact] public async Task AttendanceEditInvalidatesVerificationAndCreatesAudit()
 {
  await using var db=Db();var company=Guid.NewGuid();var period=new PayrollPeriod{CompanyId=company,StartDate=new(2026,10,25),EndDate=new(2026,11,24),Stage=PayrollStage.AttendanceVerified};db.PayrollPeriods.Add(period);await db.SaveChangesAsync();
  db.Attendances.Add(new(){CompanyId=company,EmployeeId=1,PunchDateTime=new(2026,11,20),PunchType="In"});await db.SaveChangesAsync();Assert.Equal(PayrollStage.Open,period.Stage);Assert.True(await db.PayrollAudits.AnyAsync(a=>a.Action=="Verification invalidated"));
  var audit=await db.PayrollAudits.FirstAsync();audit.Reason="Tampered";await Assert.ThrowsAsync<PayrollRuleException>(()=>db.SaveChangesAsync());
 }
}

