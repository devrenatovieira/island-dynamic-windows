// SPDX-License-Identifier: GPL-3.0-or-later
// The tray icon: open the island, customize it, start with Windows, quit.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Island.Core;

namespace Island.App;

sealed class Tray : IDisposable
{
    readonly NotifyIcon _icon;
    readonly Icon _image;

    public Tray(SettingsStore store, Action open, Action customize, Action quit)
    {
        _image = DrawIcon();
        var autostart = new ToolStripMenuItem(L.T("Iniciar com o Windows")) { Checked = store.Current.StartWithWindows, CheckOnClick = true };
        autostart.CheckedChanged += (_, _) => store.Update(s => s.StartWithWindows = autostart.Checked);
        var menu = new ContextMenuStrip();
        menu.Items.Add(L.T("Ilha Dinâmica"), null, (_, _) => open());
        menu.Items.Add(L.T("Personalizar Ilha"), null, (_, _) => customize());
        menu.Items.Add(autostart);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Sair"), null, (_, _) => quit());
        _icon = new NotifyIcon
        {
            Icon = _image,
            Text = L.T("Ilha Dinâmica"),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) open(); };
    }

    /// <summary>A small black pill with a white dot, drawn so no binary asset is needed.</summary>
    static Icon DrawIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var path = new GraphicsPath();
            var r = new Rectangle(2, 9, 28, 14);
            path.AddArc(r.X, r.Y, r.Height, r.Height, 90, 180);
            path.AddArc(r.Right - r.Height, r.Y, r.Height, r.Height, 270, 180);
            path.CloseFigure();
            g.FillPath(Brushes.Black, path);
            using var edge = new Pen(Color.FromArgb(160, 255, 255, 255), 1.5f);
            g.DrawPath(edge, path);
            g.FillEllipse(Brushes.White, 20, 13, 6, 6);
        }
        var handle = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _image.Dispose();
    }
}
