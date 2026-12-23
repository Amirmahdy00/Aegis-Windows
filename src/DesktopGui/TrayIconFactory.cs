using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Aegis.DesktopGui;

public enum TrayBadgeState
{
    Inactive = 0,
    DegradedFailClosed = 1,
    ActiveHealthy = 2
}

/// <summary>
/// Pure System.Drawing shield icon factory for the visible notification-area tray icon.
/// Immediately destroys the native HICON returned by Bitmap.GetHicon() after cloning to prevent GDI handle leaks.
/// </summary>
public static class TrayIconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Color GetStateColor(TrayBadgeState state) => state switch
    {
        TrayBadgeState.ActiveHealthy => Color.ForestGreen,
        TrayBadgeState.DegradedFailClosed => Color.DarkOrange,
        _ => Color.SlateGray
    };

    public static Icon CreateShieldIcon(TrayBadgeState state)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            var points = new Point[]
            {
                new(16, 2),
                new(28, 7),
                new(26, 19),
                new(16, 30),
                new(6, 19),
                new(4, 7)
            };

            using var fill = new SolidBrush(GetStateColor(state));
            using var border = new Pen(Color.White, 2f);
            g.FillPolygon(fill, points);
            g.DrawPolygon(border, points);
        }

        var hIcon = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
