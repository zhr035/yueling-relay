using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

// Fresh keys per handler. The client receives only the CA certificates and log public key.
internal sealed class TestAttestation : IDisposable
{
    private const string Repository = "https://github.com/zhr035/yueling-relay";
    private const string Path = ".github/workflows/release.yml";
    private const string Tag = "refs/tags/v2.3.0";
    private const string Signer = Repository + "/" + Path + "@" + Tag;
    private const string Type = "application/vnd.in-toto+json";
    private readonly ECDsa log = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly DateTimeOffset now = DateTimeOffset.UtcNow.AddHours(-2);
    public X509Certificate2 Root { get; }
    public X509Certificate2 Intermediate { get; }
    public byte[] PublicKey => log.ExportSubjectPublicKeyInfo();

    public TestAttestation()
    {
        Root = Authority("Root");
        Intermediate = Authority("Intermediate", Root);
    }

    public void Dispose()
    {
        log.Dispose();
        Root.Dispose();
        Intermediate.Dispose();
    }

    private X509Certificate2 Authority(string name, X509Certificate2? issuer = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}-{Guid.NewGuid():N}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        if (issuer == null) return request.CreateSelfSigned(now.AddDays(-2), now.AddDays(2));
        using var cert = request.Create(issuer, now.AddDays(-1), now.AddDays(1), RandomNumberGenerator.GetBytes(16));
        return cert.CopyWithPrivateKey(key);
    }

    private X509Certificate2 Leaf(ECDsa key, string fault)
    {
        var request = new CertificateRequest("CN=fixture", key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri(fault == "san" ? Signer + "0" : Signer));
        request.CertificateExtensions.Add(san.Build(true));
        void Extension(int id, string text)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            writer.WriteCharacterString(UniversalTagNumber.UTF8String, text);
            request.CertificateExtensions.Add(new X509Extension($"1.3.6.1.4.1.57264.1.{id}", writer.Encode(), false));
        }
        Extension(8, fault == "issuer" ? Repository : "https://token.actions.githubusercontent.com");
        Extension(9, fault == "signer" ? Signer + "0" : Signer);
        Extension(12, fault == "source" ? Repository + "-fork" : Repository);
        using var foreign = fault == "untrusted" ? Authority("Other") : null;
        return request.Create(foreign ?? Intermediate, now.AddMinutes(-1), now.AddMinutes(9), RandomNumberGenerator.GetBytes(16));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Response(string asset, string digest, string manifest, string fault)
    {
        if (fault == "empty") return """{"attestations":[]}""";
        var workflow = new
        {
            repository = fault == "repository" ? Repository + "-fork" : Repository,
            path = fault == "path" ? "release.yml" : Path,
            @ref = fault == "ref" ? "refs/heads/main" : Tag
        };
        var subject = new List<object>
        {
            new { name = fault == "version" ? asset.Replace("2.3.0", "2.4.0") : asset,
                digest = new { sha256 = fault == "asset" ? new string('0', 64) : digest } }
        };
        if (fault != "missingManifest")
            subject.Add(new { name = "SHA256SUMS.txt", digest = new { sha256 = Hash(Encoding.UTF8.GetBytes(
                fault == "manifest" ? manifest + "\n" : manifest)) } });
        if (fault == "duplicate") subject.Add(subject[0]);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            _type = "https://in-toto.io/Statement/v1", subject,
            predicateType = fault == "predicate" ? "other" : "https://slsa.dev/provenance/v1",
            predicate = new { buildDefinition = new { externalParameters = new { workflow } } }
        });
        bool large = fault == "p384";
        using var key = ECDsa.Create(large ? ECCurve.NamedCurves.nistP384 : ECCurve.NamedCurves.nistP256);
        using var leaf = Leaf(key, fault);
        const DSASignatureFormat der = DSASignatureFormat.Rfc3279DerSequence;
        byte[] pae = [.. Encoding.ASCII.GetBytes($"DSSEv1 {Type.Length} {Type} {payload.Length} "), .. payload];
        var signature = key.SignData(pae, large ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA256, der);
        if (fault == "signature") signature[^1] ^= 1;
        var envelope = new { payload, payloadType = Type, signatures = new[] { new { sig = signature } } };
        var body = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new
        {
            apiVersion = "0.0.1", kind = "dsse", spec = new
            {
                envelopeHash = new { algorithm = "sha256", value = Hash(JsonSerializer.SerializeToUtf8Bytes(envelope, Json)) },
                payloadHash = new { algorithm = "sha256", value = Hash(fault == "payloadHash" ? [] : payload) },
                signatures = new[] { new { signature, verifier = Encoding.ASCII.GetBytes(
                    (fault == "verifier" ? Intermediate : leaf).ExportCertificatePem() + "\n") } }
            }
        }));
        long integratedTime = now.AddMinutes(fault == "expired" ? 20 : 0).ToUnixTimeSeconds();
        const long logIndex = 4548897555;
        string logID = Hash(PublicKey);
        var set = log.SignData(JsonSerializer.SerializeToUtf8Bytes(new { body, integratedTime, logID, logIndex }, Json),
            HashAlgorithmName.SHA256, der);
        if (fault == "set") set[^1] ^= 1;
        byte[] leafHash = SHA256.HashData((byte[])[0, .. Convert.FromBase64String(body)]);
        byte[] sibling = SHA256.HashData("other leaf"u8);
        var rootHash = Convert.ToBase64String(SHA256.HashData((byte[])[1, .. sibling, .. leafHash]));
        string shard = fault == "origin" ? "invalid" : "123";
        string checkpoint = $"rekor.sigstore.dev - {shard}\n2\n{rootHash}\n";
        byte[] note = [.. SHA256.HashData(PublicKey)[..4], .. log.SignData(Encoding.UTF8.GetBytes(checkpoint), HashAlgorithmName.SHA256, der)];
        if (fault == "checkpoint") note[^1] ^= 1;
        if (fault == "merkle") sibling[^1] ^= 1;
        var entry = JsonSerializer.SerializeToNode(new
        {
            logIndex = logIndex.ToString(), integratedTime = integratedTime.ToString(),
            logId = new { keyId = fault == "logId" ? new byte[32] : SHA256.HashData(PublicKey) },
            kindVersion = new { kind = "dsse", version = "0.0.1" },
            canonicalizedBody = body, inclusionPromise = new { signedEntryTimestamp = fault == "missingSet" ? null : set },
            inclusionProof = new
            {
                logIndex = "1", treeSize = "2", hashes = new[] { sibling }, rootHash,
                checkpoint = new { envelope = checkpoint + $"\n— rekor.sigstore.dev {Convert.ToBase64String(note)}\n" }
            }
        })!.AsObject();
        var proof = entry["inclusionProof"]!.AsObject();
        if (fault == "missingProof") entry.Remove("inclusionProof");
        if (fault == "missingCheckpoint") proof.Remove("checkpoint");
        if (fault == "missingEnvelope") proof["checkpoint"]!.AsObject().Remove("envelope");
        if (fault == "missingHashes") proof.Remove("hashes");
        var rawBytes = leaf.RawData;
        if (fault == "certificate") rawBytes[^1] ^= 1;
        var bundle = new
        {
            mediaType = fault == "media" ? "other" : "application/vnd.dev.sigstore.bundle.v0.3+json",
            verificationMaterial = new { certificate = new { rawBytes }, tlogEntries = new[] { entry } },
            dsseEnvelope = envelope
        };
        return JsonSerializer.Serialize(new { attestations = new object[] { new { }, new { bundle } } });
    }
}
