using Microsoft.Win32.SafeHandles;

using System.IO;
using System.Runtime.InteropServices;

namespace CryptoBook.Services;

internal interface IWorkspaceChangeNotification: IDisposable
{
    bool IsUnchanged { get; }
}

/// <summary>Однократный сигнал об изменении дерева. Проверяется без ожидания.</summary>
internal sealed class WorkspaceChangeNotification: SafeHandleZeroOrMinusOneIsInvalid, IWorkspaceChangeNotification
{
    private const uint WaitTimeout = 0x102;
    private const NotifyFilters Changes = NotifyFilters.FileName | NotifyFilters.DirectoryName |
        NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes | NotifyFilters.Security;

    private WorkspaceChangeNotification() : base(ownsHandle: true) { }

    public static WorkspaceChangeNotification Watch(string root) =>
        FindFirstChangeNotificationW(root, true, Changes);

    // При недоступном наблюдении или ошибке ожидания нужна полная сверка.
    public bool IsUnchanged => !IsInvalid && WaitForSingleObject(this, 0) == WaitTimeout;

    protected override bool ReleaseHandle() => FindCloseChangeNotification(handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern WorkspaceChangeNotification FindFirstChangeNotificationW(
        string path, bool watchSubtree, NotifyFilters filters);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(WorkspaceChangeNotification notification, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool FindCloseChangeNotification(IntPtr notification);
}
