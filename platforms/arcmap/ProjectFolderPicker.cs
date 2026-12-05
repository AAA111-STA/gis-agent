using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GisAgent.ArcMap
{
    // Native Windows folder picker: This PC, drives, folders and New Folder.
    internal static class ProjectFolderPicker
    {
        internal static string Choose(IWin32Window owner, string initial)
        {
            IFileOpenDialog dialog = null; IShellItem selected = null;
            try {
                dialog = (IFileOpenDialog)new FileOpenDialog();
                dialog.SetOptions(0x20u | 0x40u | 0x800u | 0x8u | 0x02000000u); // folders, filesystem, existing path, no cwd or MRU changes
                dialog.SetTitle("选择项目文件夹"); dialog.SetOkButtonLabel("使用此项目");
                if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial)) {
                    IShellItem start; var iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(initial, IntPtr.Zero, ref iid, out start) == 0) { try { dialog.SetFolder(start); } finally { Marshal.ReleaseComObject(start); } }
                }
                var result = dialog.Show(owner.Handle);
                if (result == unchecked((int)0x800704C7)) return null;
                Marshal.ThrowExceptionForHR(result); dialog.GetResult(out selected);
                IntPtr name; selected.GetDisplayName(0x80058000, out name);
                try { return Marshal.PtrToStringUni(name); } finally { Marshal.FreeCoTaskMem(name); }
            } finally { if (selected != null) Marshal.ReleaseComObject(selected); if (dialog != null) Marshal.ReleaseComObject(dialog); }
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        private class FileOpenDialog { }
        [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr specs); void SetFileTypeIndex(uint index); void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie); void Unadvise(uint cookie); void SetOptions(uint options); void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem folder); void SetFolder(IShellItem folder); void GetFolder(out IShellItem folder); void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name); void GetFileName(out IntPtr name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title); void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label); void GetResult(out IShellItem result);
            void AddPlace(IShellItem item, uint place); void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int result); void SetClientGuid(ref Guid guid); void ClearClientData(); void SetFilter(IntPtr filter);
            void GetResults(out IntPtr results); void GetSelectedItems(out IntPtr items);
        }
        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetParent(out IShellItem parent); void GetDisplayName(uint kind, out IntPtr name);
            void GetAttributes(uint mask, out uint attributes); void Compare(IShellItem other, uint hint, out int order);
        }
    }
}
