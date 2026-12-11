using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace Hashiko.Branding
{
    // Kept compatible with Windows PowerShell's Add-Type compiler so the
    // installer and the application share exactly the same shell contract.
    public static class ShellRegistration
    {
        public const string AppId = "HASHI.AgentPresence";
        public const string RegistryPath = @"Software\Classes\AppUserModelId\HASHI.AgentPresence";

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant value);
        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);

        public static void SetProcessIdentity()
        {
            Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(AppId));
        }

        public static void Register(string displayName, string iconPath)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath))
            {
                key.SetValue("DisplayName", displayName, RegistryValueKind.String);
                key.SetValue("IconUri", Path.GetFullPath(iconPath), RegistryValueKind.String);
                key.SetValue("IconBackgroundColor", 0, RegistryValueKind.DWord);
                key.SetValue("ShowInSettings", 1, RegistryValueKind.DWord);
            }
        }

        public static void RefreshShell()
        {
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }

        public static void WriteShortcut(string path, string target, string arguments,
            string workingDirectory, string displayName, string iconPath, string relaunchCommand)
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
            if (parent != null) Directory.CreateDirectory(parent);
            object shellLink = new ShellLink();
            try
            {
                IShellLinkW link = (IShellLinkW)shellLink;
                link.SetPath(target);
                link.SetArguments(arguments);
                link.SetWorkingDirectory(workingDirectory);
                link.SetDescription(displayName);
                link.SetIconLocation(iconPath, 0);
                IPropertyStore properties = (IPropertyStore)shellLink;
                SetProperty(properties, 5, AppId);
                SetProperty(properties, 4, displayName);
                SetProperty(properties, 3, iconPath + ",0");
                SetProperty(properties, 2, relaunchCommand);
                properties.Commit();
                ((IPersistFile)shellLink).Save(path, true);
            }
            finally { Marshal.FinalReleaseComObject(shellLink); }
        }

        public static string[] ReadShortcut(string path)
        {
            object shellLink = new ShellLink();
            try
            {
                ((IPersistFile)shellLink).Load(path, 0);
                IShellLinkW link = (IShellLinkW)shellLink;
                StringBuilder target = new StringBuilder(32768);
                StringBuilder args = new StringBuilder(32768);
                StringBuilder icon = new StringBuilder(32768);
                link.GetPath(target, target.Capacity, IntPtr.Zero, 4);
                link.GetArguments(args, args.Capacity);
                int iconIndex;
                link.GetIconLocation(icon, icon.Capacity, out iconIndex);
                IPropertyStore properties = (IPropertyStore)shellLink;
                return new[] { target.ToString(), args.ToString(), icon.ToString(),
                    GetProperty(properties, 5), GetProperty(properties, 4) };
            }
            finally { Marshal.FinalReleaseComObject(shellLink); }
        }

        private static void SetProperty(IPropertyStore store, uint id, string text)
        {
            PropertyKey key = new PropertyKey(id);
            PropVariant value = new PropVariant();
            value.Type = 31; // VT_LPWSTR
            value.Pointer = Marshal.StringToCoTaskMemUni(text);
            try { store.SetValue(ref key, ref value); }
            finally { PropVariantClear(ref value); }
        }

        private static string GetProperty(IPropertyStore store, uint id)
        {
            PropertyKey key = new PropertyKey(id);
            PropVariant value;
            store.GetValue(ref key, out value);
            try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? "" : ""; }
            finally { PropVariantClear(ref value); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            public Guid Format;
            public uint Id;
            public PropertyKey(uint id)
            {
                Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
                Id = id;
            }
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Pointer;
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
         Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        private interface IPropertyStore
        {
            void GetCount(out uint count);
            void GetAt(uint index, out PropertyKey key);
            void GetValue(ref PropertyKey key, out PropVariant value);
            void SetValue(ref PropertyKey key, ref PropVariant value);
            void Commit();
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
         Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, IntPtr data, uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string value);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string value);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string value);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int command);
            void SetShowCmd(int command);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr window, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }
    }
}
