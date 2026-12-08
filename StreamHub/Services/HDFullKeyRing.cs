using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.AspNetCore.DataProtection;

namespace StreamHub.Services;

internal static class HDFullKeyRing
{
    internal static IDataProtectionProvider Create(string dataDir)
    {
        var path = Path.Combine(dataDir, "HDFullKeys");
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            var directory = new DirectoryInfo(path);
            if (directory.Exists)
                directory.SetAccessControl(security);
            else
                directory.Create(security);
            return DataProtectionProvider.Create(directory, builder =>
            {
                builder.SetApplicationName("StreamHub.HDFull");
                if (OperatingSystem.IsWindows())
                    builder.ProtectKeysWithDpapi();
            });
        }

        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.CreateDirectory(path, mode);
        File.SetUnixFileMode(path, mode);
        return DataProtectionProvider.Create(new DirectoryInfo(path), builder => builder.SetApplicationName("StreamHub.HDFull"));
    }
}
