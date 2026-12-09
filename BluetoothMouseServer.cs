using Wrist_Remote_for_Windows.Input;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Radios;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace Wrist_Remote_for_Windows.Bluetooth;

public sealed class BluetoothMouseServer : IDisposable
{
    private static readonly Guid ServiceUuid =
        Guid.Parse("3786dafe-0f28-4143-ad53-dd109f43f00c");

    private static readonly Guid CharacteristicUuid =
        Guid.Parse("f1c90f8a-af67-4a8e-b982-522b6a575722");

    // Сколько ждём, пока Windows запустит рекламу, в одной попытке.
    private static readonly TimeSpan AdvertisingStartTimeout =
        TimeSpan.FromSeconds(5);

    // Сколько раз пробуем запустить рекламу и пауза между попытками.
    public const int AdvertisingStartAttempts = 3;

    private static readonly TimeSpan AdvertisingRetryDelay =
        TimeSpan.FromSeconds(1);

    // Сколько даём Windows на восстановление рекламы после Aborted,
    // прежде чем считать её потерянной.
    private static readonly TimeSpan AdvertisingRecoveryDelay =
        TimeSpan.FromSeconds(3);

    private GattServiceProvider? _serviceProvider;
    private GattLocalCharacteristic? _characteristic;
    private GattSession? _session;

    // Растёт при каждом освобождении сервиса: по нему отложенная
    // обработка статуса рекламы узнаёт, что сервис уже другой.
    private int _serviceProviderGeneration;

    public bool IsRunning { get; private set; }

    // Реклама идёт, но Windows не смогла включить в неё все данные,
    // поэтому часы могут не найти компьютер.
    public bool IsAdvertisementIncomplete { get; private set; }

    // Чем закончился последний запуск рекламы или почему она прекратилась
    // (для сведений об адаптере). null — реклама ещё не запускалась.
    public GattServiceProviderAdvertisementStatus? LastAdvertisementStatus { get; private set; }
    public BluetoothError LastAdvertisementError { get; private set; }

    // Статусы рекламы по попыткам последнего запуска, например
    // "Aborted 0.08s, Started 0.15s" (для сведений об адаптере).
    public IReadOnlyList<string> LastAdvertisingAttempts { get; private set; } =
        Array.Empty<string>();

    public bool IsClientConnected { get; private set; }

    public event EventHandler? Started;
    public event EventHandler? Stopped;

    public event EventHandler? ClientConnected;
    public event EventHandler? ClientDisconnected;

    public event EventHandler<InputCommand>? CommandReceived;
    public event EventHandler? BluetoothStateChanged;

    // Реклама прекратилась не по команде Stop (например, адаптер
    // сбросился после сна). К этому моменту сервер уже остановлен.
    public event EventHandler<BluetoothError>? AdvertisingStopped;

    // Предыдущая попытка запуска рекламы не удалась, начинается
    // следующая (номер попытки, начиная с 2).
    public event EventHandler<int>? AdvertisingRetrying;

    private Radio? _bluetoothRadio;
    private string? _bluetoothRadioAdapterId;


    // ============================================================
    // Bluetooth check
    // ============================================================

    public async Task<BluetoothCheckResult>
    CheckBluetoothAsync()
    {
        // ------------------------------------------------------------
        // Bluetooth adapter
        // ------------------------------------------------------------

        var adapter = await BluetoothAdapter.GetDefaultAsync();

        if (adapter is null) return BluetoothCheckResult.AdapterNotFound;

        Debug.WriteLine(
            $"Bluetooth adapter: {adapter.DeviceId}; " +
            $"LE: {adapter.IsLowEnergySupported}; " +
            $"peripheral: {adapter.IsPeripheralRoleSupported}; " +
            $"advertisement offload: {adapter.IsAdvertisementOffloadSupported}; " +
            $"extended advertising: {adapter.IsExtendedAdvertisingSupported}; " +
            $"max advertisement data: {adapter.MaxAdvertisementDataLength}");


        // ------------------------------------------------------------
        // Bluetooth radio
        // ------------------------------------------------------------

        // Радио берём у того же адаптера: на ноутбуке со встроенным
        // адаптером и USB-донглом первое найденное радио может
        // оказаться чужим. Адаптер по умолчанию тоже может смениться.
        if (_bluetoothRadio == null ||
            _bluetoothRadioAdapterId != adapter.DeviceId)
        {
            var radioFound = await InitializeBluetoothRadioAsync(adapter);

            if (!radioFound) return BluetoothCheckResult.AdapterNotFound;
        }


        // ------------------------------------------------------------
        // Bluetooth enabled
        // ------------------------------------------------------------

        if (_bluetoothRadio!.State != RadioState.On)
        {
            return BluetoothCheckResult.BluetoothDisabled;
        }


        // ------------------------------------------------------------
        // BLE
        // ------------------------------------------------------------

        if (!adapter.IsLowEnergySupported)
            return BluetoothCheckResult.LowEnergyNotSupported;


        // ------------------------------------------------------------
        // Peripheral
        // ------------------------------------------------------------

        if (!adapter.IsPeripheralRoleSupported)
            return BluetoothCheckResult.PeripheralRoleNotSupported;


        return BluetoothCheckResult.Ok;
    }


    // ============================================================
    // Start
    // ============================================================

    public async Task StartAsync()
    {
        if (IsRunning) return;

        var bluetoothResult = await CheckBluetoothAsync();

        if (bluetoothResult != BluetoothCheckResult.Ok)
        {
            throw new InvalidOperationException(
                BluetoothCheckResultHelper.GetMessage(
                    bluetoothResult));
        }

        var advertisingParameters =
            new GattServiceProviderAdvertisingParameters
            {
                IsDiscoverable = true,
                IsConnectable = true
            };

        var attempts = new List<string>();
        LastAdvertisingAttempts = attempts;

        var status = GattServiceProviderAdvertisementStatus.Created;
        var error = BluetoothError.Success;

        // Бывает, что Windows прерывает рекламу (Aborted) и сама её не
        // восстанавливает. Тогда пересоздаём сервис и пробуем снова.
        for (int attempt = 1; attempt <= AdvertisingStartAttempts; attempt++)
        {
            if (attempt > 1)
            {
                ReleaseServiceProvider();

                AdvertisingRetrying?.Invoke(this, attempt);

                await Task.Delay(AdvertisingRetryDelay);
            }

            await CreateServiceProviderAsync();

            var statuses = new List<string>();

            (status, error) =
                await StartAdvertisingAsync(advertisingParameters, statuses);

            attempts.Add(string.Join(", ", statuses));

            if (IsAdvertising(status))
                break;
        }

        LastAdvertisementStatus = status;
        LastAdvertisementError = error;

        switch (status)
        {
            case GattServiceProviderAdvertisementStatus.Started:
                break;

            case GattServiceProviderAdvertisementStatus.StartedWithoutAllAdvertisementData:
                IsAdvertisementIncomplete = true;
                break;

            case GattServiceProviderAdvertisementStatus.Created:
                ReleaseServiceProvider();

                throw new InvalidOperationException(
                    "Bluetooth advertising did not start " +
                    $"({AdvertisingStartAttempts} attempts)");

            default:
                ReleaseServiceProvider();

                throw new InvalidOperationException(
                    error == BluetoothError.Success
                        ? $"Unable to start Bluetooth advertising: {status} " +
                          $"({AdvertisingStartAttempts} attempts)"
                        : $"Unable to start Bluetooth advertising: {status}, {error} " +
                          $"({AdvertisingStartAttempts} attempts)");
        }

        // Дальше следим, не прекратится ли реклама без нашего Stop().
        _serviceProvider!.AdvertisementStatusChanged +=
            ServiceProvider_AdvertisementStatusChanged;

        Debug.WriteLine(
            $"BLE GATT server advertising started: {status}");

        IsRunning = true;

        Started?.Invoke(
            this,
            EventArgs.Empty);
    }

    // Создаёт GATT-сервис с характеристикой для команд часов.
    private async Task CreateServiceProviderAsync()
    {
        var serviceResult =
            await GattServiceProvider.CreateAsync(
                ServiceUuid);

        if (serviceResult.Error !=
            BluetoothError.Success)
        {
            throw new InvalidOperationException(
                $"Unable to create GATT service: " +
                $"{serviceResult.Error}");
        }

        _serviceProvider =
            serviceResult.ServiceProvider;

        var parameters =
            new GattLocalCharacteristicParameters
            {
                CharacteristicProperties =
                    GattCharacteristicProperties.Write |
                    GattCharacteristicProperties.WriteWithoutResponse,

                WriteProtectionLevel =
                    GattProtectionLevel.Plain
            };

        var characteristicResult =
            await _serviceProvider.Service
                .CreateCharacteristicAsync(
                    CharacteristicUuid,
                    parameters);

        if (characteristicResult.Error !=
            BluetoothError.Success)
        {
            ReleaseServiceProvider();

            throw new InvalidOperationException(
                $"Unable to create GATT characteristic: " +
                $"{characteristicResult.Error}");
        }

        _characteristic =
            characteristicResult.Characteristic;

        _characteristic.WriteRequested +=
            Characteristic_WriteRequested;
    }

    // StartAdvertising ничего не возвращает и не бросает исключений:
    // результат приходит позже через AdvertisementStatusChanged.
    // Ждём его, чтобы не сообщать «сервер запущен», когда Windows
    // рекламу так и не начала. В statuses записываются все статусы
    // со временем от начала (для сведений об адаптере).
    private async Task<(GattServiceProviderAdvertisementStatus Status, BluetoothError Error)>
        StartAdvertisingAsync(
            GattServiceProviderAdvertisingParameters parameters,
            List<string> statuses)
    {
        var provider = _serviceProvider!;

        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var lastError = BluetoothError.Success;
        var stopwatch = Stopwatch.StartNew();

        void OnStatusChanged(
            GattServiceProvider sender,
            GattServiceProviderAdvertisementStatusChangedEventArgs args)
        {
            Debug.WriteLine(
                $"BLE advertisement status: {args.Status} ({args.Error})");

            // Время с точкой при любых настройках Windows: отчёт пересылают.
            var seconds = stopwatch.Elapsed.TotalSeconds.ToString(
                "0.00",
                CultureInfo.InvariantCulture);

            // Событие приходит из другого потока.
            lock (statuses)
            {
                statuses.Add(
                    args.Error == BluetoothError.Success
                        ? $"{args.Status} {seconds}s"
                        : $"{args.Status} ({args.Error}) {seconds}s");
            }

            if (args.Error != BluetoothError.Success)
                lastError = args.Error;

            if (IsAdvertising(args.Status))
                started.TrySetResult();
        }

        provider.AdvertisementStatusChanged += OnStatusChanged;

        try
        {
            provider.StartAdvertising(parameters);

            // Ждём именно запуска, а не первого статуса: Windows может
            // сначала сообщить Aborted, а через доли секунды Started.
            await Task.WhenAny(
                started.Task,
                Task.Delay(AdvertisingStartTimeout));

            if (!started.Task.IsCompleted)
            {
                lock (statuses)
                {
                    statuses.Add(
                        $"no Started in {AdvertisingStartTimeout.TotalSeconds:0}s");
                }
            }

            return (provider.AdvertisementStatus, lastError);
        }
        finally
        {
            provider.AdvertisementStatusChanged -= OnStatusChanged;
        }
    }

    private static bool IsAdvertising(
        GattServiceProviderAdvertisementStatus status)
    {
        return status == GattServiceProviderAdvertisementStatus.Started ||
               status == GattServiceProviderAdvertisementStatus.StartedWithoutAllAdvertisementData;
    }

    private async void ServiceProvider_AdvertisementStatusChanged(
        GattServiceProvider sender,
        GattServiceProviderAdvertisementStatusChangedEventArgs args)
    {
        try
        {
            Debug.WriteLine(
                $"BLE advertisement status changed: {args.Status} ({args.Error})");

            // Наш Stop() отписывается до StopAdvertising, так что сюда
            // попадает только остановка, которую сделала сама Windows.
            if (args.Status != GattServiceProviderAdvertisementStatus.Aborted &&
                args.Status != GattServiceProviderAdvertisementStatus.Stopped)
            {
                return;
            }

            int generation = _serviceProviderGeneration;

            // Windows может сообщить Aborted и тут же снова запустить
            // рекламу (так бывает при старте), поэтому даём ей время.
            await Task.Delay(AdvertisingRecoveryDelay);

            // За это время сервер могли остановить или перезапустить.
            if (!IsRunning ||
                generation != _serviceProviderGeneration ||
                _serviceProvider is null ||
                IsAdvertising(_serviceProvider.AdvertisementStatus))
            {
                return;
            }

            LastAdvertisementStatus = args.Status;
            LastAdvertisementError = args.Error;

            Stop();

            AdvertisingStopped?.Invoke(
                this,
                args.Error);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Advertisement status handling failed: {ex}");
        }
    }

    private async Task<bool> InitializeBluetoothRadioAsync(
        BluetoothAdapter adapter)
    {
        ReleaseBluetoothRadio();

        var radio = await adapter.GetRadioAsync();

        if (radio is null) return false;

        _bluetoothRadio = radio;
        _bluetoothRadioAdapterId = adapter.DeviceId;

        _bluetoothRadio.StateChanged += BluetoothRadio_StateChanged;

        return true;
    }

    private void ReleaseBluetoothRadio()
    {
        if (_bluetoothRadio != null)
        {
            _bluetoothRadio.StateChanged -=
                BluetoothRadio_StateChanged;

            _bluetoothRadio = null;
        }

        _bluetoothRadioAdapterId = null;
    }

    private void BluetoothRadio_StateChanged(
    Radio sender,
    object args)
    {
        Debug.WriteLine(
            $"Bluetooth radio state changed: " +
            $"{sender.State}");

        // Без радио реклама точно прекратилась, даже если Windows
        // не сообщила об этом через AdvertisementStatusChanged.
        // Останавливаем сервер, чтобы потом его можно было запустить снова.
        if (sender.State != RadioState.On)
            Stop();

        BluetoothStateChanged?.Invoke(
            this,
            EventArgs.Empty);
    }


    // ============================================================
    // Write request
    // ============================================================

    private async void Characteristic_WriteRequested(
        GattLocalCharacteristic sender,
        GattWriteRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();

        try
        {
            Debug.WriteLine("BLE WRITE REQUEST RECEIVED");

            // ----------------------------------------------------
            // Получаем GATT session подключенного клиента
            // ----------------------------------------------------

            SetSession(args.Session);

            var request = await args.GetRequestAsync();

            if (request == null)
            {
                Debug.WriteLine("BLE request is null");
                return;
            }

            var reader = DataReader.FromBuffer(request.Value);

            uint length = reader.UnconsumedBufferLength;

            if (length < 1)
            {
                Debug.WriteLine("Invalid empty BLE packet");
                return;
            }

            byte typeRaw = reader.ReadByte();
            var type = (InputCommandType)typeRaw;
            //Debug.WriteLine($"typeRaw: " + $"{typeRaw:X2}; type: " + $"{type}");

            InputCommand? command = null;

            switch (type)
            {
                case InputCommandType.Mouse:
                    command = ReadMouseCommand(reader, length);
                    break;

                case InputCommandType.Media:
                    command = ReadMediaCommand(reader, length);
                    break;

                case InputCommandType.Presentation:
                    command = ReadPresentationCommand(reader, length);
                    break;

                case InputCommandType.System:
                    command = ReadSystemCommand(reader, length);
                    break;

                case InputCommandType.Shortcut:
                    command = ReadShortcutCommand(reader, length);
                    break;


                default:

                    Debug.WriteLine(
                        $"Unknown command type: " +
                        $"{typeRaw:X2}");

                    break;
            }

            if (command != null)
            {
                Debug.WriteLine(
                    $"Command received: " +
                    $"{command.Type}");

                CommandReceived?.Invoke(
                    this,
                    command);
            }

            if (request.Option == GattWriteOption.WriteWithResponse)
            {
                request.Respond();

                Debug.WriteLine("BLE write response sent");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"BLE WRITE ERROR: {ex}");
        }
        finally
        {
            deferral.Complete();
        }
    }


    // ============================================================
    // GATT session
    // ============================================================

    private void SetSession(GattSession session)
    {
        // Если это уже наша текущая сессия,
        // ничего делать не нужно.
        if (ReferenceEquals(
            _session,
            session))
        {
            return;
        }

        // На всякий случай удаляем старую подписку.
        if (_session != null)
        {
            _session.SessionStatusChanged -=
                Session_SessionStatusChanged;

            _session.Dispose();
        }

        _session = session;

        _session.SessionStatusChanged +=
            Session_SessionStatusChanged;

        Debug.WriteLine(
            $"GATT session received. " +
            $"Status: {_session.SessionStatus}");

        if (_session.SessionStatus ==
            GattSessionStatus.Active)
        {
            SetClientConnected();
        }
    }


    private void Session_SessionStatusChanged(
        GattSession sender,
        GattSessionStatusChangedEventArgs args)
    {
        Debug.WriteLine(
            $"GATT session status changed: " +
            $"{args.Status}");

        if (args.Status ==
            GattSessionStatus.Active)
        {
            SetClientConnected();
        }
        else if (args.Status ==
                 GattSessionStatus.Closed)
        {
            SetClientDisconnected();
        }
    }


    private void SetClientConnected()
    {
        if (IsClientConnected)
            return;

        IsClientConnected = true;

        Debug.WriteLine(
            "BLE CLIENT CONNECTED");

        ClientConnected?.Invoke(
            this,
            EventArgs.Empty);
    }


    private void SetClientDisconnected()
    {
        if (!IsClientConnected)
            return;

        IsClientConnected = false;

        Debug.WriteLine(
            "BLE CLIENT DISCONNECTED");

        ClientDisconnected?.Invoke(
            this,
            EventArgs.Empty);
    }


    // ============================================================
    // Mouse
    //
    // [Type]
    // [Buttons]
    // [Action]
    // [X/Wheel - Int16]
    // [Y       - Int16]
    //
    // Total = 7 bytes
    // ============================================================

    private static MouseInputCommand?
       ReadMouseCommand(
           DataReader reader,
           uint totalLength)
    {
        //Debug.WriteLine("MouseInputCommand");
        // Mouse packet:
        //
        // [Type][Buttons][Action][X][Y]
        //
        // 1 + 1 + 1 + 2 + 2 = 7 bytes

        if (totalLength < 7)
        {
            Debug.WriteLine($"Invalid mouse packet length: {totalLength}");
            return null;
        }


        byte buttonsRaw = reader.ReadByte();
        byte actionRaw = reader.ReadByte();

        reader.ByteOrder = ByteOrder.LittleEndian;

        short data1 = reader.ReadInt16();
        short data2 = reader.ReadInt16();


        var buttons = (MouseButtons)buttonsRaw;

        var action = (MouseAction)actionRaw;
        //Debug.WriteLine(
        //    $"action: " + $"{actionRaw:X2}; " +
        //    $"buttons: " + $"{buttonsRaw:X2}");


        short x = 0;
        short y = 0;
        short wheel = 0;


        switch (action)
        {
            case MouseAction.Move:
                x = data1;
                y = data2;
                break;

            case MouseAction.Wheel:
                wheel = data1;
                break;

            default:
                Debug.WriteLine(
                    $"Unknown mouse action: " +
                    $"{actionRaw:X2}");

                return null;
        }


        return new MouseInputCommand(
            buttons,
            action,
            x,
            y,
            wheel);
    }


    // ============================================================
    // Media
    // ============================================================

    private static MediaInputCommand?
        ReadMediaCommand(
            DataReader reader,
            uint totalLength)
    {
        //Debug.WriteLine("MediaInputCommand");
        if (totalLength < 4)
        {
            Debug.WriteLine($"Invalid media packet length: {totalLength}");
            return null;
        }

        byte commandRaw = reader.ReadByte();
        byte valueRaw = reader.ReadByte();
        byte flags = reader.ReadByte();
        //Debug.WriteLine(
        //    $"commandRaw: " + $"{commandRaw:X2}; " +
        //    $"valueRaw: " + $"{valueRaw:X2}");

        var command = (MediaCommand)commandRaw;
        var value = unchecked((sbyte)valueRaw);

        return new MediaInputCommand(
            command,
            value,
            flags);
    }


    // ============================================================
    // Presentation
    // ============================================================

    private static PresentationInputCommand?
        ReadPresentationCommand(
            DataReader reader,
            uint totalLength)
    {
        //Debug.WriteLine("PresentationInputCommand");
        if (totalLength < 4)
        {
            Debug.WriteLine($"Invalid presentation packet length: {totalLength}");
            return null;
        }

        byte commandRaw = reader.ReadByte();
        byte valueRaw = reader.ReadByte();
        byte flags = reader.ReadByte();
        //Debug.WriteLine(
        //    $"commandRaw: " + $"{commandRaw:X2}; " +
        //    $"valueRaw: " + $"{valueRaw:X2}");

        var command = (PresentationCommand)commandRaw;
        var value = unchecked((sbyte)valueRaw);

        return new PresentationInputCommand(
            command,
            value,
            flags);
    }


    // ============================================================
    // System
    // ============================================================

    private static SystemInputCommand?
        ReadSystemCommand(
            DataReader reader,
            uint totalLength)
    {
        //Debug.WriteLine("SystemInputCommand");
        if (totalLength < 4)
        {
            Debug.WriteLine($"Invalid system packet length: {totalLength}");
            return null;
        }

        byte commandRaw = reader.ReadByte();
        byte valueRaw = reader.ReadByte();
        byte flags = reader.ReadByte();
        //Debug.WriteLine(
        //    $"commandRaw: " + $"{commandRaw:X2}; " +
        //    $"valueRaw: " + $"{valueRaw:X2}");

        var command = (SystemCommand)commandRaw;
        var value = unchecked((sbyte)valueRaw);

        return new SystemInputCommand(
            command,
            value,
            flags);
    }

    // ============================================================
    // Shortcut
    //
    // [Type][Command][Value][Flags]
    // Total = 4 bytes
    // ============================================================
    private static ShortcutInputCommand? 
        ReadShortcutCommand(
            DataReader reader,
            uint totalLength)
    {
        //Debug.WriteLine("ShortcutInputCommand");
        if (totalLength < 4)
        {
            Debug.WriteLine($"Invalid shortcut packet length: {totalLength}");
            return null;
        }

        byte commandRaw = reader.ReadByte();
        byte valueRaw = reader.ReadByte();
        byte flags = reader.ReadByte();
        //Debug.WriteLine(
        //    $"commandRaw: " + $"{commandRaw:X2}; " +
        //    $"valueRaw: " + $"{valueRaw:X2}");

        var command = (ShortcutCommand)commandRaw;
        var value = unchecked((sbyte)valueRaw);

        if (!Enum.IsDefined(typeof(ShortcutCommand), command))
        {
            Debug.WriteLine($"Unknown shortcut command: {commandRaw:X2}");
            return null;
        }

        return new ShortcutInputCommand(command, value, flags);
    }

    // ============================================================
    // Stop
    // ============================================================

    public void Stop()
    {
        if (!IsRunning)
            return;

        Debug.WriteLine(
            "Stopping BLE GATT server");

        // Подписку на радио не трогаем: она нужна и остановленному
        // серверу, чтобы окно узнавало о включении и выключении Bluetooth.

        // --------------------------------------------------------
        // GATT session
        // --------------------------------------------------------

        if (_session != null)
        {
            _session.SessionStatusChanged -=
                Session_SessionStatusChanged;

            _session.Dispose();

            _session = null;
        }

        SetClientDisconnected();

        ReleaseServiceProvider();

        IsRunning = false;
        IsAdvertisementIncomplete = false;

        Stopped?.Invoke(
            this,
            EventArgs.Empty);
    }


    // Останавливает рекламу и освобождает сервис и характеристику.
    private void ReleaseServiceProvider()
    {
        // --------------------------------------------------------
        // Characteristic
        // --------------------------------------------------------

        if (_characteristic != null)
        {
            _characteristic.WriteRequested -=
                Characteristic_WriteRequested;

            _characteristic = null;
        }

        // --------------------------------------------------------
        // Advertising
        // --------------------------------------------------------

        if (_serviceProvider != null)
        {
            // Отписываемся до StopAdvertising, чтобы своя остановка
            // не выглядела как остановка со стороны Windows.
            _serviceProvider.AdvertisementStatusChanged -=
                ServiceProvider_AdvertisementStatusChanged;

            try
            {
                _serviceProvider.StopAdvertising();
            }
            catch (Exception ex)
            {
                // Сюда попадаем и после сбоя запуска или пропажи адаптера:
                // исходную ошибку важнее не потерять.
                Debug.WriteLine($"StopAdvertising failed: {ex.Message}");
            }

            _serviceProvider = null;
            _serviceProviderGeneration++;
        }
    }


    // ============================================================
    // Dispose
    // ============================================================

    public void Dispose()
    {
        Stop();
        ReleaseBluetoothRadio();
    }
}