using System.Configuration;
using System.Data;
using System.Diagnostics;
using System.Windows;

namespace Wrist_Remote_for_Windows
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // До создания главного окна: оно читает настройки в конструкторе.
            UpgradeSettings();
            base.OnStartup(e);
        }

        // Настройки пользователя лежат в папке своей версии программы
        // (%LOCALAPPDATA%\Wrist_Remote_for_Windows\<exe>_Path_<хеш>\<версия>\user.config),
        // поэтому новая версия начинает с настроек по умолчанию. При первом
        // запуске новой версии переносим их из самой новой из предыдущих версий.
        // Хеш считается от пути к exe, так что перенос работает, только если
        // новую версию положили в ту же папку, что и старую.
        private static void UpgradeSettings()
        {
            var settings = Wrist_Remote_for_Windows.Properties.Settings.Default;

            try
            {
                if (!settings.UpgradeRequired)
                    return;

                // Upgrade копирует и UpgradeRequired: у версий без этой
                // настройки она остаётся True, поэтому сбрасываем её после.
                settings.Upgrade();
                settings.UpgradeRequired = false;
                settings.Save();
            }
            catch (ConfigurationException ex)
            {
                // Испорченный user.config старой версии не должен мешать запуску.
                Debug.WriteLine($"Settings upgrade failed: {ex.Message}");
            }
        }
    }

}
