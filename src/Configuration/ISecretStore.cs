namespace OurSky.Configuration;

/// <summary>凭据引用解析。实现可接环境变量或系统凭据保管库；禁止写入普通日志。</summary>
public interface ISecretStore
{
    string? GetSecret(string secretName);
}

public sealed class EnvironmentSecretStore : ISecretStore
{
    public string? GetSecret(string secretName)
    {
        if (string.IsNullOrWhiteSpace(secretName)) return null;
        return Environment.GetEnvironmentVariable(secretName);
    }
}
