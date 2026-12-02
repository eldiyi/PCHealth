using System.Security.AccessControl;
using System.Security.Principal;

namespace PCHealth.Service;

/// <summary>
/// La carpeta del historial compartido (<c>%ProgramData%\PCHealth</c>): el sistema y los administradores
/// pueden escribir; los usuarios solo leer. Sin herencia, para que nadie la haya preparado antes a su gusto.
/// </summary>
internal static class SharedFolder
{
    public static void Prepare(string folder, ILogger log)
    {
        var info = Directory.CreateDirectory(folder);
        using var me = WindowsIdentity.GetCurrent();
        if (!me.IsSystem) return; // en pruebas de consola: carpeta normal del usuario

        try
        {
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            const InheritanceFlags all = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

            var acl = new DirectorySecurity();
            acl.SetOwner(admins);
            acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            acl.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, all, PropagationFlags.None, AccessControlType.Allow));
            info.SetAccessControl(acl);

            // Los archivos que ya hubiera (de otro dueño) pasan a heredar estos permisos.
            foreach (var file in info.GetFiles())
            {
                var fileAcl = new FileSecurity();
                fileAcl.SetOwner(admins);
                fileAcl.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                file.SetAccessControl(fileAcl);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            log.LogWarning("No se pudieron ajustar los permisos de {Folder}: {Error}", folder, ex.Message);
        }
    }
}
