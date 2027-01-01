using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;

namespace BudgetApp.Infrastructure.Security;

/// <summary>
/// Encrypts ASP.NET Data Protection key XML at rest with the same AES-GCM key used
/// for sensitive columns. Existing unencrypted keys still load: the key ring only
/// invokes this decryptor for elements it previously encrypted.
/// </summary>
public sealed class AesDataProtectionXmlEncryptor : IXmlEncryptor
{
    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        var encryptor = FieldEncryption.Current
            ?? throw new InvalidOperationException("DATA_ENCRYPTION_KEY must be configured before Data Protection keys are written.");
        var protectedXml = encryptor.Protect(plaintextElement.ToString(SaveOptions.DisableFormatting));
        var element = new XElement("encryptedKey",
            new XElement("value", protectedXml));
        return new EncryptedXmlInfo(element, typeof(AesDataProtectionXmlDecryptor));
    }
}

public sealed class AesDataProtectionXmlDecryptor : IXmlDecryptor
{
    public XElement Decrypt(XElement encryptedElement)
    {
        var value = encryptedElement.Element("value")?.Value
            ?? throw new InvalidOperationException("Encrypted Data Protection key is missing its value.");
        var encryptor = FieldEncryption.Current
            ?? throw new InvalidOperationException("DATA_ENCRYPTION_KEY must be configured before Data Protection keys are read.");
        return XElement.Parse(encryptor.Unprotect(value));
    }
}
