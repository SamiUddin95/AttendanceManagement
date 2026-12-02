using AttendanceManagement.Domain.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
namespace AttendanceManagement.Web.Security;
public sealed class PayrollFeedbackFilter : IAsyncActionFilter
{
 public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
 {
  var executed=await next();
  if(context.Controller is not Controller controller)return;
  string? message=null;
  if(executed.Exception is PayrollRuleException rule){message=rule.Message;executed.ExceptionHandled=true;}
  else if(executed.Exception is DbUpdateConcurrencyException){message="This record changed while you were reviewing it. Reload and review the latest values.";executed.ExceptionHandled=true;}
  else if(executed.Result is BadRequestObjectResult bad)message=bad.Value?.ToString() ?? "Check the submitted values.";
  if(executed.Result is ForbidResult){executed.Result=new ViewResult{ViewName="~/Areas/Administrator/Views/Payroll/AccessDenied.cshtml",StatusCode=403,ViewData=controller.ViewData,TempData=controller.TempData};return;}
  if(message!=null && context.HttpContext.Request.Method=="POST") {
   controller.TempData["ErrorMessage"]=message;
   var form=context.HttpContext.Request.HasFormContentType?context.HttpContext.Request.Form:null;
   var action=context.RouteData.Values["action"]?.ToString();
   var destination=action switch { "Review" or "Transition" or "Adjustment"=>"Details", "ResolveDay" or "ImportAttendanceReview"=>"AttendanceReview", "Salary"=>"Salaries", "Policy" or "Loan" or "LeaveRule"=>"Configuration", _=>"Index" };
   var id=form?["PeriodId"].ToString();if(string.IsNullOrEmpty(id))id=form?["periodId"].ToString();if(string.IsNullOrEmpty(id))id=form?["TargetPeriodId"].ToString();if(string.IsNullOrEmpty(id))id=form?["id"].ToString();
   executed.Result=new RedirectToActionResult(destination,"Payroll",new{area="Administrator",id,employeeId=form?["EmployeeId"].ToString()});
  } else if(message!=null){controller.ViewData["PayrollError"]=message;executed.Result=new ViewResult{ViewName="~/Areas/Administrator/Views/Payroll/Problem.cshtml",StatusCode=400,ViewData=controller.ViewData,TempData=controller.TempData};}
  else if(context.HttpContext.Request.Method=="POST" && executed.Result is RedirectToActionResult)controller.TempData["SuccessMessage"]="Changes saved.";
 }
}
