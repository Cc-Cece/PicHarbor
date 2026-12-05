#pragma warning disable CS1591
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PicHarbor.Core.Device;

/// <summary>
/// Deterministic 6-character device code identity specification (v1).
/// Alphabet excludes visually ambiguous characters 0, O, 1, I (32 characters, 5 bits/char, 30-bit space).
/// Designed to be identically implemented in C#, Kotlin (Android), and Swift (iOS).
/// </summary>
public static class DeviceCodeIdentity
{
    public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int CodeLength = 6;
    public const string IdentityFileName = ".picharbor-serial";
    public const string TemporaryPrefix = "temp:";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Normalizes a user-entered phone number: strips all non-digit characters, removes leading international
    /// prefix <c>00</c> and common country codes (86, 852, 853, 886) when present so equivalent writings produce the same code.
    /// </summary>
    public static string NormalizePhoneNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (c is >= '0' and <= '9')
            {
                sb.Append(c);
            }
        }

        string digits = sb.ToString();
        if (digits.StartsWith("00", StringComparison.Ordinal) && digits.Length > 8)
        {
            digits = digits[2..];
        }

        if (digits.Length == 13 && digits.StartsWith("86", StringComparison.Ordinal))
        {
            digits = digits[2..];
        }
        else if (digits.Length == 11 && (digits.StartsWith("852", StringComparison.Ordinal) || digits.StartsWith("853", StringComparison.Ordinal)))
        {
            digits = digits[3..];
        }
        else if (digits.Length == 12 && digits.StartsWith("886", StringComparison.Ordinal))
        {
            digits = digits[3..];
        }

        return digits;
    }

    public static string GetPhoneLastFour(string? raw)
    {
        string digits = NormalizePhoneNumber(raw);
        return digits.Length <= 4 ? digits : digits[^4..];
    }

    public static string NormalizeModelCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "UNKNOWN";
        }

        var sb = new StringBuilder(raw.Length);
        bool prevDash = false;
        foreach (char c in raw.Trim())
        {
            char upper = char.ToUpperInvariant(c);
            if ((upper >= 'A' && upper <= 'Z') || (upper >= '0' && upper <= '9') || upper == '.' || upper == '_')
            {
                sb.Append(upper);
                prevDash = false;
            }
            else if (upper == '-' || char.IsWhiteSpace(upper))
            {
                if (sb.Length > 0 && !prevDash)
                {
                    sb.Append('-');
                    prevDash = true;
                }
            }
        }

        string result = sb.ToString().Trim('-');
        return result.Length == 0 ? "UNKNOWN" : result;
    }

    public static string NormalizeAppleSerial(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            char upper = char.ToUpperInvariant(c);
            if ((upper >= 'A' && upper <= 'Z') || (upper >= '0' && upper <= '9'))
            {
                sb.Append(upper);
            }
        }

        return sb.ToString();
    }

    public static DeviceCodeDerivation DeriveAndroidCode(string model, string phoneNumber)
    {
        string normModel = NormalizeModelCode(model);
        string normPhone = NormalizePhoneNumber(phoneNumber);
        if (normPhone.Length < 6)
        {
            throw new ArgumentException("Phone number must contain at least 6 digits.", nameof(phoneNumber));
        }

        string canonical = $"picharbor:device-code:v1:android|{normModel}|{normPhone}";
        return DeriveFromCanonical(canonical, normModel);
    }

    public static DeviceCodeDerivation DeriveIPhoneCode(string appleSerial)
    {
        string normSerial = NormalizeAppleSerial(appleSerial);
        if (normSerial.Length < 6)
        {
            throw new ArgumentException("Apple serial number must contain at least 6 alphanumeric characters.", nameof(appleSerial));
        }

        string canonical = $"picharbor:device-code:v1:iphone|{normSerial}";
        return DeriveFromCanonical(canonical, normSerial);
    }

    public static bool IsValidDeviceCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        string trimmed = code.Trim().ToUpperInvariant();
        if (trimmed.Length != CodeLength)
        {
            return false;
        }

        foreach (char c in trimmed)
        {
            if (Alphabet.IndexOf(c) < 0)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsLegacyPhCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string trimmed = value.Trim();
        return trimmed.StartsWith("PH-", StringComparison.OrdinalIgnoreCase) && trimmed.Length >= 8;
    }

    public static string BuildTemporaryBucketId(string platform, string model)
    {
        string normPlatform = string.IsNullOrWhiteSpace(platform) ? "android" : platform.Trim().ToLowerInvariant();
        string normModel = NormalizeModelCode(model);
        return $"{TemporaryPrefix}{normPlatform}:{normModel}";
    }

    public static bool IsTemporaryDeviceId(string? udid) =>
        !string.IsNullOrWhiteSpace(udid) && udid.StartsWith(TemporaryPrefix, StringComparison.OrdinalIgnoreCase);

    public static string SerializeIdentityFile(DeviceIdentityFilePayload payload) =>
        JsonSerializer.Serialize(payload, JsonOptions);

    public static ParsedIdentityFile ParseIdentityFile(string? rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return new ParsedIdentityFile(IdentityFileKind.Missing, null, null, null, null);
        }

        string trimmed = rawContent.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                DeviceIdentityFilePayload? payload = JsonSerializer.Deserialize<DeviceIdentityFilePayload>(trimmed, JsonOptions);
                if (payload is not null && IsValidDeviceCode(payload.DeviceCode))
                {
                    return new ParsedIdentityFile(
                        IdentityFileKind.DeviceCodeV2,
                        payload.DeviceCode!.Trim().ToUpperInvariant(),
                        null,
                        payload.Model,
                        payload.Platform);
                }
            }
            catch
            {
                // Fall through to plain-text parsing.
            }
        }

        string firstLine = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        if (IsValidDeviceCode(firstLine))
        {
            return new ParsedIdentityFile(IdentityFileKind.DeviceCodeV2, firstLine.ToUpperInvariant(), null, null, null);
        }

        if (IsLegacyPhCode(firstLine))
        {
            return new ParsedIdentityFile(IdentityFileKind.LegacyPhCode, null, firstLine, null, null);
        }

        return new ParsedIdentityFile(IdentityFileKind.Invalid, null, null, null, null);
    }

    private static DeviceCodeDerivation DeriveFromCanonical(string canonical, string normalizedSubject)
    {
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        uint top32 = ((uint)digest[0] << 24) | ((uint)digest[1] << 16) | ((uint)digest[2] << 8) | digest[3];
        uint bits30 = top32 >> 2;

        Span<char> chars = stackalloc char[CodeLength];
        for (int i = 0; i < CodeLength; i++)
        {
            int shift = (CodeLength - 1 - i) * 5;
            int idx = (int)((bits30 >> shift) & 0x1Fu);
            chars[i] = Alphabet[idx];
        }

        byte[] inputDigest = SHA256.HashData(Encoding.UTF8.GetBytes("picharbor:input-hash:v1|" + canonical));
        string inputHash = Convert.ToHexString(inputDigest)[..16];

        return new DeviceCodeDerivation(new string(chars), normalizedSubject, inputHash);
    }
}

public sealed record DeviceCodeDerivation(string DeviceCode, string NormalizedSubject, string InputHash);

public sealed record DeviceIdentityFilePayload(
    int Version,
    string DeviceCode,
    string Platform,
    string Model,
    DateTimeOffset BoundAt);

public enum IdentityFileKind
{
    Missing,
    DeviceCodeV2,
    LegacyPhCode,
    Invalid
}

public sealed record ParsedIdentityFile(
    IdentityFileKind Kind,
    string? DeviceCode,
    string? LegacyPhCode,
    string? Model,
    string? Platform);
