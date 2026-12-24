using System.Text;
using QLStudy.Domain.Constants;

namespace QLStudy.Infrastructure.Identity;

public static class PhoneAndClientHelper
{
    public static string NormalizePhone(string? rawPhone)
    {
        if (string.IsNullOrWhiteSpace(rawPhone))
        {
            return string.Empty;
        }

        var trimmed = rawPhone.Trim();
        var sb = new StringBuilder(trimmed.Length);
        var hasLeadingPlus = false;

        foreach (var ch in trimmed)
        {
            if (ch == '+' && sb.Length == 0 && !hasLeadingPlus)
            {
                hasLeadingPlus = true;
                continue;
            }

            if (char.IsDigit(ch))
            {
                sb.Append(ch);
            }
        }

        var digits = sb.ToString();
        if (digits.Length == 0)
        {
            return string.Empty;
        }

        if (digits.StartsWith("84", StringComparison.Ordinal) && digits.Length is >= 10 and <= 11)
        {
            return "0" + digits[2..];
        }

        return hasLeadingPlus ? "+" + digits : digits;
    }

    public static IReadOnlyList<string> BuildPhoneLookupCandidates(string rawIdentifier)
    {
        var normalized = NormalizePhone(rawIdentifier);
        if (normalized.Length < 8)
        {
            return [];
        }

        var candidates = new HashSet<string>(StringComparer.Ordinal)
        {
            normalized,
            rawIdentifier.Trim()
        };

        if (normalized.StartsWith('0') && normalized.Length >= 9)
        {
            var withoutZero = normalized[1..];
            candidates.Add("+84" + withoutZero);
            candidates.Add("84" + withoutZero);
        }

        return candidates.ToList();
    }

    public static bool LooksLikePhoneIdentifier(string rawIdentifier)
    {
        if (string.IsNullOrWhiteSpace(rawIdentifier) || rawIdentifier.Contains('@'))
        {
            return false;
        }

        var digitCount = 0;
        foreach (var ch in rawIdentifier)
        {
            if (char.IsDigit(ch))
            {
                digitCount++;
            }
            else if (ch is not ('+' or ' ' or '-' or '.' or '(' or ')'))
            {
                return false;
            }
        }

        return digitCount is >= 8 and <= 15;
    }

    public static string? ValidatePasswordStrength(string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return "Vui lòng nhập mật khẩu mới.";
        }

        var trimmed = password.Trim();
        if (trimmed.Length < AuthConstants.MinPasswordLength)
        {
            return $"Mật khẩu phải có ít nhất {AuthConstants.MinPasswordLength} ký tự.";
        }

        var hasLetter = false;
        var hasDigit = false;
        foreach (var ch in trimmed)
        {
            if (char.IsLetter(ch))
            {
                hasLetter = true;
            }
            else if (char.IsDigit(ch))
            {
                hasDigit = true;
            }
        }

        if (!hasLetter || !hasDigit)
        {
            return "Mật khẩu phải bao gồm cả chữ cái và chữ số để đảm bảo an toàn.";
        }

        return null;
    }

    public static string MaskIdentifier(string? email, string? phoneNumber)
    {
        if (!string.IsNullOrWhiteSpace(email) && email.Contains('@'))
        {
            var parts = email.Split('@', 2);
            var local = parts[0];
            var visible = local.Length <= 2 ? local : local[..2];
            return $"{visible}***@{parts[1]}";
        }

        if (!string.IsNullOrWhiteSpace(phoneNumber) && phoneNumber.Length >= 6)
        {
            return $"{phoneNumber[..3]}****{phoneNumber[^3..]}";
        }

        return "***";
    }

    public static string ParseDeviceName(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return "Thiết bị không xác định";
        }

        var browser = ResolveBrowserName(userAgent);
        var os = ResolveOperatingSystem(userAgent);
        return $"{browser} trên {os}";
    }

    public static string ExtractClientIp(string? forwardedFor, string? remoteIp)
    {
        if (!string.IsNullOrWhiteSpace(forwardedFor))
        {
            var firstIp = forwardedFor.Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(firstIp))
            {
                return firstIp.Length > 64 ? firstIp[..64] : firstIp;
            }
        }

        if (string.IsNullOrWhiteSpace(remoteIp))
        {
            return "unknown";
        }

        return remoteIp == "::1" ? "127.0.0.1" : (remoteIp.Length > 64 ? remoteIp[..64] : remoteIp);
    }

    private static string ResolveBrowserName(string ua)
    {
        if (ua.Contains("Edg/", StringComparison.OrdinalIgnoreCase))
        {
            return "Edge";
        }

        if (ua.Contains("CocCoc", StringComparison.OrdinalIgnoreCase)
            || ua.Contains("coc_coc_browser", StringComparison.OrdinalIgnoreCase))
        {
            return "Cốc Cốc";
        }

        if (ua.Contains("OPR/", StringComparison.OrdinalIgnoreCase))
        {
            return "Opera";
        }

        if (ua.Contains("Firefox/", StringComparison.OrdinalIgnoreCase))
        {
            return "Firefox";
        }

        if (ua.Contains("Chrome/", StringComparison.OrdinalIgnoreCase)
            || ua.Contains("CriOS/", StringComparison.OrdinalIgnoreCase))
        {
            return "Chrome";
        }

        if (ua.Contains("Safari/", StringComparison.OrdinalIgnoreCase))
        {
            return "Safari";
        }

        return "Trình duyệt";
    }

    private static string ResolveOperatingSystem(string ua)
    {
        if (ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase))
        {
            return "iPhone";
        }

        if (ua.Contains("iPad", StringComparison.OrdinalIgnoreCase))
        {
            return "iPad";
        }

        if (ua.Contains("Android", StringComparison.OrdinalIgnoreCase))
        {
            return "Android";
        }

        if (ua.Contains("Windows", StringComparison.OrdinalIgnoreCase))
        {
            return "Windows";
        }

        if (ua.Contains("Mac OS X", StringComparison.OrdinalIgnoreCase)
            || ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase))
        {
            return "macOS";
        }

        if (ua.Contains("Linux", StringComparison.OrdinalIgnoreCase))
        {
            return "Linux";
        }

        return "Thiết bị khác";
    }
}
