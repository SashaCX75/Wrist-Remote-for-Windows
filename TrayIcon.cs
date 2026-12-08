using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Wrist_Remote_for_Windows;

/// <summary>
/// Значок приложения в области уведомлений (трее).
/// Сам значок — WinForms NotifyIcon, а меню по правому клику — обычное
/// WPF-меню, чтобы оно подхватывало тёмную и светлую темы.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Drawing.Icon _icon;
    private readonly ContextMenu _menu;

    /// <summary>
    /// Щелчок левой кнопкой по значку.
    /// </summary>
    public event EventHandler? Click;

    public TrayIcon(string text, Uri iconUri, ContextMenu menu)
    {
        _menu = menu;
        _menu.Placement = PlacementMode.MousePoint;
        _menu.Opened += Menu_Opened;

        _icon = LoadIcon(iconUri);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = text,
            Visible = true
        };

        _notifyIcon.MouseClick += NotifyIcon_MouseClick;
    }

    /// <summary>
    /// Подсказка при наведении на значок.
    /// </summary>
    public string Text
    {
        get => _notifyIcon.Text;
        // NotifyIcon не принимает текст длиннее 127 символов.
        set => _notifyIcon.Text = value.Length > 127 ? value[..127] : value;
    }

    private void NotifyIcon_MouseClick(object? sender, Forms.MouseEventArgs e)
    {
        switch (e.Button)
        {
            case Forms.MouseButtons.Left:
                Click?.Invoke(this, EventArgs.Empty);
                break;

            case Forms.MouseButtons.Right:
                _menu.IsOpen = true;
                break;
        }
    }

    private void Menu_Opened(object sender, RoutedEventArgs e)
    {
        // Меню закрывается по щелчку мимо него, только если приложение
        // активно, а окно в этот момент обычно спрятано.
        if (PresentationSource.FromVisual(_menu) is HwndSource source)
            SetForegroundWindow(source.Handle);
    }

    /// <summary>
    /// Делает значок нужного для трея размера из картинки в ресурсах.
    /// </summary>
    private static Drawing.Icon LoadIcon(Uri uri)
    {
        var resource = Application.GetResourceStream(uri)
            ?? throw new InvalidOperationException($"Resource not found: {uri}");

        using var stream = resource.Stream;
        using var source = new Drawing.Bitmap(stream);

        // Размер маленького значка с учётом масштаба экрана (16 px при 100 %).
        var size = Forms.SystemInformation.SmallIconSize;

        using var bitmap = new Drawing.Bitmap(
            size.Width,
            size.Height,
            Drawing.Imaging.PixelFormat.Format32bppArgb);

        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.InterpolationMode =
                Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode =
                Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            graphics.SmoothingMode =
                Drawing.Drawing2D.SmoothingMode.HighQuality;

            graphics.DrawImage(source, 0, 0, size.Width, size.Height);
        }

        // Icon.FromHandle не владеет дескриптором, поэтому берём копию,
        // а исходный дескриптор освобождаем сами.
        IntPtr handle = bitmap.GetHicon();

        try
        {
            using var temporary = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public void Dispose()
    {
        _menu.Opened -= Menu_Opened;
        _menu.IsOpen = false;

        // Иначе значок остаётся в трее, пока на него не наведут курсор.
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
