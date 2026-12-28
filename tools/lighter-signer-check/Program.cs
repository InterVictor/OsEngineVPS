// Прототип подписи Lighter: загрузка нативной библиотеки lighter-signer (lighter-go) через P/Invoke.
// Режимы: gen <файл-ключа>   — создать пару ключей, приватный ключ записать в файл, публичный напечатать;
//         sign <файл-ключа>  — подписать тестовый ордер с фиксированными входными данными (без сети), напечатать хеши подписи.
//         check <файл-ключа> <индекс ключа> <индекс аккаунта> — основная сеть, только чтение: CheckClient, токен, данные аккаунта.
// Путь к библиотеке — переменная LIGHTER_SIGNER_LIB. Приватный ключ в вывод не печатается.
using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;

internal static class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ApiKeyResponse { public IntPtr privateKey; public IntPtr publicKey; public IntPtr err; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SignedTxResponse { public byte txType; public IntPtr txInfo; public IntPtr txHash; public IntPtr messageToSign; public IntPtr err; }

    private const string Lib = "lighter-signer";

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern ApiKeyResponse GenerateAPIKey();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CreateClient(IntPtr url, IntPtr privateKey, int chainId, int apiKeyIndex, long accountIndex);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern SignedTxResponse SignCreateOrder(long marketIndex, long clientOrderIndex, long baseAmount, int price,
        int isAsk, int orderType, int timeInForce, int reduceOnly, int triggerPrice, long orderExpiry,
        long integratorAccountIndex, int integratorTakerFee, int integratorMakerFee,
        byte selfTradeBehaviorMode, byte selfTradeEqualityMode, byte skipNonce, long nonce, int apiKeyIndex, long accountIndex);

    [StructLayout(LayoutKind.Sequential)]
    private struct StrOrErr { public IntPtr str; public IntPtr err; }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CheckClient(int apiKeyIndex, long accountIndex);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern StrOrErr CreateAuthToken(long deadline, int apiKeyIndex, long accountIndex);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern void Free(IntPtr ptr);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern SignedTxResponse SignCancelOrder(long marketIndex, long orderIndex, byte skipNonce, long nonce, int apiKeyIndex, long accountIndex);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern SignedTxResponse SignUpdateLeverage(long marketIndex, int initialMarginFraction, int marginMode, byte skipNonce, long nonce, int apiKeyIndex, long accountIndex);

    private const string MainnetUrl = "https://mainnet.zklighter.elliot.ai";
    private const int MainnetChainId = 304;

    private static void Get(HttpClient http, string path, string auth)
    {
        HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, MainnetUrl + path);
        if (auth != null) req.Headers.TryAddWithoutValidation("Authorization", auth);
        HttpResponseMessage resp = http.Send(req);
        string body = new StreamReader(resp.Content.ReadAsStream()).ReadToEnd();
        Console.WriteLine("GET " + path.Split('?')[0] + " -> " + (int)resp.StatusCode + " " + (body.Length > 1500 ? body.Substring(0, 1500) + "…" : body));
    }

    private static string Post(HttpClient http, SignedTxResponse tx)
    {
        MultipartFormDataContent form = new MultipartFormDataContent();
        form.Add(new StringContent(tx.txType.ToString()), "tx_type");
        form.Add(new StringContent(Str(tx.txInfo)), "tx_info");
        HttpResponseMessage resp = http.PostAsync(MainnetUrl + "/api/v1/sendTx", form).GetAwaiter().GetResult();
        string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        Console.WriteLine("POST /api/v1/sendTx -> " + (int)resp.StatusCode + " " + body);
        return body;
    }

    // Тестовый ордер на основной сети: ENA (рынок 29), покупка лимитным Post-Only далеко ниже рынка, затем отмена.
    // Жёсткие ограничения зашиты в код: рынок, сторона, цена не выше 0.15, сумма ордера не выше 12 USDC.
    private static int Order(string keyFile, int apiKeyIndex, long accountIndex)
    {
        const long marketIndex = 29;
        const long baseAmount = 750;      // 75.0 ENA (size_decimals 1)
        const int price = 14000;          // 0.14000 (price_decimals 5)
        if (price > 15000 || baseAmount * (long)price / 10 / 100000.0 > 12) { Console.WriteLine("Ограничения безопасности нарушены"); return 1; }

        string privateKey = File.ReadAllText(keyFile).Trim();
        IntPtr err = CreateClient(Marshal.StringToCoTaskMemUTF8(MainnetUrl), Marshal.StringToCoTaskMemUTF8(privateKey), MainnetChainId, apiKeyIndex, accountIndex);
        if (err != IntPtr.Zero) { Console.WriteLine("CreateClient ошибка " + Str(err)); return 1; }

        using HttpClient http = new HttpClient();
        long clientOrderIndex = DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 1000000000;
        long expiry = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeMilliseconds();

        SignedTxResponse tx = SignCreateOrder(marketIndex, clientOrderIndex, baseAmount, price, 0, 0, 2, 0, 0, expiry,
            0, 0, 0, 0, 0, 0, -1, apiKeyIndex, accountIndex);
        if (tx.err != IntPtr.Zero) { Console.WriteLine("SignCreateOrder ошибка: " + Str(tx.err)); return 1; }
        Console.WriteLine("Ордер подписан, clientOrderIndex=" + clientOrderIndex + ", отправляю…");
        string sent = Post(http, tx);
        if (!sent.Contains("\"code\":200")) { Console.WriteLine("Биржа не приняла ордер, отмена не требуется"); return 1; }

        // ждём появления ордера в списке активных
        System.Text.Json.JsonElement? mine = null;
        string auth = null;
        for (int i = 0; i < 20 && mine == null; i++)
        {
            System.Threading.Thread.Sleep(1500);
            StrOrErr tok = CreateAuthToken(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600, apiKeyIndex, accountIndex);
            auth = Str(tok.str);
            HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, MainnetUrl + "/api/v1/accountActiveOrders?account_index=" + accountIndex + "&market_id=" + marketIndex);
            req.Headers.TryAddWithoutValidation("Authorization", auth);
            string body = new StreamReader(http.Send(req).Content.ReadAsStream()).ReadToEnd();
            System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("orders", out System.Text.Json.JsonElement orders))
            {
                foreach (System.Text.Json.JsonElement o in orders.EnumerateArray())
                {
                    if (o.TryGetProperty("client_order_index", out System.Text.Json.JsonElement c) && c.GetInt64() == clientOrderIndex)
                    {
                        mine = o.Clone();
                        Console.WriteLine("Ордер в списке активных: " + o.ToString());
                    }
                }
            }
        }
        if (mine == null) { Console.WriteLine("Ордер не появился в списке активных за 30 с. ВНИМАНИЕ: проверьте вручную, отмена не отправлена"); return 1; }

        long orderIndex = mine.Value.GetProperty("order_index").GetInt64();
        SignedTxResponse cancel = SignCancelOrder(marketIndex, orderIndex, 0, -1, apiKeyIndex, accountIndex);
        if (cancel.err != IntPtr.Zero) { Console.WriteLine("SignCancelOrder ошибка: " + Str(cancel.err)); return 1; }
        Console.WriteLine("Отмена ордера " + orderIndex + "…");
        Post(http, cancel);

        System.Threading.Thread.Sleep(3000);
        Get(http, "/api/v1/accountActiveOrders?account_index=" + accountIndex + "&market_id=" + marketIndex, Str(CreateAuthToken(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600, apiKeyIndex, accountIndex).str));
        Get(http, "/api/v1/account?by=index&value=" + accountIndex, null);
        return 0;
    }

    private static string GetBody(HttpClient http, string path)
    {
        HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, MainnetUrl + path);
        return new StreamReader(http.Send(req).Content.ReadAsStream()).ReadToEnd();
    }

    // позиция аккаунта по рынку: размер (со знаком), средняя цена входа, залог
    private static decimal ReadPosition(HttpClient http, long accountIndex, long marketIndex, out string avgEntry, out string collateral)
    {
        System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(GetBody(http, "/api/v1/account?by=index&value=" + accountIndex));
        System.Text.Json.JsonElement acc = doc.RootElement.GetProperty("accounts")[0];
        collateral = acc.GetProperty("collateral").GetString();
        avgEntry = "-";
        foreach (System.Text.Json.JsonElement p in acc.GetProperty("positions").EnumerateArray())
        {
            if (p.GetProperty("market_id").GetInt64() != marketIndex) continue;
            avgEntry = p.GetProperty("avg_entry_price").GetString();
            decimal size = decimal.Parse(p.GetProperty("position").GetString(), System.Globalization.CultureInfo.InvariantCulture);
            return p.GetProperty("sign").GetInt32() < 0 ? -size : size;
        }
        return 0;
    }

    // Рыночный круг на ENA: покупка рыночным IOC минимального объёма и закрытие reduce-only рыночным ордером.
    // Жёсткие ограничения: рынок 29, сумма не выше 12 USDC, цена-ограничитель проскальзывания 1 %.
    private static int RoundTrip(string keyFile, int apiKeyIndex, long accountIndex)
    {
        const long marketIndex = 29;
        const long baseAmount = 520;      // 52.0 ENA (size_decimals 1), около 10.3 USDC
        string privateKey = File.ReadAllText(keyFile).Trim();
        IntPtr err = CreateClient(Marshal.StringToCoTaskMemUTF8(MainnetUrl), Marshal.StringToCoTaskMemUTF8(privateKey), MainnetChainId, apiKeyIndex, accountIndex);
        if (err != IntPtr.Zero) { Console.WriteLine("CreateClient ошибка " + Str(err)); return 1; }
        using HttpClient http = new HttpClient();

        string avg, coll;
        decimal start = ReadPosition(http, accountIndex, marketIndex, out avg, out coll);
        Console.WriteLine("До: позиция " + start + ", залог " + coll);
        if (start != 0) { Console.WriteLine("Позиция по ENA уже есть, остановка"); return 1; }

        System.Text.Json.JsonDocument book = System.Text.Json.JsonDocument.Parse(GetBody(http, "/api/v1/orderBookOrders?market_id=" + marketIndex + "&limit=3"));
        decimal ask = decimal.Parse(book.RootElement.GetProperty("asks")[0].GetProperty("price").GetString(), System.Globalization.CultureInfo.InvariantCulture);
        decimal bid = decimal.Parse(book.RootElement.GetProperty("bids")[0].GetProperty("price").GetString(), System.Globalization.CultureInfo.InvariantCulture);
        Console.WriteLine("Стакан: bid " + bid + ", ask " + ask);
        int buyCap = (int)Math.Ceiling(ask * 1.01m * 100000m);
        int sellCap = (int)Math.Floor(bid * 0.99m * 100000m);
        if (baseAmount / 10m * ask > 12m) { Console.WriteLine("Сумма выше предела безопасности"); return 1; }

        long cid = DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 1000000000;
        SignedTxResponse buy = SignCreateOrder(marketIndex, cid, baseAmount, buyCap, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, -1, apiKeyIndex, accountIndex);
        if (buy.err != IntPtr.Zero) { Console.WriteLine("Подпись покупки ошибка: " + Str(buy.err)); return 1; }
        Console.WriteLine("Покупка рыночным IOC, предел цены " + buyCap / 100000m);
        if (!Post(http, buy).Contains("\"code\":200")) return 1;

        decimal pos = 0;
        for (int i = 0; i < 15 && pos == 0; i++)
        {
            System.Threading.Thread.Sleep(1000);
            pos = ReadPosition(http, accountIndex, marketIndex, out avg, out coll);
        }
        Console.WriteLine("После покупки: позиция " + pos + ", средняя цена входа " + avg + ", залог " + coll);
        if (pos == 0) { Console.WriteLine("Покупка не исполнилась (IOC), ордеров на бирже не осталось"); return 1; }

        long sellSize = (long)(Math.Abs(pos) * 10m);
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            SignedTxResponse sell = SignCreateOrder(marketIndex, cid + attempt, sellSize, sellCap, pos > 0 ? 1 : 0, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, -1, apiKeyIndex, accountIndex);
            if (sell.err != IntPtr.Zero) { Console.WriteLine("Подпись закрытия ошибка: " + Str(sell.err)); continue; }
            Console.WriteLine("Закрытие рыночным reduce-only, попытка " + attempt + ", предел цены " + sellCap / 100000m);
            Post(http, sell);
            for (int i = 0; i < 12 && pos != 0; i++)
            {
                System.Threading.Thread.Sleep(1000);
                pos = ReadPosition(http, accountIndex, marketIndex, out avg, out coll);
            }
            if (pos == 0) break;
        }
        Console.WriteLine("Итог: позиция " + pos + ", залог " + coll + (pos != 0 ? "  ВНИМАНИЕ: позиция не закрыта, закройте вручную на сайте" : ""));
        Get(http, "/api/v1/account?by=index&value=" + accountIndex, null);
        return pos == 0 ? 0 : 1;
    }

    // Смена плеча на рынке: initialMarginFraction в десятитысячных (1000 = 10 % маржи = плечо 10x), режим маржи 0 = cross.
    private static int Leverage(string keyFile, int apiKeyIndex, long accountIndex, long marketIndex, int fraction)
    {
        string privateKey = File.ReadAllText(keyFile).Trim();
        IntPtr err = CreateClient(Marshal.StringToCoTaskMemUTF8(MainnetUrl), Marshal.StringToCoTaskMemUTF8(privateKey), MainnetChainId, apiKeyIndex, accountIndex);
        if (err != IntPtr.Zero) { Console.WriteLine("CreateClient ошибка " + Str(err)); return 1; }
        using HttpClient http = new HttpClient();
        SignedTxResponse tx = SignUpdateLeverage(marketIndex, fraction, 0, 0, -1, apiKeyIndex, accountIndex);
        if (tx.err != IntPtr.Zero) { Console.WriteLine("SignUpdateLeverage ошибка: " + Str(tx.err)); return 1; }
        Post(http, tx);
        System.Threading.Thread.Sleep(3000);
        HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, MainnetUrl + "/api/v1/account?by=index&value=" + accountIndex);
        string body = new StreamReader(http.Send(req).Content.ReadAsStream()).ReadToEnd();
        System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(body);
        foreach (System.Text.Json.JsonElement p in doc.RootElement.GetProperty("accounts")[0].GetProperty("positions").EnumerateArray())
        {
            if (p.GetProperty("market_id").GetInt64() == marketIndex)
            {
                Console.WriteLine("Позиция рынка " + marketIndex + ": initial_margin_fraction=" + p.GetProperty("initial_margin_fraction").GetString() + " margin_mode=" + p.GetProperty("margin_mode").GetInt32());
            }
        }
        return 0;
    }

    private static int Check(string keyFile, int apiKeyIndex, long accountIndex)
    {
        string privateKey = File.ReadAllText(keyFile).Trim();
        IntPtr url = Marshal.StringToCoTaskMemUTF8(MainnetUrl);
        IntPtr pk = Marshal.StringToCoTaskMemUTF8(privateKey);
        IntPtr err = CreateClient(url, pk, MainnetChainId, apiKeyIndex, accountIndex);
        Console.WriteLine("CreateClient: " + (err == IntPtr.Zero ? "ok" : "ошибка " + Str(err)));
        if (err != IntPtr.Zero) return 1;

        IntPtr chk = CheckClient(apiKeyIndex, accountIndex);
        Console.WriteLine("CheckClient (ключ совпадает с зарегистрированным на бирже): " + (chk == IntPtr.Zero ? "ok" : "ошибка " + Str(chk)));

        long deadline = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600;
        StrOrErr tok = CreateAuthToken(deadline, apiKeyIndex, accountIndex);
        if (tok.err != IntPtr.Zero) { Console.WriteLine("CreateAuthToken ошибка: " + Str(tok.err)); return 1; }
        string token = Str(tok.str);
        Console.WriteLine("CreateAuthToken: ok (длина " + token.Length + ", в вывод не печатается)");

        using HttpClient http = new HttpClient();
        Get(http, "/api/v1/account?by=index&value=" + accountIndex, null);
        Get(http, "/api/v1/nextNonce?account_index=" + accountIndex + "&api_key_index=" + apiKeyIndex, null);
        Get(http, "/api/v1/apikeys?account_index=" + accountIndex + "&api_key_index=" + apiKeyIndex, null);
        Get(http, "/api/v1/accountActiveOrders?account_index=" + accountIndex + "&market_id=0", token);
        return 0;
    }

    private static string Str(IntPtr p)
    {
        return p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p);
    }

    private static int Main(string[] args)
    {
        string libPath = Environment.GetEnvironmentVariable("LIGHTER_SIGNER_LIB");
        if (string.IsNullOrEmpty(libPath) || args.Length < 2)
        {
            Console.WriteLine("Использование: LIGHTER_SIGNER_LIB=<путь к .dll/.so> lighter-signer-check gen|sign <файл-ключа>");
            return 2;
        }

        NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(),
            (name, asm, path) => name == Lib ? NativeLibrary.Load(libPath) : IntPtr.Zero);

        Console.WriteLine("Библиотека: " + Path.GetFileName(libPath) + ", ОС: " + RuntimeInformation.OSDescription);

        if (args[0] == "gen")
        {
            ApiKeyResponse key = GenerateAPIKey();
            if (key.err != IntPtr.Zero) { Console.WriteLine("Ошибка: " + Str(key.err)); return 1; }
            File.WriteAllText(args[1], Str(key.privateKey));
            Console.WriteLine("Публичный ключ: " + Str(key.publicKey));
            Console.WriteLine("Длина приватного ключа (символов): " + Str(key.privateKey).Length + " — записан в " + args[1]);
            return 0;
        }

        if (args[0] == "check" && args.Length >= 4)
        {
            return Check(args[1], int.Parse(args[2]), long.Parse(args[3]));
        }

        if (args[0] == "round" && args.Length >= 4)
        {
            return RoundTrip(args[1], int.Parse(args[2]), long.Parse(args[3]));
        }

        if (args[0] == "leverage" && args.Length >= 6)
        {
            return Leverage(args[1], int.Parse(args[2]), long.Parse(args[3]), long.Parse(args[4]), int.Parse(args[5]));
        }

        if (args[0] == "order" && args.Length >= 4)
        {
            return Order(args[1], int.Parse(args[2]), long.Parse(args[3]));
        }

        if (args[0] == "sign")
        {
            string privateKey = File.ReadAllText(args[1]).Trim();

            // тестовая сеть (300) и несуществующий аккаунт: подпись считается локально, сеть не нужна
            const int chainId = 300;
            const int apiKeyIndex = 4;
            const long accountIndex = 1;

            IntPtr url = Marshal.StringToCoTaskMemUTF8("https://testnet.zklighter.elliot.ai");
            IntPtr pk = Marshal.StringToCoTaskMemUTF8(privateKey);
            IntPtr clientErr = CreateClient(url, pk, chainId, apiKeyIndex, accountIndex);
            Console.WriteLine("CreateClient: " + (clientErr == IntPtr.Zero ? "ok" : "ошибка " + Str(clientErr)));
            if (clientErr != IntPtr.Zero) return 1;

            // фиксированный ордер: рынок 0, лимитный GTT, ask, nonce 1, срок далеко в будущем
            for (int i = 1; i <= 2; i++)
            {
                SignedTxResponse tx = SignCreateOrder(0, 123456, 1000, 300000, 1, 0, 1, 0, 0, 1893456000000,
                    0, 0, 0, 0, 0, 1, 1, apiKeyIndex, accountIndex);
                if (tx.err != IntPtr.Zero) { Console.WriteLine("SignCreateOrder ошибка: " + Str(tx.err)); return 1; }
                Console.WriteLine("Подпись #" + i + ": txType=" + tx.txType + " txHash=" + Str(tx.txHash));
                Console.WriteLine("  messageToSign=" + Str(tx.messageToSign));
                Console.WriteLine("  txInfo=" + Str(tx.txInfo));
            }
            return 0;
        }

        Console.WriteLine("Неизвестный режим " + args[0]);
        return 2;
    }
}
