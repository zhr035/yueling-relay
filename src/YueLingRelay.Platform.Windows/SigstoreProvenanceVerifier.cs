using System.Diagnostics;
using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using static YueLingRelay.Platform.Windows.ReleaseUpdateChecker;

namespace YueLingRelay.Platform.Windows;

// Offline GitHub Actions profile. Only public trust material is injected by platform tests.
internal sealed class SigstoreProvenanceVerifier(byte[] rootDer, byte[] intermediateDer, byte[] logSpki)
{
    private const string Repository = "https://github.com/zhr035/yueling-relay";
    private const string Workflow = ".github/workflows/release.yml";
    private const string Issuer = "https://token.actions.githubusercontent.com";
    private const string PayloadType = "application/vnd.in-toto+json";
    private const DSASignatureFormat Der = DSASignatureFormat.Rfc3279DerSequence;
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    // Sigstore Public Good trusted root, active fulcio.sigstore.dev chain (2022-04-13)
    // and rekor.sigstore.dev P-256 key. The log ID is SHA-256 of the DER SPKI.
    internal static SigstoreProvenanceVerifier PublicGood { get; } = new(
        Convert.FromBase64String("MIIB9zCCAXygAwIBAgIUALZNAPFdxHPwjeDloDwyYChAO/4wCgYIKoZIzj0EAwMwKjEVMBMGA1UEChMMc2lnc3RvcmUuZGV2MREwDwYDVQQDEwhzaWdzdG9yZTAeFw0yMTEwMDcxMzU2NTlaFw0zMTEwMDUxMzU2NThaMCoxFTATBgNVBAoTDHNpZ3N0b3JlLmRldjERMA8GA1UEAxMIc2lnc3RvcmUwdjAQBgcqhkjOPQIBBgUrgQQAIgNiAAT7XeFT4rb3PQGwS4IajtLk3/OlnpgangaBclYpsYBr5i+4ynB07ceb3LP0OIOZdxexX69c5iVuyJRQ+Hz05yi+UF3uBWAlHpiS5sh0+H2GHE7SXrk1EC5m1Tr19L9gg92jYzBhMA4GA1UdDwEB/wQEAwIBBjAPBgNVHRMBAf8EBTADAQH/MB0GA1UdDgQWBBRYwB5fkUWlZql6zJChkyLQKsXF+jAfBgNVHSMEGDAWgBRYwB5fkUWlZql6zJChkyLQKsXF+jAKBggqhkjOPQQDAwNpADBmAjEAj1nHeXZp+13NWBNa+EDsDP8G1WWg1tCMWP/WHPqpaVo0jhsweNFZgSs0eE7wYI4qAjEA2WB9ot98sIkoF3vZYdd3/VtWB5b9TNMea7Ix/stJ5TfcLLeABLE4BNJOsQ4vnBHJ"),
        Convert.FromBase64String("MIICGjCCAaGgAwIBAgIUALnViVfnU0brJasmRkHrn/UnfaQwCgYIKoZIzj0EAwMwKjEVMBMGA1UEChMMc2lnc3RvcmUuZGV2MREwDwYDVQQDEwhzaWdzdG9yZTAeFw0yMjA0MTMyMDA2MTVaFw0zMTEwMDUxMzU2NThaMDcxFTATBgNVBAoTDHNpZ3N0b3JlLmRldjEeMBwGA1UEAxMVc2lnc3RvcmUtaW50ZXJtZWRpYXRlMHYwEAYHKoZIzj0CAQYFK4EEACIDYgAE8RVS/ysH+NOvuDZyPIZtilgUF9NlarYpAd9HP1vBBH1U5CV77LSS7s0ZiH4nE7Hv7ptS6LvvR/STk798LVgMzLlJ4HeIfF3tHSaexLcYpSASr1kS0N/RgBJz/9jWCiXno3sweTAOBgNVHQ8BAf8EBAMCAQYwEwYDVR0lBAwwCgYIKwYBBQUHAwMwEgYDVR0TAQH/BAgwBgEB/wIBADAdBgNVHQ4EFgQU39Ppz1YkEZb5qNjpKFWixi4YZD8wHwYDVR0jBBgwFoAUWMAeX5FFpWapesyQoZMi0CrFxfowCgYIKoZIzj0EAwMDZwAwZAIwPCsQK4DYiZYDPIaDi5HFKnfxXx6ASSVmERfsynYBiX2X6SJRnZU84/9DZdnFvvxmAjBOt6QpBlc4J/0DxvkTCqpclvziL6BCCPnjdlIB3Pu3BxsPmygUY7Ii2zbdCdliiow="),
        Convert.FromBase64String("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE2G2Y+2tabdTV5BcGiBIx0a9fAFwrkBbmLSGtks4L3qX6yYY0zufBnhC8Ur/iy55GhWP/9A/bY2LhC30M9+RYtw=="));

    private readonly byte[] logId = SHA256.HashData(logSpki);

    private static void Require(bool valid)
    {
        if (!valid) throw UnsafeUpdate();
    }

    private static string Field(JsonElement value, string key) => value.GetProperty(key).GetString() ?? throw UnsafeUpdate();
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static long Number(JsonElement entry, string key)
    {
        var value = entry.GetProperty(key);
        return value.ValueKind == JsonValueKind.Number ? value.GetInt64() :
            long.Parse(value.GetString() ?? "", NumberStyles.None, CultureInfo.InvariantCulture);
    }

    // A response can contain unrelated attestations, and a bundle can contain multiple logs.
    // Never combine evidence from different candidates.
    private static bool Invalid(Exception e) => e is JsonException or KeyNotFoundException or InvalidOperationException
        or FormatException or OverflowException or CryptographicException or ArgumentException or AsnContentException
        or Core.ProxyException;

    private static void AnyValid(JsonElement items, Action<JsonElement> verify)
    {
        string? reason = null;
        foreach (var item in items.EnumerateArray())
        {
            try { verify(item); return; }
            catch (Exception e) when (Invalid(e))
            { reason = e.GetType().Name; }
        }
        Trace.TraceWarning("No valid provenance candidate: {0}", reason ?? "empty");
        throw UnsafeUpdate();
    }

    internal void Verify(ReadOnlyMemory<byte> response, string version, string asset, string assetHash, string manifestHash)
    {
        try
        {
            var prefix = $"YueLingRelay-v{version}-win-x64-";
            Require(asset == prefix + "Setup.exe" || asset == prefix + "portable.zip");
            Require(assetHash.Length == 64 && manifestHash.Length == 64 &&
                assetHash.All(char.IsAsciiHexDigit) && manifestHash.All(char.IsAsciiHexDigit));
            using var json = JsonDocument.Parse(response, Strict);
            AnyValid(json.RootElement.GetProperty("attestations"), candidate =>
            {
                var bundle = candidate.GetProperty("bundle");
                Require(Field(bundle, "mediaType") == "application/vnd.dev.sigstore.bundle.v0.3+json");
                var material = bundle.GetProperty("verificationMaterial");
                var raw = material.GetProperty("certificate").GetProperty("rawBytes").GetBytesFromBase64();
                using var leaf = X509CertificateLoader.LoadCertificate(raw);
                Require(leaf.RawDataMemory.Span.SequenceEqual(raw));
                var envelope = bundle.GetProperty("dsseEnvelope");
                Require(Field(envelope, "payloadType") == PayloadType);
                var payload = envelope.GetProperty("payload").GetBytesFromBase64();
                var signature = envelope.GetProperty("signatures").EnumerateArray().Single().GetProperty("sig").GetBytesFromBase64();
                AnyValid(material.GetProperty("tlogEntries"), entry =>
                {
                    var time = VerifyLog(entry, payload, signature, raw);
                    VerifyChain(leaf, time);
                });
                var tag = "refs/tags/v" + version;
                VerifyIdentity(leaf, tag);
                using var key = leaf.GetECDsaPublicKey() ?? throw UnsafeUpdate();
                var algorithm = key.KeySize switch
                {
                    256 => HashAlgorithmName.SHA256,
                    384 => HashAlgorithmName.SHA384,
                    _ => throw UnsafeUpdate()
                };
                var prefixBytes = Encoding.UTF8.GetBytes(FormattableString.Invariant(
                    $"DSSEv1 {Encoding.UTF8.GetByteCount(PayloadType)} {PayloadType} {payload.Length} "));
                byte[] pae = [.. prefixBytes, .. payload];
                Require(key.VerifyData(pae, signature, algorithm, Der));
                VerifyStatement(payload, tag, asset, assetHash, manifestHash);
            });
        }
        catch (Exception e) when (Invalid(e)) { throw UnsafeUpdate(); }
    }

    private DateTime VerifyLog(JsonElement entry, byte[] payload, byte[] signature, byte[] certificate)
    {
        Require(entry.GetProperty("logId").GetProperty("keyId").GetBytesFromBase64().AsSpan().SequenceEqual(logId));
        var kind = entry.GetProperty("kindVersion");
        Require(Field(kind, "kind") == "dsse" && Field(kind, "version") == "0.0.1");
        var index = Number(entry, "logIndex");
        var seconds = Number(entry, "integratedTime");
        Require(index >= 0 && seconds > 0);
        var body = entry.GetProperty("canonicalizedBody").GetBytesFromBase64();
        // Rekor v1 SET uses JCS field order, unescaped base64, numeric time/index and hex logID.
        // Use the global index here, not inclusionProof.logIndex (shard-local). A checkpoint
        // alone does not authenticate integratedTime and cannot replace this signature.
        var signed = FormattableString.Invariant(
            $@"{{""body"":""{Convert.ToBase64String(body)}"",""integratedTime"":{seconds},""logID"":""{Convert.ToHexStringLower(logId)}"",""logIndex"":{index}}}");
        using var log = ECDsa.Create();
        log.ImportSubjectPublicKeyInfo(logSpki, out int consumed);
        var set = entry.GetProperty("inclusionPromise").GetProperty("signedEntryTimestamp").GetBytesFromBase64();
        Require(consumed == logSpki.Length && log.VerifyData(Encoding.UTF8.GetBytes(signed), set, HashAlgorithmName.SHA256, Der));
        VerifyInclusion(log, body, entry.GetProperty("inclusionProof"));

        using var document = JsonDocument.Parse(body, Strict);
        var record = document.RootElement;
        Require(Field(record, "kind") == "dsse" && Field(record, "apiVersion") == "0.0.1");
        var spec = record.GetProperty("spec");
        var signer = spec.GetProperty("signatures").EnumerateArray().Single();
        Require(signer.GetProperty("signature").GetBytesFromBase64().AsSpan().SequenceEqual(signature));
        var pem = Encoding.ASCII.GetString(signer.GetProperty("verifier").GetBytesFromBase64());
        var fields = PemEncoding.Find(pem);
        Require(pem[fields.Label] == "CERTIFICATE" && pem.Trim() == pem[fields.Location] &&
            Convert.FromBase64String(pem[fields.Base64Data]).AsSpan().SequenceEqual(certificate));
        CheckHash(spec.GetProperty("payloadHash"), payload);
        var envelope = $@"{{""payload"":""{Convert.ToBase64String(payload)}"",""payloadType"":""{PayloadType}"",""signatures"":[{{""sig"":""{Convert.ToBase64String(signature)}""}}]}}";
        CheckHash(spec.GetProperty("envelopeHash"), Encoding.UTF8.GetBytes(envelope));
        return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
    }

    private static void CheckHash(JsonElement hash, byte[] data) =>
        Require(Field(hash, "algorithm") == "sha256" && Field(hash, "value") == Hash(data));

    private void VerifyInclusion(ECDsa log, byte[] body, JsonElement proof)
    {
        long index = Number(proof, "logIndex"), size = Number(proof, "treeSize");
        Require(index >= 0 && index < size);
        long last = size - 1;
        // RFC 6962 leaf and node domain separation. Collapse unpaired right-edge levels.
        byte[] hash = SHA256.HashData((byte[])[0, .. body]);
        foreach (var node in proof.GetProperty("hashes").EnumerateArray())
        {
            var sibling = node.GetBytesFromBase64();
            Require(last > 0 && sibling.Length == 32);
            if ((index & 1) != 0 || index == last)
            {
                hash = SHA256.HashData((byte[])[1, .. sibling, .. hash]);
                while (index > 0 && (index & 1) == 0) { index >>= 1; last >>= 1; }
            }
            else hash = SHA256.HashData((byte[])[1, .. hash, .. sibling]);
            index >>= 1;
            last >>= 1;
        }
        Require(last == 0 && Field(proof, "rootHash") == Convert.ToBase64String(hash));
        var lines = Field(proof.GetProperty("checkpoint"), "envelope").Split('\n');
        const string marker = "— rekor.sigstore.dev ";
        const string origin = "rekor.sigstore.dev - ";
        Require(lines.Length == 6 && lines[0].StartsWith(origin, StringComparison.Ordinal) &&
            long.TryParse(lines[0].AsSpan(origin.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long shard) &&
            shard > 0 && lines[0] == origin + shard.ToString(CultureInfo.InvariantCulture) &&
            lines[1] == size.ToString(CultureInfo.InvariantCulture) && lines[2] == Convert.ToBase64String(hash) &&
            lines[3] == "" && lines[4].StartsWith(marker, StringComparison.Ordinal) && lines[5] == "");
        var note = Encoding.UTF8.GetBytes($"{lines[0]}\n{lines[1]}\n{lines[2]}\n");
        var sig = Convert.FromBase64String(lines[4][marker.Length..]);
        Require(sig.Length > 4 && sig.AsSpan(0, 4).SequenceEqual(logId.AsSpan(0, 4)) &&
            log.VerifyData(note, sig.AsSpan(4), HashAlgorithmName.SHA256, Der));
    }

    private void VerifyChain(X509Certificate2 leaf, DateTime time)
    {
        Require(time >= leaf.NotBefore.ToUniversalTime() && time <= leaf.NotAfter.ToUniversalTime());
        using var root = X509CertificateLoader.LoadCertificate(rootDer);
        using var intermediate = X509CertificateLoader.LoadCertificate(intermediateDer);
        using var chain = new X509Chain();
        var policy = chain.ChainPolicy;
        policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        policy.CustomTrustStore.Add(root);
        policy.ExtraStore.Add(intermediate);
        policy.RevocationMode = X509RevocationMode.NoCheck;
        policy.DisableCertificateDownloads = true;
        policy.VerificationTime = time;
        policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.3"));
        Require(chain.Build(leaf) && chain.ChainElements.Count == 3 &&
            chain.ChainElements[1].Certificate.RawDataMemory.Span.SequenceEqual(intermediateDer) &&
            chain.ChainElements[2].Certificate.RawDataMemory.Span.SequenceEqual(rootDer));
    }

    private static void VerifyIdentity(X509Certificate2 leaf, string tag)
    {
        const string oid = "1.3.6.1.4.1.57264.1.";
        string signer = $"{Repository}/{Workflow}@{tag}";
        var san = new AsnReader(leaf.Extensions["2.5.29.17"]?.RawData ?? throw UnsafeUpdate(), AsnEncodingRules.DER);
        var names = san.ReadSequence();
        Require(names.ReadCharacterString(UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 6)) == signer);
        names.ThrowIfNotEmpty();
        san.ThrowIfNotEmpty();

        string Read(string id)
        {
            var reader = new AsnReader(leaf.Extensions[oid + id]?.RawData ?? throw UnsafeUpdate(), AsnEncodingRules.DER);
            var value = reader.ReadCharacterString(UniversalTagNumber.UTF8String);
            reader.ThrowIfNotEmpty();
            return value;
        }
        Require(Read("9") == signer && Read("12") == Repository);
        var legacy = leaf.Extensions[oid + "1"];
        if (legacy != null) Require(Encoding.UTF8.GetString(legacy.RawData) == Issuer);
        if (legacy == null || leaf.Extensions[oid + "8"] != null) Require(Read("8") == Issuer);
    }

    private static void VerifyStatement(byte[] payload, string tag, string asset, string assetHash, string manifestHash)
    {
        using var document = JsonDocument.Parse(payload, Strict);
        var statement = document.RootElement;
        Require(Field(statement, "_type") == "https://in-toto.io/Statement/v1" &&
            Field(statement, "predicateType") == "https://slsa.dev/provenance/v1");
        var workflow = statement.GetProperty("predicate").GetProperty("buildDefinition")
            .GetProperty("externalParameters").GetProperty("workflow");
        Require(Field(workflow, "repository") == Repository && Field(workflow, "path") == Workflow && Field(workflow, "ref") == tag);
        var subjects = statement.GetProperty("subject");
        string Digest(string name) => Field(subjects.EnumerateArray().Single(s => Field(s, "name") == name)
            .GetProperty("digest"), "sha256");
        Require(Digest(asset) == assetHash && Digest("SHA256SUMS.txt") == manifestHash);
    }
}
