using AttendanceManagement.Domain.Entities;
using AttendanceManagement.Infrastructure.Data;
using AttendanceManagement.Web.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;
public class PayrollAutomationTests
{
 AttendanceDbContext Db()=>new(new DbContextOptionsBuilder<AttendanceDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
 // Synthetic bands exercise the engine; these are not statutory Pakistan rates.
 static readonly PayrollTaxBand[] Bands=[new(0,0),new(100000,10),new(200000,20)];
 [Theory] [InlineData(100000,0)] [InlineData(150000,5000)] [InlineData(200000,10000)] [InlineData(250000,20000)]
 public void ProgressiveTaxBoundaries(decimal income,decimal expected)=>Assert.Equal(expected,PayrollTaxCalculator.AnnualTax(income,Bands));
 [Fact] public void WithholdingUsesPriorTaxAndRemainingMonths()
 {
  Assert.Equal(2500,PayrollTaxCalculator.MonthlyWithholding(250000,5000,6,Bands));
  Assert.Equal(0,PayrollTaxCalculator.MonthlyWithholding(150000,6000,6,Bands));
  Assert.Equal(22000,PayrollTaxCalculator.AnnualTax(250000,Bands,200000,10));
  Assert.Throws<ArgumentException>(()=>PayrollTaxCalculator.AnnualTax(10,[new(10,1)]));
  Assert.Throws<ArgumentException>(()=>PayrollTaxCalculator.AnnualTax(10,[new(0,1),new(0,2)]));
 }
 [Fact] public async Task ContributionsKeepEmployerCostSeparateAndLoanCapsFinalInstallment()
 {
  await using var db=Db();var company=Guid.NewGuid();var period=new PayrollPeriod{CompanyId=company,Year=2026,Month=12};db.PayrollPeriods.Add(period);await db.SaveChangesAsync();
  var loan=new PayrollLoan{CompanyId=company,EmployeeId=1,Reference="TEST",Principal=250,MonthlyInstallment=100,FirstPayrollMonth=new(2026,1,1),ApprovedBy="finance"};db.PayrollLoans.Add(loan);await db.SaveChangesAsync();
  db.PayrollLoanRecoveries.Add(new(){CompanyId=company,LoanId=loan.Id,PeriodId=999,Amount=200});await db.SaveChangesAsync();
  var policy=new PayrollPolicy{CompanyId=company,EmployeeProvidentPercent=2,EmployerProvidentPercent=3,EobiWageBase=10000,EmployeeEobiPercent=1,EmployerEobiPercent=5,LateOccurrencesPerPenalty=3,LatePenaltyDays=1};
  var input=new PayrollInput{EmployeeId=1,ProvidentEligible=true,EobiEligible=true,LateOccurrences=3};
  var result=await PayrollAutomationService.CalculateAsync(db,period,input,[new(){MonthlyAmount=60000,ProvidentFundBase=true,ProrateForUnpaidDays=true}],policy);
  Assert.Equal(1200,result.EmployeeProvident);Assert.Equal(1800,result.EmployerProvident);Assert.Equal(100,result.EmployeeEobi);Assert.Equal(500,result.EmployerEobi);Assert.Equal(50,result.LoanRecovery);Assert.Equal(1935.48m,result.LateDeduction);
  await db.SaveChangesAsync();await Assert.ThrowsAsync<PayrollRuleException>(()=>PayrollAutomationService.CalculateAsync(db,period,input,[],policy));
 }
 [Fact] public async Task MissingTaxConfigurationCannotSilentlyProduceZeroTax()
 {
  await using var db=Db();var period=new PayrollPeriod{CompanyId=Guid.NewGuid(),Year=2026,Month=12};
  await Assert.ThrowsAsync<PayrollRuleException>(()=>PayrollAutomationService.CalculateAsync(db,period,new(){IncomeTaxEligible=true,EmployeeId=1},[new(){MonthlyAmount=100000}],new()));
 }
 [Fact] public async Task RosterReconciliationSeparatesPaidLeaveAndUnpaidLeaveAndMissingPunches()
 {
  await using var db=Db();var company=new Company{Name="Hospital"};var shift=new Shift{Company=company,Name="Day"};
  foreach(var day in Enum.GetValues<DayOfWeek>())shift.ShiftDays.Add(new(){DayOfWeek=day,IsWorking=true,StartTime=TimeSpan.FromHours(8),Duration=TimeSpan.FromHours(8)});
  var employee=new Employee{Company=company,EmployeeNo="P1",Name="Test",Shift=shift};db.Add(employee);await db.SaveChangesAsync();
  db.PayrollLeaveRules.AddRange(new(){CompanyId=company.Id,LeaveType="Paid",IsPaid=true},new(){CompanyId=company.Id,LeaveType="Unpaid",IsPaid=false});
  db.LeaveApplications.AddRange(new(){CompanyId=company.Id,EmployeeId=employee.Id,LeaveType="Paid",Status="Approved",StartDate=new(2026,1,1),EndDate=new(2026,1,1),LeaveNumber="P"},new(){CompanyId=company.Id,EmployeeId=employee.Id,LeaveType="Unpaid",Status="Approved",StartDate=new(2026,1,2),EndDate=new(2026,1,2),LeaveNumber="U"});
  db.Attendances.Add(new(){CompanyId=company.Id,EmployeeId=employee.Id,PunchDateTime=new(2026,1,3,8,0,0),PunchType="In"});await db.SaveChangesAsync();
  var rows=await PayrollAttendanceService.BuildAsync(db,new(){CompanyId=company.Id,StartDate=new(2026,1,1),EndDate=new(2026,1,3)},new());
  Assert.Equal(0,rows[0].UnpaidDays);Assert.Equal("Paid leave",rows[0].Status);Assert.Equal(1,rows[1].UnpaidDays);Assert.Contains("punch",rows[2].Exception!,StringComparison.OrdinalIgnoreCase);
 }

 [Fact] public async Task PartialEmploymentScalesTaxableAndProvidentBaseButNotEmployerIntoNetDeductions()
 {
  await using var db=Db();var period=new PayrollPeriod{CompanyId=Guid.NewGuid(),Year=2026,Month=12};
  var result=await PayrollAutomationService.CalculateAsync(db,period,new(){EmployeeId=1,PayableSalaryDays=15,ProvidentEligible=true},[new(){MonthlyAmount=62000,ProvidentFundBase=true}],new(){EmployeeProvidentPercent=2,EmployerProvidentPercent=3});
  Assert.Equal(30000,result.TaxableIncome);Assert.Equal(600,result.EmployeeProvident);Assert.Equal(900,result.EmployerProvident);
 }
 [Fact] public async Task OvertimeOnlyRoleCannotReadGeneralPayroll()
 {
  await using var db=Db();var company=new Company{Name="Hospital"};var employee=new Employee{Company=company,EmployeeNo="S",Name="Supervisor"};var role=new Role{Name="Supervisor"};db.AddRange(employee,role);await db.SaveChangesAsync();
  db.RoleAssignments.Add(new(){CompanyId=company.Id,RoleId=role.Id,EmployeeId=employee.Id,AssignmentType="Individual"});db.PayrollRoleGrants.Add(new(){CompanyId=company.Id,RoleId=role.Id,Capability=PayrollCapability.ApproveOvertime});await db.SaveChangesAsync();
  var http=new Microsoft.AspNetCore.Http.DefaultHttpContext();http.User=new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]{new System.Security.Claims.Claim("CompanyId",company.Id.ToString()),new System.Security.Claims.Claim("IsEmployee","true"),new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier,employee.Id.ToString())},"Test"));
  var controller=new AttendanceManagement.Web.Areas.Administrator.Controllers.PayrollController(db){ControllerContext=new Microsoft.AspNetCore.Mvc.ControllerContext{HttpContext=http}};
  Assert.IsType<Microsoft.AspNetCore.Mvc.ForbidResult>(await controller.Index());Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Overtime());
 }
}
