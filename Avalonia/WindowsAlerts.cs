using System.Runtime.InteropServices;

namespace ShellyDesk;

internal sealed class WindowsAlerts : IDisposable
{
    private nint host;

    public bool Show(nint window, string title, string message, bool warning)
    {
        if (!OperatingSystem.IsWindows() || window == 0) return false;
        if (host != window)
        {
            Dispose();
            var icon = new Notification(window)
            {
                Flags = 0x02 | 0x04,
                Icon = LoadIcon(0, 32512),
                Tip = "Shelly Desk"
            };
            if (!ShellNotify(0, ref icon)) return false;
            host = window;
        }
        var notice = new Notification(window)
        {
            Flags = 0x10,
            Title = title[..Math.Min(title.Length, 63)],
            Message = message[..Math.Min(message.Length, 255)],
            InfoFlags = warning ? 2u : 1u
        };
        return ShellNotify(1, ref notice);
    }

    public void Dispose()
    {
        if (host == 0) return;
        var item = new Notification(host);
        ShellNotify(2, ref item);
        host = 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Notification
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Message;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid GuidItem;
        public nint BalloonIcon;

        public Notification(nint window)
        {
            Size = (uint)Marshal.SizeOf<Notification>();
            Window = window;
            Id = 1;
            Tip = Message = Title = "";
        }
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool ShellNotify(uint action, ref Notification data);

    [DllImport("user32.dll", EntryPoint = "LoadIconW", ExactSpelling = true)]
    private static extern nint LoadIcon(nint instance, nint name);
}
