using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace ContextConvert.Worker;

internal static class OriginalFiles
{
    private const string Key = @"HKEY_CURRENT_USER\Software\Bigbee Solutions\ContextConvert";
    private const string Preference = "RecycleOriginals";
    public static bool Enabled => Registry.GetValue(Key, Preference, 0) is 1;

    public static void ShowSettings()
    {
        using var form = new Form
        {
            Text = "ContextConvert settings",
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath),
            Font = new Font("Segoe UI", 10),
            AutoScaleMode = AutoScaleMode.Font,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false, MinimizeBox = false,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        var layout = new TableLayoutPanel
        {
            ColumnCount = 1, AutoSize = true, Padding = new Padding(18), Dock = DockStyle.Fill
        };
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(460, 0), Padding = new Padding(0, 0, 0, 14),
            Text = "In File Explorer, right-click one or more files, choose ContextConvert, then choose an output format."
        });
        var recycle = new CheckBox
        {
            AutoSize = true, Checked = Enabled,
            Text = "Move originals to the Recycle Bin after conversion"
        };
        layout.Controls.Add(recycle);
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(460, 0), Padding = new Padding(20, 2, 0, 18),
            Text = "Applies to future conversions. Each original moves only after its output is saved. Compression and audio extraction always keep originals."
        });
        var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
        var save = new Button { Text = "Save", AutoSize = true, MinimumSize = new Size(90, 32) };
        var cancel = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(90, 32), DialogResult = DialogResult.Cancel };
        save.Click += (_, _) =>
        {
            try
            {
                Registry.SetValue(Key, Preference, recycle.Checked ? 1 : 0);
                form.DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                MessageBox.Show(form, ex.Message, "Could not save settings", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        buttons.Controls.AddRange([save, cancel]);
        layout.Controls.Add(buttons);
        form.Controls.Add(layout);
        form.AcceptButton = save;
        form.CancelButton = cancel;
        form.ShowDialog();
    }

    // Called on the Windows Forms STA. Never fall back to File.Delete.
    internal static void Recycle(string path)
    {
        if (new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed ||
            !File.Exists(path) || new FileInfo(path).LinkTarget != null)
            throw new IOException("Recycling requires a regular file on a local fixed drive.");

        var itemId = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(path, IntPtr.Zero, ref itemId, out var item);
        try
        {
            var op = (IFileOperation)new FileOperation();
            try
            {
                const uint recycleOnDelete = 0x80000, warnPermanent = 0x4000,
                    noConfirmation = 0x10, silent = 0x4, noErrorUI = 0x400;
                op.SetOperationFlags(recycleOnDelete | warnPermanent | noConfirmation | silent | noErrorUI);
                op.DeleteItem(item, IntPtr.Zero);
                op.PerformOperations();
                op.GetAnyOperationsAborted(out var aborted);
                if (aborted || File.Exists(path))
                    throw new IOException("Windows did not complete the move.");
            }
            finally { Marshal.ReleaseComObject(op); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr context,
        ref Guid id, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("3AD05575-8857-4850-9277-11B85BDB8E09")]
    private class FileOperation { }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem { }

    // Unused slots retain the order of the Windows SDK IFileOperation vtable.
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise();
        void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage();
        void SetProgressDialog();
        void SetProperties();
        void SetOwnerWindow();
        void ApplyPropertiesToItem();
        void ApplyPropertiesToItems();
        void RenameItem();
        void RenameItems();
        void MoveItem();
        void MoveItems();
        void CopyItem();
        void CopyItems();
        void DeleteItem(IShellItem item, IntPtr sink);
        void DeleteItems();
        void NewItem();
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}

