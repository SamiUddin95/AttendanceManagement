using AttendanceManagement.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;

namespace AttendanceManagement.Infrastructure.Data;

public class AttendanceDbContext : DbContext
{
    public DbSet<PayrollPeriod> PayrollPeriods => Set<PayrollPeriod>();
    public DbSet<PayrollPolicy> PayrollPolicies => Set<PayrollPolicy>();
    public DbSet<PayrollLeaveRule> PayrollLeaveRules => Set<PayrollLeaveRule>();
    public DbSet<PayrollAttendanceResolution> PayrollAttendanceResolutions => Set<PayrollAttendanceResolution>();
    public DbSet<PayrollLoan> PayrollLoans => Set<PayrollLoan>();
    public DbSet<PayrollLoanRecovery> PayrollLoanRecoveries => Set<PayrollLoanRecovery>();
    public DbSet<PayrollAdjustment> PayrollAdjustments => Set<PayrollAdjustment>();
    public DbSet<PayrollRoleGrant> PayrollRoleGrants => Set<PayrollRoleGrant>();
    public DbSet<PayrollAudit> PayrollAudits => Set<PayrollAudit>();
    public DbSet<SalaryComponent> SalaryComponents => Set<SalaryComponent>();
    public DbSet<PayrollInput> PayrollInputs => Set<PayrollInput>();
    public DbSet<PayrollPayslip> PayrollPayslips => Set<PayrollPayslip>();
    // Set for delegated employee requests; company superusers retain the existing global administration scope.
    public Guid? RestrictToCompanyId { get; set; }
    public string AuditActor { get; set; } = "system";

    private void ApplyCompanyFilter<TEntity>(ModelBuilder modelBuilder) where TEntity : class
        => modelBuilder.Entity<TEntity>().HasQueryFilter(e => !RestrictToCompanyId.HasValue || EF.Property<Guid>(e, "CompanyId") == RestrictToCompanyId.GetValueOrDefault());

    public override int SaveChanges() => SaveChangesAsync().GetAwaiter().GetResult();
    public override int SaveChanges(bool acceptAllChangesOnSuccess) => SaveChangesAsync(acceptAllChangesOnSuccess).GetAwaiter().GetResult();
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => SaveChangesAsync(true, cancellationToken);
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var ownsTransaction = Database.IsSqlServer() && Database.CurrentTransaction == null;
        await using var transaction = ownsTransaction ? await Database.BeginTransactionAsync(cancellationToken) : null;
        await AcquirePayrollWriteLockAsync(cancellationToken);
        var count = await SaveCheckedAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return count;
    }

    public async Task AcquirePayrollWriteLockAsync(CancellationToken cancellationToken = default)
    {
        if (Database.IsSqlServer())
            await Database.ExecuteSqlRawAsync("DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource=N'AttendanceManagement.Write', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000; IF @result < 0 THROW 51000, 'Another attendance or payroll update is in progress. Retry shortly.', 1;", cancellationToken);
    }

    private async Task<int> SaveCheckedAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        await PayrollLockGuard.CheckAsync(this, cancellationToken);
        if (RestrictToCompanyId.HasValue)
        {
            foreach (var entry in ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList())
            {
                var company = entry.Metadata.FindProperty("CompanyId");
                if (company != null && entry.Property("CompanyId").CurrentValue is Guid companyId && companyId != RestrictToCompanyId)
                    throw new UnauthorizedAccessException("Cannot change another company's records.");
                foreach (var foreignKey in entry.Metadata.GetForeignKeys().Where(f => f.PrincipalEntityType.FindProperty("CompanyId") != null))
                {
                    var keys = foreignKey.Properties.Select(p => entry.Property(p.Name).CurrentValue).ToArray();
                    if (keys.Any(k => k == null)) continue;
                    var principal = await FindAsync(foreignKey.PrincipalEntityType.ClrType, keys, cancellationToken);
                    if (principal == null) throw new UnauthorizedAccessException("Referenced record is not accessible in this company.");
                    if (Entry(principal).Property("CompanyId").CurrentValue is Guid owner && owner != RestrictToCompanyId)
                        throw new UnauthorizedAccessException("Referenced record belongs to another company.");
                }
            }
        }
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }
    public AttendanceDbContext(DbContextOptions<AttendanceDbContext> options) : base(options)
    {
    }

    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Country> Countries => Set<Country>();
    public DbSet<City> Cities => Set<City>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Designation> Designations => Set<Designation>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<ShiftDay> ShiftDays => Set<ShiftDay>();
    public DbSet<LeavePolicy> LeavePolicies => Set<LeavePolicy>();
    public DbSet<Leave> Leaves => Set<Leave>();
    public DbSet<LeaveDetail> LeaveDetails => Set<LeaveDetail>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<Group> Groups => Set<Group>();
    public DbSet<GroupDepartment> GroupDepartments => Set<GroupDepartment>();
    public DbSet<GroupLocation> GroupLocations => Set<GroupLocation>();
    public DbSet<GroupDesignation> GroupDesignations => Set<GroupDesignation>();
    public DbSet<GroupIncharge> GroupIncharges => Set<GroupIncharge>();
    public DbSet<AssignGroup> AssignGroups => Set<AssignGroup>();
    public DbSet<LeaveApplication> LeaveApplications => Set<LeaveApplication>();
    public DbSet<MarkDay> MarkDays => Set<MarkDay>();
    public DbSet<GroupEmployee> GroupEmployees => Set<GroupEmployee>();
    public DbSet<Attendance> Attendances => Set<Attendance>();
    public DbSet<EmployeeCalendarDay> EmployeeCalendarDays => Set<EmployeeCalendarDay>();
    public DbSet<EmployeeShiftSchedule> EmployeeShiftSchedules => Set<EmployeeShiftSchedule>();
    public DbSet<Module> Modules => Set<Module>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<RoleModule> RoleModules => Set<RoleModule>();
    public DbSet<RoleAssignment> RoleAssignments => Set<RoleAssignment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<PayrollPeriod>().HasIndex(x => new { x.CompanyId, x.Year, x.Month }).IsUnique();
        modelBuilder.Entity<PayrollPolicy>().HasIndex(x => x.CompanyId).IsUnique();
        modelBuilder.Entity<PayrollLeaveRule>().HasIndex(x => new { x.CompanyId, x.LeaveType }).IsUnique();
        modelBuilder.Entity<PayrollAttendanceResolution>().HasIndex(x => new { x.CompanyId, x.PeriodId, x.EmployeeId, x.Date }).IsUnique();
        modelBuilder.Entity<PayrollLoan>().HasIndex(x => new { x.CompanyId, x.Reference }).IsUnique();
        modelBuilder.Entity<PayrollLoanRecovery>().HasIndex(x => new { x.CompanyId, x.LoanId, x.PeriodId }).IsUnique();
        modelBuilder.Entity<PayrollRoleGrant>().HasIndex(x => new { x.CompanyId, x.RoleId, x.Capability }).IsUnique();
        modelBuilder.Entity<PayrollInput>().HasIndex(x => new { x.CompanyId, x.PeriodId, x.EmployeeId }).IsUnique();
        modelBuilder.Entity<PayrollPayslip>().HasIndex(x => new { x.CompanyId, x.PeriodId, x.EmployeeId }).IsUnique();
        foreach (var type in new[] { typeof(SalaryComponent), typeof(PayrollInput), typeof(PayrollPayslip), typeof(PayrollPolicy), typeof(PayrollLoan), typeof(PayrollLoanRecovery), typeof(PayrollAdjustment) })
            foreach (var property in type.GetProperties().Where(p => p.PropertyType == typeof(decimal) || p.PropertyType == typeof(decimal?)))
                modelBuilder.Entity(type).Property(property.Name).HasPrecision(18, 4);

        foreach (var type in modelBuilder.Model.GetEntityTypes().Where(t => t.FindProperty("CompanyId")?.ClrType == typeof(Guid)).ToList())
            GetType().GetMethod(nameof(ApplyCompanyFilter), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .MakeGenericMethod(type.ClrType).Invoke(this, [modelBuilder]);
        modelBuilder.Entity<Company>().HasQueryFilter(c => !RestrictToCompanyId.HasValue || c.Id == RestrictToCompanyId.GetValueOrDefault());
        modelBuilder.Entity<ShiftDay>().HasQueryFilter(d => !RestrictToCompanyId.HasValue || d.Shift.CompanyId == RestrictToCompanyId.GetValueOrDefault());
        modelBuilder.Entity<LeaveDetail>().HasQueryFilter(d => !RestrictToCompanyId.HasValue || d.Leave!.CompanyId == RestrictToCompanyId.GetValueOrDefault());
        modelBuilder.Entity<GroupEmployee>().HasQueryFilter(d => !RestrictToCompanyId.HasValue || (d.Group!.CompanyId == RestrictToCompanyId.GetValueOrDefault() && d.Employee!.CompanyId == RestrictToCompanyId.GetValueOrDefault()));
        modelBuilder.Entity<GroupIncharge>().HasQueryFilter(d => !RestrictToCompanyId.HasValue || (d.Group!.CompanyId == RestrictToCompanyId.GetValueOrDefault() && d.Employee!.CompanyId == RestrictToCompanyId.GetValueOrDefault()));
        modelBuilder.Entity<GroupDepartment>().HasQueryFilter(d => !RestrictToCompanyId.HasValue || d.Group!.CompanyId == RestrictToCompanyId.GetValueOrDefault());
        modelBuilder.Entity<GroupDesignation>().HasQueryFilter(d => !RestrictToCompanyId.HasValue || d.Group!.CompanyId == RestrictToCompanyId.GetValueOrDefault());
        modelBuilder.Entity<GroupLocation>().HasQueryFilter(d => !RestrictToCompanyId.HasValue || d.Group!.CompanyId == RestrictToCompanyId.GetValueOrDefault());        modelBuilder.Entity<Department>().HasQueryFilter(d => !RestrictToCompanyId.HasValue || d.CompanyId == null || d.CompanyId == RestrictToCompanyId.GetValueOrDefault());

        modelBuilder.Entity<Company>(entity =>
        {
            entity.ToTable("Companies");
            entity.HasIndex(e => e.Name).IsUnique(false);
            entity.Property(e => e.AdminPasswordHash).IsRequired();
            entity.Property(e => e.AdminUserId).HasMaxLength(100);
            entity.HasOne(e => e.Country)
                .WithMany(c => c.Companies)
                .HasForeignKey(e => e.CountryId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.City)
                .WithMany(c => c.Companies)
                .HasForeignKey(e => e.CityId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Country>(entity =>
        {
            entity.ToTable("Countries");
            entity.Property(e => e.Name).HasMaxLength(100);
        });

        modelBuilder.Entity<City>(entity =>
        {
            entity.ToTable("Cities");
            entity.Property(e => e.Name).HasMaxLength(100);
            entity.HasOne(e => e.Country)
                .WithMany(c => c.Cities)
                .HasForeignKey(e => e.CountryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Category>(entity =>
        {
            entity.ToTable("Categories");
            entity.Property(e => e.Name).HasMaxLength(150);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
        });

        modelBuilder.Entity<Designation>(entity =>
        {
            entity.ToTable("Designations");
            entity.Property(e => e.Name).HasMaxLength(150);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
        });

        modelBuilder.Entity<Department>(entity =>
        {
            entity.ToTable("Departments");
            entity.Property(e => e.Name).HasMaxLength(150);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Shift>(entity =>
        {
            entity.ToTable("Shifts");
            entity.Property(e => e.Name).HasMaxLength(150);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ShiftDay>(entity =>
        {
            entity.ToTable("ShiftDays");
            entity.HasOne(e => e.Shift)
                .WithMany(s => s.ShiftDays)
                .HasForeignKey(e => e.ShiftId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LeavePolicy>(entity =>
        {
            entity.ToTable("LeavePolicies");
            entity.Property(e => e.Name).HasMaxLength(150);
            entity.Property(e => e.Status).HasMaxLength(50).HasDefaultValue("Active");
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Leave>(entity =>
        {
            entity.ToTable("Leaves");
            entity.Property(e => e.Name).HasMaxLength(150);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Category)
                .WithMany()
                .HasForeignKey(e => e.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.LeavePolicy)
                .WithMany()
                .HasForeignKey(e => e.LeavePolicyId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LeaveDetail>(entity =>
        {
            entity.ToTable("LeaveDetails");
            entity.Property(e => e.LeaveType).HasMaxLength(100);
            entity.HasOne(e => e.Leave)
                .WithMany(l => l.LeaveDetails)
                .HasForeignKey(e => e.LeaveId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Employee>(entity =>
        {
            entity.ToTable("Employees");
            entity.Property(e => e.Name).HasMaxLength(150);
            entity.Property(e => e.EmployeeType).HasMaxLength(50).HasDefaultValue("Permanent");
            entity.Property(e => e.EfficiencyRequired).HasMaxLength(10);
            entity.Property(e => e.EmployeeNo).HasMaxLength(50);
            entity.Property(e => e.CardNo).HasMaxLength(50);
            entity.Property(e => e.FatherSpouseName).HasMaxLength(150);
            entity.Property(e => e.Channel).HasMaxLength(100);
            entity.Property(e => e.BloodGroup).HasMaxLength(20);
            entity.Property(e => e.Address).HasMaxLength(500);
            entity.Property(e => e.Phone).HasMaxLength(20);
            entity.Property(e => e.Cell).HasMaxLength(20);
            entity.Property(e => e.Email).HasMaxLength(150);
            entity.Property(e => e.Password).HasMaxLength(255);
            entity.Property(e => e.Gender).HasMaxLength(10);
            entity.Property(e => e.CNIC).HasMaxLength(50);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.OverTimeEntitled).HasDefaultValue(false);

            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Department)
                .WithMany()
                .HasForeignKey(e => e.DepartmentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Category)
                .WithMany()
                .HasForeignKey(e => e.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Designation)
                .WithMany()
                .HasForeignKey(e => e.DesignationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Shift)
                .WithMany()
                .HasForeignKey(e => e.ShiftId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Leave)
                .WithMany()
                .HasForeignKey(e => e.LeaveId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.InchargeCategory)
                .WithMany()
                .HasForeignKey(e => e.InchargeCategoryId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.InchargeDesignation)
                .WithMany()
                .HasForeignKey(e => e.InchargeDesignationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.InchargeEmployee)
                .WithMany()
                .HasForeignKey(e => e.InchargeEmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Location>(entity =>
        {
            entity.ToTable("Locations");
            entity.Property(e => e.Name).HasMaxLength(150);
            entity.Property(e => e.Address).HasMaxLength(500);
            entity.Property(e => e.City).HasMaxLength(100);
            entity.Property(e => e.Country).HasMaxLength(100);
            entity.Property(e => e.PostalCode).HasMaxLength(20);
            entity.Property(e => e.PhoneNumber).HasMaxLength(25);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
        });

        modelBuilder.Entity<Group>(entity =>
        {
            entity.ToTable("Groups");
            entity.Property(e => e.Name).HasMaxLength(150);
            entity.Property(e => e.Code).HasMaxLength(50);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.EmploymentType).HasMaxLength(50);
            entity.Property(e => e.Gender).HasMaxLength(20);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Junction table configurations for many-to-many relationships
        modelBuilder.Entity<GroupDepartment>(entity =>
        {
            entity.ToTable("GroupDepartments");
            entity.HasKey(e => new { e.GroupId, e.DepartmentId });
            entity.HasOne(e => e.Group)
                .WithMany(g => g.GroupDepartments)
                .HasForeignKey(e => e.GroupId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Department)
                .WithMany()
                .HasForeignKey(e => e.DepartmentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GroupLocation>(entity =>
        {
            entity.ToTable("GroupLocations");
            entity.HasKey(e => new { e.GroupId, e.LocationId });
            entity.HasOne(e => e.Group)
                .WithMany(g => g.GroupLocations)
                .HasForeignKey(e => e.GroupId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Location)
                .WithMany()
                .HasForeignKey(e => e.LocationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GroupDesignation>(entity =>
        {
            entity.ToTable("GroupDesignations");
            entity.HasKey(e => new { e.GroupId, e.DesignationId });
            entity.HasOne(e => e.Group)
                .WithMany(g => g.GroupDesignations)
                .HasForeignKey(e => e.GroupId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Designation)
                .WithMany()
                .HasForeignKey(e => e.DesignationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GroupIncharge>(entity =>
        {
            entity.ToTable("GroupIncharges");
            entity.HasKey(e => new { e.GroupId, e.EmployeeId });
            entity.HasOne(e => e.Group)
                .WithMany(g => g.GroupIncharges)
                .HasForeignKey(e => e.GroupId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Employee)
                .WithMany()
                .HasForeignKey(e => e.EmployeeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AssignGroup>(entity =>
        {
            entity.ToTable("AssignGroups");
            entity.Property(e => e.EmployeeType).HasMaxLength(50);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Group)
                .WithMany()
                .HasForeignKey(e => e.GroupId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Location)
                .WithMany()
                .HasForeignKey(e => e.LocationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Department)
                .WithMany()
                .HasForeignKey(e => e.DepartmentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.InchargeCategory)
                .WithMany()
                .HasForeignKey(e => e.InchargeCategoryId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.InchargeDesignation)
                .WithMany()
                .HasForeignKey(e => e.InchargeDesignationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.InchargeEmployee)
                .WithMany()
                .HasForeignKey(e => e.InchargeEmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LeaveApplication>(entity =>
        {
            entity.ToTable("LeaveApplications");
            entity.Property(e => e.LeaveType).HasMaxLength(50);
            entity.Property(e => e.Status).HasMaxLength(20).HasDefaultValue("Pending");
            entity.Property(e => e.InchargeApprovalStatus).HasMaxLength(20);
            entity.Property(e => e.LeaveNumber).HasMaxLength(50).IsRequired();
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Employee)
                .WithMany()
                .HasForeignKey(e => e.EmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Incharge)
                .WithMany()
                .HasForeignKey(e => e.InchargeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.CancelledByEmployee)
                .WithMany()
                .HasForeignKey(e => e.CancelledBy)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MarkDay>(entity =>
        {
            entity.ToTable("MarkDays");
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Group)
                .WithMany()
                .HasForeignKey(e => e.GroupId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<GroupEmployee>(entity =>
        {
            entity.ToTable("GroupEmployees");
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.HasOne(e => e.Group)
                .WithMany(g => g.GroupEmployees)
                .HasForeignKey(e => e.GroupId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Employee)
                .WithMany(e => e.GroupEmployees)
                .HasForeignKey(e => e.EmployeeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Attendance>(entity =>
        {
            entity.ToTable("Attendances");
            entity.HasIndex(e => new { e.EmployeeId, e.PunchDateTime });
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Employee)
                .WithMany()
                .HasForeignKey(e => e.EmployeeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmployeeCalendarDay>(entity =>
        {
            entity.ToTable("EmployeeCalendarDays");
            entity.Property(e => e.DayStatus).HasMaxLength(30).HasDefaultValue("Working");
            entity.HasIndex(e => new { e.EmployeeId, e.Date }).IsUnique();
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Employee)
                .WithMany()
                .HasForeignKey(e => e.EmployeeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.UpdatedByEmployee)
                .WithMany()
                .HasForeignKey(e => e.UpdatedByEmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EmployeeShiftSchedule>(entity =>
        {
            entity.ToTable("EmployeeShiftSchedules");
            entity.Property(e => e.EffectiveFrom).HasColumnType("date");
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.HasIndex(e => new { e.EmployeeId, e.EffectiveFrom }).IsUnique();
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Employee)
                .WithMany()
                .HasForeignKey(e => e.EmployeeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Shift)
                .WithMany()
                .HasForeignKey(e => e.ShiftId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.CreatedByEmployee)
                .WithMany()
                .HasForeignKey(e => e.CreatedByEmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.UpdatedByEmployee)
                .WithMany()
                .HasForeignKey(e => e.UpdatedByEmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Module>(entity =>
        {
            entity.ToTable("Modules");
            entity.Property(e => e.Name).HasMaxLength(100);
            entity.Property(e => e.DisplayName).HasMaxLength(200);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.HasIndex(e => e.Name).IsUnique();
        });

        modelBuilder.Entity<Role>(entity =>
        {
            entity.ToTable("Roles");
            entity.Property(e => e.Name).HasMaxLength(100);
            entity.Property(e => e.DisplayName).HasMaxLength(200);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.HasIndex(e => e.Name).IsUnique();
        });

        modelBuilder.Entity<RoleModule>(entity =>
        {
            entity.ToTable("RoleModules");
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.Role)
                .WithMany(r => r.RoleModules)
                .HasForeignKey(e => e.RoleId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Module)
                .WithMany(m => m.RoleModules)
                .HasForeignKey(e => e.ModuleId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.RoleId, e.ModuleId }).IsUnique();
        });

        modelBuilder.Entity<RoleAssignment>(entity =>
        {
            entity.ToTable("RoleAssignments");
            entity.Property(e => e.AssignmentType).HasMaxLength(20);
            entity.HasOne(e => e.Role)
                .WithMany(r => r.RoleAssignments)
                .HasForeignKey(e => e.RoleId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Company)
                .WithMany()
                .HasForeignKey(e => e.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Group)
                .WithMany()
                .HasForeignKey(e => e.GroupId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Department)
                .WithMany()
                .HasForeignKey(e => e.DepartmentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Employee)
                .WithMany()
                .HasForeignKey(e => e.EmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => new { e.RoleId, e.CompanyId, e.AssignmentType, e.GroupId, e.DepartmentId, e.EmployeeId }).IsUnique();
        });

        SeedLookups(modelBuilder);
    }

    private static void SeedLookups(ModelBuilder modelBuilder)
    {
        var countries = new List<Country>
        {
            new() { Id = 1, Name = "Pakistan" },
            new() { Id = 2, Name = "United Arab Emirates" },
            new() { Id = 3, Name = "Saudi Arabia" }
        };

        var cities = new List<City>
        {
            new() { Id = 1, Name = "Karachi", CountryId = 1 },
            new() { Id = 2, Name = "Lahore", CountryId = 1 },
            new() { Id = 3, Name = "Islamabad", CountryId = 1 },
            new() { Id = 4, Name = "Dubai", CountryId = 2 },
            new() { Id = 5, Name = "Abu Dhabi", CountryId = 2 },
            new() { Id = 6, Name = "Sharjah", CountryId = 2 },
            new() { Id = 7, Name = "Riyadh", CountryId = 3 },
            new() { Id = 8, Name = "Jeddah", CountryId = 3 }
        };

        modelBuilder.Entity<Country>().HasData(countries);
        modelBuilder.Entity<City>().HasData(cities);
    }
}
