using System.Data;
using System.Text;
using ExcelDataReader;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Entities;

namespace QLStudy.Infrastructure.Data;

public class ExcelSeeder
{
    private static readonly IReadOnlyDictionary<int, string> DayNamesByColumn = new Dictionary<int, string>
    {
        { 1, "T2" },
        { 2, "T3" },
        { 3, "T4" },
        { 4, "T5" },
        { 5, "T6" },
        { 6, "T7" },
        { 7, "CN" }
    };

    private static readonly HashSet<string> SkippedStudentRowLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "tổng",
        "tổng cộng",
        "học sinh",
        "tên học sinh",
        "tên hs",
        "tên"
    };

    private readonly QLStudyDbContext _context;

    public ExcelSeeder(QLStudyDbContext context)
    {
        _context = context;
    }

    public void Seed(string filePath)
    {
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"Excel file not found at: {filePath}");
        }

        SeedDefaultRewardOptions();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        using var stream = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var dataSet = reader.AsDataSet();

        foreach (DataTable table in dataSet.Tables)
        {
            ImportSheet(table);
        }
    }

    private void SeedDefaultRewardOptions()
    {
        string[] defaultRewards = ["Học sinh xuất sắc", "Chuyên cần", "Tiến bộ vượt bậc"];
        var existing = _context.RewardOptions
            .Select(r => r.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var added = false;
        foreach (var rewardName in defaultRewards)
        {
            if (!existing.Contains(rewardName))
            {
                _context.RewardOptions.Add(new RewardOption { Name = rewardName });
                added = true;
            }
        }

        if (added)
        {
            _context.SaveChanges();
        }
    }

    private void ImportSheet(DataTable table)
    {
        var sheetName = table.TableName;
        RemoveExistingSemester(sheetName);

        var semester = new Semester
        {
            Name = sheetName,
            IsActive = sheetName == "Sheet1"
        };
        _context.Semesters.Add(semester);
        _context.SaveChanges();

        var classByName = ParseScheduleGrid(table, semester.Id);
        if (table.Rows.Count <= 7)
        {
            return;
        }

        var tuitionPeriods = ParseTuitionHeader(table, semester.Id);
        ParseStudentRows(table, semester.Id, sheetName == "Trang_tính1", classByName, tuitionPeriods);
    }

    private void RemoveExistingSemester(string sheetName)
    {
        var existingSemester = _context.Semesters
            .Include(s => s.Classes)
            .Include(s => s.TuitionPeriods)
            .FirstOrDefault(s => s.Name == sheetName);

        if (existingSemester == null)
        {
            return;
        }

        _context.Semesters.Remove(existingSemester);
        _context.SaveChanges();
    }

    private Dictionary<string, Class> ParseScheduleGrid(DataTable table, int semesterId)
    {
        var classByName = new Dictionary<string, Class>(StringComparer.OrdinalIgnoreCase);
        var pendingSchedules = new List<(string ClassName, string DayOfWeek, string TimeSlot)>();

        for (var rowIndex = 1; rowIndex < 7 && rowIndex < table.Rows.Count; rowIndex++)
        {
            var row = table.Rows[rowIndex];
            var timeSlot = row[0]?.ToString()?.Trim() ?? string.Empty;
            if (timeSlot.Length == 0)
            {
                continue;
            }

            CollectRowSchedules(row, table.Columns.Count, semesterId, timeSlot, classByName, pendingSchedules);
        }

        if (classByName.Count > 0)
        {
            _context.SaveChanges();
        }

        foreach (var (className, dayOfWeek, timeSlot) in pendingSchedules)
        {
            _context.ClassSchedules.Add(new ClassSchedule
            {
                ClassId = classByName[className].Id,
                DayOfWeek = dayOfWeek,
                TimeSlot = timeSlot
            });
        }

        if (pendingSchedules.Count > 0)
        {
            _context.SaveChanges();
        }

        return classByName;
    }

    private void CollectRowSchedules(
        DataRow row,
        int columnCount,
        int semesterId,
        string timeSlot,
        Dictionary<string, Class> classByName,
        List<(string ClassName, string DayOfWeek, string TimeSlot)> pendingSchedules)
    {
        for (var colIndex = 1; colIndex <= 7 && colIndex < columnCount; colIndex++)
        {
            var className = row[colIndex]?.ToString()?.Trim() ?? string.Empty;
            if (className.Length == 0 || !DayNamesByColumn.TryGetValue(colIndex, out var dayOfWeek))
            {
                continue;
            }

            if (!classByName.ContainsKey(className))
            {
                var cls = new Class
                {
                    Name = className,
                    SemesterId = semesterId
                };
                _context.Classes.Add(cls);
                classByName[className] = cls;
            }

            pendingSchedules.Add((className, dayOfWeek, timeSlot));
        }
    }

    private Dictionary<int, TuitionPeriod> ParseTuitionHeader(DataTable table, int semesterId)
    {
        var tuitionPeriods = new Dictionary<int, TuitionPeriod>();
        var headerRow = table.Rows[7];
        var displayOrder = 1;

        for (var colIndex = 2; colIndex < table.Columns.Count; colIndex++)
        {
            var headerVal = headerRow[colIndex]?.ToString()?.Trim() ?? string.Empty;
            if (!headerVal.StartsWith('T') || !int.TryParse(headerVal[1..], out _))
            {
                continue;
            }

            var period = new TuitionPeriod
            {
                SemesterId = semesterId,
                MonthName = headerVal,
                DisplayOrder = displayOrder++
            };
            _context.TuitionPeriods.Add(period);
            tuitionPeriods[colIndex] = period;
        }

        if (tuitionPeriods.Count > 0)
        {
            _context.SaveChanges();
        }

        return tuitionPeriods;
    }

    private void ParseStudentRows(
        DataTable table,
        int semesterId,
        bool hasStartMonthCol,
        Dictionary<string, Class> classByName,
        IReadOnlyDictionary<int, TuitionPeriod> tuitionPeriods)
    {
        var currentClassName = "Chưa phân lớp";
        var studentByName = new Dictionary<string, Student>(StringComparer.OrdinalIgnoreCase);
        var enrolledPairs = new HashSet<(int StudentId, int ClassId)>();

        for (var rowIndex = 8; rowIndex < table.Rows.Count; rowIndex++)
        {
            var row = table.Rows[rowIndex];
            var classColVal = row[0]?.ToString()?.Trim() ?? string.Empty;

            if (classColVal.Length > 0)
            {
                if (classColVal.StartsWith("Tổng", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                currentClassName = classColVal;
            }

            var studentName = table.Columns.Count > 1 ? row[1]?.ToString()?.Trim() ?? string.Empty : string.Empty;
            if (studentName.Length == 0 || SkippedStudentRowLabels.Contains(studentName))
            {
                continue;
            }

            var studentClass = GetOrCreateClass(currentClassName, semesterId, classByName);
            var startMonth = hasStartMonthCol && table.Columns.Count > 2
                ? row[2]?.ToString()?.Trim() ?? string.Empty
                : "T7";

            var student = GetOrCreateStudent(studentName, startMonth, studentByName);
            if (enrolledPairs.Add((student.Id, studentClass.Id)))
            {
                _context.StudentClasses.Add(new StudentClass
                {
                    StudentId = student.Id,
                    ClassId = studentClass.Id,
                    StartMonth = startMonth
                });
            }

            CollectStudentPayments(row, table.Columns.Count, student.Id, studentClass.Id, tuitionPeriods);
        }

        _context.SaveChanges();
    }

    private Class GetOrCreateClass(
        string className,
        int semesterId,
        Dictionary<string, Class> classByName)
    {
        if (classByName.TryGetValue(className, out var existing))
        {
            return existing;
        }

        var created = new Class
        {
            Name = className,
            SemesterId = semesterId
        };
        _context.Classes.Add(created);
        _context.SaveChanges();
        classByName[className] = created;
        return created;
    }

    private Student GetOrCreateStudent(
        string studentName,
        string startMonth,
        Dictionary<string, Student> studentByName)
    {
        if (studentByName.TryGetValue(studentName, out var existing))
        {
            return existing;
        }

        var created = new Student
        {
            Name = studentName,
            StartMonth = startMonth
        };
        _context.Students.Add(created);
        _context.SaveChanges();
        studentByName[studentName] = created;
        return created;
    }

    private void CollectStudentPayments(
        DataRow row,
        int columnCount,
        int studentId,
        int classId,
        IReadOnlyDictionary<int, TuitionPeriod> tuitionPeriods)
    {
        foreach (var (colIndex, period) in tuitionPeriods)
        {
            if (colIndex >= columnCount)
            {
                continue;
            }

            var cellVal = row[colIndex]?.ToString()?.Trim() ?? string.Empty;
            var amountPaid = ParsePaymentAmount(cellVal);
            if (amountPaid <= 0)
            {
                continue;
            }

            _context.TuitionPayments.Add(new TuitionPayment
            {
                StudentId = studentId,
                ClassId = classId,
                TuitionPeriodId = period.Id,
                AmountPaid = amountPaid,
                Notes = cellVal.Contains('+') ? $"Nhập tay: {cellVal}" : string.Empty
            });
        }
    }

    private static decimal ParsePaymentAmount(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        var compact = text.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (!compact.Contains('+'))
        {
            return decimal.TryParse(compact, out var singleVal) ? singleVal : 0;
        }

        decimal sum = 0;
        foreach (var part in compact.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            if (decimal.TryParse(part, out var val))
            {
                sum += val;
            }
        }

        return sum;
    }
}
