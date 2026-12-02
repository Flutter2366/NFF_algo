using Envelope.Core;
using System.Text.Json;

const string text = "  WinUI 演示 🧪\r\n第二行\n\t保留空白  ";
byte[] token = "local-test-token"u8.ToArray();
using (var pair = DemoEnvelope.Create(text, "信息 B\n第二行"))
{
    Assert(pair.Open() == (text, "信息 B\n第二行"), "Unicode / multiline / whitespace round trip");
    Assert(pair.A.Nonce != pair.B.Nonce, "Demo envelopes use independent random nonces");

    // Failure showcases: tampered ciphertext and a wrong token must both stop at authentication (619).
    string tamperWire = EnvelopeLab.TamperCiphertext(pair.A.Wire);
    Assert(tamperWire != pair.A.Wire, "Tampering changes the wire");
    var labSteps = new List<EnvelopeStep>();
    CheckError(619, () => EnvelopeCodec.Open(tamperWire, token, labSteps.Add));
    Assert(labSteps.Any(s => s.Name == "解析信封 · 严格 Base64"), "Tampered envelope still parses cleanly");
    Assert(labSteps.Any(s => s.Name == "AES-256-GCM 认证失败"), "Tampered envelope fails at AES-GCM authentication");
    CheckError(619, () => EnvelopeLab.Open(tamperWire, "local-test-token"));
    CheckError(619, () => pair.OpenWithToken("definitely-not-the-token"));
    CheckError(619, () => pair.OpenTampered());
    var labSealed = EnvelopeCodec.Seal(text, token);
    Assert(EnvelopeLab.Open(labSealed.Wire, "local-test-token") == text, "Lab open with matching token text round trips");
}

var sealedValue = EnvelopeCodec.Seal(text, token);
CheckError(619, () => EnvelopeCodec.Open(sealedValue.Wire, "wrong-token"u8));
byte[] changedTag = Convert.FromBase64String(sealedValue.Tag);
changedTag[0] ^= 1;
string tampered = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(
    sealedValue.Nonce + Convert.ToBase64String(changedTag) + sealedValue.Ciphertext));
CheckError(619, () => EnvelopeCodec.Open(tampered, token));
CheckError(612, () => EnvelopeCodec.Open("abc", token));
CheckError(612, () => EnvelopeCodec.Open(sealedValue.Wire + "\n", token));
CheckError(612, () => EnvelopeCodec.Open("AB==", token));
CheckError(614, () => EnvelopeCodec.Open("", token));
CheckError(615, () => EnvelopeCodec.Seal("", token));
CheckError(613, () => EnvelopeCodec.Open(new string('A', EnvelopeCodec.MaxWireLength + 1), token));
CheckError(613, () => EnvelopeCodec.Seal(new string('A', EnvelopeCodec.MaxWireLength), token));
const int maxCleartext = 147426;
var largest = EnvelopeCodec.Seal(new string('字', maxCleartext / 3), token);
Assert(largest.Wire.Length == EnvelopeCodec.MaxWireLength, "Maximum length envelope");
Assert(EnvelopeCodec.Open(largest.Wire, token).Length == maxCleartext / 3, "Maximum length round trip");
Console.WriteLine("PASS: round trips, limits, empty input, strict Base64, wrong token, tamper rejection.");

if (args.Length == 2)
{
    using var fixture = JsonDocument.Parse(File.ReadAllText(args[0]));
    string Get(string name) => fixture.RootElement.GetProperty(name).GetString()!;
    byte[] fixtureToken = EnvelopeCodec.Utf8.GetBytes(Get("token"));
    string fixtureText = Get("text"), wire = Get("wire");
    byte[] nonce = Convert.FromHexString(Get("nonce"));
    Assert(EnvelopeCodec.Derive(fixtureToken).SequenceEqual(Convert.FromHexString(Get("key"))), "HKDF matches Python");
    Assert(EnvelopeCodec.Open(wire, fixtureToken) == fixtureText, "C# opens Python envelope");
    Assert(EnvelopeCodec.SealWithNonce(fixtureText, fixtureToken, nonce).Wire == wire, "Same nonce yields an exact wire match");
    File.WriteAllText(args[1], EnvelopeCodec.Seal(fixtureText, fixtureToken).Wire);
    Console.WriteLine("PASS: C# opened Python envelope; derived key and full fixed-nonce wire match byte for byte.");
}

static void Assert(bool correct, string name)
{
    if (!correct)
        throw new InvalidOperationException(name);
}

static void CheckError(int code, Action run)
{
    try { run(); }
    catch (EnvelopeFormatException error) when (error.Code == code) { return; }
    throw new InvalidOperationException($"Expected protocol error {code}.");
}
