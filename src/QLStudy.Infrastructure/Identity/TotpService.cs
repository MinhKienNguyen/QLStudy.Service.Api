using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using QRCoder;

namespace QLStudy.Infrastructure.Identity;

public interface ITotpService
{
    string GenerateSecretBase32();

    string ProtectSecret(string plainBase32Secret);

    string? UnprotectSecret(string? protectedSecret);

    string BuildOtpAuthUri(string issuer, string accountLabel, string secretBase32);

    string GenerateSvgQrDataUri(string otpAuthUri);

    bool VerifyTotpCode(string secretBase32, string? code);

    (IReadOnlyList<string> PlainCodes, string HashedStorage) GenerateRecoveryCodes(int count = 8);

    bool TryConsumeRecoveryCode(string? hashedStorage, string? inputCode, out string updatedStorage);

    int CountRemainingRecoveryCodes(string? hashedStorage);
}

public sealed class TotpService : ITotpService
{
    private const string ProtectorPurpose = "QLStudy.Identity.TotpSecret.v1";
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const string RecoveryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int SecretByteLength = 20;
    private const int TimeStepSeconds = 30;
    private const int CodeDigits = 6;

    private readonly IDataProtector _protector;

    public TotpService(IDataProtectionProvider dataProtectionProvider)
    {
        _protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
    }

    public string GenerateSecretBase32()
    {
        Span<byte> buffer = stackalloc byte[SecretByteLength];
        RandomNumberGenerator.Fill(buffer);
        return EncodeBase32(buffer);
    }

    public string ProtectSecret(string plainBase32Secret) =>
        _protector.Protect(plainBase32Secret.Trim().ToUpperInvariant());

    public string? UnprotectSecret(string? protectedSecret)
    {
        if (string.IsNullOrWhiteSpace(protectedSecret))
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(protectedSecret);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public string BuildOtpAuthUri(string issuer, string accountLabel, string secretBase32)
    {
        var safeIssuer = Uri.EscapeDataString(issuer.Trim());
        var safeAccount = Uri.EscapeDataString(accountLabel.Trim());
        var cleanSecret = secretBase32.Trim().ToUpperInvariant();
        return $"otpauth://totp/{safeIssuer}:{safeAccount}?secret={cleanSecret}&issuer={safeIssuer}&digits=6&period=30";
    }

    public string GenerateSvgQrDataUri(string otpAuthUri)
    {
        using var qrGenerator = new QRCodeGenerator();
        using var qrData = qrGenerator.CreateQrCode(otpAuthUri, QRCodeGenerator.ECCLevel.M);
        var svgQr = new SvgQRCode(qrData);
        var svgMarkup = svgQr.GetGraphic(4);
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(svgMarkup));
        return $"data:image/svg+xml;base64,{base64}";
    }

    public bool VerifyTotpCode(string secretBase32, string? code)
    {
        var cleanCode = NormalizeNumericCode(code);
        if (cleanCode.Length != CodeDigits)
        {
            return false;
        }

        var keyBytes = DecodeBase32(secretBase32);
        if (keyBytes.Length == 0)
        {
            return false;
        }

        var currentStep = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / TimeStepSeconds;
        var inputBytes = Encoding.ASCII.GetBytes(cleanCode);

        for (long offset = -1; offset <= 1; offset++)
        {
            var candidate = ComputeTotpForStep(keyBytes, currentStep + offset);
            var candidateBytes = Encoding.ASCII.GetBytes(candidate);
            if (CryptographicOperations.FixedTimeEquals(inputBytes, candidateBytes))
            {
                return true;
            }
        }

        return false;
    }

    public (IReadOnlyList<string> PlainCodes, string HashedStorage) GenerateRecoveryCodes(int count = 8)
    {
        var plainList = new List<string>(count);
        var hashList = new List<string>(count);

        for (var i = 0; i < count; i++)
        {
            var raw = GenerateSingleRecoveryCode();
            plainList.Add(raw);
            hashList.Add(HashRecoveryCode(raw));
        }

        return (plainList, string.Join(';', hashList));
    }

    public bool TryConsumeRecoveryCode(string? hashedStorage, string? inputCode, out string updatedStorage)
    {
        updatedStorage = hashedStorage ?? string.Empty;
        if (string.IsNullOrWhiteSpace(hashedStorage) || string.IsNullOrWhiteSpace(inputCode))
        {
            return false;
        }

        var normalizedInput = NormalizeRecoveryInput(inputCode);
        if (normalizedInput.Length < 6)
        {
            return false;
        }

        var targetHash = HashRecoveryCode(normalizedInput);
        var targetBytes = Encoding.ASCII.GetBytes(targetHash);
        var storedHashes = hashedStorage.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();

        for (var i = 0; i < storedHashes.Count; i++)
        {
            var entryBytes = Encoding.ASCII.GetBytes(storedHashes[i]);
            if (entryBytes.Length == targetBytes.Length
                && CryptographicOperations.FixedTimeEquals(entryBytes, targetBytes))
            {
                storedHashes.RemoveAt(i);
                updatedStorage = string.Join(';', storedHashes);
                return true;
            }
        }

        return false;
    }

    public int CountRemainingRecoveryCodes(string? hashedStorage) =>
        string.IsNullOrWhiteSpace(hashedStorage)
            ? 0
            : hashedStorage.Split(';', StringSplitOptions.RemoveEmptyEntries).Length;

    private static string ComputeTotpForStep(byte[] keyBytes, long counter)
    {
        Span<byte> counterBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counterBytes, counter);

        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(keyBytes, counterBytes, hash);

        var offset = hash[^1] & 0x0F;
        var binaryCode = ((hash[offset] & 0x7F) << 24)
            | ((hash[offset + 1] & 0xFF) << 16)
            | ((hash[offset + 2] & 0xFF) << 8)
            | (hash[offset + 3] & 0xFF);

        var otp = binaryCode % 1_000_000;
        return otp.ToString("D6");
    }

    private static string NormalizeNumericCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(6);
        foreach (var ch in code)
        {
            if (char.IsDigit(ch))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static string GenerateSingleRecoveryCode()
    {
        Span<byte> random = stackalloc byte[8];
        RandomNumberGenerator.Fill(random);
        var chars = new char[9];

        for (var i = 0; i < 4; i++)
        {
            chars[i] = RecoveryAlphabet[random[i] % RecoveryAlphabet.Length];
        }

        chars[4] = '-';

        for (var i = 0; i < 4; i++)
        {
            chars[i + 5] = RecoveryAlphabet[random[i + 4] % RecoveryAlphabet.Length];
        }

        return new string(chars);
    }

    private static string NormalizeRecoveryInput(string raw)
    {
        var cleaned = new StringBuilder(10);
        foreach (var ch in raw.Trim().ToUpperInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                cleaned.Append(ch);
            }
        }

        var str = cleaned.ToString();
        return str.Length == 8 ? $"{str[..4]}-{str[4..]}" : str;
    }

    private static string HashRecoveryCode(string normalizedCode)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes("QLStudy.Recovery:" + normalizedCode));
        return Convert.ToHexString(bytes);
    }

    private static string EncodeBase32(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                sb.Append(Base32Alphabet[(buffer >> (bitsLeft - 5)) & 31]);
                bitsLeft -= 5;
            }
        }

        if (bitsLeft > 0)
        {
            sb.Append(Base32Alphabet[(buffer << (5 - bitsLeft)) & 31]);
        }

        return sb.ToString();
    }

    private static byte[] DecodeBase32(string base32)
    {
        if (string.IsNullOrWhiteSpace(base32))
        {
            return [];
        }

        var clean = base32.Trim().TrimEnd('=').ToUpperInvariant();
        var output = new List<byte>(clean.Length * 5 / 8);
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var ch in clean)
        {
            if (ch is ' ' or '-')
            {
                continue;
            }

            var val = Base32Alphabet.IndexOf(ch);
            if (val < 0)
            {
                return [];
            }

            buffer = (buffer << 5) | val;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                output.Add((byte)((buffer >> (bitsLeft - 8)) & 0xFF));
                bitsLeft -= 8;
            }
        }

        return output.ToArray();
    }
}
