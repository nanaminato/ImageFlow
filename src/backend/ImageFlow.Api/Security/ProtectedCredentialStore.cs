using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.AspNetCore.DataProtection;

namespace ImageFlow;

public sealed class ProtectedCredentialStore(EngineOptions options, IDataProtectionProvider protection) : ILocalCredentialStore
{
    internal static DirectoryInfo PrivateDirectory(EngineOptions options, string name)
    {
        var path = Path.Combine(options.DataDirectory, "secrets", name);
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User ?? throw new InvalidOperationException("Cannot identify the local service account.");
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            var windowsDirectory = new DirectoryInfo(path);
            windowsDirectory.Create(security);
            windowsDirectory.SetAccessControl(security);
            return windowsDirectory;
        }
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var directory = Directory.CreateDirectory(path, mode);
        File.SetUnixFileMode(path, mode);
        return directory;
    }

    private string CredentialPath(Guid id) => Path.Combine(PrivateDirectory(options, "credentials").FullName, id.ToString("N"));
    private IDataProtector Protector(Guid id) => protection.CreateProtector("ImageFlow.ProviderCredential.v1", id.ToString("N"));

    public string Read(Guid id) => Protector(id).Unprotect(File.ReadAllText(CredentialPath(id)));

    public void Write(Guid id, string key) =>
        File.WriteAllText(CredentialPath(id), Protector(id).Protect(key));

    public void Remove(Guid id)
    {
        try { File.Delete(CredentialPath(id)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
