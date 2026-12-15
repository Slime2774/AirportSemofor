using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;


namespace AirportSemofor;

// Главная логика управления аэропортом, семафором и счётчиками
public class MainViewModel : INotifyPropertyChanged
{
    private const int MaxRunwaysLimit = 20;

    private SemaphoreSlim? _runwaySemaphore;
    private ConcurrentQueue<Runway> _availableRunways = new();
    private CancellationTokenSource? _cts;
    private readonly List<Task> _activeTasks = [];
    private readonly object _tasksLock = new();
    private bool _isStopping;

    // Очередь токенов для отмены ожидающего закрытия полосы, если нажали "+"
    private readonly Queue<CancellationTokenSource> _pendingRunwayRemovals = new();

    // Параметры аэропорта (можно менять как до запуска, так и в реальном времени)
    private int _runwayCount = 3;
    private int _spawnIntervalMs = 1500;
    private int _minLandingSec = 2;
    private int _maxLandingSec = 5;
    private bool _isRunning;

    // Атомарные счётчики
    private int _occupiedRunwaysCount;
    private int _waitingAirplanesCount;
    private int _landedAirplanesCount;
    private int _flightCounter = 100;

    public ObservableCollection<Runway> Runways { get; } = [];
    public ObservableCollection<Airplane> WaitingAirplanes { get; } = [];
    public ObservableCollection<string> Logs { get; } = [];

    // Количество полос (поддерживает изменение в реальном времени)
    public int RunwayCount
    {
        get => _runwayCount;
        set
        {
            int clamped = Math.Clamp(value, 1, MaxRunwaysLimit);
            if (!IsRunning)
            {
                _runwayCount = clamped;
                OnPropertyChanged();
            }
            else
            {
                AdjustRunwaysInRealTime(clamped);
            }
        }
    }

    // Интервал появления самолётов: 0 = автогенерация на паузе, 100..10000 = интервал в мс
    public int SpawnIntervalMs
    {
        get => Volatile.Read(ref _spawnIntervalMs);
        set
        {
            int clamped = value <= 0 ? 0 : Math.Clamp(value, 100, 10000);
            int previous = Interlocked.Exchange(ref _spawnIntervalMs, clamped);
            OnPropertyChanged();

            if (IsRunning && previous != clamped)
            {
                if (clamped == 0)
                    AddLog($"[{DateTime.Now:HH:mm:ss}] Автопоявление выключено (0 мс). Добавляйте борты кнопкой «+».");
                else
                    AddLog($"[{DateTime.Now:HH:mm:ss}] Интервал появления самолётов изменён на {clamped} мс.");
            }
        }
    }

    // Минимальное время посадки (сек)
    public int MinLandingSec
    {
        get => Volatile.Read(ref _minLandingSec);
        set
        {
            int clamped = Math.Clamp(value, 1, 30);
            Interlocked.Exchange(ref _minLandingSec, clamped);
            OnPropertyChanged();

            if (MaxLandingSec < clamped)
            {
                MaxLandingSec = clamped;
            }
        }
    }

    // Максимальное время посадки (сек)
    public int MaxLandingSec
    {
        get => Volatile.Read(ref _maxLandingSec);
        set
        {
            int clamped = Math.Max(MinLandingSec, Math.Clamp(value, 1, 60));
            Interlocked.Exchange(ref _maxLandingSec, clamped);
            OnPropertyChanged();
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            _isRunning = value;
            OnPropertyChanged();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    // Счётчики по ТЗ
    public int OccupiedRunwaysCount => Volatile.Read(ref _occupiedRunwaysCount);
    public int WaitingAirplanesCount => Volatile.Read(ref _waitingAirplanesCount);
    public int LandedAirplanesCount => Volatile.Read(ref _landedAirplanesCount);

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand AddAirplaneCommand { get; }
    public ICommand IncreaseRunwaysCommand { get; }
    public ICommand DecreaseRunwaysCommand { get; }

    public MainViewModel()
    {
        StartCommand = new RelayCommand(_ => StartSimulation(), _ => !IsRunning);
        StopCommand = new RelayCommand(async _ => await StopSimulationAsync(), _ => IsRunning);
        AddAirplaneCommand = new RelayCommand(_ => SpawnSingleAirplane(isManual: true), _ => IsRunning);

        IncreaseRunwaysCommand = new RelayCommand(_ => RunwayCount++, _ => RunwayCount < MaxRunwaysLimit);
        DecreaseRunwaysCommand = new RelayCommand(_ => RunwayCount--, _ => RunwayCount > 1);
    }

    // Запуск симуляции аэропорта
    private void StartSimulation()
    {
        if (IsRunning) return;

        Runways.Clear();
        WaitingAirplanes.Clear();
        Logs.Clear();
        _availableRunways = new ConcurrentQueue<Runway>();

        Interlocked.Exchange(ref _occupiedRunwaysCount, 0);
        Interlocked.Exchange(ref _waitingAirplanesCount, 0);
        Interlocked.Exchange(ref _landedAirplanesCount, 0);
        _flightCounter = 100;

        OnPropertyChanged(nameof(OccupiedRunwaysCount));
        OnPropertyChanged(nameof(WaitingAirplanesCount));
        OnPropertyChanged(nameof(LandedAirplanesCount));

        // Создаём семафор с начальным числом разрешений и максимумом до 20 полос
        _runwaySemaphore = new SemaphoreSlim(_runwayCount, MaxRunwaysLimit);
        for (int i = 1; i <= _runwayCount; i++)
        {
            var runway = new Runway(i);
            Runways.Add(runway);
            _availableRunways.Enqueue(runway);
        }

        lock (_tasksLock)
        {
            _isStopping = false;
            _pendingRunwayRemovals.Clear();
        }

        _cts = new CancellationTokenSource();
        IsRunning = true;

        string modeText = SpawnIntervalMs == 0
            ? "автопоявление выключено (0 мс)"
            : $"интервал прилёта: {SpawnIntervalMs} мс";
        AddLog($"[{DateTime.Now:HH:mm:ss}] Аэропорт открыт. Полос: {_runwayCount}, {modeText}.");

        var generatorTask = Task.Run(() => SpawnAirplanesLoopAsync(_cts.Token));
        TrackTask(generatorTask);
    }

    // Добавление или удаление полос прямо во время работы симуляции
    private void AdjustRunwaysInRealTime(int targetCount)
    {
        int diff;
        SemaphoreSlim? semaphore;
        CancellationToken mainToken;

        lock (_tasksLock)
        {
            if (_isStopping || _cts == null || _runwaySemaphore == null) return;

            diff = targetCount - _runwayCount;
            if (diff == 0) return;

            _runwayCount = targetCount;
            semaphore = _runwaySemaphore;
            mainToken = _cts.Token;
        }

        OnPropertyChanged(nameof(RunwayCount));

        if (diff > 0)
        {
            for (int i = 0; i < diff; i++)
            {
                CancellationTokenSource? pendingRemoval = null;
                lock (_tasksLock)
                {
                    if (_pendingRunwayRemovals.Count > 0)
                    {
                        pendingRemoval = _pendingRunwayRemovals.Dequeue();
                    }
                }

                if (pendingRemoval != null)
                {
                    pendingRemoval.Cancel();
                    pendingRemoval.Dispose();
                    AddLog($"[{DateTime.Now:HH:mm:ss}] Закрытие полосы отменено диспетчером.");
                    continue;
                }

                UpdateUi(() =>
                {
                    int nextNum = Enumerable.Range(1, MaxRunwaysLimit)
                        .First(n => !Runways.Any(r => r.Number == n));

                    var newRunway = new Runway(nextNum);
                    Runways.Add(newRunway);
                    _availableRunways.Enqueue(newRunway);

                    semaphore.Release();
                    AddLog($"[{DateTime.Now:HH:mm:ss}] Открыта дополнительная ВПП №{nextNum}.");
                });
            }
        }
        else
        {
            int toRemove = -diff;
            for (int i = 0; i < toRemove; i++)
            {
                var removalCts = CancellationTokenSource.CreateLinkedTokenSource(mainToken);
                lock (_tasksLock)
                {
                    _pendingRunwayRemovals.Enqueue(removalCts);
                }

                var removeTask = RemoveOneRunwayWhenFreeAsync(semaphore, removalCts);
                TrackTask(removeTask);
            }
        }
    }

    // Ждёт первую освободившуюся полосу и закрывает её
    private async Task RemoveOneRunwayWhenFreeAsync(SemaphoreSlim semaphore, CancellationTokenSource removalCts)
    {
        try
        {
            await semaphore.WaitAsync(removalCts.Token);

            if (_availableRunways.TryDequeue(out var runwayToRemove))
            {
                UpdateUi(() => Runways.Remove(runwayToRemove));
                AddLog($"[{DateTime.Now:HH:mm:ss}] ВПП №{runwayToRemove.Number} закрыта на обслуживание.");
            }
        }
        catch (OperationCanceledException)
        {
            // Закрытие полосы отменено или остановлена вся симуляция
        }
        finally
        {
            lock (_tasksLock)
            {
                if (_pendingRunwayRemovals.Contains(removalCts))
                {
                    var remaining = _pendingRunwayRemovals.Where(x => x != removalCts).ToList();
                    _pendingRunwayRemovals.Clear();
                    foreach (var item in remaining) _pendingRunwayRemovals.Enqueue(item);
                }
            }
            removalCts.Dispose();
        }
    }

    // Фоновый цикл появления самолётов (при 0 мс стоит на паузе)
    private async Task SpawnAirplanesLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (SpawnIntervalMs <= 0)
                {
                    await Task.Delay(100, token);
                    continue;
                }

                SpawnSingleAirplane(isManual: false);

                int elapsed = 0;
                while (elapsed < SpawnIntervalMs && SpawnIntervalMs > 0 && !token.IsCancellationRequested)
                {
                    int step = Math.Min(100, SpawnIntervalMs - elapsed);
                    if (step <= 0) break;

                    await Task.Delay(step, token);
                    elapsed += step;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Генератор штатно остановлен
        }
    }

    // Создание и запуск одного самолёта
    private void SpawnSingleAirplane(bool isManual)
    {
        SemaphoreSlim? semaphore;
        CancellationToken token;

        lock (_tasksLock)
        {
            if (_isStopping || _cts == null || _runwaySemaphore == null) return;
            semaphore = _runwaySemaphore;
            token = _cts.Token;
        }

        int flightNum = Interlocked.Increment(ref _flightCounter);
        var airplane = new Airplane($"SU-{flightNum}");

        if (isManual)
        {
            AddLog($"[{DateTime.Now:HH:mm:ss}] Диспетчер направил дополнительный борт {airplane.FlightNumber} (+).");
        }

        UpdateUi(() => WaitingAirplanes.Add(airplane));

        int minMs = MinLandingSec * 1000;
        int maxMs = MaxLandingSec * 1000;

        var planeTask = airplane.StartLifecycleAsync(
            runwaySemaphore: semaphore,
            availableRunways: _availableRunways,
            minLandingMs: minMs,
            maxLandingMs: maxMs,
            onEnteredWaiting: () =>
            {
                Interlocked.Increment(ref _waitingAirplanesCount);
                SyncCountersToUi();
            },
            onStartedLanding: () =>
            {
                Interlocked.Decrement(ref _waitingAirplanesCount);
                Interlocked.Increment(ref _occupiedRunwaysCount);
                UpdateUi(() => WaitingAirplanes.Remove(airplane));
                SyncCountersToUi();
            },
            onFinished: (landedSuccess, wasStillWaiting) =>
            {
                if (landedSuccess)
                {
                    Interlocked.Decrement(ref _occupiedRunwaysCount);
                    Interlocked.Increment(ref _landedAirplanesCount);
                }
                else if (wasStillWaiting)
                {
                    Interlocked.Decrement(ref _waitingAirplanesCount);
                }
                else
                {
                    Interlocked.Decrement(ref _occupiedRunwaysCount);
                }

                UpdateUi(() => WaitingAirplanes.Remove(airplane));
                SyncCountersToUi();
            },
            log: AddLog,
            token: token);

        TrackTask(planeTask);
    }

    // Корректное завершение всех потоков и освобождение ресурсов
    public async Task StopSimulationAsync()
    {
        if (!IsRunning || _cts == null) return;

        Task[] tasksToWait;
        lock (_tasksLock)
        {
            if (_isStopping) return;
            _isStopping = true;
            tasksToWait = [.. _activeTasks];
        }

        AddLog($"[{DateTime.Now:HH:mm:ss}] Остановка симуляции и завершение всех потоков...");
        _cts.Cancel();

        try
        {
            await Task.WhenAll(tasksToWait);
        }
        catch
        {
            // Игнорируем исключения отмены
        }
        finally
        {
            lock (_tasksLock)
            {
                _activeTasks.Clear();
                _pendingRunwayRemovals.Clear();
            }

            _cts.Dispose();
            _cts = null;

            _runwaySemaphore?.Dispose();
            _runwaySemaphore = null;

            Interlocked.Exchange(ref _occupiedRunwaysCount, 0);
            Interlocked.Exchange(ref _waitingAirplanesCount, 0);
            IsRunning = false;

            OnPropertyChanged(nameof(OccupiedRunwaysCount));
            OnPropertyChanged(nameof(WaitingAirplanesCount));

            AddLog($"[{DateTime.Now:HH:mm:ss}] Все потоки корректно завершены. Ресурсы освобождены.");
        }
    }

    private void SyncCountersToUi()
    {
        UpdateUi(() =>
        {
            if (!IsRunning) return;

            OnPropertyChanged(nameof(OccupiedRunwaysCount));
            OnPropertyChanged(nameof(WaitingAirplanesCount));
            OnPropertyChanged(nameof(LandedAirplanesCount));
        });
    }

    private void TrackTask(Task task)
    {
        lock (_tasksLock)
        {
            _activeTasks.Add(task);
        }

        task.ContinueWith(t =>
        {
            lock (_tasksLock)
            {
                _activeTasks.Remove(t);
            }
        }, TaskScheduler.Default);
    }

    private void AddLog(string message)
    {
        UpdateUi(() =>
        {
            Logs.Insert(0, message);
            if (Logs.Count > 200) Logs.RemoveAt(Logs.Count - 1);
        });
    }

    private static void UpdateUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;

        if (dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}