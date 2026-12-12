# Shared helper for the test scripts: [Kb]::Key(vk, up) injects one key event, [Kb]::SetForegroundWindow(hwnd).
# Dot-source it from Windows PowerShell 5.1:  . "$PSScriptRoot\lib-keys.ps1"
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Kb {
  [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
  [StructLayout(LayoutKind.Explicit)] struct U { [FieldOffset(0)] public KEYBDINPUT ki; [FieldOffset(0)] public long pad1; [FieldOffset(8)] public long pad2; [FieldOffset(16)] public long pad3; [FieldOffset(24)] public long pad4; } // union must be as big as MOUSEINPUT (32 bytes), or SendInput rejects the call
  [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public U u; }
  [DllImport("user32.dll", SetLastError=true)] static extern uint SendInput(uint n, INPUT[] i, int size);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  public static void Key(ushort vk, bool up) {
    var i = new INPUT[1]; i[0].type = 1; i[0].u.ki.wVk = vk; i[0].u.ki.dwFlags = (uint)((up ? 2 : 0) | (vk == 0x5B ? 1 : 0));
    if (SendInput(1, i, Marshal.SizeOf(typeof(INPUT))) != 1) throw new InvalidOperationException("SendInput failed, error " + Marshal.GetLastWin32Error());
  }
}
'@

