using System.Runtime.InteropServices;

namespace Ferah;

public static class Recycle
{
    [ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
    class FileOperation;

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem;

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(); void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage(); void SetProgressDialog(); void SetProperties();
        void SetOwnerWindow(IntPtr hwnd);
        void ApplyPropertiesToItem(); void ApplyPropertiesToItems(); void RenameItem(); void RenameItems();
        void MoveItem(); void MoveItems(); void CopyItem(); void CopyItems();
        void DeleteItem(IShellItem item, IntPtr sink);
        void DeleteItems(); void NewItem();
        [PreserveSig] int PerformOperations();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid, out IShellItem item);

    public static Task MoveAsync(IReadOnlyList<string> paths, IntPtr owner)
    {
        var done = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                var op = (IFileOperation)new FileOperation();
                op.SetOperationFlags(0x0004 | 0x0010 | 0x0040 | 0x4000 | 0x00080000);
                if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
                var any = false;
                foreach (var path in paths)
                {
                    try { SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItem).GUID, out var item); op.DeleteItem(item, IntPtr.Zero); any = true; }
                    catch (Exception e) when (e is COMException or System.IO.IOException or UnauthorizedAccessException) { }
                }
                if (any) op.PerformOperations();
                Marshal.ReleaseComObject(op);
                done.SetResult();
            }
            catch (Exception e) { done.SetException(e); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
