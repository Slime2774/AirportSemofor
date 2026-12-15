using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace AirportSemofor;

// Модель самолёта — каждый экземпляр работает в своей отдельной фоновой задаче
public class Airplane(string flightNumber) : INotifyPropertyChanged
{
    private string _status = "Подлетает";
    private int _assignedRunway;

    public string FlightNumber { get; } = flightNumber;

    // Текущий этап полёта для отображения в очереди в небе
    public string Status
    {
        get => _status;
        set { _status = value; OnPropertyChanged(); }
    }

    // Номер полосы, которую занял самолёт
    public int AssignedRunway
    {
        get => _assignedRunway;
        set { _assignedRunway = value; OnPropertyChanged(); }
    }

    // Главный жизненный цикл самолёта от прилёта до освобождения полосы
    public Task StartLifecycleAsync(
        SemaphoreSlim runwaySemaphore,
        ConcurrentQueue<Runway> availableRunways,
        int minLandingMs,
        int maxLandingMs,
        Action onEnteredWaiting,
        Action onStartedLanding,
        Action<bool, bool> onFinished,
        Action<string> log,
        CancellationToken token)
    {
        // Запускаем без передачи token в Task.Run, чтобы блок try/finally сработал всегда
        return Task.Run(async () =>
        {
            bool semaphoreAcquired = false; // Занял ли самолёт место в семафоре
            bool isWaiting = false;         // Ждёт ли самолёт сейчас в очереди в небе
            bool landedSuccess = false;     // Успешно ли завершилась посадка
            Runway? currentRunway = null;

            try
            {
                // 1. Самолёт прилетел и встал в очередь ожидания в небе
                Status = "В небе (ожидает полосу)";
                isWaiting = true;
                onEnteredWaiting();
                log($"[{DateTime.Now:HH:mm:ss}] Борт {FlightNumber} прибыл и ждёт свободную полосу.");

                // 2. Ждём свободное место в семафоре (если все полосы заняты — поток ждёт здесь)
                await runwaySemaphore.WaitAsync(token);
                semaphoreAcquired = true;

                // Забираем конкретную свободную полосу из потокобезопасной очереди
                if (availableRunways.TryDequeue(out currentRunway))
                {
                    AssignedRunway = currentRunway.Number;
                    currentRunway.LandingProgress = 0.0;
                    currentRunway.CurrentAirplane = FlightNumber;
                    currentRunway.IsOccupied = true;
                }

                // Самолёт вышел из очереди и начал пробег по полосе
                isWaiting = false;
                int landingDurationMs = Random.Shared.Next(minLandingMs, maxLandingMs + 1);
                Status = $"Садится на ВПП №{AssignedRunway} ({landingDurationMs / 1000.0:F1} с)";
                onStartedLanding();
                log($"[{DateTime.Now:HH:mm:ss}] Борт {FlightNumber} занял ВПП №{AssignedRunway} на {landingDurationMs / 1000.0:F1} сек.");

                // 3. Плавно двигаем самолёт по полосе за случайное время t
                var stopwatch = Stopwatch.StartNew();
                while (stopwatch.ElapsedMilliseconds < landingDurationMs)
                {
                    token.ThrowIfCancellationRequested();

                    if (currentRunway != null)
                    {
                        currentRunway.LandingProgress = Math.Clamp(
                            (double)stopwatch.ElapsedMilliseconds / landingDurationMs, 0.0, 1.0);
                    }

                    int remaining = landingDurationMs - (int)stopwatch.ElapsedMilliseconds;
                    if (remaining > 0)
                    {
                        await Task.Delay(Math.Min(33, remaining), token);
                    }
                }

                if (currentRunway != null)
                {
                    currentRunway.LandingProgress = 1.0;
                }

                // 4. Посадка успешно завершена — самолёт уходит с полосы
                landedSuccess = true;
                Status = "Приземлился";
                log($"[{DateTime.Now:HH:mm:ss}] Борт {FlightNumber} завершил посадку и освободил ВПП №{AssignedRunway}.");
            }
            catch (OperationCanceledException)
            {
                // Сюда попадаем при нажатии "Стоп" или закрытии окна
                Status = "Отменён (диспетчер)";
            }
            finally
            {
                // Возвращаем полосу обратно в очередь свободных, если мы её занимали
                if (currentRunway != null)
                {
                    currentRunway.IsOccupied = false;
                    currentRunway.CurrentAirplane = "СВОБОДНА";
                    currentRunway.LandingProgress = 0.0;
                    availableRunways.Enqueue(currentRunway);
                }

                // Освобождаем семафор строго в том случае, если успели его занять
                if (semaphoreAcquired)
                {
                    runwaySemaphore.Release();
                }

                // Передаём точные флаги состояния для обновления счётчиков
                onFinished(landedSuccess, isWaiting);
            }
        });
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}