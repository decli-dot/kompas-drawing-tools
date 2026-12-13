using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KompasDrawingTools;

// The .NET Framework 4.8 FolderBrowserDialog uses the old shell tree.
// Use the Windows common file dialog in folder mode, including its address bar.
internal static class FolderPicker
{
    internal static string? Show(IWin32Window owner, string folder, string product)
    {
        const uint PickFolders = 0x20, ForceFileSystem = 0x40, PathMustExist = 0x800;
        var dialog = (IFileDialog)new FileOpenDialog();
        try
        {
            dialog.GetOptions(out uint flags);
            dialog.SetOptions(flags | PickFolders | ForceFileSystem | PathMustExist);
            dialog.SetTitle("Выберите папку для «" + product + "»");
            dialog.SetOkButtonLabel("Выбрать папку");
            if (Directory.Exists(folder))
            {
                var iid = typeof(IShellItem).GUID;
                SHCreateItemFromParsingName(folder, IntPtr.Zero, ref iid, out var initial);
                try { dialog.SetFolder(initial); }
                finally { Marshal.ReleaseComObject(initial); }
            }
            int result = dialog.Show(owner.Handle);
            if (result == unchecked((int)0x800704C7)) return null; // cancelled
            Marshal.ThrowExceptionForHR(result);
            dialog.GetResult(out var selected);
            try
            {
                selected.GetDisplayName(0x80058000, out string path); // SIGDN_FILESYSPATH
                return path;
            }
            finally { Marshal.ReleaseComObject(selected); }
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);

    [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
    private class FileOpenDialog { }

    // Unused members keep the native IUnknown vtable slots in order.
    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes();
        void SetFileTypeIndex();
        void GetFileTypeIndex();
        void Advise();
        void Unadvise();
        void SetOptions(uint flags);
        void GetOptions(out uint flags);
        void SetDefaultFolder();
        void SetFolder(IShellItem folder);
        void GetFolder();
        void GetCurrentSelection();
        void SetFileName();
        void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFileNameLabel();
        void GetResult(out IShellItem item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }
}
