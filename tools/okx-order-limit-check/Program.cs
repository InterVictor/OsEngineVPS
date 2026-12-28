// Стенд: частота заявок OKX у лид-трейдера (4 заявки за 2 с на инструмент). Настоящий OkxServerRealization против поддельной биржи
// на localhost: биржа сама считает окно и отвечает 50011, как OKX. Реальных заявок и ключей нет.
// Запуск: dotnet run --project tools/okx-order-limit-check   (код выхода - число непройденных проверок)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OsEngine.Entity;
using OsEngine.Logging;
using OsEngine.Market.Servers;
using OsEngine.Market.Servers.OKX;

class FakeOkx
{
    public int Port;
    public int Limit = 4;
    public string Role = "1";
    public bool ConfigFails;
    public int LatencyMax;
    public int ForceRateLimit;          // столько ближайших заявок отклонить по 50011 независимо от окна
    public string ForceError;           // другая ошибка биржи
    public List<(double T, string Inst, string Id)> Accepted = new();
    public int Rejected;
    public int Requests;
    public List<(double T, string Id)> Cancels = new();
    private readonly Dictionary<string, List<double>> _window = new();
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private readonly HttpListener _l = new();
    private readonly Random _rnd = new(1);

    public double Now => _sw.Elapsed.TotalSeconds;

    public FakeOkx(int port)
    {
        Port = port;
        _l.Prefixes.Add($"http://localhost:{port}/");
        _l.Start();
        new Thread(() => { while (true) { HttpListenerContext c; try { c = _l.GetContext(); } catch { return; } ThreadPool.QueueUserWorkItem(_ => Handle(c)); } }) { IsBackground = true }.Start();
    }

    public void Stop() => _l.Close();

    private void Handle(HttpListenerContext c)
    {
        string body = new StreamReader(c.Request.InputStream).ReadToEnd();
        string path = c.Request.Url.AbsolutePath;
        string answer = "{\"code\":\"0\",\"data\":[],\"msg\":\"\"}";
        int before, after;
        lock (_rnd) { before = _rnd.Next(LatencyMax + 1); after = _rnd.Next(LatencyMax + 1); }
        Thread.Sleep(before);

        if (path.EndsWith("/account/config"))
        {
            answer = ConfigFails ? "{\"code\":\"50001\",\"data\":[],\"msg\":\"unavailable\"}"
                : "{\"code\":\"0\",\"data\":[{\"posMode\":\"long_short_mode\",\"roleType\":\"" + Role + "\",\"traderInsts\":[]}],\"msg\":\"\"}";
        }
        else if (path.EndsWith("/trade/order") && c.Request.HttpMethod == "POST")
        {
            JObject o = JObject.Parse(body);
            string inst = (string)o["instId"], id = (string)o["clOrdId"];
            lock (_window)
            {
                Requests++;
                double now = Now;
                if (!_window.TryGetValue(inst, out var w)) { _window[inst] = w = new(); }
                w.RemoveAll(t => now - t >= 2.0);
                if (ForceError != null) { Rejected++; answer = Err("51008", ForceError); }
                else if (ForceRateLimit > 0 || w.Count >= Limit)
                {
                    if (ForceRateLimit > 0) { ForceRateLimit--; }
                    Rejected++;
                    answer = Err("50011", "Rate limit reached. Refer to API documentation and throttle requests accordingly. ");
                }
                else { w.Add(now); Accepted.Add((now, inst, id)); answer = "{\"code\":\"0\",\"data\":[{\"ordId\":\"9" + id + "\",\"clOrdId\":\"" + id + "\",\"sCode\":\"0\",\"sMsg\":\"\"}],\"msg\":\"\"}"; }
            }
        }
        else if (path.EndsWith("/trade/cancel-order"))
        {
            lock (Cancels) { Cancels.Add((Now, (string)JObject.Parse(body)["ordId"])); }
        }

        Thread.Sleep(after);
        byte[] b = Encoding.UTF8.GetBytes(answer);
        c.Response.ContentType = "application/json";
        try { c.Response.OutputStream.Write(b, 0, b.Length); c.Response.Close(); } catch { }
    }

    private static string Err(string code, string msg) => "{\"code\":\"1\",\"data\":[{\"ordId\":\"\",\"sCode\":\"" + code + "\",\"sMsg\":\"" + msg + "\"}],\"msg\":\"\"}";
}

class Bench : IDisposable
{
    private static int _port = 18650;
    private static int _num = 1000;
    public FakeOkx X;
    public OkxServerRealization R;
    public List<int> Failed = new();
    public List<string> Errors = new();

    public Bench(Action<FakeOkx> setup = null)
    {
        X = new FakeOkx(_port++);
        setup?.Invoke(X);
        R = new OkxServerRealization();
        Set("_baseUrl", "http://localhost:" + X.Port);
        Set("_publicKey", "k"); Set("_secretKey", "s"); Set("_password", "p"); Set("_marginMode", "cross");
        Set("_hedgeMode", true);
        var dict = (System.Collections.IDictionary)F("_securitiesDict").GetValue(R);
        foreach (string n in new[] { "ACT-USDT-SWAP", "XPL-USDT-SWAP" })
        {
            dict[n] = new Security { Name = n, NameId = n + "_1", PriceStep = 0.000001m, VolumeStep = 1, MinTradeAmount = 1 };
        }
        R.MyOrderEvent += o => { if (o.State == OrderStateType.Fail) { lock (Failed) { Failed.Add(o.NumberUser); } } };
        R.LogMessageEvent += (m, t) => { if (t == LogMessageType.Error) { lock (Errors) { Errors.Add(m); } } };
        R.ServerStatus = ServerConnectStatus.Connect;
        typeof(OkxServerRealization).GetMethod("SetPositionModeThread", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(R, null);
        Errors.Clear();
    }

    private static FieldInfo F(string n) => typeof(OkxServerRealization).GetField(n, BindingFlags.NonPublic | BindingFlags.Instance);
    private void Set(string n, object v) => F(n).SetValue(R, v);

    public Order New(string inst = "ACT-USDT-SWAP", OrderPriceType type = OrderPriceType.Limit) => new Order
    {
        SecurityNameCode = inst, SecurityClassCode = "SWAP_USDT", NumberUser = Interlocked.Increment(ref _num), Side = Side.Sell,
        Price = 0.007m, Volume = 1000, TypeOrder = type, PositionConditionType = OrderPositionConditionType.Open
    };

    public List<Order> Send(int n, string inst = "ACT-USDT-SWAP", OrderPriceType type = OrderPriceType.Limit)
    {
        List<Order> l = new();
        for (int i = 0; i < n; i++) { Order o = New(inst, type); l.Add(o); R.SendOrder(o); }
        return l;
    }

    // ждём, пока каждая заявка принята или отклонена
    public bool Wait(int n, double sec)
    {
        Stopwatch s = Stopwatch.StartNew();
        while (s.Elapsed.TotalSeconds < sec) { lock (X.Accepted) { if (X.Accepted.Count + Failed.Count >= n) { Thread.Sleep(150); return true; } } Thread.Sleep(10); }
        return false;
    }

    public void Dispose() { R.IsCompletelyDeleted = true; X.Stop(); }
}

static class Program
{
    static int _bad;
    static void Check(string name, bool ok, string info = "")
    {
        if (!ok) { _bad++; }
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (info == "" ? "" : "  [" + info + "]"));
    }

    static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        using (Bench b = new())
        {
            b.Send(7); bool done = b.Wait(7, 8);
            Check("1. лид-трейдер, сетка из 7 заявок: все приняты, отказов биржи нет", done && b.X.Accepted.Count == 7 && b.X.Rejected == 0 && b.Failed.Count == 0, $"принято {b.X.Accepted.Count}, отказов {b.X.Rejected}, Fail {b.Failed.Count}");
            Check("1. порядок заявок сохранён", b.X.Accepted.Select(a => int.Parse(a.Id)).SequenceEqual(b.X.Accepted.Select(a => int.Parse(a.Id)).OrderBy(v => v)));
        }

        using (Bench b = new(x => x.LatencyMax = 150))
        {
            b.Send(13); b.Wait(13, 14);
            Check("2. 13 заявок при плавающей задержке сети: отказов нет", b.X.Accepted.Count == 13 && b.X.Rejected == 0, $"принято {b.X.Accepted.Count}, отказов {b.X.Rejected}");
        }

        using (Bench b = new())
        {
            Stopwatch s = Stopwatch.StartNew();
            b.Send(7); double back = s.Elapsed.TotalSeconds; double t0 = b.X.Now;
            b.Send(1, "XPL-USDT-SWAP");
            Order c = b.New(); c.NumberMarket = "777"; b.R.CancelOrder(c);
            Thread.Sleep(600);
            Check("3. SendOrder не держит общий поток", back < 0.6, $"{back:0.00} с");
            var xpl = b.X.Accepted.Where(a => a.Inst == "XPL-USDT-SWAP").ToList();
            Check("3. другая монета не ждёт очередь ACT", xpl.Count == 1 && xpl[0].T - t0 < 0.5);
            Check("3. отмена не ждёт очередь", b.X.Cancels.Count == 1 && b.X.Cancels[0].T - t0 < 0.5);
            b.Wait(8, 6);
        }

        using (Bench b = new())
        {
            b.Send(12); Thread.Sleep(500);
            Order m = b.Send(1, type: OrderPriceType.Market)[0];
            b.Wait(13, 12);
            int place = b.X.Accepted.FindIndex(a => a.Id == m.NumberUser.ToString());
            Check("4. рыночная заявка (стоп) обходит ждущие лимитки", place == 4 && b.X.Rejected == 0, $"место {place + 1} из {b.X.Accepted.Count}, отказов {b.X.Rejected}");
        }

        using (Bench b = new(x => x.ForceRateLimit = 2))
        {
            b.Send(1); b.Wait(1, 10);
            Check("5. отказ 50011 повторяется сам, робот не видит Fail", b.X.Accepted.Count == 1 && b.Failed.Count == 0, $"запросов {b.X.Requests}, Fail {b.Failed.Count}");
            Check("5. в аварийный лог повтор не пишется", b.Errors.Count == 0, string.Join(" | ", b.Errors));
        }

        using (Bench b = new(x => x.ForceRateLimit = 1000))
        {
            b.Send(1); b.Wait(1, 14);
            Check("6. бесконечные отказы: Fail и запись в аварийный лог", b.Failed.Count == 1 && b.Errors.Count == 1 && b.X.Requests <= 5, $"запросов {b.X.Requests}");
        }

        using (Bench b = new(x => x.ForceError = "Insufficient margin"))
        {
            b.Send(1); b.Wait(1, 3);
            Check("7. другая ошибка биржи: сразу Fail, без повтора", b.Failed.Count == 1 && b.X.Requests == 1);
        }

        using (Bench b = new(x => { x.Role = "0"; x.Limit = 60; }))
        {
            Stopwatch s = Stopwatch.StartNew();
            b.Send(12); double t = s.Elapsed.TotalSeconds; b.Wait(12, 3);
            Check("8. обычный счёт: без очереди, как раньше", b.X.Accepted.Count == 12 && b.X.Accepted.Last().T - b.X.Accepted[0].T < 1.5, $"{t:0.00} с");
        }

        using (Bench b = new(x => x.ConfigFails = true))
        {
            b.Send(7); b.Wait(7, 8);
            Check("9. роль счёта не прочитана: лимит лид-трейдера соблюдается", b.X.Accepted.Count == 7 && b.X.Rejected == 0, $"отказов {b.X.Rejected}");
        }

        using (Bench b = new())
        {
            b.Send(7); Thread.Sleep(700);
            b.R.ServerStatus = ServerConnectStatus.Disconnect; b.Wait(7, 5);
            int acc = b.X.Accepted.Count; Thread.Sleep(2500);
            Check("10. разрыв связи: ждущие заявки получают Fail и позже не уходят", acc == 4 && b.Failed.Count == 3 && b.X.Accepted.Count == 4, $"принято {b.X.Accepted.Count}, Fail {b.Failed.Count}");
        }

        using (Bench b = new())
        {
            List<Order> l = b.Send(7); Thread.Sleep(700);
            OrderStateType st = b.R.GetOrderStatus(l[6]);
            Check("11. проверка статуса ждущей заявки: None без ошибки в логе", st == OrderStateType.None && b.Errors.Count == 0, string.Join(" | ", b.Errors));
            b.Wait(7, 6);
        }

        Console.WriteLine(_bad == 0 ? "ИТОГ: все проверки пройдены" : "ИТОГ: не пройдено " + _bad);
        return _bad;
    }
}
