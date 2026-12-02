using AttendanceManagement.Domain.Entities;
using AttendanceManagement.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
namespace AttendanceManagement.Web.Services;
public static class PayrollAttendanceService
{
 public static async Task<List<PayrollDayReview>> BuildAsync(AttendanceDbContext db, PayrollPeriod period, PayrollPolicy policy)
 {
  var company=period.CompanyId;var start=period.StartDate;var end=period.EndDate;var now=DateTime.UtcNow.AddHours(5);
  var employees=await db.Employees.AsNoTracking().Where(e=>e.CompanyId==company && (e.IsActive || e.ResignationDate>=start) && (!e.JoiningDate.HasValue || e.JoiningDate<=end) && (!e.ResignationDate.HasValue || e.ResignationDate>=start)).ToListAsync();
  var punches=await db.Attendances.AsNoTracking().Where(a=>a.CompanyId==company && a.PunchDateTime>=start.AddDays(-1) && a.PunchDateTime<end.AddDays(3)).OrderBy(a=>a.PunchDateTime).ThenBy(a=>a.Id).ToListAsync();
  var shifts=await db.Shifts.AsNoTracking().Include(s=>s.ShiftDays).Where(s=>s.CompanyId==company).ToListAsync();
  var schedules=await db.EmployeeShiftSchedules.AsNoTracking().Where(s=>s.CompanyId==company && s.IsActive && s.EffectiveFrom<=end).ToListAsync();
  var overrides=await db.EmployeeCalendarDays.AsNoTracking().Where(d=>d.CompanyId==company && d.Date>=start && d.Date<=end).ToListAsync();
  var leaves=await db.LeaveApplications.AsNoTracking().Where(l=>l.CompanyId==company && l.Status=="Approved" && l.StartDate<=end && l.EndDate>=start).ToListAsync();
  var rules=await db.PayrollLeaveRules.AsNoTracking().Where(r=>r.CompanyId==company).ToListAsync();
  var marks=await db.MarkDays.AsNoTracking().Where(m=>m.CompanyId==company).ToListAsync();
  var groups=await db.GroupEmployees.AsNoTracking().Where(g=>g.IsActive && g.Group!.CompanyId==company).Select(g=>new{g.EmployeeId,g.GroupId}).ToListAsync();
  var resolutions=await db.PayrollAttendanceResolutions.AsNoTracking().Where(r=>r.CompanyId==company && r.PeriodId==period.Id).ToListAsync();
  var rows=new List<PayrollDayReview>();
  foreach(var employee in employees) {
   ShiftDay? Day(DateTime date) {var schedule=schedules.Where(s=>s.EmployeeId==employee.Id && s.EffectiveFrom<=date).OrderByDescending(s=>s.EffectiveFrom).ThenByDescending(s=>s.Id).FirstOrDefault();var shiftId=schedule?.ShiftId ?? ((!employee.AssignedShiftDate.HasValue || employee.AssignedShiftDate<=date)?employee.ShiftId:null);return shifts.FirstOrDefault(s=>s.Id==shiftId)?.ShiftDays.FirstOrDefault(d=>d.DayOfWeek==date.DayOfWeek);}
   var pairs=new List<(DateTime? In,DateTime? Out)>();DateTime? pending=null;
   foreach(var punch in punches.Where(p=>p.EmployeeId==employee.Id)) {
    if(punch.PunchType.Equals("In",StringComparison.OrdinalIgnoreCase)){if(pending.HasValue)pairs.Add((pending,null));pending=punch.PunchDateTime;}
    else if(punch.PunchType.Equals("Out",StringComparison.OrdinalIgnoreCase)) {if(pending.HasValue && punch.PunchDateTime-pending.Value>TimeSpan.FromHours(24)){pairs.Add((pending,null));pending=null;}pairs.Add((pending,punch.PunchDateTime));pending=null;}
    else pairs.Add((punch.PunchDateTime,null));
   }
   if(pending.HasValue)pairs.Add((pending,null));
   DateTime DutyDate((DateTime? In,DateTime? Out) pair) {
    var instant=pair.In??pair.Out!.Value;DateTime? best=null;double distance=double.MaxValue;
    for(var offset=-1;offset<=1;offset++) {var date=instant.Date.AddDays(offset);var d=Day(date);if(d?.IsWorking!=true || !d.StartTime.HasValue || !d.Duration.HasValue)continue;var expected=date+d.StartTime.Value;var finish=expected+d.Duration.Value;var boundary=pair.In.HasValue?expected:finish;
     if(instant>=expected.AddHours(-4) && instant<=finish.AddHours(4) && Math.Abs((instant-boundary).TotalMinutes)<distance){best=date;distance=Math.Abs((instant-boundary).TotalMinutes);}}
    return best??instant.Date;
   }
   var byDay=pairs.GroupBy(DutyDate).ToDictionary(g=>g.Key,g=>g.ToList());
   for(var date=start;date<=end;date=date.AddDays(1)) {
    if(employee.JoiningDate.HasValue && date<employee.JoiningDate.Value.Date || employee.ResignationDate.HasValue && date>employee.ResignationDate.Value.Date)continue;
    var d=Day(date);var work=d?.IsWorking==true;string? error=null;var status=work?"Working":"Off";
    if(d==null)error="No effective shift configured";
    if(d?.IsAlternate==true || d?.IsOther==true)error="Define this rotating/custom duty in the daily calendar";
    var groupIds=groups.Where(g=>g.EmployeeId==employee.Id).Select(g=>g.GroupId).ToHashSet();
    var matching=marks.Where(m=>(m.AppliesToAllGroups || m.GroupId.HasValue && groupIds.Contains(m.GroupId.Value)) && MarkDayDates.GetOccurrences(m,date,date).Any()).OrderBy(m=>m.Id).LastOrDefault();
    if(matching!=null){if(matching.IsOff || matching.IsGazettedHoliday || matching.IsProvincialHoliday || matching.IsEid){work=false;status="Holiday";error=null;}else if(matching.IsOn){work=true;status="Working";}else if(matching.IsStrike)error="Strike day requires HR resolution";}
    var calendar=overrides.LastOrDefault(o=>o.EmployeeId==employee.Id && o.Date.Date==date);
    if(calendar!=null){if(new[]{"Off","Sunday","Gazetted","Provincial"}.Contains(calendar.DayStatus)){work=false;status=calendar.DayStatus;error=null;}else if(calendar.DayStatus=="Working"){work=true;status="Working";error=null;}else error="Calendar status requires HR resolution";}
    var daily=byDay.GetValueOrDefault(date) ?? new();
    var leave=leaves.Where(l=>l.EmployeeId==employee.Id && l.StartDate.Date<=date && l.EndDate.Date>=date).ToList();
    decimal unpaid=0, overtime=0;var late=0;
    if(work) {
     var scheduledEnd=d?.StartTime.HasValue==true && d.Duration.HasValue?date+d.StartTime.Value+d.Duration.Value:date.AddDays(1);
     if(scheduledEnd>now)error="Duty has not finished";
     if(leave.Count>1)error="Overlapping approved leave";
     if(leave.Count==1){var rule=rules.FirstOrDefault(r=>string.Equals(r.LeaveType,leave[0].LeaveType,StringComparison.OrdinalIgnoreCase));if(rule==null)error="Classify this leave type as paid or unpaid";else {status=rule.IsPaid?"Paid leave":"Unpaid leave";unpaid=rule.IsPaid?0:1;}if(daily.Count>0)error="Punches overlap approved leave";}
     else if(daily.Count==0){status="Absent";unpaid=1;}
     else if(daily.Any(pair=>!pair.In.HasValue || !pair.Out.HasValue)){status="Exception";error="Missing or repeated punch";}
     else if(d?.StartTime.HasValue!=true || !d.Duration.HasValue || d.Duration<=TimeSpan.Zero){error="Working hours are not configured";}
     else {
      status="Present";var worked=daily.Sum(pair=>(pair.Out!.Value-pair.In!.Value).TotalMinutes);var expected=Math.Max(0,(d.Duration.Value-(d.LunchBreak??TimeSpan.Zero)-(d.PrayerBreak??TimeSpan.Zero)-(d.TeaBreak??TimeSpan.Zero)).TotalMinutes);
      if(worked<expected)error="Short working hours require review";
      if(!d.IsFlexible && daily.Min(pair=>pair.In!.Value)>date+d.StartTime.GetValueOrDefault()+TimeSpan.FromMinutes(policy.LateGraceMinutes))late=1;
      // Break treatment can differ by hospital. Overtime is a candidate only and needs explicit supervisor approval.
      overtime=decimal.Round((decimal)Math.Max(0,worked-d.Duration.Value.TotalMinutes)/60m,2);
     }
    } else if(daily.Count>0){status="Off-day attendance";error="Review work on an off day or holiday";}
    var resolved=resolutions.FirstOrDefault(r=>r.EmployeeId==employee.Id && r.Date.Date==date);
    if(resolved!=null && date<now.Date){status="Resolved: "+resolved.Result;unpaid=resolved.Result=="Unpaid"?1:0;error=null;}
    rows.Add(new(employee.Id,employee.EmployeeNo,employee.Name,date,status,unpaid,late,overtime,work,error));
   }
  }
  return rows;
 }
}
