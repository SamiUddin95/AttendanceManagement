using AttendanceManagement.Domain.Entities;
namespace AttendanceManagement.Web.ViewModels.Shifts;

public class MyShiftViewModel
{
    public Shift? Current { get; set; }
    public DateTime? EffectiveFrom { get; set; }
    public List<EmployeeShiftSchedule> Upcoming { get; set; } = new();
}
