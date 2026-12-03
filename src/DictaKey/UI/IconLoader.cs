using System.Buffers.Binary;
using DictaKey.Diagnostics;
using DictaKey.Native;

namespace DictaKey.UI;

/// <summary>Loads icons embedded as resources (Assets\*.ico), picking the image that best fits the tray size.</summary>
internal static unsafe class IconLoader
{
    /// <summary>Returns an HICON (caller destroys it) or a stock icon if loading fails.</summary>
    public static nint LoadTrayIcon(string name)
    {
        int size = User32.GetSystemMetrics(User32.SM_CXSMICON);
        if (size <= 0)
        {
            size = 16;
        }

        try
        {
            using Stream? stream = typeof(IconLoader).Assembly.GetManifestResourceStream($"DictaKey.Assets.{name}.ico");
            if (stream is null)
            {
                Log.Warn($"Icon resource '{name}' not found");
                return User32.LoadIconW(0, User32.IDI_APPLICATION);
            }

            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            nint icon = FromIco(data, size);
            if (icon != 0)
            {
                return icon;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Could not load icon '{name}'", ex);
        }

        return User32.LoadIconW(0, User32.IDI_APPLICATION);
    }

    /// <summary>Destroys an icon created by <see cref="LoadTrayIcon"/> (stock icons are ignored by Windows).</summary>
    public static void Destroy(nint icon)
    {
        if (icon != 0)
        {
            User32.DestroyIcon(icon);
        }
    }

    private static nint FromIco(byte[] ico, int size)
    {
        ReadOnlySpan<byte> span = ico;
        if (span.Length < 6 || BinaryPrimitives.ReadUInt16LittleEndian(span[2..]) != 1)
        {
            return 0;
        }

        int count = BinaryPrimitives.ReadUInt16LittleEndian(span[4..]);

        // Smallest image at least as large as wanted, otherwise the largest one.
        int best = -1, bestWidth = 0;
        for (int i = 0; i < count; i++)
        {
            int entry = 6 + 16 * i;
            if (entry + 16 > span.Length)
            {
                return 0;
            }

            int width = span[entry] == 0 ? 256 : span[entry];
            bool better = best < 0 ||
                          (width >= size && (bestWidth < size || width < bestWidth)) ||
                          (width < size && bestWidth < size && width > bestWidth);
            if (better)
            {
                best = i;
                bestWidth = width;
            }
        }

        if (best < 0)
        {
            return 0;
        }

        int e = 6 + 16 * best;
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(span[(e + 8)..]);
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(span[(e + 12)..]);
        if (offset + (ulong)length > (ulong)span.Length)
        {
            return 0;
        }

        fixed (byte* p = &ico[offset])
        {
            return User32.CreateIconFromResourceEx(p, length, true, 0x00030000, size, size, User32.LR_DEFAULTCOLOR);
        }
    }
}
