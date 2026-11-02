using System.Security.Cryptography;
using System.Text;

namespace Janus.Host;

internal static class AhpToken
{
    public const string FileName = "ahp-token";

    public static string PathFor(string dataDirectory) =>
        Path.Combine(dataDirectory, FileName);

    public static string WriteNew(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var path = PathFor(dataDirectory);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, token + "\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return token;
    }

    public static string Read(string dataDirectory)
    {
        var path = PathFor(dataDirectory);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException("AHP token file is missing.");
        }

        var token = File.ReadAllText(path).Trim();
        if (token.Length == 0)
        {
            throw new InvalidOperationException("AHP token file is empty.");
        }

        return token;
    }

    public static bool Matches(string expected, string? presented)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(presented))
        {
            return false;
        }

        var left = Encoding.UTF8.GetBytes(expected);
        var right = Encoding.UTF8.GetBytes(presented);
        return left.Length == right.Length
            && CryptographicOperations.FixedTimeEquals(left, right);
    }
}
