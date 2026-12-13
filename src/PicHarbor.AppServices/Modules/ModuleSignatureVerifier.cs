using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PicHarbor.AppServices.Modules;

/// <summary>
/// Represents a trusted NIST P-256 public signing key matching <c>harbor_remote.py</c> key coordinates.
/// </summary>
public sealed record ModuleTrustedPublicKey(
    string KeyId,
    string XBase64Url,
    string YBase64Url,
    string TrustTier = ModuleTrustTiers.Official)
{
    /// <summary>Creates an <see cref="ECDsa"/> NIST P-256 verifier instance from this public key.</summary>
    public ECDsa CreateVerifier()
    {
        byte[] x = DecodeBase64Url(XBase64Url);
        byte[] y = DecodeBase64Url(YBase64Url);
        if (x.Length != 32 || y.Length != 32)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.SignatureKey,
                $"Trusted public key '{KeyId}' has invalid P-256 coordinate length.");
        }

        return ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = x, Y = y }
        });
    }

    /// <summary>Encodes an <see cref="ECDsa"/> P-256 public key into a <see cref="ModuleTrustedPublicKey"/>.</summary>
    public static ModuleTrustedPublicKey FromECDsa(string keyId, ECDsa ecdsa, string trustTier = ModuleTrustTiers.Official)
    {
        ECParameters parameters = ecdsa.ExportParameters(includePrivateParameters: false);
        if (parameters.Q.X is not { Length: 32 } || parameters.Q.Y is not { Length: 32 })
        {
            throw new ArgumentException("Only NIST P-256 ECDSA keys are supported.", nameof(ecdsa));
        }

        return new ModuleTrustedPublicKey(
            keyId,
            EncodeBase64Url(parameters.Q.X),
            EncodeBase64Url(parameters.Q.Y),
            trustTier);
    }

    internal static byte[] DecodeBase64Url(string value)
    {
        string normalized = value.Replace('-', '+').Replace('_', '/');
        int mod = normalized.Length % 4;
        if (mod == 2) normalized += "==";
        else if (mod == 3) normalized += "=";
        else if (mod != 0) throw new FormatException("Invalid base64url length.");
        return Convert.FromBase64String(normalized);
    }

    internal static string EncodeBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// Registry of trusted public keys used by <see cref="ModuleSignatureVerifier"/>.
/// Defaults to PicHarbor's official <c>harbor_remote.py</c> ECDSA P-256 key (<c>picharbor-2026</c>).
/// </summary>
public sealed class ModuleTrustKeyRing
{
    /// <summary>Official key selector shared with <c>src/PicHarbor.Core/Remote/harbor_remote.py</c>.</summary>
    public const string OfficialSigningKeyId = "picharbor-2026";

    /// <summary>Official NIST P-256 public key X coordinate (base64url) from <c>harbor_remote.py</c>.</summary>
    public const string OfficialPublicKeyX = "iuedfHRaV44kApnWvkzd4I8845b5jR3fF-J4ZhT-4d8";

    /// <summary>Official NIST P-256 public key Y coordinate (base64url) from <c>harbor_remote.py</c>.</summary>
    public const string OfficialPublicKeyY = "VnI6wfaBJwEcODfDuEm8Hw1ck7ucrVV6xfMRma3YH2U";

    private readonly Dictionary<string, ModuleTrustedPublicKey> keys;

    /// <summary>Default production key ring trusting only PicHarbor's official signing key.</summary>
    public static ModuleTrustKeyRing OfficialDefault { get; } = new(
    [
        new ModuleTrustedPublicKey(
            OfficialSigningKeyId,
            OfficialPublicKeyX,
            OfficialPublicKeyY,
            ModuleTrustTiers.Official)
    ]);

    /// <summary>Creates a key ring from the supplied public keys.</summary>
    public ModuleTrustKeyRing(IEnumerable<ModuleTrustedPublicKey> trustedKeys)
    {
        ArgumentNullException.ThrowIfNull(trustedKeys);
        keys = new Dictionary<string, ModuleTrustedPublicKey>(StringComparer.Ordinal);
        foreach (ModuleTrustedPublicKey key in trustedKeys)
        {
            if (!string.IsNullOrWhiteSpace(key.KeyId))
            {
                keys[key.KeyId] = key;
            }
        }
    }

    /// <summary>Creates a key ring containing <see cref="OfficialDefault"/> plus additional keys (e.g. dev/test).</summary>
    public static ModuleTrustKeyRing WithAdditionalKeys(IEnumerable<ModuleTrustedPublicKey> extraKeys)
    {
        var list = new List<ModuleTrustedPublicKey>(OfficialDefault.keys.Values);
        list.AddRange(extraKeys);
        return new ModuleTrustKeyRing(list);
    }

    /// <summary>Loads additional trusted public keys from a JSON array file for local dev/test harnesses.</summary>
    public static ModuleTrustKeyRing LoadWithAdditionalKeysFile(string jsonFilePath)
    {
        if (string.IsNullOrWhiteSpace(jsonFilePath) || !File.Exists(jsonFilePath))
        {
            return OfficialDefault;
        }

        string text = File.ReadAllText(jsonFilePath);
        List<ModuleTrustedPublicKey>? extra = JsonSerializer.Deserialize<List<ModuleTrustedPublicKey>>(
            text,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        return extra is { Count: > 0 } ? WithAdditionalKeys(extra) : OfficialDefault;
    }

    /// <summary>Attempts to find a trusted public key by <paramref name="keyId"/>.</summary>
    public bool TryGetKey(string? keyId, out ModuleTrustedPublicKey? key)
    {
        if (string.IsNullOrWhiteSpace(keyId))
        {
            key = null;
            return false;
        }

        return keys.TryGetValue(keyId, out key);
    }
}

/// <summary>
/// Signed envelope stored in <c>signature.json</c>, mirroring <c>harbor_remote.py</c>'s envelope format.
/// </summary>
public sealed class ModuleSignatureEnvelope
{
    /// <summary>Trusted key identifier (e.g. <c>picharbor-2026</c>).</summary>
    [JsonPropertyName("key_id")]
    public string KeyId { get; init; } = "";

    /// <summary>Base64-encoded exact UTF-8 JSON bytes of <see cref="ModuleSignaturePayload"/>.</summary>
    [JsonPropertyName("payload")]
    public string Payload { get; init; } = "";

    /// <summary>Base64-encoded strict ASN.1 DER ECDSA/SHA-256 signature over the raw payload bytes.</summary>
    [JsonPropertyName("signature")]
    public string Signature { get; init; } = "";
}

/// <summary>
/// Decoded signed payload inside <see cref="ModuleSignatureEnvelope.Payload"/>.
/// </summary>
public sealed class ModuleSignaturePayload
{
    /// <summary>Envelope payload schema version (must be 1).</summary>
    [JsonPropertyName("schema")]
    public int Schema { get; init; }

    /// <summary>Application identifier (must be <c>picharbor</c>).</summary>
    [JsonPropertyName("app")]
    public string App { get; init; } = "";

    /// <summary>Artifact kind (must be <c>module</c>).</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "";

    /// <summary>Module identifier matching <c>module.json</c>.</summary>
    [JsonPropertyName("module_id")]
    public string ModuleId { get; init; } = "";

    /// <summary>Module version matching <c>module.json</c>.</summary>
    [JsonPropertyName("version")]
    public string Version { get; init; } = "";

    /// <summary>Verified trust tier (<c>official</c> in v1).</summary>
    [JsonPropertyName("trust_tier")]
    public string TrustTier { get; init; } = "";

    /// <summary>Complete map of relative POSIX file paths (excluding <c>signature.json</c>) to lowercase SHA-256 hex digests.</summary>
    [JsonPropertyName("files")]
    public Dictionary<string, string> Files { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Result returned when package signature and integrity verification succeeds.
/// </summary>
public sealed record ModuleSignatureVerificationResult(
    string KeyId,
    string TrustTier,
    int VerifiedFileCount);

/// <summary>
/// Verifies official ECDSA/SHA-256 countersignatures and complete package file integrity
/// using the same NIST P-256 strict-DER scheme as <c>harbor_remote.py</c>.
/// </summary>
public sealed class ModuleSignatureVerifier
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Disallow
    };

    private readonly ModuleTrustKeyRing keyRing;

    /// <summary>Creates a verifier backed by the specified key ring (defaults to <see cref="ModuleTrustKeyRing.OfficialDefault"/>).</summary>
    public ModuleSignatureVerifier(ModuleTrustKeyRing? keyRing = null)
    {
        this.keyRing = keyRing ?? ModuleTrustKeyRing.OfficialDefault;
    }

    /// <summary>
    /// Verifies <c>signature.json</c> and every file in <paramref name="packageDirectory"/> against <paramref name="manifest"/>.
    /// Throws <see cref="ModuleFrameworkException"/> with a specific error code on any failure.
    /// </summary>
    public ModuleSignatureVerificationResult VerifyPackageDirectory(string packageDirectory, ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        if (!string.Equals(manifest.TrustTier, ModuleTrustTiers.Official, StringComparison.Ordinal))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ThirdPartyNotSupported,
                $"Module '{manifest.Id}' declares trustTier '{manifest.TrustTier}'. v1 only permits officially countersigned modules.");
        }

        string sigPath = Path.Combine(packageDirectory, ModuleConstants.SignatureFileName);
        if (!File.Exists(sigPath))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.SignatureMissing,
                $"Module '{manifest.Id}' is unsigned (missing {ModuleConstants.SignatureFileName}). Only officially signed modules can be installed.");
        }

        ModuleSignatureEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<ModuleSignatureEnvelope>(File.ReadAllText(sigPath), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.SignatureFormat,
                $"Invalid {ModuleConstants.SignatureFileName}: {ex.Message}",
                ex);
        }

        if (envelope is null || string.IsNullOrWhiteSpace(envelope.Payload) || string.IsNullOrWhiteSpace(envelope.Signature))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.SignatureFormat,
                $"{ModuleConstants.SignatureFileName} must contain key_id, payload, and signature.");
        }

        if (!keyRing.TryGetKey(envelope.KeyId, out ModuleTrustedPublicKey? trustedKey) || trustedKey is null)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.SignatureKey,
                $"Module signature key_id '{envelope.KeyId}' is not a trusted official PicHarbor key.");
        }

        if (!string.Equals(trustedKey.TrustTier, ModuleTrustTiers.Official, StringComparison.Ordinal))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ThirdPartyNotSupported,
                $"Signature key '{trustedKey.KeyId}' is not authorized for official modules.");
        }

        byte[] rawPayload;
        byte[] rawSig;
        try
        {
            rawPayload = Convert.FromBase64String(envelope.Payload);
            rawSig = Convert.FromBase64String(envelope.Signature);
        }
        catch (FormatException ex)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.SignatureFormat,
                $"Invalid base64 encoding in {ModuleConstants.SignatureFileName}.",
                ex);
        }

        if (rawPayload.Length == 0 || rawPayload.Length > ModuleConstants.MaxSignaturePayloadBytes || !IsStrictDerEcdsaSignature(rawSig))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.SignatureFormat,
                "Signature does not conform to strict DER ECDSA/SHA-256 format.");
        }

        using (ECDsa verifier = trustedKey.CreateVerifier())
        {
            bool valid = verifier.VerifyData(
                rawPayload,
                rawSig,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);

            if (!valid)
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.SignatureInvalid,
                    $"ECDSA signature verification failed for module '{manifest.Id}'.");
            }
        }

        ModuleSignaturePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ModuleSignaturePayload>(rawPayload, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.SignatureFormat,
                $"Signed payload is not valid JSON: {ex.Message}",
                ex);
        }

        if (payload is null
            || payload.Schema != 1
            || !string.Equals(payload.App, "picharbor", StringComparison.Ordinal)
            || !string.Equals(payload.Kind, "module", StringComparison.Ordinal)
            || !string.Equals(payload.ModuleId, manifest.Id, StringComparison.Ordinal)
            || !string.Equals(payload.Version, manifest.Version, StringComparison.Ordinal)
            || !string.Equals(payload.TrustTier, ModuleTrustTiers.Official, StringComparison.Ordinal))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.SignaturePayloadMismatch,
                $"Signed payload metadata does not match manifest for module '{manifest.Id}' v{manifest.Version}.");
        }

        Dictionary<string, string> actualHashes = ComputePackageFileHashes(packageDirectory);
        if (payload.Files.Count == 0 || !payload.Files.ContainsKey(ModuleConstants.ManifestFileName))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.PackageIntegrityFailed,
                "Signed file inventory must cover module.json and all package files.");
        }

        if (actualHashes.Count != payload.Files.Count)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.PackageIntegrityFailed,
                $"Package file count ({actualHashes.Count}) does not match signed inventory ({payload.Files.Count}).");
        }

        foreach ((string relPath, string expectedSha256) in payload.Files)
        {
            if (!actualHashes.TryGetValue(relPath, out string? actualSha256)
                || !string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.PackageIntegrityFailed,
                    $"File integrity mismatch for '{relPath}' in module '{manifest.Id}'.");
            }
        }

        return new ModuleSignatureVerificationResult(trustedKey.KeyId, trustedKey.TrustTier, actualHashes.Count);
    }

    /// <summary>
    /// Computes SHA-256 hex digests for all files inside <paramref name="packageDirectory"/>
    /// excluding <c>signature.json</c>. Paths are normalized to forward-slash relative paths.
    /// </summary>
    public static Dictionary<string, string> ComputePackageFileHashes(string packageDirectory)
    {
        string root = Path.GetFullPath(packageDirectory);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string fullPath in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, fullPath).Replace('\\', '/');
            if (string.Equals(rel, ModuleConstants.SignatureFileName, StringComparison.Ordinal))
            {
                continue;
            }

            byte[] bytes = File.ReadAllBytes(fullPath);
            result[rel] = Convert.ToHexStringLower(SHA256.HashData(bytes));
        }

        return result;
    }

    /// <summary>
    /// Signs a module package directory and writes <c>signature.json</c> using strict DER ECDSA/SHA-256.
    /// Intended for automated tests and local developer signing workflows.
    /// </summary>
    public static ModuleSignatureEnvelope SignPackageDirectory(
        string packageDirectory,
        ECDsa privateKey,
        string keyId,
        string trustTier = ModuleTrustTiers.Official)
    {
        ModuleManifest manifest = ModuleManifestParser.LoadFromDirectory(packageDirectory);
        Dictionary<string, string> files = ComputePackageFileHashes(packageDirectory);
        var sortedFiles = new SortedDictionary<string, string>(files, StringComparer.Ordinal);

        var payload = new ModuleSignaturePayload
        {
            Schema = 1,
            App = "picharbor",
            Kind = "module",
            ModuleId = manifest.Id,
            Version = manifest.Version,
            TrustTier = trustTier,
            Files = new Dictionary<string, string>(sortedFiles, StringComparer.Ordinal)
        };

        byte[] payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        byte[] derSig = privateKey.SignData(payloadBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        var envelope = new ModuleSignatureEnvelope
        {
            KeyId = keyId,
            Payload = Convert.ToBase64String(payloadBytes),
            Signature = Convert.ToBase64String(derSig)
        };

        string sigPath = Path.Combine(packageDirectory, ModuleConstants.SignatureFileName);
        File.WriteAllText(
            sigPath,
            JsonSerializer.Serialize(envelope, new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));

        return envelope;
    }

    /// <summary>
    /// Validates strict ASN.1 DER sequence encoding of two canonical positive integers (r, s),
    /// matching the verification rules in <c>harbor_remote.py</c>.
    /// </summary>
    public static bool IsStrictDerEcdsaSignature(ReadOnlySpan<byte> sig)
    {
        if (sig.Length < 8 || sig[0] != 0x30 || sig[1] != sig.Length - 2)
        {
            return false;
        }

        if (!TryReadDerInteger(sig, 2, out int next))
        {
            return false;
        }

        if (!TryReadDerInteger(sig, next, out int end))
        {
            return false;
        }

        return end == sig.Length;
    }

    private static bool TryReadDerInteger(ReadOnlySpan<byte> sig, int offset, out int nextOffset)
    {
        nextOffset = 0;
        if (offset + 2 > sig.Length || sig[offset] != 0x02)
        {
            return false;
        }

        int size = sig[offset + 1];
        int end = offset + 2 + size;
        if (size <= 0 || size > 33 || end > sig.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> value = sig.Slice(offset + 2, size);
        // Must be positive (MSB 0) and minimal (no redundant leading 0x00 unless next byte has MSB 1).
        if ((value[0] & 0x80) != 0)
        {
            return false;
        }

        if (size > 1 && value[0] == 0x00 && (value[1] & 0x80) == 0)
        {
            return false;
        }

        // Must be non-zero.
        bool anyNonZero = false;
        foreach (byte b in value)
        {
            if (b != 0)
            {
                anyNonZero = true;
                break;
            }
        }

        if (!anyNonZero)
        {
            return false;
        }

        nextOffset = end;
        return true;
    }
}
