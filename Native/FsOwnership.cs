using System.Security.AccessControl;
using System.Security.Principal;

namespace LiberaEspaco.Native;

/// <summary>Toma posse de arquivos e pastas e concede controle total aos Administradores, sem depender do idioma do takeown.</summary>
public static class FsOwnership
{
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    public static int TakeRecursive(string path, CancellationToken ct = default)
    {
        Privileges.EnableAllForRemoval();
        var count = 0;
        if (File.Exists(path)) { if (TakeFile(path)) count++; return count; }
        if (!Directory.Exists(path)) return 0;

        var stack = new Stack<string>();
        stack.Push(path);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            if (TakeDirectory(dir)) count++;
            IEnumerable<string> files = [], dirs = [];
            try { files = Directory.EnumerateFiles(dir).ToList(); } catch { }
            try
            {
                dirs = Directory.EnumerateDirectories(dir)
                    .Where(d => (new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) == 0).ToList();
            }
            catch { }
            foreach (var f in files) if (TakeFile(f)) count++;
            foreach (var d in dirs) stack.Push(d);
        }
        return count;
    }

    private static bool TakeDirectory(string dir)
    {
        try
        {
            var di = new DirectoryInfo(dir);
            var owner = new DirectorySecurity();
            owner.SetOwner(Admins);
            di.SetAccessControl(owner);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            sec.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(sec);
            try { di.Attributes = FileAttributes.Directory; } catch { }
            return true;
        }
        catch { return false; }
    }

    private static bool TakeFile(string file)
    {
        try
        {
            var fi = new FileInfo(file);
            var owner = new FileSecurity();
            owner.SetOwner(Admins);
            fi.SetAccessControl(owner);
            var sec = fi.GetAccessControl(AccessControlSections.Access);
            sec.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, AccessControlType.Allow));
            fi.SetAccessControl(sec);
            try { fi.Attributes = FileAttributes.Normal; } catch { }
            return true;
        }
        catch { return false; }
    }
}
