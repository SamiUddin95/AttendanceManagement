using AttendanceManagement.Domain.Entities;
using Xunit;

public class PayrollPeriodRulesTests
{
    [Theory]
    [InlineData(2026, 12, 2026, 11, 31)]
    [InlineData(2027, 1, 2026, 12, 31)]
    [InlineData(2028, 2, 2028, 1, 29)]
    [InlineData(2027, 2, 2027, 1, 28)]
    public void UsesPayrollMonthCalendar(int year, int month, int previousYear, int previousMonth, int divisor)
    {
        var period = PayrollPeriodRules.Dates(year, month);
        Assert.Equal(new DateTime(previousYear, previousMonth, 25), period.Start);
        Assert.Equal(new DateTime(year, month, 24), period.End);
        Assert.Equal(divisor, PayrollPeriodRules.Divisor(year, month, SalaryProrationMethod.ActualCalendarDays));
    }

    [Fact]
    public void CalculatesWithoutRoundingDailyRateFirst()
    {
        Assert.Equal(3870.97m, PayrollPeriodRules.UnpaidDeduction(60000, 2, 2026, 12, SalaryProrationMethod.ActualCalendarDays));
        Assert.Equal(4000m, PayrollPeriodRules.UnpaidDeduction(60000, 2, 2026, 12, SalaryProrationMethod.FixedThirtyDays));
        Assert.Equal(5000m, PayrollPeriodRules.UnpaidDeduction(60000, 2, 2026, 12, SalaryProrationMethod.ScheduledWorkingDays, 24));
    }

    [Fact]
    public void RejectsInvalidInputs()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PayrollPeriodRules.UnpaidDeduction(60000, -1, 2026, 12, SalaryProrationMethod.ActualCalendarDays));
        Assert.Throws<ArgumentOutOfRangeException>(() => PayrollPeriodRules.Divisor(2026, 12, SalaryProrationMethod.ScheduledWorkingDays));
    }
}
