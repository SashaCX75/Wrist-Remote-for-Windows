using Wrist_Remote_for_Windows.Bluetooth;
using Wrist_Remote_for_Windows.Input;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Devices.Bluetooth;

namespace Wrist_Remote_for_Windows
{
    public partial class MainWindow : Window
    {
        private readonly BluetoothMouseServer _server;
        private readonly ContextMenu _trayMenu;
        private readonly TrayIcon _trayIcon;
        private MouseButtons _previousMouseButtons;
        private bool _isDarkTheme = true;
        private bool _minimizeToTray;
        private BluetoothInfoWindow? _bluetoothInfoWindow;
        private UpdateWindow? _updateWindow;

        // Проверка обновлений: первая вскоре после запуска, дальше раз в сутки.
        private static readonly TimeSpan FirstUpdateCheckDelay = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);

        private readonly DispatcherTimer _updateTimer = new();
        private UpdateCheckResult? _availableUpdate;

        // Пункты меню трея, которые меняются по ходу работы.
        private readonly MenuItem _trayStartItem = new() { Header = "Start Bluetooth Server" };
        private readonly MenuItem _trayStopItem = new() { Header = "Stop Bluetooth Server" };
        private readonly MenuItem _trayMinimizeToTrayItem = new() { Header = "Minimize to Tray", IsCheckable = true };
        private readonly MenuItem _trayUpdateItem = new() { Header = "Check for Updates" };

        public MainWindow()
        {
            InitializeComponent();

            _minimizeToTray = Properties.Settings.Default.MinimizeToTray;

            VersionText.Text = $"v{UpdateChecker.CurrentVersion.ToString(3)}";

            // Меню нужно до ApplyTheme(): тема применяется и к нему.
            _trayMenu = CreateTrayMenu();

            _isDarkTheme = Properties.Settings.Default.IsDarkTheme;
            ApplyTheme();

            _trayIcon = new TrayIcon(
                "Wrist Remote",
                new Uri("pack://application:,,,/logo.png"),
                _trayMenu);

            _trayIcon.Click += (_, _) => ShowFromTray();

            // Подсказка значка в трее повторяет статус из окна.
            DependencyPropertyDescriptor
                .FromProperty(TextBlock.TextProperty, typeof(TextBlock))
                .AddValueChanged(StatusText, (_, _) => UpdateTrayText());

            UpdateTrayText();

            _server = new BluetoothMouseServer();

            _server.Started += Server_Started;
            _server.Stopped += Server_Stopped;

            _server.ClientConnected += Server_ClientConnected;
            _server.ClientDisconnected += Server_ClientDisconnected;

            _server.CommandReceived += Server_CommandReceived;

            _server.BluetoothStateChanged += Server_BluetoothStateChanged;
            _server.AdvertisingStopped += Server_AdvertisingStopped;
            _server.AdvertisingRetrying += Server_AdvertisingRetrying;

            StartUpdateChecks();
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            RestoreWindowPosition();
            try
            {
                StatusText.Text = "Checking Bluetooth...";

                var result = await _server.CheckBluetoothAsync();

                if (result != BluetoothCheckResult.Ok)
                {
                    StatusText.Text = BluetoothCheckResultHelper.GetMessage(result);
                    StatusText.Foreground = Brushes.Red;

                    StartButton.IsEnabled = false;
                    StopButton.IsEnabled = true;

                    return;
                }

                StatusText.Text = "Bluetooth ready";
                StatusText.Foreground = Brushes.Goldenrod;
                StartButton.IsEnabled = true;
                StopButton.IsEnabled = false;
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Bluetooth error: {ex.Message}";
                StatusText.Foreground = Brushes.Red;
            }
        }

        private void RestoreWindowPosition()
        {
            var settings = Properties.Settings.Default;

            var workArea = SystemParameters.WorkArea;

            // Восстанавливаем размер и положение окна.
            //Width = settings.WindowWidth;
            //Height = settings.WindowHeight;
            Left = settings.WindowLeft;
            Top = settings.WindowTop;

            // Не позволяем окну полностью оказаться за пределами экрана.

            if (Left + Width < workArea.Left + 50 ||
                Left > workArea.Right - 50)
            {
                Left = workArea.Left + 100;
            }

            if (Top + Height < workArea.Top + 50 ||
                Top > workArea.Bottom - 50)
            {
                Top = workArea.Top + 100;
            }
        }

        private void SaveWindowPosition()
        {
            double left = Left;
            double top = Top;

            // У свёрнутого окна (в том числе спрятанного в трей) обычное
            // положение хранится в RestoreBounds.
            if (WindowState != WindowState.Normal)
            {
                var bounds = RestoreBounds;

                if (bounds.IsEmpty)
                    return;

                left = bounds.Left;
                top = bounds.Top;
            }

            var settings = Properties.Settings.Default;

            settings.WindowLeft = left;
            settings.WindowTop = top;
            //settings.WindowWidth = Width;
            //settings.WindowHeight = Height;

            settings.Save();
        }

        private ContextMenu CreateTrayMenu()
        {
            var showItem = new MenuItem
            {
                Header = "Show Window",
                FontWeight = FontWeights.SemiBold
            };
            showItem.Click += (_, _) => ShowFromTray();

            _trayStartItem.Click += StartButton_Click;
            _trayStopItem.Click += StopButton_Click;

            _trayMinimizeToTrayItem.IsChecked = _minimizeToTray;
            _trayMinimizeToTrayItem.Click += TrayMinimizeToTrayItem_Click;

            var infoItem = new MenuItem { Header = "Bluetooth Info..." };
            infoItem.Click += (_, _) => ShowBluetoothInfo();

            _trayUpdateItem.Click += TrayUpdateItem_Click;

            var exitItem = new MenuItem { Header = "Exit" };
            exitItem.Click += (_, _) => Close();

            var menu = new ContextMenu
            {
                Style = (Style)FindResource("TrayMenuStyle")
            };

            menu.Items.Add(showItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(_trayStartItem);
            menu.Items.Add(_trayStopItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(_trayMinimizeToTrayItem);
            menu.Items.Add(infoItem);
            menu.Items.Add(_trayUpdateItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(exitItem);

            // Start и Stop доступны так же, как одноимённые кнопки в окне.
            menu.Opened += (_, _) =>
            {
                _trayStartItem.IsEnabled = StartButton.IsEnabled;
                _trayStopItem.IsEnabled = StopButton.IsEnabled;
            };

            return menu;
        }

        private void UpdateTrayText()
        {
            var text = "Wrist Remote";

            if (_availableUpdate?.LatestVersion is { } version)
                text += $"\nUpdate available: v{version.ToString(3)}";

            _trayIcon.Text = $"{text}\n{StatusText.Text}";
        }

        private void TrayMinimizeToTrayItem_Click(object sender, RoutedEventArgs e)
        {
            // Галочка у IsCheckable-пункта уже переключилась сама.
            _minimizeToTray = _trayMinimizeToTrayItem.IsChecked;

            Properties.Settings.Default.MinimizeToTray = _minimizeToTray;
            Properties.Settings.Default.Save();

            // Уже свёрнутое окно сразу переносим туда, куда теперь нужно.
            if (WindowState == WindowState.Minimized)
            {
                if (_minimizeToTray)
                    Hide();
                else
                    Show();
            }
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);

            // Скрытое окно пропадает из панели задач, остаётся только значок в трее.
            if (WindowState == WindowState.Minimized && _minimizeToTray)
                Hide();
        }

        private void StartUpdateChecks()
        {
            _updateTimer.Interval = FirstUpdateCheckDelay;

            _updateTimer.Tick += async (_, _) =>
            {
                _updateTimer.Interval = UpdateCheckInterval;
                await CheckForUpdatesAutomaticallyAsync();
            };

            _updateTimer.Start();
        }

        // Проверяет обновления и запоминает найденную версию: пункт меню
        // и подсказка значка показывают её до конца работы программы.
        private async Task<UpdateCheckResult> CheckForUpdatesAsync()
        {
            var result = await UpdateChecker.CheckAsync();

            if (result.Status == UpdateCheckStatus.UpdateAvailable)
            {
                _availableUpdate = result;

                _trayUpdateItem.Header = $"Download v{result.LatestVersion!.ToString(3)}...";
                _trayUpdateItem.FontWeight = FontWeights.SemiBold;

                UpdateTrayText();
            }

            return result;
        }

        // Автоматическая проверка молчит, если обновления нет или GitHub
        // недоступен. О новой версии сообщает тем же окном, что и ручная,
        // причём об одной и той же версии — один раз за запуск.
        // Окно не забирает фокус, чтобы не мешать тому, что пользователь
        // сейчас печатает.
        private async Task CheckForUpdatesAutomaticallyAsync()
        {
            var knownVersion = _availableUpdate?.LatestVersion;

            var result = await CheckForUpdatesAsync();

            if (result.Status != UpdateCheckStatus.UpdateAvailable ||
                result.LatestVersion == knownVersion)
            {
                return;
            }

            var window = _updateWindow ?? OpenUpdateWindow(activate: false);
            window.ShowResult(result);
        }

        private async void TrayUpdateItem_Click(object sender, RoutedEventArgs e)
        {
            // Обновление уже найдено — пункт ведёт на страницу загрузки.
            if (_availableUpdate?.ReleaseUrl is { } url)
            {
                UpdateChecker.OpenReleasePage(url);
                return;
            }

            // Окно уже открыто: проверка идёт или результат на экране.
            if (_updateWindow != null)
            {
                ActivateChildWindow(_updateWindow);
                return;
            }

            var window = OpenUpdateWindow(activate: true);

            var result = await CheckForUpdatesAsync();

            // Окно могли закрыть, пока шла проверка.
            if (_updateWindow == window)
                window.ShowResult(result);
        }

        // Результат проверки показываем в окне программы, а не уведомлением
        // Windows: уведомления могут быть выключены или скрыты режимом
        // «Не беспокоить».
        private UpdateWindow OpenUpdateWindow(bool activate)
        {
            var window = new UpdateWindow();
            window.Closed += (_, _) => _updateWindow = null;

            _updateWindow = window;
            ShowChildWindow(window, activate);

            return window;
        }

        private void ShowBluetoothInfo()
        {
            if (_bluetoothInfoWindow != null)
            {
                ActivateChildWindow(_bluetoothInfoWindow);
                return;
            }

            var window = new BluetoothInfoWindow(_server);
            window.Closed += (_, _) => _bluetoothInfoWindow = null;

            _bluetoothInfoWindow = window;
            ShowChildWindow(window);
        }

        // Показывает дочернее окно в текущей теме: поверх главного окна,
        // если оно на экране, а если спрятано в трей — посреди экрана.
        // activate = false — для окон, которые программа открывает сама:
        // они не забирают фокус, но всё равно появляются поверх других окон.
        private void ShowChildWindow(ChildWindow window, bool activate = true)
        {
            ApplyThemeTo(window);

            if (IsVisible && WindowState == WindowState.Normal)
            {
                window.Owner = this;
                window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            window.ShowActivated = activate;

            if (!activate)
            {
                // Неактивное окно Windows ставит под активное окно другой
                // программы. Ненадолго делаем его «поверх всех»: после снятия
                // флага оно остаётся над обычными окнами, а фокус не забирает.
                window.Topmost = true;
                window.ContentRendered += (_, _) => window.Topmost = false;
            }

            window.Show();
        }

        // Уже открытое дочернее окно выводим вперёд.
        private static void ActivateChildWindow(Window window)
        {
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;

            window.Activate();
        }

        private void ShowFromTray()
        {
            Show();

            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;

            Activate();
        }

        private void ThemeButton_Click(object sender, RoutedEventArgs e)
        {
            _isDarkTheme = !_isDarkTheme;
            ApplyTheme();

            Properties.Settings.Default.IsDarkTheme = _isDarkTheme;
            Properties.Settings.Default.Save();
        }



        private void ApplyTheme()
        {
            ApplyThemeTo(this);

            // Меню трея и дочерние окна не входят в дерево этого окна
            // и не видят его ресурсы, поэтому тема подключается к ним отдельно.
            ApplyThemeTo(_trayMenu);

            foreach (Window window in Application.Current.Windows)
            {
                if (window != this)
                    ApplyThemeTo(window);
            }

            ThemeSunIcon.Visibility = _isDarkTheme
                ? Visibility.Visible
                : Visibility.Collapsed;

            ThemeMoonIcon.Visibility = _isDarkTheme
                ? Visibility.Collapsed
                : Visibility.Visible;

            ThemeButton.ToolTip = _isDarkTheme
                ? "Switch to light theme"
                : "Switch to dark theme";
        }

        private void ApplyThemeTo(FrameworkElement element)
        {
            var themeUri = new Uri(
                _isDarkTheme
                    ? "Themes/DarkTheme.xaml"
                    : "Themes/LightTheme.xaml",
                UriKind.Relative);

            element.Resources.MergedDictionaries.Clear();
            element.Resources.MergedDictionaries.Add(
                new ResourceDictionary { Source = themeUri });
        }


        private void Server_ClientConnected(
        object? sender,
        EventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                StatusText.Text = "Watch connected";
                StatusText.Foreground = Brushes.LimeGreen;
            });
        }


        private void Server_ClientDisconnected(
            object? sender,
            EventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                if (_previousMouseButtons.HasFlag(
                    MouseButtons.Left))
                {
                    WindowsMouse.LeftUp();
                }

                if (_previousMouseButtons.HasFlag(
                    MouseButtons.Right))
                {
                    WindowsMouse.RightUp();
                }

                if (_previousMouseButtons.HasFlag(
                    MouseButtons.Middle))
                {
                    WindowsMouse.MiddleUp();
                }

                _previousMouseButtons = MouseButtons.None;

                StatusText.Text = "Watch disconnected";
            });
        }


        private async void StartButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                Debug.WriteLine( "StartButton_Click");

                StatusText.Text = "Starting BLE server...";
                StatusText.Foreground = Brushes.Goldenrod;

                // Запуск ждёт ответа Windows о рекламе (до нескольких секунд):
                // не даём запустить сервер второй раз за это время.
                StartButton.IsEnabled = false;

                await _server.StartAsync();
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Error: {ex.Message}";
                StatusText.Foreground = Brushes.Red;
                StartButton.IsEnabled = true;
            }
        }


        private void StopButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            Debug.WriteLine( "StopButton_Click");
            _server.Stop();
        }


        private void Server_Started(
            object? sender,
            EventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                if (_server.IsAdvertisementIncomplete)
                {
                    StatusText.Text = "BLE server running, but advertising is incomplete";
                    StatusText.Foreground = Brushes.Goldenrod;
                }
                else
                {
                    StatusText.Text = "BLE server running";
                    StatusText.Foreground = Brushes.LimeGreen;
                }

                StartButton.IsEnabled = false;
                StopButton.IsEnabled = true;
            });
        }


        private void Server_AdvertisingRetrying(
            object? sender,
            int attempt)
        {
            Dispatcher.Invoke(() =>
            {
                StatusText.Text =
                    $"Starting BLE server (attempt {attempt} of " +
                    $"{BluetoothMouseServer.AdvertisingStartAttempts})...";
                StatusText.Foreground = Brushes.Goldenrod;
            });
        }


        private void Server_AdvertisingStopped(
            object? sender,
            BluetoothError error)
        {
            // Сервер уже остановлен (Server_Stopped отработал),
            // уточняем причину в статусе.
            Dispatcher.Invoke(() =>
            {
                StatusText.Text = error == BluetoothError.Success
                    ? "Windows stopped BLE advertising"
                    : $"Windows stopped BLE advertising: {error}";
                StatusText.Foreground = Brushes.Red;
            });
        }


        private void Server_Stopped(
            object? sender,
            EventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                StatusText.Text = "BLE server stopped";
                StatusText.Foreground = Brushes.Goldenrod;
                StartButton.IsEnabled = true;
                StopButton.IsEnabled = false;
            });
        }


        private async void Server_CommandReceived(
            object? sender,
            InputCommand command)
        {
            await Dispatcher.InvokeAsync(async () =>
            {
                switch (command)
                {
                    case MouseInputCommand mouse:
                        HandleMouseCommand(mouse);
                        break;


                    case MediaInputCommand media:
                        HandleMediaCommand(media);
                        break;


                    case PresentationInputCommand presentation:
                        HandlePresentationCommand(presentation);
                        break;


                    case SystemInputCommand system:
                        await HandleSystemCommand(system);
                        break;

                    case ShortcutInputCommand shortcut:
                        await HandleShortcutCommand(shortcut);
                        break;
                }
            });
        }

        private async void Server_BluetoothStateChanged(
        object? sender,
        EventArgs e)
        {
            try
            {
                var result = await _server.CheckBluetoothAsync();

                Dispatcher.Invoke(() =>
                {
                    if (result != BluetoothCheckResult.Ok)
                    {
                        StatusText.Text = BluetoothCheckResultHelper.GetMessage(result);
                        StatusText.Foreground = Brushes.Red;

                        // Без радио сервер к этому моменту уже остановлен.
                        StartButton.IsEnabled = false;
                        StopButton.IsEnabled = _server.IsRunning;

                        return;
                    }

                    // Сервер работает — статус и кнопки уже верные.
                    if (_server.IsRunning)
                        return;

                    StatusText.Text = "Bluetooth ready";
                    StatusText.Foreground = Brushes.Goldenrod;
                    StartButton.IsEnabled = true;
                    StopButton.IsEnabled = false;
                });
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() =>
                {
                    StatusText.Text = $"Bluetooth error: {ex.Message}";
                    StatusText.Foreground = Brushes.Red;
                });
            }
        }

        private void HandleMouseCommand(
            MouseInputCommand command)
        {
            // Движение
            if (command.Action == MouseAction.Move)
            {
                if (command.X != 0 || command.Y != 0)
                {
                    Debug.WriteLine($"Mouse move: {command.X}, {command.Y}");
                    WindowsMouse.Move(
                        command.X,
                        command.Y);
                }
            }


            // Колесо
            if (command.Action == MouseAction.Wheel)
            {
                if (command.Wheel != 0)
                {
                    Debug.WriteLine($"Mouse wheel: {command.Wheel}");
                    WindowsMouse.Wheel(
                        command.Wheel * 120);
                }
            }


            // Кнопки мыши

            MouseButtons currentButtons =
                command.Buttons;

            MouseButtons previousButtons =
                _previousMouseButtons;


            // Левая кнопка
            bool leftNow =
                currentButtons.HasFlag(
                    MouseButtons.Left);

            bool leftBefore =
                previousButtons.HasFlag(
                    MouseButtons.Left);


            if (leftNow && !leftBefore)
                WindowsMouse.LeftDown();

            if (!leftNow && leftBefore)
                WindowsMouse.LeftUp();


            // Правая кнопка
            bool rightNow =
                currentButtons.HasFlag(
                    MouseButtons.Right);

            bool rightBefore =
                previousButtons.HasFlag(
                    MouseButtons.Right);


            if (rightNow && !rightBefore)
                WindowsMouse.RightDown();

            if (!rightNow && rightBefore)
                WindowsMouse.RightUp();


            // Средняя кнопка
            bool middleNow =
                currentButtons.HasFlag(
                    MouseButtons.Middle);

            bool middleBefore =
                previousButtons.HasFlag(
                    MouseButtons.Middle);


            if (middleNow && !middleBefore)
                WindowsMouse.MiddleDown();

            if (!middleNow && middleBefore)
                WindowsMouse.MiddleUp();


            _previousMouseButtons =
                currentButtons;
        }


        private void HandleMediaCommand(
            MediaInputCommand command)
        {
            switch (command.Command)
            {
                case MediaCommand.PlayPause:
                    Debug.WriteLine("Media: Play/Pause");
                    WindowsMedia.PlayPause();
                    break;


                case MediaCommand.Next:
                    Debug.WriteLine("Media: Next");
                    WindowsMedia.Next();
                    break;


                case MediaCommand.Previous:
                    Debug.WriteLine("Media: Previous");
                    WindowsMedia.Previous();
                    break;


                case MediaCommand.VolumeUp:
                    Debug.WriteLine("Media: Volume Up");
                    WindowsMedia.VolumeUp();
                    break;


                case MediaCommand.VolumeDown:
                    Debug.WriteLine("Media: Volume Down");
                    WindowsMedia.VolumeDown();
                    break;


                case MediaCommand.Mute:
                    Debug.WriteLine("Media: Mute");
                    WindowsMedia.Mute();
                    break;
            }
        }


        private void HandlePresentationCommand(
            PresentationInputCommand command)
        {
            switch (command.Command)
            {
                case PresentationCommand.NextSlide:
                    Debug.WriteLine("Presentation: Next Slide");
                    WindowsPresentation.NextSlide();
                    break;


                case PresentationCommand.PreviousSlide:
                    Debug.WriteLine("Presentation: Previous Slide");
                    WindowsPresentation.PreviousSlide();
                    break;


                case PresentationCommand.StartPresentation:
                    Debug.WriteLine("Presentation: Start");
                    WindowsPresentation.StartPresentation();
                    break;


                case PresentationCommand.EndPresentation:
                    Debug.WriteLine("Presentation: End");
                    WindowsPresentation.EndPresentation();
                    break;


                case PresentationCommand.BlackScreen:
                    Debug.WriteLine("Presentation: Black Screen");
                    WindowsPresentation.BlackScreen();
                    break;


                case PresentationCommand.WhiteScreen:
                    Debug.WriteLine("Presentation: White Screen");
                    WindowsPresentation.WhiteScreen();
                    break;
            }
        }


        private async Task HandleSystemCommand(SystemInputCommand command)
        {
            switch (command.Command)
            {
                case SystemCommand.ShowDesktop:
                    Debug.WriteLine("System: Show Desktop");
                    WindowsKeyboard.ShowDesktop();
                    break;

                case SystemCommand.LockWindows:
                    Debug.WriteLine("System: Lock Windows");
                    WindowsKeyboard.LockWindows();
                    break;

                case SystemCommand.CursorHome:
                    Debug.WriteLine("System: Cursor Home");
                    WindowsKeyboard.Home();
                    break;


                case SystemCommand.CursorEnd:
                    Debug.WriteLine("System: Cursor End");
                    WindowsKeyboard.End();
                    break;

                case SystemCommand.CursorLeft:
                    Debug.WriteLine("System: Cursor Left");
                    WindowsKeyboard.Left();
                    break;


                case SystemCommand.CursorRight:
                    Debug.WriteLine("System: Cursor Right");
                    WindowsKeyboard.Right();
                    break;


                case SystemCommand.CursorUp:
                    Debug.WriteLine("System: Cursor Up");
                    WindowsKeyboard.Up();
                    break;


                case SystemCommand.CursorDown:
                    Debug.WriteLine("System: Cursor Down");
                    WindowsKeyboard.Down();
                    break;

                case SystemCommand.Enter:
                    Debug.WriteLine("System: Enter");
                    WindowsKeyboard.Enter();
                    break;


                case SystemCommand.LeftClick:
                    Debug.WriteLine("System: Mouse Left Click");
                    await WindowsMouse.LeftClick();
                    break;


                case SystemCommand.RightClick:
                    Debug.WriteLine("System: Mouse Right Click");
                    await WindowsMouse.RightClick();
                    break;
            }
        }

        private async Task HandleShortcutCommand(ShortcutInputCommand command)
        {
            switch (command.Command)
            {
                case ShortcutCommand.ShowDesktop:
                    WindowsKeyboard.ShowDesktop();
                    break;

                case ShortcutCommand.HomeWeb:
                    WindowsKeyboard.HomeWeb();
                    break;

                case ShortcutCommand.Back:
                    WindowsKeyboard.Back();
                    break;

                case ShortcutCommand.Forward:
                    WindowsKeyboard.Forward();
                    break;

                case ShortcutCommand.Keyboard:
                    WindowsKeyboard.OpenVirtualKeyboard();
                    break;

                case ShortcutCommand.ZoomIn:
                    WindowsMouse.Zoom(120);
                    break;

                case ShortcutCommand.ZoomOut:
                    WindowsMouse.Zoom(-120);
                    break;

                case ShortcutCommand.DoubleClick:
                    await WindowsMouse.DoubleClick();
                    break;

                case ShortcutCommand.TaskView:
                    WindowsKeyboard.TaskView();
                    break;

                case ShortcutCommand.LockPC:
                    WindowsKeyboard.LockWindows();
                    break;

                case ShortcutCommand.Menu:
                    WindowsKeyboard.Menu();
                    break;
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // Сохраняем до закрытия: после него RestoreBounds уже пустые.
            SaveWindowPosition();
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            _updateTimer.Stop();

            // Дочерние окна без владельца сами не закроются
            // и не дадут программе завершиться.
            foreach (var window in Application.Current.Windows.OfType<Window>().ToList())
            {
                if (window != this)
                    window.Close();
            }

            _trayIcon.Dispose();
            _server.Dispose();
            base.OnClosed(e);
        }
    }
}