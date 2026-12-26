using System.Runtime.InteropServices;
using LumenSync.Core.Icons;

namespace LumenSync.Hardware.System;

public static class ProceduralIconFactory
{
    public static void EnsureIconFiles(string directory) => LumenSyncIconGenerator.EnsureIconFiles(directory);

    public static IntPtr LoadIconFromFile(string icoPath, int size = 32)
    {
        return LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, size, size, LR_LOADFROMFILE | LR_DEFAULTSIZE);
    }

    public static void DestroyHIcon(IntPtr hIcon)
    {
        if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
    }

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint LR_DEFAULTSIZE = 0x00000040;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
