// Стенд: настоящий CandleManager из серверной сборки, вместо биржи — имитация, первый запрос истории которой не отвечает (как 502 24.12.2026).
// Ожидание: связь всё время Connect, переподключения нет, но серия сама догружает свечи через ~1 мин. Код возврата 1, если нет.
// Перед запуском собрать headless (bash headless/shimloop.sh). Запуск: dotnet run --project tools/candle-history-retry-check
using System.Reflection;
using System.Runtime.CompilerServices;
using OsEngine.Entity;
using OsEngine.Market;
using OsEngine.Market.Servers;
using OsEngine.Market.Servers.Entity;

Directory.SetCurrentDirectory(Directory.CreateTempSubdirectory().FullName);
Directory.CreateDirectory("Engine");
const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

var worked = (MemberInfo?)typeof(OsEngine.MainWindow).GetField("ProccesIsWorked") ?? typeof(OsEngine.MainWindow).GetProperty("ProccesIsWorked");
if (worked is FieldInfo wf) wf.SetValue(null, true); else ((PropertyInfo)worked!).SetValue(null, true);
var exchange = DispatchProxy.Create<IServerRealization, FakeExchange>();
var server = (AServer)RuntimeHelpers.GetUninitializedObject(typeof(FakeServer));
void Set(string name, object value) => typeof(AServer).GetField(name, F)!.SetValue(server, value);
Set("_serverRealization", exchange);
Set("_serverConnectStatus", ServerConnectStatus.Connect);
Set("_needToSaveCandlesParam", new ServerParameterBool());
Set("_needToSaveTicksParam", new ServerParameterBool());
int std = (int)typeof(AServer).GetField("_serverStandardParamsCount", F | BindingFlags.Static)!.GetValue(server)!;
if (std == 0) { std = 12; Set("_serverStandardParamsCount", std); }
FakeExchange.Params = Enumerable.Range(0, std).Select(_ => (IServerParameter)new ServerParameterInt { Value = 100 }).ToList();

server.ServerParameters = FakeExchange.Params;
var manager = new CandleManager(server, StartProgram.IsOsTrader);
Set("_candleManager", manager);
manager.LogMessageEvent += (m, t) => Console.WriteLine($"{DateTime.UtcNow:HH:mm:ss} [{t}] {m}");

var builder = new TimeFrameBuilder(StartProgram.IsOsTrader) { TimeFrame = TimeFrame.Min15 };
var series = new CandleSeries(builder, new Security { Name = "TRUMP", NameClass = "USDC" }, StartProgram.IsOsTrader);
var start = DateTime.UtcNow;
manager.StartSeries(series);

while ((DateTime.UtcNow - start).TotalSeconds < 90 && !(series.CandlesAll?.Count > 0)) Thread.Sleep(200);
double sec = (DateTime.UtcNow - start).TotalSeconds;
Thread.Sleep(3000); // после успеха новых запросов быть не должно
bool ok = series.CandlesAll?.Count == 100 && series.IsStarted && !series.HistoryPending && FakeExchange.Requests == 2 && sec > 50;
Console.WriteLine($"свечей={series.CandlesAll?.Count ?? 0}, запросов={FakeExchange.Requests}, через {sec:F0} с, started={series.IsStarted}, pending={series.HistoryPending}: {(ok ? "OK" : "ОШИБКА")}");
Environment.Exit(ok ? 0 : 1);

abstract class FakeBase : AServer { }
class FakeServer : FakeBase { }

public class FakeExchange : DispatchProxy
{
    public static int Requests;
    public static List<IServerParameter> Params = new();
    protected override object? Invoke(MethodInfo? m, object?[]? args)
    {
        switch (m!.Name)
        {
            case "get_ServerType": return ServerType.HyperliquidFutures;
            case "get_ServerStatus": return ServerConnectStatus.Connect;
            case "get_ServerParameters": return Params;
            case "GetLastCandleHistory":
                if (Interlocked.Increment(ref Requests) == 1) return null; // сбой биржи
                var t = DateTime.UtcNow.Date;
                return Enumerable.Range(0, 100).Select(i => new Candle { TimeStart = t.AddMinutes(15 * (i - 100)), Open = 1, High = 1, Low = 1, Close = 1, Volume = 1, State = CandleState.Finished }).ToList();
        }
        return m.ReturnType.IsValueType && m.ReturnType != typeof(void) ? Activator.CreateInstance(m.ReturnType) : null;
    }
}
