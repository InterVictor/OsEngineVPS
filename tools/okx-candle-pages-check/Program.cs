// Стенд: настоящий OkxServerRealization из серверной сборки, вместо OKX — локальный HTTP-сервер, который портит вторую страницу истории
// (как SOON 22.12.2026: страница из 300 свечей оборвалась, в истории молча осталась дыра на три дня).
// Ожидание: ряд либо сплошной, либо null (тогда CandleManager повторит загрузку). Код возврата 1, если нет.
// Перед запуском собрать headless (bash headless/shimloop.sh). Запуск: dotnet run --project tools/okx-candle-pages-check
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using OsEngine.Entity;
using OsEngine.Market.Servers.OKX;

Directory.SetCurrentDirectory(Directory.CreateTempSubdirectory().FullName);
const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
const long Bar = 15 * 60000;

string mode = "";
int failsLeft = 0, requests = 0;
var urls = new List<string>();

var free = new TcpListener(IPAddress.Loopback, 0);
free.Start();
int port = ((IPEndPoint)free.LocalEndpoint).Port;
free.Stop();
var http = new HttpListener();
http.Prefixes.Add($"http://127.0.0.1:{port}/");
http.Start();
_ = Task.Run(() =>
{
    while (true)
    {
        var c = http.GetContext();
        var q = c.Request.QueryString;
        long after = long.Parse(q["after"]!);
        int limit = int.Parse(q["limit"]!);
        requests++;
        if (!urls.Contains(c.Request.RawUrl!)) urls.Add(c.Request.RawUrl!);
        int page = urls.IndexOf(c.Request.RawUrl!) + 1;
        string body;
        if (page == 2 && failsLeft > 0)
        {
            failsLeft--;
            if (mode == "abort") { c.Response.Abort(); continue; }
            if (mode == "http500") c.Response.StatusCode = 500;
            body = mode == "code50" ? "{\"code\":\"50001\",\"msg\":\"unavailable\",\"data\":[]}" : mode == "nodata" ? "{\"code\":\"0\"}" : "oops";
        }
        else if (mode == "young" && page >= 2) body = "{\"code\":\"0\",\"msg\":\"\",\"data\":[]}";
        else
        {
            long t = (after - 1) / Bar * Bar;
            body = "{\"code\":\"0\",\"msg\":\"\",\"data\":[" + string.Join(",", Enumerable.Range(0, limit).Select(i => $"[\"{t - i * Bar}\",\"1\",\"2\",\"1\",\"2\",\"5\",\"5\",\"5\",\"1\"]")) + "]}";
        }
        var bytes = Encoding.UTF8.GetBytes(body);
        c.Response.OutputStream.Write(bytes);
        c.Response.Close();
    }
});

var server = (OkxServerRealization)RuntimeHelpers.GetUninitializedObject(typeof(OkxServerRealization));
typeof(OkxServerRealization).GetField("_baseUrl", F)!.SetValue(server, $"http://127.0.0.1:{port}");
server._rateGateCandles = new OsEngine.Market.Servers.Entity.RateGate(1, TimeSpan.FromMilliseconds(60));
server._rateGateCandlesHistory = new OsEngine.Market.Servers.Entity.RateGate(1, TimeSpan.FromMilliseconds(110));
int errors = 0;
server.LogMessageEvent += (m, t) => { if (t == OsEngine.Logging.LogMessageType.Error) errors++; };
var builder = new TimeFrameBuilder(OsEngine.Entity.StartProgram.IsOsTrader) { TimeFrame = TimeFrame.Min15 };
bool allOk = true;

// expected: число свечей, null — загрузка признана неудачной
void Check(string name, string m, int fails, int? expected, int expectedErrors)
{
    mode = m; failsLeft = fails; requests = 0; errors = 0; urls.Clear();
    var list = server.GetLastCandleHistory(new Security { Name = "SOON-USDT-SWAP" }, builder, 650);
    int gaps = list == null ? 0 : Enumerable.Range(1, Math.Max(0, list.Count - 1)).Count(i => list[i].TimeStart - list[i - 1].TimeStart != TimeSpan.FromMinutes(15));
    bool ok = list?.Count == expected && gaps == 0 && errors == expectedErrors;
    allOk &= ok;
    Console.WriteLine($"{(ok ? "OK    " : "ОШИБКА")} {name}: свечей={(list == null ? "null" : list.Count)}, дыр={gaps}, запросов={requests}, ошибок в логе={errors}");
}

Check("без сбоев", "ok", 0, 650, 0);
Check("обрыв связи дважды", "abort", 2, 650, 0);
Check("HTTP 500 дважды", "http500", 2, 650, 0);
Check("код 50001 один раз", "code50", 1, 650, 0);
Check("ответ без data один раз", "nodata", 1, 650, 0);
Check("обрыв без восстановления", "abort", 99, null, 1);
Check("молодая бумага, пустые страницы", "young", 0, 300, 0);
Environment.Exit(allOk ? 0 : 1);
