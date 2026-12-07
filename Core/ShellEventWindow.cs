using System.Runtime.InteropServices;
using static OledSplitTaskbar.Core.NativeMethods;

namespace OledSplitTaskbar.Core;

/// <summary>
/// Hidden TOP-LEVEL window that receives the system broadcasts we care about.
/// It must not be a message-only (HWND_MESSAGE) window: those never receive
/// broadcasts such as WM_DISPLAYCHANGE, WM_SETTINGCHANGE or "TaskbarCreated".
/// </summary>
internal sealed class ShellEventWindow : NativeWindow, IDisposable
{
    private readonly uint _taskbarCreatedMsg;
    private bool _wtsRegistered;

    /// <summary>Display layout, DPI, resume, unlock, Explorer restart, taskbar settings changed.</summary>
    public event Action<string>? EnvironmentChanged;

    /// <summary>Somebody (usually Explorer) changed a work area.</summary>
    public event Action? WorkAreaChanged;

    /// <summary>Logoff / shutdown is happening: restore NOW, we may not get another chance.</summary>
    public event Action? SessionEnding;

    public ShellEventWindow()
    {
        _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");

        CreateHandle(new CreateParams
        {
            Caption = "OledSplitTaskbar.ShellEvents",
            ExStyle = WS_EX_TOOLWINDOW,   // never appears in Alt+Tab
            Style   = 0,                  // not WS_VISIBLE, not WS_CHILD → hidden top-level
        });

        _wtsRegistered = WTSRegisterSessionNotification(Handle, NOTIFY_FOR_THIS_SESSION);
    }

    protected override void WndProc(ref Message m)
    {
        try
        {
            if (_taskbarCreatedMsg != 0 && m.Msg == (int)_taskbarCreatedMsg)
            {
                EnvironmentChanged?.Invoke("TaskbarCreated (Explorer restarted)");
            }
            else switch (m.Msg)
            {
                case WM_DISPLAYCHANGE:
                    EnvironmentChanged?.Invoke("WM_DISPLAYCHANGE");
                    break;

                case WM_DPICHANGED:
                    EnvironmentChanged?.Invoke("WM_DPICHANGED");
                    break;

                case WM_SETTINGCHANGE:
                    if ((uint)m.WParam.ToInt64() == SPI_SETWORKAREA)
                    {
                        WorkAreaChanged?.Invoke();
                    }
                    else
                    {
                        // "TraySettings" = taskbar settings changed (e.g. auto-hide toggled by the user)
                        string? area = m.LParam != IntPtr.Zero ? Marshal.PtrToStringUni(m.LParam) : null;
                        if (area == "TraySettings")
                            EnvironmentChanged?.Invoke("WM_SETTINGCHANGE TraySettings");
                    }
                    break;

                case WM_POWERBROADCAST:
                    int evt = (int)m.WParam.ToInt64();
                    if (evt is PBT_APMRESUMEAUTOMATIC or PBT_APMRESUMESUSPEND)
                        EnvironmentChanged?.Invoke("resume from sleep");
                    break;

                case WM_WTSSESSION_CHANGE:
                    if ((int)m.WParam.ToInt64() == WTS_SESSION_UNLOCK)
                        EnvironmentChanged?.Invoke("session unlocked");
                    break;

                case WM_QUERYENDSESSION:
                    m.Result = new IntPtr(1);
                    return;

                case WM_ENDSESSION:
                    if (m.WParam != IntPtr.Zero)
                        SessionEnding?.Invoke();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"ShellEventWindow handler for msg 0x{m.Msg:X}", ex);
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle == IntPtr.Zero) return;
        if (_wtsRegistered) WTSUnRegisterSessionNotification(Handle);
        _wtsRegistered = false;
        DestroyHandle();
    }
}
