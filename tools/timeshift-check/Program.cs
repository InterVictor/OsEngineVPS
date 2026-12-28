// Стенд: TimeShiftCandle через полночь. Реальный класс из OsEngine, поток сделок раз в 7 с, начало со смещением 3 с (чтобы сделка не попала ровно на границу сетки).
// Ожидание для каждого сдвига: все старты свечей лежат на сетке (сдвиг + k*15 мин), без дыр и перекрытий. Код возврата 1 при ошибке.
using System.Reflection;
using OsEngine.Candles.Series;
using OsEngine.Entity;

int bad = 0;
foreach (int shift in new[] { 0, 30, -30, 45, -3 })
{
    var s = new TimeShiftCandle();
    var t = typeof(TimeShiftCandle);
    t.GetField("_timeFrameSpan", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(s, TimeSpan.FromMinutes(15));
    s.SecondsShift = (OsEngine.Candles.Factory.CandlesParameterInt)Activator.CreateInstance(typeof(OsEngine.Candles.Factory.CandlesParameterInt), new object[] { "SecondsShift", "x", shift });
    t.GetMethod("CreateCandlesTimes", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(s, null);
    var d0 = new DateTime(2026, 10, 29, 22, 0, 3);
    for (var tm = d0; tm < d0.AddHours(4); tm = tm.AddSeconds(7)) s.UpDateCandle(tm, 100, 1, false, Side.Buy);
    var c = s.CandlesAll; int err = 0;
    for (int i = 0; i < c.Count; i++)
    {
        var st = c[i].TimeStart; long sec = (long)(st - new DateTime(2026, 10, 29)).TotalSeconds - shift;
        bool onGrid = ((sec % 900) + 900) % 900 == 0;
        bool chain = i == 0 || st - c[i - 1].TimeStart == TimeSpan.FromMinutes(15);
        if (!onGrid || !chain) { err++; Console.WriteLine($"  shift {shift}: bad start {st:HH:mm:ss} onGrid={onGrid} chain={chain}"); }
    }
    Console.WriteLine($"shift {shift,4}: candles={c.Count} errors={err}");
    bad += err;
}

// Сценарий 2 (2026-11-23): достройка истории после переподключения. История с биржи — ровные 15-минутки до 19:15:00 включительно
// (последняя может быть ещё формирующейся), затем живые сделки с момента переподключения. Раньше при сдвиге > 0 первая сделка в
// [19:30:00, 19:30:00 + сдвиг) открывала свечу 19:15:00 + сдвиг — вторую за тот же период (дубль BybitCopy160, ложные аварийные выходы).
// Ожидание: соседние старты не ближе полубара и не дальше полутора баров; все живые свечи после первой — на сетке со сдвигом.
int bad2 = 0;
foreach (int shift in new[] { 0, 10, 20, 30, 45, -30, -3 })
foreach (var restart in new[] { new TimeSpan(19, 20, 3), new TimeSpan(19, 30, 5), new TimeSpan(19, 32, 3) })
{
    var s = new TimeShiftCandle();
    var t = typeof(TimeShiftCandle);
    t.GetField("_timeFrameSpan", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(s, TimeSpan.FromMinutes(15));
    s.SecondsShift = (OsEngine.Candles.Factory.CandlesParameterInt)Activator.CreateInstance(typeof(OsEngine.Candles.Factory.CandlesParameterInt), new object[] { "SecondsShift", "x", shift });
    t.GetMethod("CreateCandlesTimes", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(s, null);
    var day = new DateTime(2026, 11, 22);
    var hist = new List<Candle>();
    for (var st = day.AddHours(17); st <= day.AddHours(19).AddMinutes(15); st = st.AddMinutes(15))
        hist.Add(new Candle { TimeStart = st, Open = 100, High = 100, Low = 100, Close = 100, Volume = 1, State = CandleState.Finished });
    s.CandlesAll = hist;
    int nHist = hist.Count;
    var d0 = day + restart;
    for (var tm = d0; tm < d0.AddHours(2); tm = tm.AddSeconds(7)) s.UpDateCandle(tm, 100, 1, false, Side.Buy);
    var c = s.CandlesAll; int err = 0;
    for (int i = 1; i < c.Count; i++)
    {
        var step = c[i].TimeStart - c[i - 1].TimeStart;
        bool stepOk = step >= TimeSpan.FromMinutes(7.5) && step <= TimeSpan.FromMinutes(22.5);
        long sec = (long)(c[i].TimeStart - day).TotalSeconds - shift;
        bool onGrid = i < nHist || i == nHist || ((sec % 900) + 900) % 900 == 0;
        if (!stepOk || !onGrid) { err++; Console.WriteLine($"  shift {shift}, restart {restart}: {c[i - 1].TimeStart:HH:mm:ss} -> {c[i].TimeStart:HH:mm:ss} step={step.TotalSeconds}s onGrid={onGrid}"); }
    }
    Console.WriteLine($"history shift {shift,4} restart {restart}: candles={c.Count} (history {nHist}) errors={err}");
    bad2 += err;
}

// Сценарий 3 (2026-12-02): GetCandleEndTime — время, когда CandleSeries.SetNewTime закрывает свечу по таймеру сервера, должно
// совпадать с моментом, когда UpDateCandle сам начал бы новую свечу (сделка за 1 с до конца — та же свеча, сделка в конце — новая).
// Свеча на сетке (первая сделка через 3 с после старта) и не на сетке (история с ровным временем 19:15:00).
int bad3 = 0;
foreach (int shift in new[] { 0, 10, 20, 30, 45, -30, -3 })
foreach (bool offGrid in new[] { false, true })
{
    var s = new TimeShiftCandle();
    var t = typeof(TimeShiftCandle);
    t.GetField("_timeFrameSpan", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(s, TimeSpan.FromMinutes(15));
    s.SecondsShift = (OsEngine.Candles.Factory.CandlesParameterInt)Activator.CreateInstance(typeof(OsEngine.Candles.Factory.CandlesParameterInt), new object[] { "SecondsShift", "x", shift });
    t.GetMethod("CreateCandlesTimes", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(s, null);
    var day = new DateTime(2026, 12, 2);
    if (offGrid)
        s.CandlesAll = new List<Candle> { new Candle { TimeStart = day.AddHours(19).AddMinutes(15), Open = 100, High = 100, Low = 100, Close = 100, Volume = 1, State = CandleState.Started } };
    else
        s.UpDateCandle(day.AddHours(19).AddMinutes(15).AddSeconds(shift + 3), 100, 1, false, Side.Buy);
    var last = s.CandlesAll[^1];
    var end = s.GetCandleEndTime(last);
    int n = s.CandlesAll.Count;
    s.UpDateCandle(end.AddSeconds(-1), 100, 1, false, Side.Buy);
    bool sameBefore = s.CandlesAll.Count == n;
    s.UpDateCandle(end, 100, 1, false, Side.Buy);
    bool newAtEnd = s.CandlesAll.Count == n + 1;
    bool ok = sameBefore && newAtEnd;
    if (!ok) bad3++;
    Console.WriteLine($"end shift {shift,4} {(offGrid ? "off-grid" : "on-grid ")}: start {last.TimeStart:HH:mm:ss} end {end:HH:mm:ss} {(ok ? "ok" : "ERROR")} (same before={sameBefore}, new at end={newAtEnd})");
}
Environment.ExitCode = bad + bad2 + bad3 == 0 ? 0 : 1;
