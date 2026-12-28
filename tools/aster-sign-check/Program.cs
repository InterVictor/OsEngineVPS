// Проверка подписи Aster V3 на testnet: перебирает варианты формата запроса GET /fapi/v3/balance (только чтение).
// Ключ API-кошелька вводится в консоли и нигде не печатается и не сохраняется.
// Запуск: dotnet run --project tools/aster-sign-check
using System;
using System.Net.Http;
using System.Text;
using Nethereum.Util;
using OsEngine.Market.Servers.Aster.Futures;

class Program
{
    static void Main()
    {
        Console.Write("User wallet address (основной кошелёк, Account 2): ");
        string user = Console.ReadLine().Trim();
        Console.Write("API wallet address (signer): ");
        string signer = Console.ReadLine().Trim();
        Console.Write("API wallet private key (не печатается): ");
        string key = ReadSecret();
        Console.Write("Хост (Enter = https://fapi.asterdex-testnet.com): ");
        string host = Console.ReadLine().Trim();
        if (host == "") host = "https://fapi.asterdex-testnet.com";

        bool testnet = host.Contains("testnet");
        Console.WriteLine("chainId подписи: " + (testnet ? AsterSigner.ChainIdTestnet : AsterSigner.ChainIdMainnet));
        AsterSigner s = new AsterSigner(key, testnet ? AsterSigner.ChainIdTestnet : AsterSigner.ChainIdMainnet);
        Console.WriteLine("Адрес по ключу: " + s.SignerAddress + (string.Equals(s.SignerAddress, signer, StringComparison.OrdinalIgnoreCase) ? "  (совпадает)" : "  (НЕ СОВПАДАЕТ с signer!)"));

        var util = new AddressUtil();
        string userCs = util.ConvertToChecksumAddress(user);
        string signerCs = util.ConvertToChecksumAddress(signer);

        HttpClient http = new HttpClient();
        long micro = (DateTime.UtcNow - new DateTime(1970, 1, 1)).Ticks / 10;
        int n = 0;

        foreach (bool withUser in new[] { true, false })
        foreach (bool prefix0x in new[] { true, false })
        foreach (bool checksum in new[] { true, false })
        foreach (bool lowerSig in new[] { false, true })
        {
            micro += 1000;
            string u = checksum ? userCs : user.ToLower();
            string g = checksum ? signerCs : signer.ToLower();
            string msg = "nonce=" + micro + (withUser ? "&user=" + u : "") + "&signer=" + g;
            string sig = s.Sign(msg);
            if (!prefix0x) sig = sig.Substring(2);
            if (lowerSig) sig = sig.ToLower();
            string url = host + "/fapi/v3/balance?" + msg + "&signature=" + sig;
            string text;
            try
            {
                var r = http.GetAsync(url).Result;
                text = (int)r.StatusCode + " " + r.Content.ReadAsStringAsync().Result;
            }
            catch (Exception ex) { text = "ошибка запроса: " + ex.Message; }
            if (text.Length > 160) text = text.Substring(0, 160);
            Console.WriteLine("#" + (++n) + " user=" + (withUser ? "да" : "нет") + " 0x=" + (prefix0x ? "да" : "нет")
                + " checksum=" + (checksum ? "да" : "нет") + " sigLower=" + (lowerSig ? "да" : "нет") + " -> " + text);
            System.Threading.Thread.Sleep(300);
        }
    }

    static string ReadSecret()
    {
        StringBuilder sb = new StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(true);
            if (k.Key == ConsoleKey.Enter) { Console.WriteLine(); break; }
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
            sb.Append(k.KeyChar);
        }
        return sb.ToString().Trim();
    }
}
