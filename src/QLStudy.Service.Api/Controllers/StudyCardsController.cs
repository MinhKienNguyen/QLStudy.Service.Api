using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Models;
using QLStudy.Infrastructure.Data;
using QLStudy.Infrastructure.Identity;
using QLStudy.Service.Api.Authentication;
using QLStudy.Service.Api.Services.StudyCards;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/study-cards")]
public class StudyCardsController : BaseApiController
{
    private const string DefaultAnonymousStudentName = "Học sinh tự luyện";
    private const string DefaultSubjectName = "Toán";
    private const string DefaultGradeLevel = "Lớp 6";
    private const string MissingTitleMessage = "Vui lòng nhập tiêu đề chuyên đề công thức.";

    private readonly ITotpService _totpService;

    public StudyCardsController(QLStudyDbContext context, ITotpService totpService)
        : base(context)
    {
        _totpService = totpService;
    }

    public sealed class StudyCardSaveDto
    {
        public string? ShareCode { get; set; }
        public string SubjectName { get; set; } = DefaultSubjectName;
        public string GradeLevel { get; set; } = DefaultGradeLevel;
        public string TopicName { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string CardHighlightFormula { get; set; } = string.Empty;
        public bool IsPublished { get; set; } = true;
        public StudyCardContentPayload? Content { get; set; }
    }

    public sealed class SubmitStudyCardAttemptDto
    {
        public string? StudentName { get; set; }
        public string? ClassName { get; set; }
        public List<int> Answers { get; set; } = [];
    }

    [HttpGet("public/{shareCode}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetPublicCard(
        string shareCode,
        CancellationToken cancellationToken = default)
    {
        var lookupResult = await FindPublishedCardWithCenterAsync(shareCode, cancellationToken);
        if (lookupResult == null)
        {
            return NotFound(new { message = "Không tìm thấy thẻ công thức QR hoặc thẻ đang tạm ẩn." });
        }

        var (card, center) = lookupResult.Value;

        await Context.StudyCards
            .IgnoreQueryFilters()
            .Where(c => c.Id == card.Id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.ViewCount, x => x.ViewCount + 1),
                cancellationToken);

        var content = StudyCardContentHelper.ParseContent(card.ContentJson);
        var userCtx = GetCurrentUserContext();
        var prefillStudentName = userCtx != null && userCtx.CenterId == card.CenterId
            ? ResolveUserDisplayStudentName(userCtx)
            : null;

        return Ok(new
        {
            card.Id,
            card.ShareCode,
            card.SubjectName,
            card.GradeLevel,
            card.TopicName,
            card.Title,
            card.Summary,
            card.CardHighlightFormula,
            viewCount = card.ViewCount + 1,
            card.AttemptCount,
            card.UpdatedAt,
            prefillStudentName,
            center = new
            {
                center.Name,
                center.Code,
                center.LogoUrl,
                center.LogoIcon,
                center.UiAccentTheme,
                center.UiBackgroundColor
            },
            formulas = content.Formulas,
            examples = content.Examples,
            quizzes = content.Quizzes
                .Select((q, index) => new { index, q.Question, q.Options })
                .ToList(),
            exercises = content.Exercises
        });
    }

    [HttpPost("public/{shareCode}/submit-attempt")]
    [AllowAnonymous]
    public async Task<IActionResult> SubmitPublicAttempt(
        string shareCode,
        [FromBody] SubmitStudyCardAttemptDto dto,
        CancellationToken cancellationToken = default)
    {
        var lookupResult = await FindPublishedCardWithCenterAsync(shareCode, cancellationToken);
        if (lookupResult == null)
        {
            return NotFound(new { message = "Không tìm thấy thẻ học tập để chấm bài." });
        }

        var (card, _) = lookupResult.Value;
        var content = StudyCardContentHelper.ParseContent(card.ContentJson);
        if (content.Quizzes.Count == 0)
        {
            return BadRequest(new { message = "Thẻ học tập này chưa có câu hỏi trắc nghiệm." });
        }

        var gradedItems = StudyCardContentHelper.GradeQuizAnswers(
            content.Quizzes,
            dto.Answers ?? [],
            out var correctCount);

        var totalQuestions = content.Quizzes.Count;
        var score10 = Math.Round(
            (decimal)correctCount * 10m / totalQuestions,
            1,
            MidpointRounding.AwayFromZero);

        var (studentId, displayName) = ResolveAttemptIdentity(card.CenterId, dto.StudentName);
        var attempt = new StudyCardAttempt
        {
            CenterId = card.CenterId,
            StudyCardId = card.Id,
            StudentId = studentId,
            StudentDisplayName = displayName,
            ClassName = StudyCardContentHelper.TruncateText(dto.ClassName?.Trim(), 60),
            CorrectCount = correctCount,
            TotalQuestions = totalQuestions,
            Score10 = score10,
            CompletedAt = DateTime.UtcNow
        };

        Context.StudyCardAttempts.Add(attempt);
        await Context.SaveChangesAsync(cancellationToken);

        await Context.StudyCards
            .IgnoreQueryFilters()
            .Where(c => c.Id == card.Id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.AttemptCount, x => x.AttemptCount + 1),
                cancellationToken);

        return Ok(new
        {
            attemptId = attempt.Id,
            correctCount,
            totalQuestions,
            score10,
            studentDisplayName = displayName,
            results = gradedItems
        });
    }

    [HttpGet("portal-list")]
    [Authorize]
    public async Task<IActionResult> GetPortalCards(
        [FromQuery] string grade = "all",
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
    {
        var publishedCards = await Context.StudyCards
            .AsNoTracking()
            .Where(c => c.IsPublished)
            .OrderBy(c => c.GradeLevel)
            .ThenBy(c => c.Title)
            .ToListAsync(cancellationToken);

        var grades = publishedCards
            .Select(c => c.GradeLevel)
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g)
            .ToList();

        var filtered = StudyCardContentHelper.FilterCards(publishedCards, grade, "all", search);
        var items = filtered
            .Select(c =>
            {
                var parsed = StudyCardContentHelper.ParseContent(c.ContentJson);
                return new
                {
                    c.Id,
                    c.ShareCode,
                    c.SubjectName,
                    c.GradeLevel,
                    c.TopicName,
                    c.Title,
                    c.Summary,
                    c.CardHighlightFormula,
                    formulaCount = parsed.Formulas.Count,
                    exampleCount = parsed.Examples.Count,
                    quizCount = parsed.Quizzes.Count,
                    exerciseCount = parsed.Exercises.Count,
                    publicPath = $"/study-card/{c.ShareCode}"
                };
            })
            .ToList();

        return Ok(new { grades, items });
    }

    [HttpGet]
    [Authorize]
    [RequireScreenPermission(ScreenKeys.FormulaLibrary)]
    public async Task<IActionResult> GetLibrary(
        [FromQuery] string grade = "all",
        [FromQuery] string subject = "all",
        [FromQuery] string? search = null,
        [FromQuery] string? baseUrl = null,
        CancellationToken cancellationToken = default)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        var allCards = await Context.StudyCards
            .AsNoTracking()
            .OrderBy(c => c.GradeLevel)
            .ThenBy(c => c.Title)
            .ToListAsync(cancellationToken);

        var center = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.Id == CurrentTenant.CenterId)
            .Select(c => new { c.Name, c.Code, c.LogoUrl, c.LogoIcon, c.UiAccentTheme })
            .FirstOrDefaultAsync(cancellationToken);

        var origin = ResolvePublicOrigin(baseUrl);
        var filtered = StudyCardContentHelper.FilterCards(allCards, grade, subject, search);

        var grades = allCards
            .Select(c => c.GradeLevel)
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g)
            .ToList();

        var subjects = allCards
            .Select(c => c.SubjectName)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s)
            .ToList();

        return Ok(new
        {
            center,
            grades,
            subjects,
            summary = new
            {
                totalCards = allCards.Count,
                publishedCards = allCards.Count(c => c.IsPublished),
                totalViews = allCards.Sum(c => c.ViewCount),
                totalAttempts = allCards.Sum(c => c.AttemptCount)
            },
            items = filtered.Select(c => ProjectStaffCardItem(c, origin)).ToList()
        });
    }

    [HttpGet("{id:int}/attempts")]
    [Authorize]
    [RequireScreenPermission(ScreenKeys.FormulaLibrary)]
    public async Task<IActionResult> GetCardAttempts(
        int id,
        CancellationToken cancellationToken = default)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        var exists = await Context.StudyCards
            .AsNoTracking()
            .AnyAsync(c => c.Id == id, cancellationToken);

        if (!exists)
        {
            return NotFound(new { message = "Không tìm thấy thẻ học tập." });
        }

        var attempts = await Context.StudyCardAttempts
            .AsNoTracking()
            .Where(a => a.StudyCardId == id)
            .OrderByDescending(a => a.CompletedAt)
            .Take(50)
            .Select(a => new
            {
                a.Id,
                a.StudentId,
                a.StudentDisplayName,
                a.ClassName,
                a.CorrectCount,
                a.TotalQuestions,
                a.Score10,
                a.CompletedAt
            })
            .ToListAsync(cancellationToken);

        return Ok(attempts);
    }

    [HttpPost]
    [Authorize]
    [RequireScreenPermission(ScreenKeys.FormulaLibrary)]
    public async Task<IActionResult> CreateCard(
        [FromBody] StudyCardSaveDto dto,
        [FromQuery] string? baseUrl = null,
        CancellationToken cancellationToken = default)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(dto.Title))
        {
            return BadRequest(new { message = MissingTitleMessage });
        }

        var shareCode = await BuildUniqueShareCodeAsync(
            dto.ShareCode,
            dto.GradeLevel,
            dto.Title,
            excludeId: null,
            cancellationToken);

        var card = new StudyCard
        {
            CenterId = CurrentTenant.CenterId,
            ShareCode = shareCode,
            SubjectName = StudyCardContentHelper.FallbackText(dto.SubjectName, DefaultSubjectName),
            GradeLevel = StudyCardContentHelper.FallbackText(dto.GradeLevel, DefaultGradeLevel),
            TopicName = dto.TopicName?.Trim() ?? string.Empty,
            Title = dto.Title.Trim(),
            Summary = dto.Summary?.Trim() ?? string.Empty,
            CardHighlightFormula = dto.CardHighlightFormula?.Trim() ?? string.Empty,
            ContentJson = StudyCardContentHelper.SerializeSanitized(dto.Content),
            IsPublished = dto.IsPublished,
            CreatedByName = user.FullName,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        Context.StudyCards.Add(card);
        await Context.SaveChangesAsync(cancellationToken);

        return Ok(ProjectStaffCardItem(card, ResolvePublicOrigin(baseUrl)));
    }

    [HttpPut("{id:int}")]
    [Authorize]
    [RequireScreenPermission(ScreenKeys.FormulaLibrary)]
    public async Task<IActionResult> UpdateCard(
        int id,
        [FromBody] StudyCardSaveDto dto,
        [FromQuery] string? baseUrl = null,
        CancellationToken cancellationToken = default)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(dto.Title))
        {
            return BadRequest(new { message = MissingTitleMessage });
        }

        var card = await Context.StudyCards
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (card == null)
        {
            return NotFound(new { message = "Không tìm thấy thẻ học tập cần cập nhật." });
        }

        card.ShareCode = await BuildUniqueShareCodeAsync(
            dto.ShareCode,
            dto.GradeLevel,
            dto.Title,
            excludeId: card.Id,
            cancellationToken);

        card.SubjectName = StudyCardContentHelper.FallbackText(dto.SubjectName, DefaultSubjectName);
        card.GradeLevel = StudyCardContentHelper.FallbackText(dto.GradeLevel, DefaultGradeLevel);
        card.TopicName = dto.TopicName?.Trim() ?? string.Empty;
        card.Title = dto.Title.Trim();
        card.Summary = dto.Summary?.Trim() ?? string.Empty;
        card.CardHighlightFormula = dto.CardHighlightFormula?.Trim() ?? string.Empty;
        card.ContentJson = StudyCardContentHelper.SerializeSanitized(dto.Content);
        card.IsPublished = dto.IsPublished;
        card.UpdatedAt = DateTime.UtcNow;

        await Context.SaveChangesAsync(cancellationToken);

        return Ok(ProjectStaffCardItem(card, ResolvePublicOrigin(baseUrl)));
    }

    [HttpDelete("{id:int}")]
    [Authorize]
    [RequireScreenPermission(ScreenKeys.FormulaLibrary)]
    public async Task<IActionResult> DeleteCard(
        int id,
        CancellationToken cancellationToken = default)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        var card = await Context.StudyCards
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (card == null)
        {
            return NotFound(new { message = "Không tìm thấy thẻ học tập cần xóa." });
        }

        await Context.StudyCardAttempts
            .Where(a => a.StudyCardId == id)
            .ExecuteDeleteAsync(cancellationToken);

        Context.StudyCards.Remove(card);
        await Context.SaveChangesAsync(cancellationToken);

        return Ok(new { message = "Đã xóa thẻ công thức và lịch sử làm bài liên quan." });
    }

    private async Task<(StudyCard Card, Center Center)?> FindPublishedCardWithCenterAsync(
        string rawShareCode,
        CancellationToken cancellationToken)
    {
        var cleanCode = StudyCardContentHelper.SlugifyVietnamese(rawShareCode);
        if (string.IsNullOrEmpty(cleanCode))
        {
            return null;
        }

        var card = await Context.StudyCards
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.ShareCode == cleanCode && c.IsPublished, cancellationToken);

        if (card == null)
        {
            return null;
        }

        var center = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == card.CenterId, cancellationToken);

        return center != null && center.Status == EntityStatuses.Active
            ? (card, center)
            : null;
    }

    private object ProjectStaffCardItem(StudyCard card, string origin)
    {
        var content = StudyCardContentHelper.ParseContent(card.ContentJson);
        var publicUrl = $"{origin}/study-card/{card.ShareCode}";
        return new
        {
            card.Id,
            card.ShareCode,
            card.SubjectName,
            card.GradeLevel,
            card.TopicName,
            card.Title,
            card.Summary,
            card.CardHighlightFormula,
            card.IsPublished,
            card.ViewCount,
            card.AttemptCount,
            card.CreatedByName,
            card.CreatedAt,
            card.UpdatedAt,
            content,
            formulaCount = content.Formulas.Count,
            exampleCount = content.Examples.Count,
            quizCount = content.Quizzes.Count,
            exerciseCount = content.Exercises.Count,
            publicUrl,
            qrSvgDataUrl = _totpService.GenerateSvgQrDataUri(publicUrl)
        };
    }

    private (int? StudentId, string DisplayName) ResolveAttemptIdentity(
        int cardCenterId,
        string? inputStudentName)
    {
        var userCtx = GetCurrentUserContext();
        int? studentId = null;
        string? fallbackName = null;

        if (userCtx != null && userCtx.CenterId == cardCenterId)
        {
            studentId = userCtx.StudentId ?? userCtx.AssociatedStudents.FirstOrDefault()?.Id;
            fallbackName = ResolveUserDisplayStudentName(userCtx);
        }

        var rawName = !string.IsNullOrWhiteSpace(inputStudentName)
            ? inputStudentName.Trim()
            : fallbackName;

        var finalName = StudyCardContentHelper.TruncateText(rawName, 120)
            ?? DefaultAnonymousStudentName;

        return (studentId, finalName);
    }

    private static string ResolveUserDisplayStudentName(AuthenticatedUserContext userCtx) =>
        userCtx.Role == UserRoles.Parent && userCtx.AssociatedStudents.Count > 0
            ? userCtx.AssociatedStudents[0].Name
            : userCtx.FullName;

    private async Task<string> BuildUniqueShareCodeAsync(
        string? requestedCode,
        string gradeLevel,
        string title,
        int? excludeId,
        CancellationToken cancellationToken)
    {
        var baseSlug = !string.IsNullOrWhiteSpace(requestedCode)
            ? StudyCardContentHelper.SlugifyVietnamese(requestedCode)
            : StudyCardContentHelper.SlugifyVietnamese($"{gradeLevel}-{title}");

        if (string.IsNullOrEmpty(baseSlug))
        {
            baseSlug = $"the-toan-{RandomNumberGenerator.GetInt32(1000, 9999)}";
        }

        if (baseSlug.Length > 48)
        {
            baseSlug = baseSlug[..48].TrimEnd('-');
        }

        var candidate = baseSlug;
        var suffix = 2;

        while (await Context.StudyCards
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(
                c => c.ShareCode == candidate && (!excludeId.HasValue || c.Id != excludeId.Value),
                cancellationToken))
        {
            candidate = $"{baseSlug}-{suffix}";
            suffix++;
        }

        return candidate;
    }

    private string ResolvePublicOrigin(string? clientBaseUrl)
    {
        if (!string.IsNullOrWhiteSpace(clientBaseUrl)
            && Uri.TryCreate(clientBaseUrl.Trim(), UriKind.Absolute, out var parsed)
            && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
        {
            return $"{parsed.Scheme}://{parsed.Authority}";
        }

        var originHeader = Request.Headers.Origin.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(originHeader)
            && Uri.TryCreate(originHeader.Trim(), UriKind.Absolute, out var originUri))
        {
            return $"{originUri.Scheme}://{originUri.Authority}";
        }

        return $"{Request.Scheme}://{Request.Host}";
    }
}
