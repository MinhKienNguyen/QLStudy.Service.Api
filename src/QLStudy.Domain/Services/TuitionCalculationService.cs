using QLStudy.Domain.Constants;

namespace QLStudy.Domain.Services;

public static class TuitionCalculationService
{
    public static decimal CalculateAdjustedTuition(
        decimal standardFee,
        string? adjustmentType,
        decimal adjustmentValue)
    {
        var amountDue = adjustmentType switch
        {
            AdjustmentTypes.DiscountPercent =>
                standardFee * (100 - Math.Min(100, Math.Max(0, adjustmentValue))) / 100,
            AdjustmentTypes.DiscountAmount =>
                standardFee - Math.Max(0, adjustmentValue),
            AdjustmentTypes.FixedAmount =>
                Math.Max(0, adjustmentValue),
            AdjustmentTypes.Free => 0,
            _ => standardFee
        };

        return Math.Round(Math.Max(0, amountDue), 0);
    }

    public static long NormalizeVndAmount(decimal storedAmount)
    {
        if (storedAmount <= 0)
        {
            return 0;
        }

        // Tuition fees in QLStudy are stored in thousands (e.g., 500 = 500,000 VND).
        // If an amount was already entered as full VND (>= 10,000), preserve it safely.
        var vnd = storedAmount < 10000 ? storedAmount * 1000m : storedAmount;
        return (long)Math.Round(vnd, 0);
    }
}
