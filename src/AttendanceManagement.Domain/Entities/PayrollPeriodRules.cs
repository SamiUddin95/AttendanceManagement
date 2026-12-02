namespace AttendanceManagement.Domain.Entities;

public enum SalaryProrationMethod { ActualCalendarDays, FixedThirtyDays, ScheduledWorkingDays }

/// <summary>Calendar rules shared by payroll preparation and attendance closing.</summary>
public static class PayrollPeriodRules
{
    public static (DateTime Start, DateTime End) Dates(int year, int month)
    {
        if (year < 2000 || year > 2100) throw new ArgumentOutOfRangeException(nameof(year));
        var end = new DateTime(year, month, 24);
        return (end.AddMonths(-1).AddDays(1), end);
    }

    public static int Divisor(int year, int month, SalaryProrationMethod method, int scheduledDays = 0)
    {
        _ = Dates(year, month);
        return method switch
        {
            SalaryProrationMethod.ActualCalendarDays => DateTime.DaysInMonth(year, month),
            SalaryProrationMethod.FixedThirtyDays => 30,
            SalaryProrationMethod.ScheduledWorkingDays when scheduledDays > 0 => scheduledDays,
            _ => throw new ArgumentOutOfRangeException(nameof(method), "Scheduled working days must be positive.")
        };
    }

    public static decimal UnpaidDeduction(decimal eligibleMonthlySalary, decimal unpaidDays,
        int year, int month, SalaryProrationMethod method, int scheduledDays = 0)
    {
        if (eligibleMonthlySalary < 0) throw new ArgumentOutOfRangeException(nameof(eligibleMonthlySalary));
        if (unpaidDays < 0) throw new ArgumentOutOfRangeException(nameof(unpaidDays));
        var divisor = Divisor(year, month, method, scheduledDays);
        if (unpaidDays > divisor) throw new ArgumentOutOfRangeException(nameof(unpaidDays), "Deductible days exceed the salary basis; review attendance before payroll.");
        return decimal.Round(eligibleMonthlySalary * unpaidDays / divisor, 2, MidpointRounding.AwayFromZero);
    }
}
