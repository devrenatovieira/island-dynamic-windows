// SPDX-License-Identifier: GPL-3.0-or-later
// Clipboard history (like the Linux version, and like Win+V): the last copies,
// kept only in memory. A message-only window gets WM_CLIPBOARDUPDATE for every
// copy and reads the content right then, with plain Win32 calls: no OLE, so a
// clipboard held by another app never blocks the UI thread; we just try again
// a few times. Copies a password manager flags as secret are never read.
// Picking an item puts it back on the clipboard and, if wanted, pastes it into
// the app you were using.

using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Island.Core;

namespace Island.App.Services;

public sealed class ClipboardService : IIslandService
{
    public const string TabId = "clipboard";
    const int HotkeyId = 0x434C; // "CL"
    const int MaxRetries = 5;
    static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(80);
    static readonly TimeSpan PasteDelay = TimeSpan.FromMilliseconds(140);

    static ClipboardService? _hooked; // the WinEvent callback is static

    readonly DispatcherTimer _retry = new() { Interval = RetryDelay };
    readonly uint _excludeFormat = Native.RegisterClipboardFormat(ClipHistory.ExcludeFormat);
    readonly uint _historyFormat = Native.RegisterClipboardFormat(ClipHistory.HistoryFormat);
    readonly uint _ignoreFormat = Native.RegisterClipboardFormat(ClipHistory.ViewerIgnoreFormat);
    readonly uint _pngFormat = Native.RegisterClipboardFormat("PNG");
    IIslandHost? _host;
    HwndSource? _window;
    bool _listening;
    bool _hotkey;
    IntPtr _hook;
    IntPtr _target;
    int _retries;
    uint _lastSeq;
    bool _selfSet;
    List<ClipItem> _items = new();

    /// <summary>Newest first.</summary>
    public IReadOnlyList<ClipItem> Items => _items;

    /// <summary>The history changed (UI thread).</summary>
    public event Action? Changed;

    public bool Enabled => _host?.Settings.EnableClipboard ?? false;

    public void Start(IIslandHost host)
    {
        _host = host;
        _window = new HwndSource(new HwndSourceParameters("IlhaDinamica.Clipboard")
        {
            ParentWindow = Native.HWND_MESSAGE,
            WindowStyle = 0,
        });
        _window.AddHook(WndProc);
        _retry.Tick += (_, _) =>
        {
            _retry.Stop();
            Read();
        };
        host.Store.Changed += _ => host.Dispatcher.BeginInvoke(Apply);
        Apply();
    }

    /// <summary>Listen, hot key and foreground tracking follow the settings.</summary>
    void Apply()
    {
        if (_host is null || _window is null)
            return;
        var s = _host.Settings;
        var hwnd = _window.Handle;
        if (s.EnableClipboard && !_listening)
        {
            _listening = Native.AddClipboardFormatListener(hwnd);
            if (!_listening)
                Log.Error($"clipboard listener failed: {Marshal.GetLastPInvokeError()}");
            _lastSeq = Native.GetClipboardSequenceNumber(); // what was copied before is not history
        }
        else if (!s.EnableClipboard && _listening)
        {
            Native.RemoveClipboardFormatListener(hwnd);
            _listening = false;
            _retry.Stop();
            Clear();
        }

        var wantKey = s.EnableClipboard && s.ClipboardShortcut;
        if (wantKey && !_hotkey)
        {
            _hotkey = Native.RegisterHotKey(hwnd, HotkeyId, Native.MOD_WIN | Native.MOD_ALT | Native.MOD_NOREPEAT, Native.VK_V);
            if (!_hotkey)
                Log.Error("clipboard: Win+Alt+V is taken by another app");
        }
        else if (!wantKey && _hotkey)
        {
            Native.UnregisterHotKey(hwnd, HotkeyId);
            _hotkey = false;
        }

        SetForegroundTracking(s.EnableClipboard && s.ClipboardPasteOnSelect);

        var keep = _items.Where(i => s.ClipboardImages || i.Kind != ClipKind.Image).Take(Math.Max(1, s.ClipboardMaxItems)).ToList();
        if (keep.Count != _items.Count)
        {
            _items = keep;
            Changed?.Invoke();
        }
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_CLIPBOARDUPDATE)
        {
            _retries = 0;
            _retry.Stop();
            Read();
            handled = true;
        }
        else if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            Open();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ------------------------------------------------------------- reading ---

    /// <summary>What a read found: nothing to keep, try again later, or an item.</summary>
    enum ReadResult { Skip, Busy, Done }

    void Read()
    {
        if (!Enabled || _window is null)
            return;
        var seq = Native.GetClipboardSequenceNumber();
        if (seq == _lastSeq && _retries == 0)
            return;
        // secrets are known by format alone: no need to open the clipboard
        if (Native.IsClipboardFormatAvailable(_excludeFormat) || Native.IsClipboardFormatAvailable(_ignoreFormat))
        {
            _lastSeq = seq;
            _selfSet = false;
            return;
        }
        ClipItem? item = null;
        ReadResult result;
        try
        {
            result = ReadOpen(out item);
        }
        catch (Exception e) when (e is COMException or ExternalException or OutOfMemoryException or ArgumentException or OverflowException)
        {
            Log.Error("clipboard read", e);
            result = ReadResult.Skip;
        }
        if (result == ReadResult.Busy)
        {
            // another app holds the clipboard: try again shortly, then give up
            if (++_retries <= MaxRetries)
                _retry.Start();
            return;
        }
        _lastSeq = seq;
        _retries = 0;
        var self = _selfSet;
        _selfSet = false;
        if (result == ReadResult.Done && item is not null)
            Add(item, self);
    }

    ReadResult ReadOpen(out ClipItem? item)
    {
        item = null;
        if (!Native.OpenClipboard(_window!.Handle))
            return ReadResult.Busy;
        try
        {
            uint? canInclude = null;
            if (Native.IsClipboardFormatAvailable(_historyFormat) && ReadBytes(_historyFormat, 4) is { Length: >= 4 } dword)
                canInclude = BitConverter.ToUInt32(dword, 0);
            if (ClipHistory.IsSecret([], canInclude))
                return ReadResult.Skip;

            if (Native.IsClipboardFormatAvailable(Native.CF_HDROP))
            {
                var files = ReadFiles();
                if (files.Count == 0)
                    return ReadResult.Skip;
                item = ClipItem.FromFiles(files);
                return ReadResult.Done;
            }
            // text first: Office and browsers put a picture of the cells or the page next to the text
            if (Native.IsClipboardFormatAvailable(Native.CF_UNICODETEXT))
            {
                var text = ReadText();
                if (!ClipHistory.Keep(text))
                    return ReadResult.Skip;
                item = ClipItem.FromText(text!);
                return ReadResult.Done;
            }
            if (_host!.Settings.ClipboardImages)
            {
                // PNG keeps transparency; CF_DIB is there for every image (Windows makes it up)
                var image = Native.IsClipboardFormatAvailable(_pngFormat)
                    ? ReadBytes(_pngFormat, ClipHistory.MaxImage)
                    : Native.IsClipboardFormatAvailable(Native.CF_DIB) ? DibToBmp(ReadBytes(Native.CF_DIB, ClipHistory.MaxImage)) : null;
                if (image is not null)
                {
                    item = ClipItem.FromImage(image);
                    return ReadResult.Done;
                }
            }
            return ReadResult.Skip;
        }
        finally
        {
            Native.CloseClipboard();
        }
    }

    /// <summary>The bytes of a clipboard format; null when missing or bigger than <paramref name="max"/>.</summary>
    static byte[]? ReadBytes(uint format, int max)
    {
        var handle = Native.GetClipboardData(format);
        if (handle == IntPtr.Zero)
            return null;
        var size = Native.GlobalSize(handle);
        if (size == 0 || size > (nuint)max)
            return null;
        var ptr = Native.GlobalLock(handle);
        if (ptr == IntPtr.Zero)
            return null;
        try
        {
            var bytes = new byte[(int)size];
            Marshal.Copy(ptr, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            Native.GlobalUnlock(handle);
        }
    }

    static string? ReadText()
    {
        var bytes = ReadBytes(Native.CF_UNICODETEXT, (ClipHistory.MaxText + 1) * 2);
        if (bytes is null)
            return null;
        var text = System.Text.Encoding.Unicode.GetString(bytes);
        var end = text.IndexOf('\0');
        return end >= 0 ? text[..end] : text;
    }

    static List<string> ReadFiles()
    {
        var drop = Native.GetClipboardData(Native.CF_HDROP);
        var files = new List<string>();
        if (drop == IntPtr.Zero)
            return files;
        var count = Native.DragQueryFile(drop, 0xFFFFFFFF, null, 0);
        for (uint i = 0; i < count && i < 1000; i++)
        {
            var len = Native.DragQueryFile(drop, i, null, 0);
            if (len == 0 || len > 32767)
                continue;
            var buf = new char[len + 1];
            if (Native.DragQueryFile(drop, i, buf, len + 1) > 0)
                files.Add(new string(buf, 0, (int)len));
        }
        return files;
    }

    /// <summary>A CF_DIB (header + pixels) as a .bmp file a decoder can read.</summary>
    static byte[]? DibToBmp(byte[]? dib)
    {
        if (dib is null || dib.Length < 40)
            return null;
        var headerSize = BitConverter.ToInt32(dib, 0);
        if (headerSize < 40 || headerSize > dib.Length)
            return null;
        int bits = BitConverter.ToUInt16(dib, 14);
        var compression = BitConverter.ToUInt32(dib, 16);
        var used = BitConverter.ToUInt32(dib, 32);
        var colors = used != 0 ? (long)used : bits <= 8 ? 1L << bits : 0;
        var masks = headerSize == 40 && compression == 3 /* BI_BITFIELDS */ ? 12 : 0;
        var offset = 14 + headerSize + masks + colors * 4;
        if (offset > 14 + dib.Length)
            return null;
        var bmp = new byte[14 + dib.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.TryWriteBytes(bmp.AsSpan(2), bmp.Length);
        BitConverter.TryWriteBytes(bmp.AsSpan(10), (int)offset);
        dib.CopyTo(bmp, 14);
        return bmp;
    }

    /// <summary>A small preview; null when the image cannot be decoded (then it is not kept).</summary>
    static BitmapSource? Thumbnail(byte[] bytes)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.DecodePixelHeight = 112;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or InvalidOperationException or FileFormatException or COMException)
        {
            Log.Error("clipboard image", e);
            return null;
        }
    }

    void Add(ClipItem item, bool self)
    {
        if (_host is not { } host)
            return;
        if (item.Kind == ClipKind.Image)
        {
            // reuse the preview of the same image already in the list
            item.Thumbnail = _items.FirstOrDefault(i => i.Key == item.Key)?.Thumbnail ?? Thumbnail(item.ImageBytes!);
            if (item.Thumbnail is null)
                return;
        }
        _items = ClipHistory.Push(_items, item, host.Settings.ClipboardMaxItems);
        Changed?.Invoke();
        if (!self && host.Settings.ClipboardCopyToast)
        {
            host.Toast(new Toast
            {
                Id = "clipboard",
                Glyph = "",
                Title = L.T("Copiado"),
                Subtitle = ClipHistory.Describe(item),
                Duration = TimeSpan.FromMilliseconds(1500),
                Tab = TabId,
            });
        }
    }

    // ------------------------------------------------------------ commands ---

    public void Remove(ClipItem item)
    {
        _items = _items.Where(i => i != item).ToList();
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_items.Count == 0)
            return;
        _items = new();
        Changed?.Invoke();
    }

    /// <summary>Win+Alt+V: the island on the history, or closed again.</summary>
    public void Open()
    {
        if (!Enabled || _host is not { } host)
            return;
        if (host.Expanded)
        {
            host.Collapse();
            return;
        }
        RememberForeground(Native.GetForegroundWindow());
        host.Expand(TabId);
    }

    /// <summary>Back on the clipboard and, if wanted, pasted into the app you were using.</summary>
    public void Pick(ClipItem item)
    {
        if (_host is not { } host)
            return;
        if (!Put(item))
        {
            host.Toast(new Toast
            {
                Glyph = "",
                Title = L.T("Não foi possível copiar"),
                Subtitle = L.T("Outro app está usando a área de transferência"),
                Accent = "#ff453a",
            });
            return;
        }
        var target = _target;
        host.Collapse();
        if (target == IntPtr.Zero || !host.Settings.ClipboardPasteOnSelect)
            return;
        Later(PasteDelay, () =>
        {
            if (!Native.IsWindow(target)) // closed meanwhile
                return;
            Native.SetForegroundWindow(target);
            Later(PasteDelay, () =>
            {
                if (Native.GetForegroundWindow() == target)
                    SendPaste();
            });
        });
    }

    bool Put(ClipItem item)
    {
        _selfSet = true;
        try
        {
            switch (item.Kind)
            {
                case ClipKind.Text:
                    Clipboard.SetText(item.Text, TextDataFormat.UnicodeText);
                    break;
                case ClipKind.Image:
                    var frame = BitmapFrame.Create(new MemoryStream(item.ImageBytes!), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    Clipboard.SetImage(frame);
                    break;
                default:
                    var list = new StringCollection();
                    list.AddRange(item.Files.ToArray());
                    Clipboard.SetFileDropList(list);
                    break;
            }
            return true;
        }
        catch (Exception e) when (e is COMException or ExternalException or NotSupportedException or IOException or ArgumentException or FileFormatException)
        {
            _selfSet = false;
            Log.Error("clipboard put", e);
            return false;
        }
    }

    /// <summary>Open a copied file with its app, or several in their folder.</summary>
    public bool OpenFiles(ClipItem item)
    {
        if (item.Files.Count == 0)
            return false;
        try
        {
            var path = item.Files.Count == 1 ? item.Files[0] : Path.GetDirectoryName(item.Files[0]) ?? item.Files[0];
            if (!File.Exists(path) && !Directory.Exists(path))
                return false;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            _host?.Collapse();
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Error("clipboard open", e);
            return false;
        }
    }

    static void SendPaste()
    {
        Native.keybd_event(Native.VK_CONTROL, 0, 0, UIntPtr.Zero);
        Native.keybd_event(Native.VK_V, 0, 0, UIntPtr.Zero);
        Native.keybd_event(Native.VK_V, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
        Native.keybd_event(Native.VK_CONTROL, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    static void Later(TimeSpan delay, Action a)
    {
        var t = new DispatcherTimer { Interval = delay };
        t.Tick += (_, _) =>
        {
            t.Stop();
            a();
        };
        t.Start();
    }

    // ----------------------------------------------- the app to paste into ---

    /// <summary>
    /// The island takes focus when it opens, so the last window of another app
    /// that had focus is remembered as it changes (an event, not polling).
    /// </summary>
    unsafe void SetForegroundTracking(bool on)
    {
        if (on && _hook == IntPtr.Zero)
        {
            _hooked = this;
            _hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                &OnForeground, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
            RememberForeground(Native.GetForegroundWindow());
        }
        else if (!on && _hook != IntPtr.Zero)
        {
            Native.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
            _hooked = null;
            _target = IntPtr.Zero;
        }
    }

    [UnmanagedCallersOnly]
    static void OnForeground(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            _hooked?.RememberForeground(hwnd);
        }
        catch (Exception e)
        {
            // an exception must never cross back into native code
            Log.Error("clipboard foreground", e);
        }
    }

    void RememberForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid != (uint)Environment.ProcessId)
            _target = hwnd;
    }

    public void Dispose()
    {
        _retry.Stop();
        SetForegroundTracking(false);
        if (_window is not null)
        {
            if (_listening)
                Native.RemoveClipboardFormatListener(_window.Handle);
            if (_hotkey)
                Native.UnregisterHotKey(_window.Handle, HotkeyId);
            _window.RemoveHook(WndProc);
            _window.Dispose();
            _window = null;
        }
        _listening = _hotkey = false;
        _items = new();
    }
}
