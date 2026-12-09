using System;
using System.Windows;

namespace Wrist_Remote_for_Windows
{
    /// <summary>
    /// Результат ручной проверки обновлений. Показывается в окне программы,
    /// а не уведомлением Windows: уведомления могут быть выключены или
    /// скрыты режимом «Не беспокоить».
    /// </summary>
    public partial class UpdateWindow : ChildWindow
    {
        private Uri? _releaseUrl;

        public UpdateWindow()
        {
            InitializeComponent();
        }

        public void ShowResult(UpdateCheckResult result)
        {
            var current = UpdateChecker.CurrentVersion.ToString(3);

            switch (result.Status)
            {
                case UpdateCheckStatus.UpdateAvailable:
                    MessageText.Text =
                        $"Version {result.LatestVersion!.ToString(3)} is available. " +
                        $"You have version {current}.";

                    _releaseUrl = result.ReleaseUrl;

                    DownloadButton.Visibility = Visibility.Visible;
                    DownloadButton.IsDefault = true;
                    CloseButton.IsDefault = false;
                    CloseButton.Content = "Later";
                    break;

                case UpdateCheckStatus.UpToDate:
                    MessageText.Text = $"You have the latest version ({current}).";
                    break;

                default:
                    MessageText.Text =
                        "Unable to check for updates. " +
                        "Check your internet connection and try again later.";
                    break;
            }
        }

        private void DownloadButton_Click(object sender, RoutedEventArgs e)
        {
            if (_releaseUrl != null)
                UpdateChecker.OpenReleasePage(_releaseUrl);

            Close();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
