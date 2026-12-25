using SGSFramework.Core.Configurations.Management;

namespace SGSFramework.Core.Security.FieldEncryption
{
    /// <summary>以 <see cref="FieldEncryptor"/> 加解密配置值（共用 Data Protection 金鑰環；未初始化時 Fail-Closed）</summary>
    public sealed class ConfigurationProtector : IConfigurationProtector
    {
        public string Protect(string plainText)
        {
            ArgumentNullException.ThrowIfNull(plainText);
            return FieldEncryptor.Protect(plainText);
        }

        public string Unprotect(string storedValue)
        {
            ArgumentNullException.ThrowIfNull(storedValue);
            return FieldEncryptor.Unprotect(storedValue);
        }
    }
}
