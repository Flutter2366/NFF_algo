using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Envelope.Core;

public sealed record EnvelopeStep(string Name, string Details, TimeSpan Duration);

public sealed record SealedEnvelope(string Wire, string Nonce, string Tag, string Ciphertext);

public sealed class EnvelopeFormatException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

internal static class EnvelopeCodec
{
    internal const int MaxWireLength = 0x40000;
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static ReadOnlySpan<byte> Aad => "entry-response"u8;

    internal static SealedEnvelope Seal(string text, ReadOnlySpan<byte> token, Action<EnvelopeStep>? trace = null) =>
        SealWithNonce(text, token, RandomNumberGenerator.GetBytes(NonceSize), trace);

    internal static SealedEnvelope SealWithNonce(string text, ReadOnlySpan<byte> token, ReadOnlySpan<byte> nonce,
        Action<EnvelopeStep>? trace = null)
    {
        long start = Stopwatch.GetTimestamp();
        int count = Utf8.GetByteCount(text);
        if (count == 0)
            throw new EnvelopeFormatException(615, "原格式不允许空密文，请输入内容。");
        int encodedLength = 4 * ((40 + 4 * ((count + 2) / 3) + 2) / 3);
        if (encodedLength > MaxWireLength)
            throw new EnvelopeFormatException(613, "编码后的信封超过 262,144 字节。");
        byte[] plain = Utf8.GetBytes(text);
        try
        {
            Step(trace, start, "编码明文 · UTF-8", $"{plain.Length:N0} 字节");
            byte[] key = Derive(token, trace);
            var ciphertext = new byte[plain.Length];
            var tag = new byte[TagSize];
            try
            {
                start = Stopwatch.GetTimestamp();
                using var aes = new AesGcm(key, TagSize);
                aes.Encrypt(nonce, plain, ciphertext, tag, Aad);
                Step(trace, start, "AES-256-GCM 加密", $"nonce {nonce.Length} B · tag {tag.Length} B · 密文 {ciphertext.Length:N0} B · SHA-256 {Fingerprint(ciphertext)}");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }

            start = Stopwatch.GetTimestamp();
            string n = Convert.ToBase64String(nonce);
            string t = Convert.ToBase64String(tag);
            string c = Convert.ToBase64String(ciphertext);
            string wire = Convert.ToBase64String(Encoding.ASCII.GetBytes(n + t + c));
            Step(trace, start, "封装双层 Base64", $"内层 {n.Length + t.Length + c.Length:N0} B · 外层 {wire.Length:N0} B");
            return new(wire, n, t, c);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    internal static string Open(string wire, ReadOnlySpan<byte> token, Action<EnvelopeStep>? trace = null)
    {
        long start = Stopwatch.GetTimestamp();
        if (wire.Length == 0)
            throw new EnvelopeFormatException(614, "信封为空。");
        if (wire.Length > MaxWireLength)
            throw new EnvelopeFormatException(613, "信封超过 262,144 字节。");
        byte[] inner = DecodeBase64(wire);
        if (inner.Length <= 40 || inner.Any(b => b > 127))
            throw new EnvelopeFormatException(614, "信封缺少字段或内层不是 ASCII。");
        string raw = Encoding.ASCII.GetString(inner);
        byte[] nonce = DecodeBase64(raw[..16]);
        byte[] tag = DecodeBase64(raw[16..40]);
        byte[] ciphertext = DecodeBase64(raw[40..]);
        if (nonce.Length != NonceSize || tag.Length != TagSize || ciphertext.Length == 0)
            throw new EnvelopeFormatException(615, "信封字段长度不符合格式。");
        Step(trace, start, "解析信封 · 严格 Base64", $"外层 {wire.Length:N0} B · nonce {nonce.Length} B · tag {tag.Length} B · 密文 {ciphertext.Length:N0} B · SHA-256 {Fingerprint(ciphertext)}");

        var plain = new byte[ciphertext.Length];
        byte[] key = Derive(token, trace);
        try
        {
            start = Stopwatch.GetTimestamp();
            using var aes = new AesGcm(key, TagSize);
            try
            {
                aes.Decrypt(nonce, ciphertext, tag, plain, Aad);
            }
            catch (AuthenticationTagMismatchException)
            {
                Step(trace, start, "AES-256-GCM 认证失败", "未输出明文");
                throw new EnvelopeFormatException(619, "认证标签不匹配，不能还原明文。");
            }
            Step(trace, start, "AES-256-GCM 认证并解密", $"标签有效 · 明文 {plain.Length:N0} B");

            start = Stopwatch.GetTimestamp();
            string text;
            try
            {
                text = Utf8.GetString(plain);
            }
            catch (DecoderFallbackException)
            {
                throw new EnvelopeFormatException(620, "还原数据不是合法的 UTF-8。");
            }
            Step(trace, start, "还原文本 · UTF-8", $"{plain.Length:N0} 字节");
            return text;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    internal static byte[] Derive(ReadOnlySpan<byte> token, Action<EnvelopeStep>? trace = null)
    {
        long start = Stopwatch.GetTimestamp();
        var key = new byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, token, key, ReadOnlySpan<byte>.Empty, Aad);
        Step(trace, start, "HKDF-SHA-256 派生", $"输出 {key.Length} B · salt 为空 · info/AAD: entry-response ({Aad.Length} B) · 不显示密钥");
        return key;
    }

    private static byte[] DecodeBase64(string value)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            throw new EnvelopeFormatException(612, "Base64 编码不合法。");
        }
        if (!string.Equals(Convert.ToBase64String(bytes), value, StringComparison.Ordinal))
            throw new EnvelopeFormatException(612, "Base64 编码不是规范形式。");
        return bytes;
    }

    private static string Fingerprint(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes).AsSpan(0, 6)) + "…";

    private static void Step(Action<EnvelopeStep>? trace, long start, string name, string details) =>
        trace?.Invoke(new(name, details, Stopwatch.GetElapsedTime(start)));
}

public sealed class DemoEnvelope : IDisposable
{
    private byte[]? _token;

    private DemoEnvelope(byte[] token, SealedEnvelope a, SealedEnvelope b) => (_token, A, B) = (token, a, b);

    public SealedEnvelope A { get; }
    public SealedEnvelope B { get; }

    public static DemoEnvelope Create(string a, string b, Action<string, EnvelopeStep>? trace = null)
    {
        long start = Stopwatch.GetTimestamp();
        byte[] token = RandomNumberGenerator.GetBytes(32);
        // Use 64 ASCII hex bytes, equivalent to a temporary UTF-8 token in the Python reference.
        byte[] ascii = new byte[token.Length * 2];
        for (int i = 0; i < token.Length; i++)
        {
            ascii[2 * i] = "0123456789abcdef"u8[token[i] >> 4];
            ascii[2 * i + 1] = "0123456789abcdef"u8[token[i] & 15];
        }
        CryptographicOperations.ZeroMemory(token);
        try
        {
            trace?.Invoke("会话", new("生成临时演示 token", "32 B 随机熵 · 默认隐藏", Stopwatch.GetElapsedTime(start)));
            return new(ascii, EnvelopeCodec.Seal(a, ascii, step => trace?.Invoke("A", step)),
                EnvelopeCodec.Seal(b, ascii, step => trace?.Invoke("B", step)));
        }
        catch
        {
            CryptographicOperations.ZeroMemory(ascii);
            throw;
        }
    }

    public string GetDemoTokenText() => Encoding.ASCII.GetString(_token ?? throw new ObjectDisposedException(nameof(DemoEnvelope)));

    public (string A, string B) Open(Action<string, EnvelopeStep>? trace = null)
    {
        byte[] token = _token ?? throw new ObjectDisposedException(nameof(DemoEnvelope));
        return (EnvelopeCodec.Open(A.Wire, token, step => trace?.Invoke("A", step)),
            EnvelopeCodec.Open(B.Wire, token, step => trace?.Invoke("B", step)));
    }

    // Wire of envelope A with one ciphertext character flipped: still parses, always fails authentication.
    public string TamperedWire() => EnvelopeLab.TamperCiphertext(A.Wire);

    // Failure showcase: correct session token against a tampered envelope -> 619.
    public void OpenTampered(Action<string, EnvelopeStep>? trace = null)
    {
        byte[] token = _token ?? throw new ObjectDisposedException(nameof(DemoEnvelope));
        EnvelopeCodec.Open(TamperedWire(), token, step => trace?.Invoke("A", step));
    }

    // Failure showcase: untouched envelope opened with a different token -> 619.
    public void OpenWithToken(string tokenText, Action<string, EnvelopeStep>? trace = null)
    {
        _ = _token ?? throw new ObjectDisposedException(nameof(DemoEnvelope));
        EnvelopeCodec.Open(A.Wire, EnvelopeCodec.Utf8.GetBytes(tokenText), step => trace?.Invoke("A", step));
    }

    public void Dispose()
    {
        if (_token is { } token)
        {
            CryptographicOperations.ZeroMemory(token);
            _token = null;
        }
    }
}

// Public helpers behind the desktop demo's failure-path showcases. They never change how
// envelopes are produced - only stage inputs for the existing seal/open pipeline.
public static class EnvelopeLab
{
    // Flips the first ciphertext character of the inner ASCII (offset 40). Every bit of that position is
    // consumed by the decoded bytes - unlike the final quantum's last data char, whose unused bits must
    // stay zero for canonical Base64 - so the envelope still parses cleanly and always fails AES-GCM.
    public static string TamperCiphertext(string wire)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wire);
        string ascii = Encoding.ASCII.GetString(Convert.FromBase64String(wire));
        if (ascii.Length <= 41)
            throw new EnvelopeFormatException(614, "信封缺少字段。");
        char[] chars = ascii.ToCharArray();
        chars[40] = chars[40] == 'A' ? 'B' : 'A';
        return Convert.ToBase64String(Encoding.ASCII.GetBytes(chars));
    }

    // Opens an arbitrary envelope wire with a caller-supplied token text (encoded as UTF-8).
    public static string Open(string wire, string tokenText, Action<EnvelopeStep>? trace = null) =>
        EnvelopeCodec.Open(wire, EnvelopeCodec.Utf8.GetBytes(tokenText), trace);
}
