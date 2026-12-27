// Exile - reprendre la main sur un fichier ou une clé dont les droits excluent même les administrateurs. Compatible C# 5.
//
// Sert uniquement quand Windows vient de refuser une suppression que l'utilisateur a confirmée. Sans droits administrateur : aucun effet.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace Exile
{
    static class Rights
    {
        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct Privilege { public int Count; public long Id; public int Attributes; }
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "LookupPrivilegeValueW")] static extern bool LookupPrivilegeValue(string system, string name, out long id);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref Privilege state, int length, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        static readonly SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        static readonly bool ready = Admin.Is && Enable("SeTakeOwnershipPrivilege") && Enable("SeRestorePrivilege");

        // Un administrateur possède ces privilèges, mais Windows les laisse éteints tant qu'on ne les demande pas.
        static bool Enable(string name)
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token)) return false;
            try
            {
                var p = new Privilege { Count = 1, Attributes = 2 };
                return LookupPrivilegeValue(null, name, out p.Id) && AdjustTokenPrivileges(token, false, ref p, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
            }
            finally { CloseHandle(token); }
        }

        // false : rien n'a changé, inutile de réessayer. Un lien n'est jamais touché : ce serait changer les droits de ce qu'il désigne.
        public static bool TakeFile(string path)
        {
            if (!ready || Fs.IsLink(path)) return false;
            try
            {
                if (Directory.Exists(path))
                {
                    var own = new DirectorySecurity(); own.SetOwner(Admins); Directory.SetAccessControl(path, own);
                    DirectorySecurity s = Directory.GetAccessControl(path, AccessControlSections.Access);
                    s.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                    Directory.SetAccessControl(path, s);
                }
                else
                {
                    var own = new FileSecurity(); own.SetOwner(Admins); File.SetAccessControl(path, own);
                    FileSecurity s = File.GetAccessControl(path, AccessControlSections.Access);
                    s.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, AccessControlType.Allow));
                    File.SetAccessControl(path, s);
                }
                Cleaner.Log("TAKE RIGHTS", path);
                return true;
            }
            catch { return false; }
        }

        public static bool TakeKey(RegistryHive hive, string path)
        {
            if (!ready) return false;
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64)) TakeKey(root, path);
                Cleaner.Log("TAKE RIGHTS", hive + "\\" + path);
                return true;
            }
            catch { return false; }
        }

        static void TakeKey(RegistryKey parent, string name)
        {
            using (RegistryKey k = parent.OpenSubKey(name, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.TakeOwnership))
            {
                if (k == null) return;
                var own = new RegistrySecurity(); own.SetOwner(Admins); k.SetAccessControl(own);
            }
            using (RegistryKey k = parent.OpenSubKey(name, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions | RegistryRights.ReadPermissions))
            {
                RegistrySecurity s = k.GetAccessControl(AccessControlSections.Access);
                s.AddAccessRule(new RegistryAccessRule(Admins, RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                k.SetAccessControl(s);
            }
            using (RegistryKey k = parent.OpenSubKey(name)) foreach (string sub in k.GetSubKeyNames()) TakeKey(k, sub);
        }
    }
}
