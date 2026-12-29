using System.Security.Cryptography;
using System.Text;

namespace Janus.Host;

internal static class AhpToken
{
    public const string FileName = "ahp-token";
    public const string Missing = "AHP token file is missing.";
    public const string Empty = "AHP token file is empty.";
    public const string Busy = "AHP token file is busy.";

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
        string token;
        try
        {
            token = File.ReadAllText(PathFor(dataDirectory)).Trim();
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidOperationException(Missing, ex);
        }
        catch (IOException ex) when (IsLockConflict(ex))
        {
            throw new InvalidOperationException(Busy, ex);
        }

        if (token.Length == 0)
        {
            throw new InvalidOperationException(Empty);
        }

        return token;
    }

    private static bool IsLockConflict(IOException ex) =>
        OperatingSystem.IsWindows()
            ? (ex.HResult & 0xffff) is 32 or 33 // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION
            : ex.HResult is 11 or 35; // EAGAIN on Linux and macOS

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
