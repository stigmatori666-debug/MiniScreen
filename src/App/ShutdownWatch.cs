using System;
using System.Windows.Forms;

namespace MiniScreen.App;

/// <summary>
/// Невидимое окно, которому Windows сообщает о выключении, перезагрузке и выходе из системы.
/// Пока обработчик не вернулся, Windows ждёт (около пяти секунд).
/// </summary>
public sealed class ShutdownWatch : NativeWindow
{
    private const int EndSession = 0x0016;
    private readonly Action _ending;

    public ShutdownWatch(Action ending)
    {
        _ending = ending;
        CreateHandle(new CreateParams { Caption = "MiniScreen" });
    }

    protected override void WndProc(ref Message m)
    {
        // Установщик тем же сообщением просит только закрыться (ENDSESSION_CLOSEAPP): тогда не прощаемся.
        if (m.Msg == EndSession && m.WParam != IntPtr.Zero && (m.LParam.ToInt64() & 1) == 0)
        {
            try { _ending(); }
            catch (Exception e) { Console.Error.WriteLine($"Прощание: {e.Message}"); }
        }
        base.WndProc(ref m);
    }
}
