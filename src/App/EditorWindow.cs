using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MiniScreen.App;

/// <summary>
/// Своё окно программы: та же страница, что и в браузере, на движке WebView2 из Windows. Закрытое окно
/// уничтожается целиком и не занимает ни памяти, ни процессора; программа остаётся у часов.
/// </summary>
public sealed class EditorWindow : Form
{
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);

    private static EditorWindow? _open;
    private readonly WebView2 _view = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(17, 19, 24) };

    private EditorWindow(Icon icon)
    {
        Text = "Мини-PC Монитор";
        Icon = icon;
        BackColor = _view.DefaultBackgroundColor;
        var area = Screen.PrimaryScreen!.WorkingArea; // всегда на основном мониторе, не на виртуальном
        Size = new Size(area.Width * 3 / 4, area.Height * 5 / 6);
        StartPosition = FormStartPosition.Manual;
        Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
        Controls.Add(_view);
    }

    /// <summary>Открывает окно или поднимает уже открытое. Вызывать из потока значка у часов.</summary>
    public static void Open(string url, string userData, Icon icon)
    {
        if (_open is { IsDisposed: false })
        {
            if (_open.WindowState == FormWindowState.Minimized) _open.WindowState = FormWindowState.Normal;
            _open.Raise();
            _open.Show(url);
            return;
        }
        _open = new EditorWindow(icon);
        _open.Show();
        _open.Raise();
        _open.Load(url, userData);
    }

    // Уже открытое окно переводим на нужное место (адрес с «#»).
    private void Show(string url)
    {
        if (!url.Contains('#') || _view.CoreWebView2 is null) return;
        _view.Focus();
        _view.CoreWebView2.Navigate(url);
    }

    // Windows не всегда даёт фоновой программе выйти вперёд: на мгновение делаем окно «поверх всех».
    private void Raise()
    {
        TopMost = true;
        TopMost = false;
        SetForegroundWindow(Handle);
    }

    private async void Load(string url, string userData)
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.GetFullPath(userData));
            await _view.EnsureCoreWebView2Async(environment);
            // Чужие ссылки открываются в обычном браузере.
            _view.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
            };
            _view.CoreWebView2.Navigate(url);
            _view.Focus();
        }
        catch (Exception e)
        {
            // Без WebView2 остаётся прежний путь: страница в браузере.
            if (IsDisposed) return;
            Console.Error.WriteLine($"Своё окно не открылось: {e.Message}");
            Close();
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
}
