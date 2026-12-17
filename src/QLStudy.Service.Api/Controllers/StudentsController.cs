using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class StudentsController : BaseApiController
{
    public StudentsController(QLStudyDbContext context)
        : base(context)
    {
    }

    public sealed class StudentClassEnrollmentDto
    {
        public int Id { get; set; }
        public int ClassId { get; set; }
        public string ClassName { get; set; } = string.Empty;
        public string StartMonth { get; set; } = string.Empty;
        public string? EndMonth { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? Reason { get; set; }
    }

    public sealed class EnrollmentStatusDto
    {
        public string EffectiveMonth { get; set; } = string.Empty;
        public string? Reason { get; set; }
    }

    public sealed class StudentResponseDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? PhoneNumber { get; set; }
        public string? Email { get; set; }
        public string StartMonth { get; set; } = string.Empty;
        public List<int> ClassIds { get; set; } = [];
        public List<string> ClassNames { get; set; } = [];
        public Dictionary<int, string> ClassStartMonths { get; set; } = [];
        public Dictionary<int, string> ClassStatuses { get; set; } = [];
        public List<StudentClassEnrollmentDto> Enrollments { get; set; } = [];
        public List<int> RewardIds { get; set; } = [];
        public List<string> RewardNames { get; set; } = [];
    }

    public sealed class EnrollmentPlanDto
    {
        public string Status { get; set; } = EntityStatuses.Active;
        public string? InactiveFromMonth { get; set; }
        public string? ResumeMonth { get; set; }
        public string? Reason { get; set; }
    }

    public sealed class StudentSaveDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? PhoneNumber { get; set; }
        public string? Email { get; set; }
        public string StartMonth { get; set; } = string.Empty;
        public List<int> ClassIds { get; set; } = [];
        public Dictionary<int, string> ClassStartMonths { get; set; } = [];
        public Dictionary<int, EnrollmentPlanDto> ClassEnrollmentPlans { get; set; } = [];
        public List<int> RewardIds { get; set; } = [];
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<StudentResponseDto>>> GetStudents(int? classId, int? semesterId)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!IsStaffUser(user))
        {
            return Forbid();
        }

        var query = BuildStudentGraphQuery();
        HashSet<int>? scopedClassIds = null;

        if (user.Role == UserRoles.Teacher)
        {
            var teacherClasses = ScopeClassesForTeacher(Context.Classes, user);
            if (semesterId.HasValue)
            {
                teacherClasses = teacherClasses.Where(c => c.SemesterId == semesterId.Value);
            }

            scopedClassIds = (await teacherClasses.Select(c => c.Id).ToListAsync()).ToHashSet();
            if (classId.HasValue)
            {
                if (!scopedClassIds.Contains(classId.Value))
                {
                    return Ok(new List<StudentResponseDto>());
                }

                scopedClassIds = [classId.Value];
            }

            if (scopedClassIds.Count == 0)
            {
                return Ok(new List<StudentResponseDto>());
            }

            var allowedList = scopedClassIds.ToList();
            query = query.Where(s => s.StudentClasses.Any(sc => allowedList.Contains(sc.ClassId)));
        }
        else if (classId.HasValue)
        {
            if (semesterId.HasValue)
            {
                var matchesSemester = await Context.Classes
                    .AnyAsync(c => c.Id == classId.Value && c.SemesterId == semesterId.Value);
                if (!matchesSemester)
                {
                    return Ok(new List<StudentResponseDto>());
                }
            }

            query = query.Where(s => s.StudentClasses.Any(sc => sc.ClassId == classId.Value));
        }
        else if (semesterId.HasValue)
        {
            query = query.Where(s => s.StudentClasses.Any(sc => sc.Class != null && sc.Class.SemesterId == semesterId.Value));
        }

        var students = await query.OrderBy(s => s.Name).ToListAsync();
        return Ok(students.Select(s => ToDto(s, scopedClassIds)).ToList());
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<StudentResponseDto>> GetStudent(int id)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!IsStaffUser(user))
        {
            return Forbid();
        }

        var student = await BuildStudentGraphQuery().FirstOrDefaultAsync(s => s.Id == id);
        if (student == null)
        {
            return NotFound();
        }

        HashSet<int>? scopedClassIds = null;
        if (user.Role == UserRoles.Teacher)
        {
            scopedClassIds = (await ScopeClassesForTeacher(Context.Classes, user)
                .Select(c => c.Id)
                .ToListAsync()).ToHashSet();

            if (!student.StudentClasses.Any(sc => scopedClassIds.Contains(sc.ClassId)))
            {
                return Forbid();
            }
        }

        return Ok(ToDto(student, scopedClassIds));
    }

    [HttpPost]
    public async Task<ActionResult<Student>> CreateStudent([FromBody] StudentSaveDto dto)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return Forbid();
        }

        var cleanName = dto.Name?.Trim() ?? string.Empty;
        if (cleanName.Length == 0)
        {
            return BadRequest(new { message = "Vui lòng nhập họ tên học sinh." });
        }

        var validationError = await ValidateStudentStartMonthsAsync(dto.ClassStartMonths, dto.ClassIds, dto.StartMonth);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var primaryStart = GetPrimaryStartMonth(dto);
        var student = new Student
        {
            Name = cleanName,
            PhoneNumber = dto.PhoneNumber?.Trim(),
            Email = dto.Email?.Trim(),
            StartMonth = primaryStart
        };

        Context.Students.Add(student);
        await Context.SaveChangesAsync();

        AddStudentRelations(student.Id, dto, primaryStart);
        await Context.SaveChangesAsync();

        return CreatedAtAction(nameof(GetStudent), new { id = student.Id }, student);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateStudent(int id, [FromBody] StudentSaveDto dto)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!IsStaffUser(user))
        {
            return Forbid();
        }

        if (dto.Id != 0 && id != dto.Id)
        {
            return BadRequest();
        }

        var cleanName = dto.Name?.Trim() ?? string.Empty;
        if (cleanName.Length == 0)
        {
            return BadRequest(new { message = "Vui lòng nhập họ tên học sinh." });
        }

        var student = await Context.Students
            .Include(s => s.StudentClasses)
            .Include(s => s.StudentClassEnrollments)
            .Include(s => s.StudentRewards)
            .FirstOrDefaultAsync(s => s.Id == id);

        if (student == null)
        {
            return NotFound();
        }

        if (user.Role == UserRoles.Teacher)
        {
            var teacherClassIds = (await ScopeClassesForTeacher(Context.Classes, user)
                .Select(c => c.Id)
                .ToListAsync()).ToHashSet();

            if (!student.StudentClasses.Any(sc => teacherClassIds.Contains(sc.ClassId)))
            {
                return Forbid();
            }

            // Teachers may update student contact details without erasing class enrollments or rewards
            student.Name = cleanName;
            student.PhoneNumber = dto.PhoneNumber?.Trim();
            student.Email = dto.Email?.Trim();
            await Context.SaveChangesAsync();
            return NoContent();
        }

        var validationError = await ValidateStudentStartMonthsAsync(dto.ClassStartMonths, dto.ClassIds, dto.StartMonth);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var primaryStart = GetPrimaryStartMonth(dto);
        student.Name = cleanName;
        student.PhoneNumber = dto.PhoneNumber?.Trim();
        student.Email = dto.Email?.Trim();
        student.StartMonth = primaryStart;

        Context.StudentClasses.RemoveRange(student.StudentClasses);
        Context.StudentClassEnrollments.RemoveRange(student.StudentClassEnrollments);
        Context.StudentRewards.RemoveRange(student.StudentRewards);
        AddStudentRelations(student.Id, dto, primaryStart);

        await Context.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("{studentId:int}/classes/{classId:int}/pause")]
    public Task<IActionResult> PauseClassEnrollment(
        int studentId,
        int classId,
        [FromBody] EnrollmentStatusDto dto) =>
        CloseCurrentEnrollmentAsync(studentId, classId, dto, EntityStatuses.Paused);

    [HttpPost("{studentId:int}/classes/{classId:int}/stop")]
    public Task<IActionResult> StopClassEnrollment(
        int studentId,
        int classId,
        [FromBody] EnrollmentStatusDto dto) =>
        CloseCurrentEnrollmentAsync(studentId, classId, dto, EntityStatuses.Stopped);

    [HttpPost("{studentId:int}/classes/{classId:int}/resume")]
    public async Task<IActionResult> ResumeClassEnrollment(
        int studentId,
        int classId,
        [FromBody] EnrollmentStatusDto dto)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return Forbid();
        }

        var singleDict = new Dictionary<int, string> { [classId] = dto.EffectiveMonth };
        var validationError = await ValidateStudentStartMonthsAsync(singleDict, [classId], dto.EffectiveMonth);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var exists = await Context.Students.AnyAsync(s => s.Id == studentId)
            && await Context.Classes.AnyAsync(c => c.Id == classId);

        if (!exists)
        {
            return NotFound();
        }

        var currentActive = await Context.StudentClassEnrollments
            .Where(e => e.StudentId == studentId && e.ClassId == classId && e.Status == EntityStatuses.Active)
            .OrderByDescending(e => e.CreatedAt)
            .FirstOrDefaultAsync();

        var normalizedMonth = dto.EffectiveMonth.Trim().ToUpperInvariant();
        if (currentActive == null)
        {
            Context.StudentClassEnrollments.Add(new StudentClassEnrollment
            {
                StudentId = studentId,
                ClassId = classId,
                StartMonth = normalizedMonth,
                Status = EntityStatuses.Active,
                Reason = dto.Reason
            });
        }

        var relation = await Context.StudentClasses
            .FirstOrDefaultAsync(sc => sc.StudentId == studentId && sc.ClassId == classId);

        if (relation == null)
        {
            Context.StudentClasses.Add(new StudentClass
            {
                StudentId = studentId,
                ClassId = classId,
                StartMonth = normalizedMonth
            });
        }

        await Context.SaveChangesAsync();
        return Ok(new { message = "Cập nhật học lại thành công." });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteStudent(int id)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return Forbid();
        }

        var student = await Context.Students.FirstOrDefaultAsync(s => s.Id == id);
        if (student == null)
        {
            return NotFound();
        }

        if (await Context.Attendances.AnyAsync(a => a.StudentId == id))
        {
            return BadRequest(new { message = "Không thể xóa học sinh đã có dữ liệu điểm danh." });
        }

        if (await Context.TuitionPayments.AnyAsync(p => p.StudentId == id && p.AmountPaid > 0))
        {
            return BadRequest(new { message = "Không thể xóa học sinh đã có dữ liệu đóng học phí." });
        }

        Context.Students.Remove(student);
        await Context.SaveChangesAsync();
        return NoContent();
    }

    [HttpGet("{id:int}/dashboard-data")]
    public async Task<IActionResult> GetDashboardData(int id)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanViewStudentDashboardAsync(user, id))
        {
            return Forbid();
        }

        var student = await Context.Students.FirstOrDefaultAsync(s => s.Id == id);
        if (student == null)
        {
            return NotFound();
        }

        var activeSemester = await Context.Semesters.FirstOrDefaultAsync(s => s.IsActive)
            ?? await Context.Semesters.OrderByDescending(s => s.Id).FirstOrDefaultAsync();

        if (activeSemester == null)
        {
            return Ok(BuildEmptyDashboardResponse(student.Name));
        }

        var studentClasses = await Context.StudentClasses
            .Include(sc => sc.Class)
                .ThenInclude(c => c!.Schedules)
            .Include(sc => sc.Class)
                .ThenInclude(c => c!.Teacher)
            .Where(sc => sc.StudentId == id && sc.Class != null && sc.Class.SemesterId == activeSemester.Id)
            .ToListAsync();

        var schedules = studentClasses
            .SelectMany(sc => sc.Class!.Schedules.Select(sched => new
            {
                className = sc.Class.Name,
                dayOfWeek = sched.DayOfWeek,
                timeSlot = sched.TimeSlot,
                room = sc.Class.Teacher != null ? $"GV: {sc.Class.Teacher.FullName}" : "Theo lịch trung tâm"
            }))
            .ToList();

        var attendanceSummary = await BuildAttendanceSummaryAsync(id, activeSemester.Id);
        var tuitionSummary = await BuildStudentTuitionSummaryAsync(student, activeSemester.Id, studentClasses);
        var penalties = await LoadStudentPenaltiesAsync(id, activeSemester.Id);
        var announcements = await LoadStudentAnnouncementsAsync(studentClasses.Select(sc => sc.ClassId).ToList());

        return Ok(new
        {
            studentName = student.Name,
            schedules,
            tuition = tuitionSummary,
            attendance = attendanceSummary,
            penalties,
            announcements
        });
    }

    private IQueryable<Student> BuildStudentGraphQuery() =>
        Context.Students
            .Include(s => s.StudentClasses)
                .ThenInclude(sc => sc.Class)
            .Include(s => s.StudentClassEnrollments)
                .ThenInclude(e => e.Class)
            .Include(s => s.StudentRewards)
                .ThenInclude(sr => sr.RewardOption);

    private async Task<bool> CanViewStudentDashboardAsync(User user, int studentId)
    {
        if (user.Role == UserRoles.Manager)
        {
            return true;
        }

        if (user.Role is UserRoles.Student or UserRoles.Parent)
        {
            return CanStudentOrParentAccessStudent(user, studentId);
        }

        if (user.Role == UserRoles.Teacher)
        {
            var accessibleClassIds = await ScopeClassesForTeacher(Context.Classes, user)
                .Select(c => c.Id)
                .ToListAsync();

            return await Context.StudentClasses
                .AnyAsync(sc => sc.StudentId == studentId && accessibleClassIds.Contains(sc.ClassId));
        }

        return false;
    }

    private async Task<object> BuildAttendanceSummaryAsync(int studentId, int semesterId)
    {
        var statuses = await Context.Attendances
            .Where(a => a.StudentId == studentId && a.Class != null && a.Class.SemesterId == semesterId)
            .Select(a => a.Status)
            .ToListAsync();

        var presentCount = statuses.Count(s => s == AttendanceStatuses.Present);
        var lateCount = statuses.Count(s => s == AttendanceStatuses.Late);
        var absentCount = statuses.Count(s => s == AttendanceStatuses.Absent);
        var total = presentCount + lateCount + absentCount;

        var rate = total == 0 ? 100 : (int)Math.Round((double)(presentCount + lateCount) / total * 100);
        var statusLabel = rate switch
        {
            < 70 => "Cần cố gắng",
            < 90 => "Khá",
            _ => "Xuất sắc"
        };

        return new
        {
            attendanceRate = rate,
            attendanceStatus = statusLabel,
            presentCount,
            lateCount,
            absentCount
        };
    }

    private async Task<object> BuildStudentTuitionSummaryAsync(
        Student student,
        int semesterId,
        IReadOnlyList<StudentClass> studentClasses)
    {
        var currentPeriod = await Context.TuitionPeriods
            .Where(p => p.SemesterId == semesterId)
            .OrderByDescending(p => p.DisplayOrder)
            .FirstOrDefaultAsync();

        decimal totalDueThousands = 0;
        decimal totalPaidThousands = 0;

        if (currentPeriod != null)
        {
            var adjustments = await Context.TuitionAdjustments
                .Where(a => a.StudentId == student.Id && a.TuitionPeriodId == currentPeriod.Id)
                .ToListAsync();

            var adjustmentMap = adjustments
                .GroupBy(a => a.ClassId)
                .ToDictionary(g => g.Key, g => g.Last());

            var payments = await Context.TuitionPayments
                .Where(p => p.StudentId == student.Id && p.TuitionPeriodId == currentPeriod.Id)
                .ToListAsync();

            var paymentMap = payments
                .GroupBy(p => p.ClassId)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.AmountPaid));

            foreach (var sc in studentClasses)
            {
                var standardFee = sc.Class!.TuitionFee;
                var adjustedFee = adjustmentMap.TryGetValue(sc.ClassId, out var adj)
                    ? TuitionCalculationService.CalculateAdjustedTuition(
                        standardFee,
                        adj.AdjustmentType,
                        adj.AdjustmentValue)
                    : standardFee;

                totalDueThousands += adjustedFee;
                if (paymentMap.TryGetValue(sc.ClassId, out var paid))
                {
                    totalPaidThousands += paid;
                }
            }
        }

        var fullDueVnd = TuitionCalculationService.NormalizeVndAmount(totalDueThousands);
        var fullPaidVnd = TuitionCalculationService.NormalizeVndAmount(totalPaidThousands);
        var isPaid = fullDueVnd <= 0 || fullPaidVnd >= fullDueVnd;
        var monthLabel = currentPeriod?.MonthName ?? "Chưa mở kỳ thu";

        var center = await Context.Centers
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == student.CenterId);

        var qrUrl = BuildSafePaymentQrUrl(center, student.Name, monthLabel, Math.Max(0, fullDueVnd - fullPaidVnd));
        var isPayOSConfigured = center != null
            && !string.IsNullOrWhiteSpace(center.PayOSClientId)
            && !string.IsNullOrWhiteSpace(center.PayOSApiKey)
            && !string.IsNullOrWhiteSpace(center.PayOSChecksumKey);

        return new
        {
            monthName = monthLabel,
            amountDue = fullDueVnd,
            amountPaid = fullPaidVnd,
            isPaid,
            bankTitle = center?.BankName ?? string.Empty,
            accountNumber = center?.BankAccountNumber ?? string.Empty,
            accountName = center?.BankAccountName ?? string.Empty,
            qrUrl,
            isPayOSConfigured,
            studentId = student.Id,
            periodId = currentPeriod?.Id ?? 0
        };
    }

    private static string? BuildSafePaymentQrUrl(
        Center? center,
        string studentName,
        string monthLabel,
        long remainingVnd)
    {
        if (center == null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(center.PaymentQrCode))
        {
            return center.PaymentQrCode;
        }

        // Never fallback to a fake hardcoded bank account number
        if (string.IsNullOrWhiteSpace(center.BankAccountNumber) || string.IsNullOrWhiteSpace(center.BankName))
        {
            return null;
        }

        var bankCode = ResolveVietQrBankCode(center.BankName);
        if (bankCode == null)
        {
            return null;
        }

        var info = Uri.EscapeDataString($"QLSTUDY {studentName} HP {monthLabel}");
        var escapedAccount = Uri.EscapeDataString(center.BankAccountNumber.Trim());
        return $"https://img.vietqr.io/image/{bankCode}/{escapedAccount}/compact.png?amount={remainingVnd}&addInfo={info}";
    }

    private static string? ResolveVietQrBankCode(string bankName)
    {
        var lower = bankName.ToLowerInvariant();
        return lower switch
        {
            _ when lower.Contains("vietcombank") || lower.Contains("vcb") => "vietcombank",
            _ when lower.Contains("techcombank") || lower.Contains("tcb") => "techcombank",
            _ when lower.Contains("mbbank") || lower.Contains("mb") => "mb",
            _ when lower.Contains("vietinbank") || lower.Contains("ctg") => "vietinbank",
            _ when lower.Contains("acb") => "acb",
            _ when lower.Contains("tpbank") => "tpbank",
            _ when lower.Contains("vpbank") => "vpbank",
            _ when lower.Contains("sacombank") => "sacombank",
            _ when lower.Contains("agribank") => "agribank",
            _ when lower.Contains("bidv") => "bidv",
            _ => null
        };
    }

    private async Task<object> LoadStudentPenaltiesAsync(int studentId, int semesterId)
    {
        var raw = await Context.StudentPenalties
            .Include(p => p.Class)
            .Include(p => p.PenaltyRule)
            .Where(p => p.StudentId == studentId && p.Class != null && p.Class.SemesterId == semesterId)
            .OrderByDescending(p => p.Date)
            .Select(p => new
            {
                className = p.Class!.Name,
                ruleName = p.PenaltyRule!.Name,
                p.Date,
                p.Amount,
                p.Note
            })
            .ToListAsync();

        return raw
            .Select(p => new
            {
                p.className,
                p.ruleName,
                date = p.Date.ToString(AuthConstants.IsoDateFormat),
                amount = TuitionCalculationService.NormalizeVndAmount(p.Amount),
                note = p.Note
            })
            .ToList();
    }

    private async Task<object> LoadStudentAnnouncementsAsync(List<int> classIds)
    {
        var now = DateTime.UtcNow;
        return await Context.Announcements
            .Include(a => a.Class)
            .Where(a => a.StartDate == null || a.StartDate <= now)
            .Where(a => a.EndDate == null || a.EndDate >= now)
            .Where(a => a.Type == "Center" || (a.Type == "Class" && a.ClassId.HasValue && classIds.Contains(a.ClassId.Value)))
            .OrderByDescending(a => a.CreatedAt)
            .Select(a => new
            {
                title = a.Title,
                content = a.Content,
                type = a.Type,
                className = a.Class != null ? a.Class.Name : null,
                createdAt = a.CreatedAt
            })
            .ToListAsync();
    }

    private static object BuildEmptyDashboardResponse(string studentName) =>
        new
        {
            studentName,
            schedules = Array.Empty<object>(),
            tuition = new { monthName = "N/A", amountDue = 0, amountPaid = 0, isPaid = true },
            attendance = new
            {
                attendanceRate = 100,
                attendanceStatus = "N/A",
                presentCount = 0,
                lateCount = 0,
                absentCount = 0
            },
            penalties = Array.Empty<object>(),
            announcements = Array.Empty<object>()
        };

    private static StudentResponseDto ToDto(Student student, IReadOnlySet<int>? scopedClassIds)
    {
        var filteredClasses = scopedClassIds == null
            ? student.StudentClasses.ToList()
            : student.StudentClasses.Where(sc => scopedClassIds.Contains(sc.ClassId)).ToList();

        var filteredEnrollments = scopedClassIds == null
            ? student.StudentClassEnrollments.ToList()
            : student.StudentClassEnrollments.Where(e => scopedClassIds.Contains(e.ClassId)).ToList();

        return new StudentResponseDto
        {
            Id = student.Id,
            Name = student.Name,
            PhoneNumber = student.PhoneNumber,
            Email = student.Email,
            StartMonth = student.StartMonth,
            ClassIds = filteredClasses.Select(sc => sc.ClassId).ToList(),
            ClassNames = filteredClasses.Where(sc => sc.Class != null).Select(sc => sc.Class!.Name).ToList(),
            ClassStartMonths = filteredClasses.ToDictionary(
                sc => sc.ClassId,
                sc => string.IsNullOrWhiteSpace(sc.StartMonth) ? student.StartMonth : sc.StartMonth),
            ClassStatuses = filteredClasses.ToDictionary(
                sc => sc.ClassId,
                sc => GetCurrentEnrollmentStatus(filteredEnrollments, sc.ClassId)),
            Enrollments = filteredEnrollments
                .OrderBy(e => e.ClassId)
                .ThenBy(e => e.CreatedAt)
                .Select(e => new StudentClassEnrollmentDto
                {
                    Id = e.Id,
                    ClassId = e.ClassId,
                    ClassName = e.Class?.Name ?? string.Empty,
                    StartMonth = e.StartMonth,
                    EndMonth = e.EndMonth,
                    Status = e.Status,
                    Reason = e.Reason
                })
                .ToList(),
            RewardIds = student.StudentRewards.Select(sr => sr.RewardOptionId).ToList(),
            RewardNames = student.StudentRewards
                .Where(sr => sr.RewardOption != null)
                .Select(sr => sr.RewardOption!.Name)
                .ToList()
        };
    }

    private void AddStudentRelations(int studentId, StudentSaveDto dto, string primaryStartMonth)
    {
        foreach (var classId in dto.ClassIds.Distinct())
        {
            var classStart = GetClassStartMonth(dto, classId, primaryStartMonth);
            Context.StudentClasses.Add(new StudentClass
            {
                StudentId = studentId,
                ClassId = classId,
                StartMonth = classStart
            });

            var plan = dto.ClassEnrollmentPlans.TryGetValue(classId, out var foundPlan) ? foundPlan : null;
            AddEnrollmentPlan(studentId, classId, classStart, plan);
        }

        foreach (var rewardId in dto.RewardIds.Distinct())
        {
            Context.StudentRewards.Add(new StudentReward
            {
                StudentId = studentId,
                RewardOptionId = rewardId
            });
        }
    }

    private void AddEnrollmentPlan(int studentId, int classId, string startMonth, EnrollmentPlanDto? plan)
    {
        var status = plan?.Status is EntityStatuses.Paused or EntityStatuses.Stopped
            ? plan.Status
            : EntityStatuses.Active;
        var reason = plan?.Reason;

        if (status == EntityStatuses.Active
            || !AcademicMonthHelper.TryParseMonth(plan?.InactiveFromMonth, out var inactiveFromMonth))
        {
            AddEnrollmentRecord(studentId, classId, startMonth, null, EntityStatuses.Active, reason);
            return;
        }

        var prevMonth = inactiveFromMonth <= 1 ? 12 : inactiveFromMonth - 1;
        AddEnrollmentRecord(studentId, classId, startMonth, $"T{prevMonth}", status, reason);

        if (!string.IsNullOrWhiteSpace(plan?.ResumeMonth))
        {
            var resumeMonth = plan.ResumeMonth.Trim().ToUpperInvariant();
            AddEnrollmentRecord(studentId, classId, resumeMonth, null, EntityStatuses.Active, reason);
        }
    }

    private void AddEnrollmentRecord(
        int studentId,
        int classId,
        string startMonth,
        string? endMonth,
        string status,
        string? reason)
    {
        Context.StudentClassEnrollments.Add(new StudentClassEnrollment
        {
            StudentId = studentId,
            ClassId = classId,
            StartMonth = startMonth,
            EndMonth = endMonth,
            Status = status,
            Reason = reason,
            EndedAt = status == EntityStatuses.Active ? null : DateTime.UtcNow
        });
    }

    private async Task<IActionResult> CloseCurrentEnrollmentAsync(
        int studentId,
        int classId,
        EnrollmentStatusDto dto,
        string status)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return Forbid();
        }

        if (!AcademicMonthHelper.TryParseMonth(dto.EffectiveMonth, out var effectiveMonth))
        {
            return BadRequest(new { message = "Vui lòng chọn tháng bắt đầu nghỉ hợp lệ, ví dụ T8." });
        }

        var enrollment = await Context.StudentClassEnrollments
            .Where(e => e.StudentId == studentId && e.ClassId == classId && e.Status == EntityStatuses.Active)
            .OrderByDescending(e => e.CreatedAt)
            .FirstOrDefaultAsync();

        if (enrollment == null)
        {
            return NotFound();
        }

        var prevMonth = effectiveMonth <= 1 ? 12 : effectiveMonth - 1;
        enrollment.Status = status;
        enrollment.EndMonth = $"T{prevMonth}";
        enrollment.Reason = dto.Reason;
        enrollment.EndedAt = DateTime.UtcNow;

        await Context.SaveChangesAsync();
        var msg = status == EntityStatuses.Paused
            ? "Đã tạm nghỉ học sinh khỏi lớp."
            : "Đã cho học sinh nghỉ hẳn khỏi lớp.";

        return Ok(new { message = msg });
    }

    private async Task<string?> ValidateStudentStartMonthsAsync(
        Dictionary<int, string> classStartMonths,
        List<int> classIds,
        string fallbackStartMonth)
    {
        if (classIds.Count == 0)
        {
            return "Vui lòng chọn ít nhất một lớp học.";
        }

        var distinctClassIds = classIds.Distinct().ToList();
        var classes = await Context.Classes
            .Where(c => distinctClassIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Name, c.StartDate, c.EndDate })
            .ToListAsync();

        if (classes.Count != distinctClassIds.Count)
        {
            return "Một hoặc nhiều lớp học không tồn tại.";
        }

        foreach (var cls in classes)
        {
            var rawStart = classStartMonths.TryGetValue(cls.Id, out var specified) && !string.IsNullOrWhiteSpace(specified)
                ? specified
                : fallbackStartMonth;

            var resolved = AcademicMonthHelper.ResolveMonthForClassRange(rawStart, cls.StartDate, cls.EndDate);
            if (resolved == null)
            {
                return $"Vui lòng chọn tháng bắt đầu học hợp lệ cho lớp {cls.Name}.";
            }

            if (cls.StartDate.HasValue)
            {
                var classStart = new DateOnly(cls.StartDate.Value.Year, cls.StartDate.Value.Month, 1);
                if (resolved.Value < classStart)
                {
                    var minLabel = AcademicMonthHelper.FormatPeriodName(classStart);
                    return $"Tháng bắt đầu học của lớp {cls.Name} không được nhỏ hơn {minLabel}.";
                }
            }

            if (cls.EndDate.HasValue)
            {
                var classEnd = new DateOnly(cls.EndDate.Value.Year, cls.EndDate.Value.Month, 1);
                if (resolved.Value > classEnd)
                {
                    return $"Tháng bắt đầu học của lớp {cls.Name} vượt quá thời gian kết thúc lớp.";
                }
            }
        }

        return null;
    }

    private static string GetCurrentEnrollmentStatus(
        IEnumerable<StudentClassEnrollment> enrollments,
        int classId) =>
        enrollments
            .Where(e => e.ClassId == classId)
            .OrderByDescending(e => e.Status == EntityStatuses.Active)
            .ThenByDescending(e => e.CreatedAt)
            .FirstOrDefault()?.Status ?? EntityStatuses.Active;

    private static string GetClassStartMonth(StudentSaveDto dto, int classId, string fallback) =>
        dto.ClassStartMonths.TryGetValue(classId, out var month) && !string.IsNullOrWhiteSpace(month)
            ? month.Trim().ToUpperInvariant()
            : fallback;

    private static string GetPrimaryStartMonth(StudentSaveDto dto)
    {
        var fallback = string.IsNullOrWhiteSpace(dto.StartMonth) ? "T1" : dto.StartMonth.Trim().ToUpperInvariant();
        var firstClassId = dto.ClassIds.FirstOrDefault();
        return firstClassId > 0 ? GetClassStartMonth(dto, firstClassId, fallback) : fallback;
    }
}
