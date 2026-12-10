using System.ComponentModel;
using System.Windows;

namespace Wrist_Remote_for_Windows;

/// <summary>
/// Дочернее окно программы (сведения об адаптере, обновления).
/// Показывает его MainWindow.ShowChildWindow: в текущей теме и поверх
/// главного окна, если оно на экране.
/// </summary>
public class ChildWindow : Window
{
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);

        // После закрытия Windows активирует не владельца, а следующее
        // окно по порядку, и главное окно уходит под другие окна.
        // Активируем его сами, пока это окно ещё не закрылось.
        // Спрятанное в трей или свёрнутое главное окно не трогаем.
        if (!e.Cancel &&
            Owner is { IsVisible: true } owner &&
            owner.WindowState != WindowState.Minimized)
        {
            owner.Activate();
        }
    }
}
