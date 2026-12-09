using Wrist_Remote_for_Windows.Bluetooth;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;

namespace Wrist_Remote_for_Windows
{
    /// <summary>
    /// Окно со сведениями о Bluetooth-адаптере и кнопкой «Copy»,
    /// чтобы пользователь мог прислать их, если сервер не работает.
    /// </summary>
    public partial class BluetoothInfoWindow : ChildWindow
    {
        private readonly BluetoothMouseServer _server;

        public BluetoothInfoWindow(BluetoothMouseServer server)
        {
            InitializeComponent();

            _server = server;
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                InfoText.Text = await BluetoothInfo.GetReportAsync(_server);
                CopyButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                InfoText.Text = $"Unable to collect Bluetooth info: {ex.Message}";
            }
        }

        private async void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(InfoText.Text);
                CopyButton.Content = "Copied";
            }
            catch (Exception ex)
            {
                // Буфер обмена может быть занят другой программой.
                Debug.WriteLine($"Clipboard error: {ex.Message}");
                CopyButton.Content = "Copy failed";
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
            CopyButton.Content = "Copy";
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
