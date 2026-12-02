using System.Security.Claims;
using AttendanceManagement.Domain.Entities;
using AttendanceManagement.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
namespace AttendanceManagement.Web.Services;
public static class PayrollAccess
{
 public static Guid Company(ClaimsPrincipal user) => Guid.TryParse(user.FindFirstValue("CompanyId"), out var id) ? id : Guid.Empty;
 public static string Actor(ClaimsPrincipal user) => (user.FindFirstValue("IsEmployee") == "true" ? "employee:" : "admin:") + user.FindFirstValue(ClaimTypes.NameIdentifier);
 public static bool IsSetupAdmin(ClaimsPrincipal user) => user.IsInRole("SuperUser") && user.FindFirstValue("IsEmployee") != "true";
 public static async Task<bool> HasAsync(AttendanceDbContext db, ClaimsPrincipal user, PayrollCapability capability)
 {
  var company = Company(user);
  if (!await db.Companies.AnyAsync(c => c.Id == company && c.IsActive)) return false;
  // Company administrators maintain payroll setup; approval remains a separate employee responsibility.
  if (IsSetupAdmin(user) && capability == PayrollCapability.ConfigureSalary) return true;
  if (user.FindFirstValue("IsEmployee") != "true" || !int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) return false;
  var employee = await db.Employees.FirstOrDefaultAsync(e => e.Id == id && e.CompanyId == company && e.IsActive);
  if (employee == null) return false;
  var groups = db.GroupEmployees.Where(g => g.EmployeeId == id && g.IsActive && g.Group!.IsActive).Select(g => g.GroupId);
  var roles = db.RoleAssignments.Where(r => r.CompanyId == company && r.IsActive && r.Role!.IsActive &&
   ((r.AssignmentType == "Individual" && r.EmployeeId == id) || (r.AssignmentType == "Group" && r.GroupId.HasValue && groups.Contains(r.GroupId.Value)))) .Select(r => r.RoleId);
  return await db.PayrollRoleGrants.AnyAsync(g => g.CompanyId == company && roles.Contains(g.RoleId) && g.Capability == capability);
 }
}
