using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Models;

namespace QLStudy.Service.Api.Services.StudyCards;

public static class StudyCardContentHelper
{
    private const string DefaultLevel = "Cơ bản";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static StudyCardContentPayload ParseContent(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new StudyCardContentPayload();
        }

        try
        {
            return JsonSerializer.Deserialize<StudyCardContentPayload>(json, JsonOptions)
                ?? new StudyCardContentPayload();
        }
        catch (JsonException)
        {
            return new StudyCardContentPayload();
        }
    }

    public static string SerializeSanitized(StudyCardContentPayload? input) =>
        JsonSerializer.Serialize(SanitizeContent(input), JsonOptions);

    public static StudyCardContentPayload SanitizeContent(StudyCardContentPayload? input)
    {
        if (input == null)
        {
            return new StudyCardContentPayload();
        }

        return new StudyCardContentPayload
        {
            Formulas = (input.Formulas ?? [])
                .Where(f => !string.IsNullOrWhiteSpace(f.Name) || !string.IsNullOrWhiteSpace(f.Expression))
                .Select(f => new StudyCardFormulaItem
                {
                    Name = f.Name?.Trim() ?? string.Empty,
                    Expression = f.Expression?.Trim() ?? string.Empty,
                    Note = f.Note?.Trim() ?? string.Empty
                })
                .ToList(),
            Examples = (input.Examples ?? [])
                .Where(e => !string.IsNullOrWhiteSpace(e.Problem))
                .Select(e => new StudyCardExampleItem
                {
                    Problem = e.Problem.Trim(),
                    Solution = e.Solution?.Trim() ?? string.Empty
                })
                .ToList(),
            Quizzes = (input.Quizzes ?? [])
                .Where(q => !string.IsNullOrWhiteSpace(q.Question))
                .Select(SanitizeQuizItem)
                .ToList(),
            Exercises = (input.Exercises ?? [])
                .Where(ex => !string.IsNullOrWhiteSpace(ex.Problem))
                .Select(ex => new StudyCardExerciseItem
                {
                    Level = FallbackText(ex.Level, DefaultLevel),
                    Problem = ex.Problem.Trim(),
                    Hint = ex.Hint?.Trim() ?? string.Empty,
                    Solution = ex.Solution?.Trim() ?? string.Empty
                })
                .ToList()
        };
    }

    public static List<object> GradeQuizAnswers(
        List<StudyCardQuizItem> quizzes,
        List<int> answers,
        out int correctCount)
    {
        correctCount = 0;
        var results = new List<object>(quizzes.Count);

        for (var i = 0; i < quizzes.Count; i++)
        {
            var quiz = quizzes[i];
            var selectedIndex = i < answers.Count ? answers[i] : -1;
            var isCorrect = selectedIndex >= 0 && selectedIndex == quiz.CorrectIndex;
            if (isCorrect)
            {
                correctCount++;
            }

            results.Add(new
            {
                index = i,
                selectedIndex,
                correctIndex = quiz.CorrectIndex,
                isCorrect,
                explanation = quiz.Explanation
            });
        }

        return results;
    }

    public static List<StudyCard> FilterCards(
        List<StudyCard> cards,
        string grade,
        string subject,
        string? search)
    {
        IEnumerable<StudyCard> query = cards;

        if (!string.IsNullOrWhiteSpace(grade)
            && !string.Equals(grade, "all", StringComparison.OrdinalIgnoreCase))
        {
            var cleanGrade = grade.Trim();
            query = query.Where(c =>
                string.Equals(c.GradeLevel, cleanGrade, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(subject)
            && !string.Equals(subject, "all", StringComparison.OrdinalIgnoreCase))
        {
            var cleanSubject = subject.Trim();
            query = query.Where(c =>
                string.Equals(c.SubjectName, cleanSubject, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var kw = search.Trim();
            query = query.Where(c =>
                c.Title.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || c.TopicName.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || c.Summary.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || c.ShareCode.Contains(kw, StringComparison.OrdinalIgnoreCase));
        }

        return query.ToList();
    }

    public static string SlugifyVietnamese(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var normalized = raw
            .Trim()
            .ToLowerInvariant()
            .Replace('đ', 'd')
            .Normalize(NormalizationForm.FormD);

        var sb = new StringBuilder(normalized.Length);
        var prevDash = false;

        foreach (var ch in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                sb.Append(ch);
                prevDash = false;
            }
            else if (!prevDash && sb.Length > 0)
            {
                sb.Append('-');
                prevDash = true;
            }
        }

        return sb.ToString().Trim('-');
    }

    public static string FallbackText(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    public static string? TruncateText(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Length <= maxLen ? value : value[..maxLen];
    }

    private static StudyCardQuizItem SanitizeQuizItem(StudyCardQuizItem q)
    {
        var cleanOptions = (q.Options ?? [])
            .Select(o => o?.Trim() ?? string.Empty)
            .Where(o => o.Length > 0)
            .ToList();

        if (cleanOptions.Count < 2)
        {
            cleanOptions = ["Đáp án A", "Đáp án B"];
        }

        var safeIndex = q.CorrectIndex >= 0 && q.CorrectIndex < cleanOptions.Count
            ? q.CorrectIndex
            : 0;

        return new StudyCardQuizItem
        {
            Question = q.Question.Trim(),
            Options = cleanOptions,
            CorrectIndex = safeIndex,
            Explanation = q.Explanation?.Trim() ?? string.Empty
        };
    }
}
