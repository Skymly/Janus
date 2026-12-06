using System.Security.Cryptography;
using System.Text;

namespace Janus.Runtime;

public static class PilotKeyStore
{
    private const int MaxKeyLength = 1024;

    public static bool CanSaveLocally => OperatingSystem.IsWindows();

    public static string RootDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Janus",
            "credentials");

    public static bool IsValidKey(string? key)
    {
        if (key is null)
        {
            return false;
        }

        var trimmed = key.Trim();
        if (trimmed.Length == 0 || trimmed.Length != key.Length || trimmed.Length > MaxKeyLength)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (ch < 0x21 || ch > 0x7E)
            {
                return false;
            }
        }

        return true;
    }

    public static bool HasSavedKey(string id) => Read(id) is not null;

    public static string? Read(string id) => Read(RootDirectory, id);

    internal static string? Read(string root, string id)
    {
        return TryPath(root, id, out var path) ? ReadProtected(path, Entropy(id)) : null;
    }

    internal static string? ReadProtected(string path, byte[] entropy, Func<string, bool>? isValid = null)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var encrypted = File.ReadAllBytes(path);
            var plain = ProtectedData.Unprotect(encrypted, entropy, DataProtectionScope.CurrentUser);
            try
            {
                var key = Encoding.UTF8.GetString(plain);
                return (isValid ?? IsValidKey)(key) ? key : null;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch
        {
            return null;
        }
    }

    public static bool TrySave(string id, string key, out string? error) =>
        TrySave(RootDirectory, id, key, out error);

    internal static bool TrySave(string root, string id, string key, out string? error)
    {
        error = null;
        if (!TryPath(root, id, out var path))
        {
            error = "未知的内置模型提供商。";
            return false;
        }

        return TrySaveProtected(path, Entropy(id), key, out error);
    }

    internal static bool TrySaveProtected(string path, byte[] entropy, string key, out string? error, Func<string, bool>? isValid = null)
    {
        error = null;
        if (!OperatingSystem.IsWindows())
        {
            error = "当前系统不支持 Janus 本机密钥保管；请使用对应的环境变量。";
            return false;
        }

        if (!(isValid ?? IsValidKey)(key))
        {
            error = isValid is null ? "密钥格式无效：不能为空白、包含空白/控制字符或非 ASCII 字符，且长度不能超过 1024 字符。" : "凭据格式无效。";
            return false;
        }

        var temp = Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var plain = Encoding.UTF8.GetBytes(key);
            byte[] encrypted;
            try
            {
                encrypted = ProtectedData.Protect(plain, entropy, DataProtectionScope.CurrentUser);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch
        {
            error = "无法保存本机密钥；密钥未写入。";
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch
            {
            }
        }
    }

    public static bool TryForget(string id, out string? error) =>
        TryForget(RootDirectory, id, out error);

    internal static bool TryForget(string root, string id, out string? error)
    {
        error = null;
        if (!TryPath(root, id, out var path))
        {
            error = "未知的内置模型提供商。";
            return false;
        }

        return TryForgetProtected(path, out error);
    }

    internal static bool TryForgetProtected(string path, out string? error)
    {
        error = null;
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return true;
        }
        catch
        {
            error = "无法移除本机密钥。";
            return false;
        }
    }

    private static bool TryPath(string root, string id, out string path)
    {
        path = "";
        if (!ProviderPilots.TryGet(id, out var pilot) || pilot is null)
        {
            return false;
        }

        path = Path.Combine(root, pilot.Id + ".bin");
        return true;
    }

    private static byte[] Entropy(string id) =>
        Encoding.UTF8.GetBytes("Janus.ProviderKey/v1/" + id.ToLowerInvariant());
}
