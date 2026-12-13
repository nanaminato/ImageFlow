using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ImageFlow;

[SupportedOSPlatform("windows")]
internal static class DesktopTray
{
    private const uint TrayMessage = 0x8001;
    private const uint Close = 0x10;
    private const uint Destroy = 2;
    private const uint RightUp = 0x205;
    private const uint DoubleClick = 0x203;
    private const uint Command = 0x111;
    private const int OpenWorkspace = 1;
    private const int ExitProgram = 2;
    private const string Title = "ImageFlow";
    private static readonly WindowProcedure Procedure = HandleMessage;
    private static nint originalProcedure;
    private static uint taskbarCreated;
    private static NotifyIconData icon;
    private static int workspacePort;
    private static readonly bool Chinese = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";

    public static void Open(int port)
    {
        var address = $"http://127.0.0.1:{port}/";
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            MessageBoxW(0, address, Title, 0x40);
        }
    }

    public static void Run(WebApplication app, int port, bool openBrowser)
    {
        workspacePort = port;
        var window = CreateWindowExW(0, "STATIC", "ImageFlow.Tray", 0, 0, 0, 0, 0, 0, 0, 0, 0);
        if (window == 0) throw new Win32Exception();
        var image = ExtractIconW(0, Environment.ProcessPath!, 0);
        try
        {
            originalProcedure = SetWindowLongPtrW(window, -4, Marshal.GetFunctionPointerForDelegate(Procedure));
            if (originalProcedure == 0) throw new Win32Exception();
            taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            icon = new NotifyIconData
            {
                Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = window, Id = 1,
                Flags = 7, Callback = TrayMessage, Image = image, Tip = Title
            };
            if (image <= 1 || !Shell_NotifyIconW(0, ref icon)) throw new Win32Exception();
            using var stopping = app.Lifetime.ApplicationStopping.Register(() => PostMessageW(window, Close, 0, 0));
            if (openBrowser) Open(port);
            while (GetMessageW(out var message, 0, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessageW(ref message);
            }
        }
        finally
        {
            Shell_NotifyIconW(2, ref icon);
            DestroyWindow(window);
            if (image > 1) DestroyIcon(image);
        }
    }

    private static nint HandleMessage(nint window, uint message, nint wParam, nint lParam)
    {
        if (message == taskbarCreated && taskbarCreated != 0) Shell_NotifyIconW(0, ref icon);
        if (message == Destroy) PostQuitMessage(0);
        if (message == Close)
        {
            PostQuitMessage(0);
            return 0;
        }
        if (message == TrayMessage || message == Command)
        {
            var action = message == Command ? (int)wParam : 0;
            if (message == TrayMessage && lParam == DoubleClick) action = OpenWorkspace;
            if (message == TrayMessage && lParam == RightUp) action = ShowMenu(window);
            if (action == OpenWorkspace) Open(workspacePort);
            if (action == ExitProgram) PostQuitMessage(0);
            return 0;
        }
        return CallWindowProcW(originalProcedure, window, message, wParam, lParam);
    }

    private static int ShowMenu(nint window)
    {
        var menu = CreatePopupMenu();
        try
        {
            AppendMenuW(menu, 0, OpenWorkspace, Chinese ? "打开工作区" : "Open workspace");
            AppendMenuW(menu, 0x800, 0, null);
            AppendMenuW(menu, 0, ExitProgram, Chinese ? "退出程序" : "Exit ImageFlow");
            GetCursorPos(out var point);
            SetForegroundWindow(window);
            var selected = TrackPopupMenu(menu, 0x102, point.X, point.Y, 0, window, 0);
            PostMessageW(window, 0, 0, 0);
            return selected;
        }
        finally { DestroyMenu(menu); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Image;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public System.Drawing.Point Point;
        public uint Private;
    }

    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32", SetLastError = true)] private static extern nint SetWindowLongPtrW(nint window, int index, nint proc);
    [DllImport("user32")] private static extern nint CallWindowProcW(nint proc, nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32")] private static extern int GetMessageW(out Message msg, nint window, uint min, uint max);
    [DllImport("user32")] private static extern bool TranslateMessage(ref Message msg);
    [DllImport("user32")] private static extern nint DispatchMessageW(ref Message msg);
    [DllImport("user32")] private static extern void PostQuitMessage(int code);
    [DllImport("user32")] private static extern bool PostMessageW(nint window, uint msg, nint wParam, nint lParam);
    [DllImport("user32")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32")] private static extern bool DestroyIcon(nint image);
    [DllImport("user32")] private static extern nint CreatePopupMenu();
    [DllImport("user32")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, int id, string? text);
    [DllImport("user32")] private static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rect);
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern nint ExtractIconW(nint instance, string file, uint index);
    [DllImport("shell32", SetLastError = true)] private static extern bool Shell_NotifyIconW(uint operation, ref NotifyIconData data);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern int MessageBoxW(nint window, string message, string title, uint flags);
}
