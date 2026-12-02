using System.Globalization;
using Windows.Storage;

namespace Envelope.Demo;

// Lightweight in-app localization. Render both live UI and recorded diagnostics in the
// selected language without changing envelope data or measurements.
internal static class L10n
{
    private const string SettingsKey = "UiLanguageEnglish";
    private static readonly bool _defaultEnglish = DetectEnglish();

    public static bool English { get; private set; } = LoadPersisted();

    public static event Action? Changed;

    public static string T(string zh, string en) => English ? en : zh;

    internal readonly record struct Text(string Zh, string En)
    {
        public string Value => T(Zh, En) ?? "";

        public Text Append(Text suffix) => new(Zh + suffix.Zh, En + suffix.En);
    }

    // Codec diagnostics are data, not UI strings. Translate their known vocabulary at the
    // presentation boundary so recorded byte counts, digests and timings stay unchanged.
    public static Text TraceName(string name) => new(name, name switch
    {
        "生成临时演示 token" => "Generate temporary demo token",
        "编码明文 · UTF-8" => "Encode plaintext · UTF-8",
        "HKDF-SHA-256 派生" => "HKDF-SHA-256 derivation",
        "AES-256-GCM 加密" => "AES-256-GCM encryption",
        "封装双层 Base64" => "Double Base64 wrapping",
        "解析信封 · 严格 Base64" => "Parse envelope · strict Base64",
        "AES-256-GCM 认证并解密" => "AES-256-GCM authentication and decryption",
        "AES-256-GCM 认证失败" => "AES-256-GCM authentication failed",
        "还原文本 · UTF-8" => "Decode text · UTF-8",
        _ => name
    });

    public static Text TraceDetails(string details) => new(details, details
        .Replace("仅保留在本地内存", "kept in local memory only", StringComparison.Ordinal)
        .Replace("随机熵", "random entropy", StringComparison.Ordinal)
        .Replace("字节", "bytes", StringComparison.Ordinal)
        .Replace("密文", "ciphertext", StringComparison.Ordinal)
        .Replace("内层", "inner", StringComparison.Ordinal)
        .Replace("外层", "outer", StringComparison.Ordinal)
        .Replace("未输出明文", "no plaintext output", StringComparison.Ordinal)
        .Replace("标签有效", "tag verified", StringComparison.Ordinal)
        .Replace("明文", "plaintext", StringComparison.Ordinal)
        .Replace("输出", "output", StringComparison.Ordinal)
        .Replace("salt 为空", "empty salt", StringComparison.Ordinal)
        .Replace("不显示密钥", "key not shown", StringComparison.Ordinal));

    public static Text FormatError(Envelope.Core.EnvelopeFormatException error)
    {
        string english = error.Message switch
        {
            "原格式不允许空密文，请输入内容。" => "The format does not allow empty ciphertext. Enter a message.",
            "编码后的信封超过 262,144 字节。" => "The encoded envelope exceeds 262,144 bytes.",
            "信封为空。" => "The envelope is empty.",
            "信封超过 262,144 字节。" => "The envelope exceeds 262,144 bytes.",
            "信封缺少字段或内层不是 ASCII。" => "The envelope is missing fields or its inner layer is not ASCII.",
            "信封缺少字段。" => "The envelope is missing fields.",
            "信封字段长度不符合格式。" => "The envelope field lengths do not match the format.",
            "认证标签不匹配，不能还原明文。" => "The authentication tag did not match; no plaintext was restored.",
            "还原数据不是合法的 UTF-8。" => "The restored data is not valid UTF-8.",
            "Base64 编码不合法。" => "Invalid Base64 encoding.",
            "Base64 编码不是规范形式。" => "The Base64 encoding is not canonical.",
            _ => "The operation was rejected by the envelope codec."
        };
        return new($"{error.Message} (协议错误 {error.Code})", $"{english} (protocol error {error.Code})");
    }

    public static void Toggle()
    {
        English = !English;
        try
        {
            ApplicationData.Current.LocalSettings.Values[SettingsKey] = English;
        }
        catch
        {
            // Unpackaged settings can be unavailable in restricted sessions; the in-session toggle still works.
        }
        Changed?.Invoke();
    }

    private static bool LoadPersisted()
    {
        try
        {
            if (ApplicationData.Current.LocalSettings.Values[SettingsKey] is bool persisted)
                return persisted;
        }
        catch
        {
            // fall through to the culture default
        }
        return _defaultEnglish;
    }

    private static bool DetectEnglish() =>
        !CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
}
