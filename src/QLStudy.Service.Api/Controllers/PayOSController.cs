using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PayOS;
using PayOS.Models.V2.PaymentRequests;
using PayOS.Models.Webhooks;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;
using TLog;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class PayOSController : BaseApiController
{
    private readonly IConfiguration _configuration;
    private readonly ILogWriter? _logger;

    public PayOSController(
        QLStudyDbContext context,
        IConfiguration configuration,
        ILogWriter? logger = null)
        : base(context)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public sealed record CreatePaymentLinkDto(int StudentId, int? ClassId, int PeriodId, decimal Amount);

    [Authorize]
    [HttpPost("create-payment-link")]
    public async Task<IActionResult> CreatePaymentLink([FromBody] CreatePaymentLinkDto dto)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!IsAuthorizedForStudentPayment(user, dto.StudentId))
        {
            return Forbid();
        }

        if (dto.Amount < 1000 || dto.Amount > int.MaxValue)
        {
            return BadRequest(new { message = "Số tiền thanh toán không hợp lệ." });
        }

        var student = await Context.Students.FirstOrDefaultAsync(s => s.Id == dto.StudentId);
        if (student == null)
        {
            return NotFound(new { message = "Không tìm thấy học sinh." });
        }

        var period = await Context.TuitionPeriods.FirstOrDefaultAsync(p => p.Id == dto.PeriodId);
        if (period == null)
        {
            return NotFound(new { message = "Không tìm thấy kỳ thu học phí." });
        }

        var center = await Context.Centers
            .AsNoTracking()
            .Where(c => c.Id == student.CenterId)
            .Select(c => new { c.PayOSClientId, c.PayOSApiKey, c.PayOSChecksumKey })
            .FirstOrDefaultAsync();

        if (center == null
            || string.IsNullOrWhiteSpace(center.PayOSClientId)
            || string.IsNullOrWhiteSpace(center.PayOSApiKey)
            || string.IsNullOrWhiteSpace(center.PayOSChecksumKey))
        {
            return BadRequest(new { message = "Cổng thanh toán trực tuyến PayOS chưa được cấu hình cho trung tâm này." });
        }

        var transaction = new PayOSTransaction
        {
            CenterId = student.CenterId,
            StudentId = dto.StudentId,
            ClassId = dto.ClassId,
            TuitionPeriodId = dto.PeriodId,
            Amount = Math.Round(dto.Amount, 0),
            Status = EntityStatuses.Pending,
            CreatedAt = DateTime.UtcNow
        };

        Context.PayOSTransactions.Add(transaction);
        await Context.SaveChangesAsync();

        try
        {
            var payOS = new PayOSClient(center.PayOSClientId, center.PayOSApiKey, center.PayOSChecksumKey);
            var safeOrigin = ResolveTrustedOrigin();
            var amountVnd = Convert.ToInt32(transaction.Amount);

            var paymentRequest = new CreatePaymentLinkRequest
            {
                OrderCode = transaction.Id,
                Amount = amountVnd,
                Description = $"HP {transaction.Id}",
                ReturnUrl = $"{safeOrigin}/dashboard?paymentStatus=success&transactionId={transaction.Id}",
                CancelUrl = $"{safeOrigin}/dashboard?paymentStatus=cancel&transactionId={transaction.Id}",
                Items =
                [
                    new PaymentLinkItem
                    {
                        Name = "Hoc phi QLStudy",
                        Quantity = 1,
                        Price = amountVnd
                    }
                ]
            };

            var response = await payOS.PaymentRequests.CreateAsync(paymentRequest);
            transaction.PaymentLinkId = response.PaymentLinkId;
            transaction.CheckoutUrl = response.CheckoutUrl;
            await Context.SaveChangesAsync();

            return Ok(new
            {
                checkoutUrl = response.CheckoutUrl,
                orderCode = response.OrderCode,
                paymentLinkId = response.PaymentLinkId
            });
        }
        catch (Exception ex)
        {
            transaction.Status = EntityStatuses.Cancelled;
            await Context.SaveChangesAsync();
            _logger?.Exception(ex, $"PayOS CreatePaymentLink failed for tx #{transaction.Id}", nameof(PayOSController));
            return BadRequest(new { message = "Không thể khởi tạo liên kết thanh toán PayOS vào lúc này." });
        }
    }

    [AllowAnonymous]
    [HttpPost("webhook")]
    public async Task<IActionResult> HandleWebhook([FromBody] Webhook webhookBody)
    {
        if (webhookBody.Data?.OrderCode == 123)
        {
            return Ok(new { success = true, message = "Test webhook verified." });
        }

        if (webhookBody.Data == null)
        {
            return BadRequest(new { message = "Webhook payload data is missing." });
        }

        try
        {
            var transactionId = (int)webhookBody.Data.OrderCode;
            // Bypass default tenant filter because PayOS server webhook does not carry X-Center-Code
            var transaction = await Context.PayOSTransactions
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(t => t.Id == transactionId);

            if (transaction == null)
            {
                return NotFound(new { message = "Transaction not found." });
            }

            var center = await Context.Centers
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(c => c.Id == transaction.CenterId)
                .Select(c => new { c.PayOSClientId, c.PayOSApiKey, c.PayOSChecksumKey })
                .FirstOrDefaultAsync();

            if (center == null
                || string.IsNullOrWhiteSpace(center.PayOSClientId)
                || string.IsNullOrWhiteSpace(center.PayOSApiKey)
                || string.IsNullOrWhiteSpace(center.PayOSChecksumKey))
            {
                return BadRequest(new { message = "PayOS configuration is incomplete for this center." });
            }

            var payOS = new PayOSClient(center.PayOSClientId, center.PayOSApiKey, center.PayOSChecksumKey);
            var verifiedData = await payOS.Webhooks.VerifyAsync(webhookBody);
            if (verifiedData == null || !webhookBody.Success)
            {
                return BadRequest(new { message = "Webhook signature or status verification failed." });
            }

            if (verifiedData.Amount < (long)transaction.Amount)
            {
                return BadRequest(new { message = "Paid amount is lower than expected transaction amount." });
            }

            await ApplyVerifiedPaymentTransactionAsync(transactionId);
            return Ok(new { success = true });
        }
        catch (Exception ex)
        {
            _logger?.Exception(ex, "PayOS webhook processing error", nameof(PayOSController));
            return BadRequest(new { message = "Webhook processing failed." });
        }
    }

    private async Task ApplyVerifiedPaymentTransactionAsync(int transactionId)
    {
        await using var dbTx = await Context.Database.BeginTransactionAsync();

        var transaction = await Context.PayOSTransactions
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Id == transactionId);

        if (transaction == null || transaction.Status != EntityStatuses.Pending)
        {
            await dbTx.CommitAsync();
            return;
        }

        transaction.Status = EntityStatuses.Paid;
        transaction.PaidAt = DateTime.UtcNow;

        var amountInThousands = transaction.Amount / 1000m;
        if (transaction.ClassId.HasValue)
        {
            await ApplyDirectClassPaymentAsync(transaction, transaction.ClassId.Value, amountInThousands);
        }
        else
        {
            await DistributeBundledPaymentAsync(transaction, amountInThousands);
        }

        await Context.SaveChangesAsync();
        await dbTx.CommitAsync();
    }

    private async Task ApplyDirectClassPaymentAsync(PayOSTransaction tx, int classId, decimal amountInThousands)
    {
        var existing = await Context.TuitionPayments
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(p =>
                p.CenterId == tx.CenterId
                && p.StudentId == tx.StudentId
                && p.ClassId == classId
                && p.TuitionPeriodId == tx.TuitionPeriodId);

        if (existing != null)
        {
            existing.AmountPaid += amountInThousands;
            existing.Notes = AppendPayOsNote(existing.Notes, $"+{amountInThousands}k (GD: {tx.Id})");
            existing.PaidAt = DateTime.UtcNow;
            return;
        }

        Context.TuitionPayments.Add(new TuitionPayment
        {
            CenterId = tx.CenterId,
            StudentId = tx.StudentId,
            ClassId = classId,
            TuitionPeriodId = tx.TuitionPeriodId,
            AmountPaid = amountInThousands,
            Notes = $"Thanh toán PayOS (GD: {tx.Id})",
            PaidAt = DateTime.UtcNow
        });
    }

    private async Task DistributeBundledPaymentAsync(PayOSTransaction tx, decimal amountInThousands)
    {
        var studentClasses = await Context.StudentClasses
            .IgnoreQueryFilters()
            .Include(sc => sc.Class)
            .Where(sc => sc.StudentId == tx.StudentId && sc.Class != null && sc.Class.CenterId == tx.CenterId)
            .ToListAsync();

        if (studentClasses.Count == 0)
        {
            return;
        }

        var payments = await Context.TuitionPayments
            .IgnoreQueryFilters()
            .Where(p =>
                p.CenterId == tx.CenterId
                && p.StudentId == tx.StudentId
                && p.TuitionPeriodId == tx.TuitionPeriodId)
            .ToListAsync();

        var paymentByClass = payments
            .GroupBy(p => p.ClassId)
            .ToDictionary(g => g.Key, g => g.Last());

        var adjustments = await Context.TuitionAdjustments
            .IgnoreQueryFilters()
            .Where(a =>
                a.CenterId == tx.CenterId
                && a.StudentId == tx.StudentId
                && a.TuitionPeriodId == tx.TuitionPeriodId)
            .ToListAsync();

        var adjustmentByClass = adjustments
            .GroupBy(a => a.ClassId)
            .ToDictionary(g => g.Key, g => g.Last());

        var remaining = amountInThousands;
        foreach (var sc in studentClasses)
        {
            if (remaining <= 0)
            {
                break;
            }

            var standardFee = sc.Class!.TuitionFee;
            var due = adjustmentByClass.TryGetValue(sc.ClassId, out var adj)
                ? TuitionCalculationService.CalculateAdjustedTuition(standardFee, adj.AdjustmentType, adj.AdjustmentValue)
                : standardFee;

            var alreadyPaid = paymentByClass.TryGetValue(sc.ClassId, out var existingPayment)
                ? existingPayment.AmountPaid
                : 0m;

            var unpaid = due - alreadyPaid;
            if (unpaid <= 0)
            {
                continue;
            }

            var applied = Math.Min(remaining, unpaid);
            remaining -= applied;
            UpsertBundledClassPayment(tx, sc.ClassId, applied, $"GD gộp: {tx.Id}", paymentByClass);
        }

        if (remaining > 0)
        {
            var firstClassId = studentClasses[0].ClassId;
            UpsertBundledClassPayment(tx, firstClassId, remaining, $"Thừa +{remaining}k GD: {tx.Id}", paymentByClass);
        }
    }

    private void UpsertBundledClassPayment(
        PayOSTransaction tx,
        int classId,
        decimal appliedAmount,
        string tag,
        Dictionary<int, TuitionPayment> paymentByClass)
    {
        if (paymentByClass.TryGetValue(classId, out var existing))
        {
            existing.AmountPaid += appliedAmount;
            existing.Notes = AppendPayOsNote(existing.Notes, $"+{appliedAmount}k ({tag})");
            existing.PaidAt = DateTime.UtcNow;
            return;
        }

        var created = new TuitionPayment
        {
            CenterId = tx.CenterId,
            StudentId = tx.StudentId,
            ClassId = classId,
            TuitionPeriodId = tx.TuitionPeriodId,
            AmountPaid = appliedAmount,
            Notes = $"Thanh toán PayOS ({tag})",
            PaidAt = DateTime.UtcNow
        };

        Context.TuitionPayments.Add(created);
        paymentByClass[classId] = created;
    }

    private bool IsAuthorizedForStudentPayment(User user, int studentId)
    {
        if (user.Role == UserRoles.Manager)
        {
            return true;
        }

        if (user.Role is UserRoles.Student or UserRoles.Parent)
        {
            return CanStudentOrParentAccessStudent(user, studentId);
        }

        return false;
    }

    private string ResolveTrustedOrigin()
    {
        var allowedOrigins = _configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
            ?? ["http://localhost:4200", "http://localhost:4300"];

        if (Request.Headers.TryGetValue("Origin", out var originHeader))
        {
            var candidate = originHeader.ToString().TrimEnd('/');
            if (allowedOrigins.Any(o => string.Equals(o.TrimEnd('/'), candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }

        return allowedOrigins[0].TrimEnd('/');
    }

    private static string AppendPayOsNote(string? existingNotes, string suffix) =>
        string.IsNullOrWhiteSpace(existingNotes)
            ? $"Thanh toán PayOS: {suffix}"
            : $"{existingNotes}, {suffix}";
}
