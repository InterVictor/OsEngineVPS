/*
 *Your rights to use the code are governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 *Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OsEngine.Entity;
using OsEngine.Entity.WebSocketOsEngine;
using OsEngine.Language;
using OsEngine.Logging;
using OsEngine.Market.Servers.Entity;
using RestSharp;

namespace OsEngine.Market.Servers.Hyperliquid.Futures
{
    /// <summary>
    /// Hyperliquid, бессрочные фьючерсы (perps в USDC). Один адрес основного кошелька для данных и API-кошелёк (агент) для подписи.
    /// На бирже одна нетто-позиция по монете (режима hedge нет): позиции портфеля называются COIN_LONG / COIN_SHORT.
    /// </summary>
    public class HyperliquidServerFutures : AServer
    {
        public HyperliquidServerFutures(int uniqueNumber)
        {
            ServerNum = uniqueNumber;

            HyperliquidServerFuturesRealization realization = new HyperliquidServerFuturesRealization();
            ServerRealization = realization;

            // порядок параметров важен: realization читает их по индексам HyperliquidServerFuturesRealization.Param*
            CreateParameterString("Account address (main wallet)", "");
            CreateParameterPassword("API wallet private key", "");
            CreateParameterBoolean("Testnet", false);
            CreateParameterInt("Market order slippage, %", 3);

            ServerParameters[0].Comment = "Address of the account that owns the funds (0x...). Data and positions are read by this address";
            ServerParameters[1].Comment = "Private key of the API wallet (agent) approved on app.hyperliquid.xyz. It signs orders and can not withdraw funds";
            ServerParameters[2].Comment = "On: api.hyperliquid-testnet.xyz, off: api.hyperliquid.xyz";
            ServerParameters[3].Comment = "Market orders are sent as IOC limit orders at best price plus/minus this slippage";
        }
    }

    public class HyperliquidServerFuturesRealization : IServerRealization, IServerMarginInfo, IServerExchangeStop
    {
        #region 1 Constructor, Status, Connection

        public HyperliquidServerFuturesRealization()
        {
            ServerStatus = ServerConnectStatus.Disconnect;

            Thread worker1 = new Thread(PortfolioUpdater);
            worker1.Name = "HyperliquidFutThread_PortfolioUpdater";
            worker1.IsBackground = true;
            worker1.Start();

            Thread worker2 = new Thread(PingSender);
            worker2.Name = "HyperliquidFutThread_Ping";
            worker2.IsBackground = true;
            worker2.Start();

            Thread worker3 = new Thread(MessagesConverter);
            worker3.Name = "HyperliquidFutThread_MessagesConverter";
            worker3.IsBackground = true;
            worker3.Start();
        }

        private WebProxy _myProxy;

        public void Connect(WebProxy proxy = null)
        {
            _myProxy = proxy;

            string account = ((ServerParameterString)ServerParameters[ParamAccount]).Value.Trim();
            string privateKey = ((ServerParameterPassword)ServerParameters[ParamPrivateKey]).Value.Trim();
            _isMainnet = ((ServerParameterBool)ServerParameters[ParamTestnet]).Value == false;

            if (IsAddress(account) == false)
            {
                SendLogMessage("Can`t run Hyperliquid connector. Account address must look like 0x + 40 hex characters", LogMessageType.Error);
                return;
            }

            if (string.IsNullOrEmpty(privateKey))
            {
                SendLogMessage("Can`t run Hyperliquid connector. API wallet private key is empty", LogMessageType.Error);
                return;
            }

            try
            {
                _signer = new HyperliquidSigner(privateKey);
            }
            catch (Exception ex)
            {
                SendLogMessage("Can`t run Hyperliquid connector. Wrong API wallet private key: " + ex.Message, LogMessageType.Error);
                return;
            }

            _account = account.ToLowerInvariant();

            if (string.Equals(_signer.SignerAddress, account, StringComparison.OrdinalIgnoreCase))
            {
                SendLogMessage("Hyperliquid: the key belongs to the account address itself (" + _signer.SignerAddress
                    + "). It works, but an API wallet (agent) is safer: it can not withdraw funds", LogMessageType.System);
            }
            else
            {
                SendLogMessage("Hyperliquid: signing with API wallet " + _signer.SignerAddress + " for account " + account, LogMessageType.System);
            }

            _baseUrl = _isMainnet ? "https://api.hyperliquid.xyz" : "https://api.hyperliquid-testnet.xyz";
            _wsUrl = _isMainnet ? "wss://api.hyperliquid.xyz/ws" : "wss://api.hyperliquid-testnet.xyz/ws";

            if (LoadMeta() == false)
            {
                SendLogMessage("Can`t run Hyperliquid connector. No answer to the meta request: check internet connection", LogMessageType.Error);
                return;
            }

            LoadAbstraction();

            ActivateSocket();
        }

        public void Dispose()
        {
            if (ServerStatus != ServerConnectStatus.Disconnect)
            {
                ServerStatus = ServerConnectStatus.Disconnect;

                if (DisconnectEvent != null)
                {
                    DisconnectEvent();
                }
            }

            DisposeSocket();

            lock (_subscribeLocker)
            {
                _subscribedSecurities.Clear();
            }

            _securities = new List<Security>();
            _queueMessages = new ConcurrentQueue<string>();
        }

        public ServerType ServerType
        {
            get { return ServerType.HyperliquidFutures; }
        }

        public ServerConnectStatus ServerStatus { get; set; }

        public DateTime ServerTime { get; set; }

        public event Action ConnectEvent;

        public event Action DisconnectEvent;

        // после быстрого переподключения сокета (см. FastReconnect) просим узел ордеров пересверить активные ордера
        public event Action ForceCheckOrdersAfterReconnectEvent;

        public bool IsCompletelyDeleted { get; set; }

        #endregion

        #region 2 Properties

        public List<IServerParameter> ServerParameters { get; set; }

        // индексы собственных параметров, см. конструктор HyperliquidServerFutures
        private const int ParamAccount = 0;
        private const int ParamPrivateKey = 1;
        private const int ParamTestnet = 2;
        private const int ParamSlippage = 3;

        private const string PortfolioNumber = "HyperliquidFutures";

        private string _baseUrl = "https://api.hyperliquid.xyz";

        private string _wsUrl = "wss://api.hyperliquid.xyz/ws";

        private bool _isMainnet = true;

        private string _account;

        private HyperliquidSigner _signer;

        private static bool IsAddress(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 42 || value.StartsWith("0x") == false)
            {
                return false;
            }

            for (int i = 2; i < value.Length; i++)
            {
                if (Uri.IsHexDigit(value[i]) == false)
                {
                    return false;
                }
            }

            return true;
        }

        private static decimal D(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return 0;
            }

            return decimal.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static string Fmt(decimal value)
        {
            // без хвостовых нулей и без экспоненты: так требует подпись Hyperliquid
            string result = value.ToString("0.########", CultureInfo.InvariantCulture);
            return result == "-0" ? "0" : result;
        }

        private static DateTime FromMs(long ms)
        {
            return new DateTime(1970, 1, 1).AddMilliseconds(ms);
        }

        private static long ToMs(DateTime time)
        {
            return (long)(time - new DateTime(1970, 1, 1)).TotalMilliseconds;
        }

        #endregion

        #region 3 Securities

        // индекс монеты в universe = её номер asset в ордерах
        private Dictionary<string, int> _assetIndex = new Dictionary<string, int>();

        private Dictionary<string, int> _szDecimals = new Dictionary<string, int>();

        private List<string> _delisted = new List<string>();

        private List<Security> _securities = new List<Security>();

        private bool LoadMeta()
        {
            try
            {
                string res = Info(new JObject { { "type", "meta" } }, 20);

                if (string.IsNullOrEmpty(res))
                {
                    return false;
                }

                JObject meta = JObject.Parse(res);
                JArray universe = (JArray)meta["universe"];

                Dictionary<string, int> assetIndex = new Dictionary<string, int>();
                Dictionary<string, int> szDecimals = new Dictionary<string, int>();
                List<string> delisted = new List<string>();

                for (int i = 0; i < universe.Count; i++)
                {
                    string name = universe[i]["name"].ToString();
                    assetIndex[name] = i;
                    szDecimals[name] = universe[i]["szDecimals"].Value<int>();

                    if (universe[i]["isDelisted"] != null && universe[i]["isDelisted"].Value<bool>())
                    {
                        delisted.Add(name);
                    }
                }

                _assetIndex = assetIndex;
                _szDecimals = szDecimals;
                _delisted = delisted;
                return true;
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
                return false;
            }
        }

        public void GetSecurities()
        {
            try
            {
                if (_assetIndex.Count == 0 && LoadMeta() == false)
                {
                    return;
                }

                Dictionary<string, decimal> mids = GetAllMids();

                List<Security> securities = new List<Security>();

                foreach (KeyValuePair<string, int> asset in _assetIndex)
                {
                    if (_delisted.Contains(asset.Key))
                    {
                        continue;
                    }

                    int szDec = _szDecimals[asset.Key];

                    Security security = new Security();
                    security.Name = asset.Key;
                    security.NameFull = asset.Key;
                    security.NameClass = "USDC";
                    security.NameId = asset.Value.ToString();
                    security.SecurityType = SecurityType.Futures;
                    security.Exchange = ServerType.HyperliquidFutures.ToString();
                    security.Lot = 1;

                    decimal mid = 0;
                    mids.TryGetValue(asset.Key, out mid);

                    int priceDecimals = GetPriceDecimals(mid, szDec);
                    security.Decimals = priceDecimals;
                    security.PriceStep = (decimal)Math.Pow(10, -priceDecimals);
                    security.PriceStepCost = security.PriceStep;

                    security.DecimalsVolume = szDec;
                    security.VolumeStep = (decimal)Math.Pow(10, -szDec);

                    security.MinTradeAmount = 10;
                    security.MinTradeAmountType = MinTradeAmountType.C_Currency;
                    security.State = SecurityStateType.Activ;

                    securities.Add(security);
                }

                _securities = securities.OrderBy(s => s.Name).ToList();

                if (SecurityEvent != null)
                {
                    SecurityEvent(_securities);
                }
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
            }
        }

        private Dictionary<string, decimal> GetAllMids()
        {
            Dictionary<string, decimal> result = new Dictionary<string, decimal>();

            string res = Info(new JObject { { "type", "allMids" } }, 2);

            if (string.IsNullOrEmpty(res))
            {
                return result;
            }

            JObject mids = JObject.Parse(res);

            foreach (JProperty property in mids.Properties())
            {
                result[property.Name] = D(property.Value.ToString());
            }

            return result;
        }

        /// <summary>
        /// Допустимое число знаков после запятой цены: не более 5 значащих цифр и не более 6 - szDecimals знаков (целые цены допустимы всегда)
        /// </summary>
        private static int GetPriceDecimals(decimal price, int szDecimals)
        {
            int maxDecimals = Math.Max(0, 6 - szDecimals);

            if (price <= 0)
            {
                return maxDecimals;
            }

            int decimalsBySigFigs;

            if (price >= 1)
            {
                int integerDigits = (int)Math.Floor(Math.Log10((double)price)) + 1;
                decimalsBySigFigs = 5 - integerDigits;
            }
            else
            {
                int leadingZeros = -(int)Math.Floor(Math.Log10((double)price)) - 1;
                decimalsBySigFigs = leadingZeros + 5;
            }

            return Math.Max(0, Math.Min(maxDecimals, decimalsBySigFigs));
        }

        private decimal RoundPrice(string coin, decimal price, int roundMode)
        {
            // roundMode: 0 - к ближайшему, 1 - вверх (покупка по рынку), -1 - вниз (продажа по рынку)
            int szDec = _szDecimals.ContainsKey(coin) ? _szDecimals[coin] : 0;
            int decimals = GetPriceDecimals(price, szDec);
            decimal scale = (decimal)Math.Pow(10, decimals);

            if (roundMode > 0)
            {
                return Math.Ceiling(price * scale) / scale;
            }

            if (roundMode < 0)
            {
                return Math.Floor(price * scale) / scale;
            }

            return Math.Round(price, decimals);
        }

        private decimal RoundVolume(string coin, decimal volume)
        {
            int szDec = _szDecimals.ContainsKey(coin) ? _szDecimals[coin] : 0;
            decimal scale = (decimal)Math.Pow(10, szDec);
            return Math.Floor(volume * scale) / scale;
        }

        public void SetLeverage(Security security, decimal leverage) { }

        public event Action<List<Security>> SecurityEvent;

        #endregion

        #region 4 Portfolios

        private List<Portfolio> _portfolios = new List<Portfolio>();

        public void GetPortfolios()
        {
            UpdatePortfolio(true);
        }

        // режим аккаунта: default / unifiedAccount / portfolioMargin / dexAbstraction / disabled
        private string _abstraction = "default";

        private DateTime _abstractionTime = DateTime.MinValue;

        private void LoadAbstraction()
        {
            try
            {
                string res = Info(new JObject { { "type", "userAbstraction" }, { "user", _account } }, 20);

                if (string.IsNullOrEmpty(res))
                {
                    return;
                }

                _abstraction = res.Trim().Trim('"');
                _abstractionTime = DateTime.UtcNow;
                SendLogMessage("Hyperliquid: account mode is " + _abstraction, LogMessageType.System);
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
            }
        }

        private bool IsUnifiedAccount()
        {
            if (_abstractionTime.AddMinutes(5) < DateTime.UtcNow)
            {
                LoadAbstraction();
            }

            return _abstraction == "unifiedAccount" || _abstraction == "portfolioMargin";
        }

        private bool GetSpotUsdc(out decimal total, out decimal hold)
        {
            total = 0;
            hold = 0;

            string res = Info(new JObject { { "type", "spotClearinghouseState" }, { "user", _account } }, 2);

            if (string.IsNullOrEmpty(res))
            {
                return false;
            }

            JArray balances = (JArray)JObject.Parse(res)["balances"];

            for (int i = 0; balances != null && i < balances.Count; i++)
            {
                if (balances[i]["coin"].ToString() == "USDC")
                {
                    total = D(balances[i]["total"].ToString());
                    hold = D(balances[i]["hold"].ToString());
                    return true;
                }
            }

            return true;
        }

        private void PortfolioUpdater()
        {
            while (true)
            {
                try
                {
                    Thread.Sleep(5000);

                    if (IsCompletelyDeleted == true)
                    {
                        return;
                    }

                    if (ServerStatus == ServerConnectStatus.Disconnect)
                    {
                        continue;
                    }

                    UpdatePortfolio(false);
                }
                catch (Exception ex)
                {
                    SendLogMessage(ex.ToString(), LogMessageType.Error);
                }
            }
        }

        private object _portfolioLocker = new object();

        private void UpdatePortfolio(bool isUpdateValueBegin)
        {
            lock (_portfolioLocker)
            {
                try
                {
                    string res = Info(new JObject { { "type", "clearinghouseState" }, { "user", _account } }, 2);

                    if (string.IsNullOrEmpty(res))
                    {
                        return;
                    }

                    JObject state = JObject.Parse(res);

                    Portfolio portfolio = _portfolios.Find(p => p.Number == PortfolioNumber);

                    if (portfolio == null)
                    {
                        portfolio = new Portfolio();
                        portfolio.Number = PortfolioNumber;
                        portfolio.ValueBegin = 1;
                        portfolio.ValueCurrent = 1;
                        _portfolios.Add(portfolio);
                        isUpdateValueBegin = true;
                    }

                    decimal accountValue = D(state["marginSummary"]["accountValue"].ToString());
                    decimal marginUsed = D(state["marginSummary"]["totalMarginUsed"].ToString());

                    bool unified = IsUnifiedAccount();
                    decimal spotTotal = 0;
                    decimal spotHold = 0;

                    decimal unrealizedPnl = 0;

                    HashSet<string> openNames = new HashSet<string>();

                    JArray assetPositions = (JArray)state["assetPositions"];

                    for (int i = 0; assetPositions != null && i < assetPositions.Count; i++)
                    {
                        JToken position = assetPositions[i]["position"];

                        string coin = position["coin"].ToString();
                        decimal size = D(position["szi"].ToString());

                        if (size == 0)
                        {
                            continue;
                        }

                        unrealizedPnl += D(position["unrealizedPnl"].ToString());

                        if (position["leverage"] != null)
                        {
                            SaveMarginInfo(coin, position["leverage"]);
                        }

                        string name = coin + (size > 0 ? "_LONG" : "_SHORT");
                        openNames.Add(name);

                        SetPositionOnBoard(portfolio, name, size, D(position["unrealizedPnl"].ToString()), D(position["marginUsed"].ToString()));

                        // противоположная сторона той же монеты закрыта
                        string oppositeName = coin + (size > 0 ? "_SHORT" : "_LONG");
                        openNames.Add(oppositeName);
                        SetPositionOnBoard(portfolio, oppositeName, 0, 0, 0);
                    }

                    // позиции, которые были открыты раньше, а теперь закрыты
                    List<PositionOnBoard> known = portfolio.GetPositionOnBoard();

                    for (int i = 0; known != null && i < known.Count; i++)
                    {
                        if (known[i].SecurityNameCode == "USDC" || openNames.Contains(known[i].SecurityNameCode))
                        {
                            continue;
                        }

                        if (known[i].ValueCurrent != 0)
                        {
                            known[i].ValueCurrent = 0;
                            known[i].UnrealizedPnl = 0;
                        }
                    }

                    if (unified)
                    {
                        // унифицированный аккаунт: залогом перпов служит spot-USDC, перп-счёт показывает ноль
                        if (GetSpotUsdc(out spotTotal, out spotHold) == false)
                        {
                            return;
                        }

                        accountValue = spotTotal + unrealizedPnl;
                        marginUsed = Math.Max(marginUsed, spotHold);
                    }

                    SetPositionOnBoard(portfolio, "USDC", accountValue, unrealizedPnl, marginUsed);

                    if (isUpdateValueBegin)
                    {
                        portfolio.ValueBegin = accountValue == 0 ? 1 : accountValue;
                    }

                    portfolio.ValueCurrent = accountValue == 0 ? 1 : accountValue;
                    portfolio.ValueBlocked = marginUsed;
                    portfolio.UnrealizedPnl = unrealizedPnl;

                    if (PortfolioEvent != null)
                    {
                        PortfolioEvent(_portfolios);
                    }
                }
                catch (Exception ex)
                {
                    SendLogMessage(ex.ToString(), LogMessageType.Error);
                }
            }
        }

        private void SetPositionOnBoard(Portfolio portfolio, string name, decimal value, decimal unrealizedPnl, decimal blocked)
        {
            List<PositionOnBoard> positions = portfolio.GetPositionOnBoard();
            PositionOnBoard position = positions == null ? null : positions.Find(p => p.SecurityNameCode == name);

            if (position == null)
            {
                position = new PositionOnBoard();
                position.SecurityNameCode = name;
                position.PortfolioName = PortfolioNumber;
                position.ValueBegin = value;
                portfolio.SetNewPosition(position);
            }

            position.ValueCurrent = value;
            position.ValueBlocked = blocked;
            position.UnrealizedPnl = unrealizedPnl;
        }

        public event Action<List<Portfolio>> PortfolioEvent;

        #region 4.1 Margin mode and leverage (IServerMarginInfo, read only)

        // плечо и тип маржи по монете (cross / isolated); меняется только на бирже (сайт), коннектор их не пишет
        private ConcurrentDictionary<string, SecurityMarginInfo> _marginInfo = new ConcurrentDictionary<string, SecurityMarginInfo>();

        private ConcurrentDictionary<string, DateTime> _marginRequested = new ConcurrentDictionary<string, DateTime>();

        public SecurityMarginInfo GetMarginInfo(string securityNameCode)
        {
            if (string.IsNullOrEmpty(securityNameCode))
            {
                return null;
            }

            // вызывается из интерфейса: сеть здесь не трогаем, отдаём кэш, а устаревшее обновляем в фоне
            SecurityMarginInfo info;
            _marginInfo.TryGetValue(securityNameCode, out info);

            if ((info == null || (DateTime.UtcNow - info.TimeUpdate).TotalSeconds > 60)
                && ServerStatus == ServerConnectStatus.Connect)
            {
                RequestMarginInfo(securityNameCode);
            }

            return info;
        }

        private void RequestMarginInfo(string coin)
        {
            DateTime last;

            if (_marginRequested.TryGetValue(coin, out last) && (DateTime.UtcNow - last).TotalSeconds < 30)
            {
                return;
            }

            _marginRequested[coin] = DateTime.UtcNow;

            ThreadPool.QueueUserWorkItem(delegate { LoadMarginInfo(coin); });
        }

        private void LoadMarginInfo(string coin)
        {
            try
            {
                if (_assetIndex.ContainsKey(coin) == false)
                {
                    return;
                }

                string res = Info(new JObject { { "type", "activeAssetData" }, { "user", _account }, { "coin", coin } }, 20);

                if (string.IsNullOrEmpty(res))
                {
                    return;
                }

                JToken leverage = JObject.Parse(res)["leverage"];

                if (leverage != null)
                {
                    SaveMarginInfo(coin, leverage);
                }
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
            }
        }

        private void SaveMarginInfo(string coin, JToken leverage)
        {
            SecurityMarginInfo info = new SecurityMarginInfo();
            info.SecurityNameCode = coin;
            info.Leverage = D(leverage["value"].ToString());
            info.IsIsolated = leverage["type"] != null && leverage["type"].ToString() == "isolated";
            info.TimeUpdate = DateTime.UtcNow;
            _marginInfo[coin] = info;
        }

        #endregion

        #endregion

        #region 5 Data

        // допустимые интервалы Hyperliquid в минутах; остальные собираются из более мелких
        private static readonly Dictionary<int, string> _intervals = new Dictionary<int, string>()
        {
            { 1, "1m" }, { 3, "3m" }, { 5, "5m" }, { 15, "15m" }, { 30, "30m" }, { 60, "1h" }, { 120, "2h" },
            { 240, "4h" }, { 480, "8h" }, { 720, "12h" }, { 1440, "1d" }
        };

        public List<Candle> GetLastCandleHistory(Security security, TimeFrameBuilder timeFrameBuilder, int candleCount)
        {
            int tfMinutes = (int)timeFrameBuilder.TimeFrameTimeSpan.TotalMinutes;
            DateTime endTime = DateTime.UtcNow;
            DateTime startTime = endTime.AddMinutes(-tfMinutes * candleCount);

            return GetCandleDataToSecurity(security, timeFrameBuilder, startTime, endTime, startTime);
        }

        public List<Candle> GetCandleDataToSecurity(Security security, TimeFrameBuilder timeFrameBuilder,
            DateTime startTime, DateTime endTime, DateTime actualTime)
        {
            try
            {
                if (actualTime > endTime || startTime > endTime)
                {
                    return null;
                }

                int tfMinutes = (int)timeFrameBuilder.TimeFrameTimeSpan.TotalMinutes;

                if (tfMinutes < 1)
                {
                    return null; // секундных свечей у Hyperliquid нет
                }

                int baseMinutes = tfMinutes;

                if (_intervals.ContainsKey(tfMinutes) == false)
                {
                    // Min2, Min10, Min20, Min45 и т.п.: собираем из ближайшего меньшего интервала, на который делится
                    baseMinutes = _intervals.Keys.Where(k => k < tfMinutes && tfMinutes % k == 0).DefaultIfEmpty(0).Max();

                    if (baseMinutes == 0)
                    {
                        return null;
                    }
                }

                if (endTime > DateTime.UtcNow)
                {
                    endTime = DateTime.UtcNow;
                }

                List<Candle> candles = new List<Candle>();

                DateTime chunkStart = startTime;

                // snapshot отдаёт не более 5000 свечей за запрос
                TimeSpan chunk = TimeSpan.FromMinutes(baseMinutes * 4500);

                while (chunkStart < endTime)
                {
                    DateTime chunkEnd = chunkStart + chunk;

                    if (chunkEnd > endTime)
                    {
                        chunkEnd = endTime;
                    }

                    List<Candle> part = GetCandlesChunk(security.Name, baseMinutes, chunkStart, chunkEnd);

                    if (part != null && part.Count > 0)
                    {
                        if (candles.Count > 0)
                        {
                            part = part.Where(c => c.TimeStart > candles[candles.Count - 1].TimeStart).ToList();
                        }

                        candles.AddRange(part);
                    }

                    chunkStart = chunkEnd;

                    if (chunkEnd >= endTime)
                    {
                        break;
                    }
                }

                if (candles.Count == 0)
                {
                    return null;
                }

                if (baseMinutes != tfMinutes)
                {
                    candles = BuildCandles(candles, tfMinutes);
                }

                return candles;
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
                return null;
            }
        }

        private List<Candle> GetCandlesChunk(string coin, int baseMinutes, DateTime start, DateTime end)
        {
            JObject req = new JObject();
            req["coin"] = coin;
            req["interval"] = _intervals[baseMinutes];
            req["startTime"] = ToMs(start);
            req["endTime"] = ToMs(end);

            JObject body = new JObject { { "type", "candleSnapshot" }, { "req", req } };

            string res = Info(body, 20 + 5);

            if (string.IsNullOrEmpty(res) || res == "[]")
            {
                return null;
            }

            JArray array = JArray.Parse(res);
            List<Candle> candles = new List<Candle>();

            for (int i = 0; i < array.Count; i++)
            {
                Candle candle = new Candle();
                candle.TimeStart = FromMs(array[i]["t"].Value<long>());
                candle.Open = D(array[i]["o"].ToString());
                candle.High = D(array[i]["h"].ToString());
                candle.Low = D(array[i]["l"].ToString());
                candle.Close = D(array[i]["c"].ToString());
                candle.Volume = D(array[i]["v"].ToString());
                candles.Add(candle);
            }

            return candles;
        }

        private List<Candle> BuildCandles(List<Candle> oldCandles, int needMinutes)
        {
            List<Candle> result = new List<Candle>();
            long bucketMs = (long)needMinutes * 60 * 1000;

            Candle current = null;
            long currentBucket = -1;

            for (int i = 0; i < oldCandles.Count; i++)
            {
                long bucket = ToMs(oldCandles[i].TimeStart) / bucketMs * bucketMs;

                if (bucket != currentBucket)
                {
                    current = new Candle();
                    current.TimeStart = FromMs(bucket);
                    current.Open = oldCandles[i].Open;
                    current.High = oldCandles[i].High;
                    current.Low = oldCandles[i].Low;
                    current.Close = oldCandles[i].Close;
                    current.Volume = oldCandles[i].Volume;
                    result.Add(current);
                    currentBucket = bucket;
                }
                else
                {
                    if (oldCandles[i].High > current.High)
                    {
                        current.High = oldCandles[i].High;
                    }

                    if (oldCandles[i].Low < current.Low)
                    {
                        current.Low = oldCandles[i].Low;
                    }

                    current.Close = oldCandles[i].Close;
                    current.Volume += oldCandles[i].Volume;
                }
            }

            return result;
        }

        public List<Trade> GetTickDataToSecurity(Security security, DateTime startTime, DateTime endTime, DateTime actualTime)
        {
            // публичной истории сделок у Hyperliquid нет
            return null;
        }

        #endregion

        #region 6 WebSocket

        private WebSocket _socket;

        private ConcurrentQueue<string> _queueMessages = new ConcurrentQueue<string>();

        private void ActivateSocket()
        {
            try
            {
                DisposeSocket();

                _socket = new WebSocket(_wsUrl);

                if (_myProxy != null)
                {
                    _socket.SetProxy(_myProxy);
                }

                _socket.EmitOnPing = true;
                _socket.OnOpen += _socket_Opened;
                _socket.OnMessage += _socket_Message;
                _socket.OnError += _socket_Error;
                _socket.OnClose += _socket_Closed;
                _socket.ConnectAsync();
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
            }
        }

        private void DisposeSocket()
        {
            try
            {
                if (_socket != null)
                {
                    _socket.OnOpen -= _socket_Opened;
                    _socket.OnMessage -= _socket_Message;
                    _socket.OnError -= _socket_Error;
                    _socket.OnClose -= _socket_Closed;

                    try
                    {
                        _socket.CloseAsync();
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }
            catch
            {
                // ignore
            }

            _socket = null;
        }

        private void SendSocket(JObject message)
        {
            WebSocket socket = _socket;

            if (socket == null)
            {
                return;
            }

            socket.SendAsync(message.ToString(Formatting.None));
        }

        private void SendSubscribe(JObject subscription)
        {
            SendSocket(new JObject { { "method", "subscribe" }, { "subscription", subscription } });
        }

        // сокет сейчас открыт; нужен FastReconnect, чтобы понять, что новое соединение поднялось
        private volatile bool _socketIsOpen;

        private int _fastReconnectRunning;

        private void _socket_Opened(object sender, EventArgs e)
        {
            try
            {
                _socketIsOpen = true;

                // подписки на события аккаунта: ордера и исполнения
                SendSubscribe(new JObject { { "type", "orderUpdates" }, { "user", _account } });
                SendSubscribe(new JObject { { "type", "userFills" }, { "user", _account } });

                lock (_subscribeLocker)
                {
                    for (int i = 0; i < _subscribedSecurities.Count; i++)
                    {
                        SubscribeMarketData(_subscribedSecurities[i].Name);
                    }
                }

                if (ServerStatus != ServerConnectStatus.Connect)
                {
                    SendLogMessage("Websockets activate. Connection status", LogMessageType.System);

                    ServerStatus = ServerConnectStatus.Connect;

                    if (ConnectEvent != null)
                    {
                        ConnectEvent();
                    }
                }
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
            }
        }

        private void _socket_Closed(object sender, CloseEventArgs e)
        {
            try
            {
                _socketIsOpen = false;

                if (ServerStatus == ServerConnectStatus.Disconnect)
                {
                    return;
                }

                // Hyperliquid закрывает сокет примерно раз в 3 часа и при сбоях. Полный цикл Disconnect/Connect ядра пересоздаёт
                // менеджер свечей (около 15 секунд без данных, закрытие свечи в этот момент можно пропустить), поэтому сначала
                // пробуем быстро поднять тот же сокет, не меняя статус. Сделки в разрыве теряются, но следующая сделка закроет свечу.
                if (Interlocked.CompareExchange(ref _fastReconnectRunning, 1, 0) != 0)
                {
                    return;
                }

                Thread worker = new Thread(FastReconnect);
                worker.Name = "HyperliquidFutThread_FastReconnect";
                worker.IsBackground = true;
                worker.Start();
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
            }
        }

        // паузы перед попытками, мс; с ожиданием открытия (до 3 секунд на попытку) всего около 35 секунд, потом обычный путь через ядро
        private static readonly int[] _fastReconnectDelaysMs = new int[] { 300, 1000, 2000, 3000, 5000, 5000 };

        private void FastReconnect()
        {
            try
            {
                DateTime start = DateTime.UtcNow;

                for (int i = 0; i < _fastReconnectDelaysMs.Length; i++)
                {
                    Thread.Sleep(_fastReconnectDelaysMs[i]);

                    if (ServerStatus == ServerConnectStatus.Disconnect || IsCompletelyDeleted)
                    {
                        return;
                    }

                    _socketIsOpen = false;
                    ActivateSocket();

                    if (ServerStatus == ServerConnectStatus.Disconnect || IsCompletelyDeleted)
                    {
                        DisposeSocket();
                        return;
                    }

                    // ждём открытия нового сокета до 3 секунд
                    for (int w = 0; w < 30 && _socketIsOpen == false; w++)
                    {
                        Thread.Sleep(100);
                    }

                    if (_socketIsOpen == false)
                    {
                        continue;
                    }

                    // сокет мог открыться и сразу закрыться: событие закрытия в это время игнорируется флагом запуска
                    Thread.Sleep(1500);

                    if (_socketIsOpen == false)
                    {
                        continue;
                    }

                    SendLogMessage("Hyperliquid: WebSocket reconnected in " + (int)(DateTime.UtcNow - start).TotalSeconds
                        + " s without full reconnect (attempt " + (i + 1) + ")", LogMessageType.System);

                    // пока сокет был закрыт, мы могли пропустить обновления ордеров и исполнения: просим пересверить активные ордера
                    if (ForceCheckOrdersAfterReconnectEvent != null)
                    {
                        ForceCheckOrdersAfterReconnectEvent();
                    }

                    return;
                }

                if (ServerStatus != ServerConnectStatus.Disconnect)
                {
                    string message = this.GetType().Name + OsLocalization.Market.Message101 + "\n";
                    message += OsLocalization.Market.Message102;

                    SendLogMessage(message, LogMessageType.Error);
                    ServerStatus = ServerConnectStatus.Disconnect;
                    DisconnectEvent();
                }
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
            }
            finally
            {
                Interlocked.Exchange(ref _fastReconnectRunning, 0);
            }

            // сокет закрылся, пока шла эта процедура, и событие закрытия было проигнорировано флагом запуска: запускаем заново
            if (_socketIsOpen == false
                && ServerStatus == ServerConnectStatus.Connect
                && IsCompletelyDeleted == false)
            {
                _socket_Closed(null, null);
            }
        }

        private void _socket_Error(object sender, ErrorEventArgs e)
        {
            try
            {
                if (ServerStatus == ServerConnectStatus.Disconnect)
                {
                    return;
                }

                if (e.Exception != null)
                {
                    string message = e.Exception.ToString();

                    if (message.Contains("The remote party closed the WebSocket connection") == false)
                    {
                        SendLogMessage(message, LogMessageType.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                SendLogMessage("Data socket error" + ex.ToString(), LogMessageType.Error);
            }
        }

        private void _socket_Message(object sender, MessageEventArgs e)
        {
            if (ServerStatus == ServerConnectStatus.Disconnect)
            {
                return;
            }

            _queueMessages.Enqueue(e.Data);
        }

        private void PingSender()
        {
            // сервер закрывает соединение без сообщений около минуты: шлём ping каждые 40 секунд
            while (true)
            {
                try
                {
                    Thread.Sleep(40000);

                    if (IsCompletelyDeleted == true)
                    {
                        return;
                    }

                    if (ServerStatus == ServerConnectStatus.Disconnect)
                    {
                        continue;
                    }

                    SendSocket(new JObject { { "method", "ping" } });
                }
                catch (Exception ex)
                {
                    SendLogMessage(ex.ToString(), LogMessageType.Error);
                }
            }
        }

        #endregion

        #region 7 Security subscribe

        private List<Security> _subscribedSecurities = new List<Security>();

        private object _subscribeLocker = new object();

        public void Subscribe(Security security)
        {
            try
            {
                if (ServerStatus == ServerConnectStatus.Disconnect)
                {
                    return;
                }

                lock (_subscribeLocker)
                {
                    for (int i = 0; i < _subscribedSecurities.Count; i++)
                    {
                        if (_subscribedSecurities[i].Name == security.Name)
                        {
                            return;
                        }
                    }

                    _subscribedSecurities.Add(security);
                }

                SubscribeMarketData(security.Name);
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.Message, LogMessageType.Error);
            }
        }

        private void SubscribeMarketData(string coin)
        {
            SendSubscribe(new JObject { { "type", "l2Book" }, { "coin", coin } });
            SendSubscribe(new JObject { { "type", "trades" }, { "coin", coin } });
        }

        public bool SubscribeNews()
        {
            return false;
        }

        public event Action<News> NewsEvent { add { } remove { } }

        #endregion

        #region 8 WebSocket parsing the messages

        private void MessagesConverter()
        {
            while (true)
            {
                try
                {
                    string message;

                    if (_queueMessages.TryDequeue(out message) == false)
                    {
                        if (IsCompletelyDeleted == true)
                        {
                            return;
                        }

                        Thread.Sleep(1);
                        continue;
                    }

                    JObject root = JObject.Parse(message);
                    string channel = root["channel"] != null ? root["channel"].ToString() : "";

                    if (channel == "l2Book")
                    {
                        UpdateMarketDepth(root["data"]);
                    }
                    else if (channel == "trades")
                    {
                        UpdateTrades((JArray)root["data"]);
                    }
                    else if (channel == "orderUpdates")
                    {
                        UpdateOrders((JArray)root["data"]);
                    }
                    else if (channel == "userFills")
                    {
                        UpdateMyTrades(root["data"]);
                    }
                    else if (channel == "error")
                    {
                        SendLogMessage(message, LogMessageType.Error);
                    }
                }
                catch (Exception ex)
                {
                    SendLogMessage(ex.ToString(), LogMessageType.Error);
                    Thread.Sleep(1000);
                }
            }
        }

        private DateTime _lastTimeMd = DateTime.MinValue;

        private void UpdateMarketDepth(JToken data)
        {
            JArray levels = (JArray)data["levels"];

            if (levels == null || levels.Count < 2)
            {
                return;
            }

            JArray bidsJson = (JArray)levels[0];
            JArray asksJson = (JArray)levels[1];

            if (bidsJson.Count == 0 || asksJson.Count == 0)
            {
                return;
            }

            MarketDepth depth = new MarketDepth();
            depth.SecurityNameCode = data["coin"].ToString();

            List<MarketDepthLevel> asks = new List<MarketDepthLevel>();
            List<MarketDepthLevel> bids = new List<MarketDepthLevel>();

            for (int i = 0; i < asksJson.Count; i++)
            {
                asks.Add(new MarketDepthLevel()
                {
                    Price = (double)D(asksJson[i]["px"].ToString()),
                    Ask = (double)D(asksJson[i]["sz"].ToString())
                });
            }

            for (int i = 0; i < bidsJson.Count; i++)
            {
                bids.Add(new MarketDepthLevel()
                {
                    Price = (double)D(bidsJson[i]["px"].ToString()),
                    Bid = (double)D(bidsJson[i]["sz"].ToString())
                });
            }

            depth.Asks = asks;
            depth.Bids = bids;
            depth.Time = FromMs(data["time"].Value<long>());

            if (depth.Time <= _lastTimeMd)
            {
                depth.Time = _lastTimeMd.AddTicks(1);
            }

            _lastTimeMd = depth.Time;

            ServerTime = depth.Time;

            SaveBestPrices(depth.SecurityNameCode, (decimal)bids[0].Price, (decimal)asks[0].Price);

            if (MarketDepthEvent != null)
            {
                MarketDepthEvent(depth);
            }
        }

        private ConcurrentDictionary<string, KeyValuePair<decimal, decimal>> _bestPrices
            = new ConcurrentDictionary<string, KeyValuePair<decimal, decimal>>();

        private void SaveBestPrices(string coin, decimal bid, decimal ask)
        {
            _bestPrices[coin] = new KeyValuePair<decimal, decimal>(bid, ask);
        }

        private void UpdateTrades(JArray trades)
        {
            if (trades == null)
            {
                return;
            }

            for (int i = 0; i < trades.Count; i++)
            {
                Trade trade = new Trade();
                trade.SecurityNameCode = trades[i]["coin"].ToString();
                trade.Price = D(trades[i]["px"].ToString());
                trade.Volume = D(trades[i]["sz"].ToString());
                trade.Side = trades[i]["side"].ToString() == "B" ? Side.Buy : Side.Sell;
                trade.Time = FromMs(trades[i]["time"].Value<long>());
                trade.Id = trades[i]["tid"].ToString();

                if (NewTradesEvent != null)
                {
                    NewTradesEvent(trade);
                }
            }
        }

        // у Hyperliquid cloid - 128-битное число в hex: в нём хранится номер ордера терминала (NumberUser)
        private static string ToCloid(int numberUser)
        {
            return "0x" + numberUser.ToString("x32");
        }

        private static int FromCloid(string cloid, string oid)
        {
            try
            {
                if (string.IsNullOrEmpty(cloid) == false && cloid.Length > 2)
                {
                    return Convert.ToInt32(cloid.Substring(cloid.Length - 8), 16);
                }
            }
            catch
            {
                // чужой cloid: ниже берём номер от oid
            }

            return oid.GetHashCode();
        }

        private OrderStateType ConvertStatus(string status, bool partial)
        {
            if (status == "open")
            {
                return partial ? OrderStateType.Partial : OrderStateType.Active;
            }

            if (status == "filled")
            {
                return OrderStateType.Done;
            }

            if (status == "canceled" || status == "marginCanceled" || status == "scheduledCancel"
                || status == "siblingFilledCanceled" || status == "delistedCanceled" || status == "liquidatedCanceled"
                || status == "reduceOnlyCanceled" || status == "selfTradeCanceled" || status == "outcomeCanceled")
            {
                return OrderStateType.Cancel;
            }

            if (status != null && status.EndsWith("Rejected") || status == "rejected")
            {
                return OrderStateType.Fail;
            }

            return OrderStateType.None;
        }

        private void UpdateOrders(JArray updates)
        {
            if (updates == null)
            {
                return;
            }

            for (int i = 0; i < updates.Count; i++)
            {
                JToken order = updates[i]["order"];
                string status = updates[i]["status"].ToString();

                decimal size = D(order["sz"].ToString());
                decimal origSize = order["origSz"] != null ? D(order["origSz"].ToString()) : size;

                OrderStateType state = ConvertStatus(status, size < origSize);

                if (state == OrderStateType.None)
                {
                    continue; // triggered и прочие служебные статусы
                }

                string cloid = order["cloid"] != null && order["cloid"].Type != JTokenType.Null ? order["cloid"].ToString() : null;
                string oid = order["oid"].ToString();

                if (IsExchangeStopCloid(cloid))
                {
                    // аварийный стоп на бирже (IServerExchangeStop): не ордер терминала, номер из cloid не NumberUser
                    SendLogMessage("Hyperliquid: exchange stop " + oid + " " + order["coin"] + " status " + status, LogMessageType.System);
                    continue;
                }

                Order newOrder = new Order();
                newOrder.SecurityNameCode = order["coin"].ToString();
                newOrder.NumberUser = FromCloid(cloid, oid);
                newOrder.NumberMarket = oid;
                newOrder.Side = order["side"].ToString() == "B" ? Side.Buy : Side.Sell;
                state = DoneOnlyWhenFilled(oid, origSize, state); // orderUpdates и userFills - разные каналы
                newOrder.State = state;
                newOrder.Volume = origSize;
                newOrder.Price = D(order["limitPx"].ToString());
                newOrder.TypeOrder = GetOrderType(newOrder.NumberUser);
                newOrder.ServerType = ServerType.HyperliquidFutures;
                newOrder.PortfolioNumber = PortfolioNumber;
                newOrder.TimeCallBack = FromMs(updates[i]["statusTimestamp"].Value<long>());

                if (state == OrderStateType.Cancel)
                {
                    newOrder.TimeCancel = newOrder.TimeCallBack;
                }

                if (state == OrderStateType.Done)
                {
                    newOrder.TimeDone = newOrder.TimeCallBack;
                }

                if (MyOrderEvent != null)
                {
                    MyOrderEvent(newOrder);
                }
            }
        }

        private void UpdateMyTrades(JToken data)
        {
            if (data == null)
            {
                return;
            }

            if (data["isSnapshot"] != null && data["isSnapshot"].Value<bool>())
            {
                return; // история исполнений при подписке: старые сделки терминал уже знает
            }

            JArray fills = (JArray)data["fills"];

            for (int i = 0; fills != null && i < fills.Count; i++)
            {
                MyTrade trade = CreateMyTrade(fills[i]);

                if (MyTradeEvent != null)
                {
                    MyTradeEvent(trade);
                }
            }
        }

        private MyTrade CreateMyTrade(JToken fill)
        {
            MyTrade trade = new MyTrade();
            trade.Time = FromMs(fill["time"].Value<long>());
            trade.NumberOrderParent = fill["oid"].ToString();
            trade.NumberTrade = fill["tid"].ToString();
            trade.Volume = D(fill["sz"].ToString());
            trade.Price = D(fill["px"].ToString());
            trade.SecurityNameCode = fill["coin"].ToString();
            trade.Side = fill["side"].ToString() == "B" ? Side.Buy : Side.Sell;
            RegisterFill(trade);
            return trade;
        }

        // Исполненный объём по биржевому номеру ордера (по сделкам, без повторов одной сделки).
        // Ядро нельзя извещать о Done раньше сделок: позиция без сделок с ордером Done и без закрывающих ордеров
        // считается закрытой (Position.SetOrder → State = Done), и пришедшая следом сделка её уже не откроет.
        // Так 22.10.2026 лонг WLD 22.2 остался на бирже, а в журнале робота позиция №97 стала Done:
        // ответ биржи «filled» пришёл раньше сделки из userFills.
        private ConcurrentDictionary<string, decimal> _filledByOid = new ConcurrentDictionary<string, decimal>();

        private ConcurrentDictionary<string, byte> _countedFills = new ConcurrentDictionary<string, byte>();

        private void RegisterFill(MyTrade trade)
        {
            if (string.IsNullOrEmpty(trade.NumberOrderParent) || string.IsNullOrEmpty(trade.NumberTrade))
            {
                return;
            }

            if (_countedFills.TryAdd(trade.NumberOrderParent + "|" + trade.NumberTrade, 0) == false)
            {
                return;
            }

            _filledByOid.AddOrUpdate(trade.NumberOrderParent, trade.Volume, (k, v) => v + trade.Volume);
        }

        // Done - только когда сделки уже пришли на весь объём ордера; иначе Partial (часть есть) или Active (сделок нет).
        // Ордер станет Done в ядре сам, когда придёт сделка на полный объём (Order.SetTrade)
        private OrderStateType DoneOnlyWhenFilled(string oid, decimal volume, OrderStateType state)
        {
            if (state != OrderStateType.Done || string.IsNullOrEmpty(oid) || volume <= 0)
            {
                return state;
            }

            decimal filled;
            _filledByOid.TryGetValue(oid, out filled);

            if (filled >= volume)
            {
                return OrderStateType.Done;
            }

            return filled > 0 ? OrderStateType.Partial : OrderStateType.Active;
        }

        public event Action<MarketDepth> MarketDepthEvent;

        public event Action<Trade> NewTradesEvent;

        public event Action<Funding> FundingUpdateEvent { add { } remove { } }

        public event Action<SecurityVolumes> Volume24hUpdateEvent { add { } remove { } }

        #endregion

        #region 9 Trade

        private object _lockOrder = new object();

        // тип ордера (Limit / Market) по номеру терминала: в сообщениях Hyperliquid типа нет, рыночный ордер это IOC-лимит
        private ConcurrentDictionary<int, OrderPriceType> _orderTypes = new ConcurrentDictionary<int, OrderPriceType>();

        private OrderPriceType GetOrderType(int numberUser)
        {
            OrderPriceType type;
            return _orderTypes.TryGetValue(numberUser, out type) ? type : OrderPriceType.Limit;
        }

        private long _lastNonce;

        private object _nonceLocker = new object();

        private long NextNonce()
        {
            lock (_nonceLocker)
            {
                long nonce = ToMs(DateTime.UtcNow);

                if (nonce <= _lastNonce)
                {
                    nonce = _lastNonce + 1;
                }

                _lastNonce = nonce;
                return nonce;
            }
        }

        private static JToken ToJson(object value)
        {
            if (value is HlMap map)
            {
                JObject obj = new JObject();

                for (int i = 0; i < map.Items.Count; i++)
                {
                    obj[map.Items[i].Key] = ToJson(map.Items[i].Value);
                }

                return obj;
            }

            if (value is System.Collections.IList list)
            {
                JArray array = new JArray();

                for (int i = 0; i < list.Count; i++)
                {
                    array.Add(ToJson(list[i]));
                }

                return array;
            }

            return new JValue(value);
        }

        /// <summary>
        /// Отправка подписанного действия. Возвращает ответ биржи (JSON) или null при сбое запроса
        /// </summary>
        private JObject Exchange(HlMap action)
        {
            long nonce = NextNonce();
            HyperliquidSignature signature = _signer.SignL1Action(action, nonce, _isMainnet);

            JObject body = new JObject();
            body["action"] = ToJson(action);
            body["nonce"] = nonce;
            body["signature"] = new JObject { { "r", signature.R }, { "s", signature.S }, { "v", signature.V } };

            string res = Post("/exchange", body.ToString(Formatting.None), 1);

            if (string.IsNullOrEmpty(res))
            {
                return null;
            }

            try
            {
                return JObject.Parse(res);
            }
            catch
            {
                SendLogMessage("Hyperliquid: unexpected answer to the exchange request: " + res, LogMessageType.Error);
                return null;
            }
        }

        #region Exchange emergency stop (IServerExchangeStop)

        // Trigger order {"trigger":{"isMarket":true,"triggerPx":..,"tpsl":"sl"}} with reduceOnly. Hyperliquid needs a size:
        // the caller passes a cap (reduce-only never opens). "p" of a market trigger is the worst execution price, so it is
        // shifted by the connector slippage. Our cloid: 0xe5 + ASCII of clientId, so terminal order updates skip it.

        private const string ExchangeStopCloidMark = "0xe5";

        private static string ToExchangeStopCloid(string clientId)
        {
            StringBuilder hex = new StringBuilder(ExchangeStopCloidMark);
            string id = clientId ?? "";

            for (int i = 0; i < id.Length && i < 15; i++)
            {
                hex.Append(((int)id[i] & 0x7F).ToString("x2"));
            }

            while (hex.Length < 34)
            {
                hex.Append('0');
            }

            return hex.ToString();
        }

        private static bool IsExchangeStopCloid(string cloid)
        {
            return cloid != null && cloid.StartsWith(ExchangeStopCloidMark, StringComparison.OrdinalIgnoreCase);
        }

        private static string FromExchangeStopCloid(string cloid)
        {
            if (IsExchangeStopCloid(cloid) == false)
            {
                return null;
            }

            StringBuilder id = new StringBuilder();

            for (int i = ExchangeStopCloidMark.Length; i + 1 < cloid.Length; i += 2)
            {
                int code = Convert.ToInt32(cloid.Substring(i, 2), 16);

                if (code == 0)
                {
                    break;
                }

                id.Append((char)code);
            }

            return id.ToString();
        }

        public bool PlaceExchangeStop(string securityNameCode, Side positionDirection, decimal triggerPrice, decimal volume,
            string clientId, out string exchangeId, out string message)
        {
            exchangeId = null;
            message = null;
            string coin = securityNameCode;

            if (_assetIndex.ContainsKey(coin) == false)
            {
                message = "Unknown security " + coin;
                return false;
            }

            if (triggerPrice <= 0)
            {
                message = "Trigger price is zero";
                return false;
            }

            decimal size = RoundVolume(coin, volume);

            if (size <= 0)
            {
                message = "Volume " + volume + " is less than the volume step";
                return false;
            }

            bool isBuy = positionDirection == Side.Sell; // стоп шорта - покупка
            decimal slippage = ((ServerParameterInt)ServerParameters[ParamSlippage]).Value / 100m;

            if (slippage < 0.05m)
            {
                slippage = 0.05m;
            }

            decimal trigger = RoundPrice(coin, triggerPrice, 0);
            decimal limit = RoundPrice(coin, trigger * (isBuy ? 1 + slippage : 1 - slippage), isBuy ? 1 : -1);

            HlMap wire = new HlMap()
                .Add("a", _assetIndex[coin])
                .Add("b", isBuy)
                .Add("p", Fmt(limit))
                .Add("s", Fmt(size))
                .Add("r", true)
                .Add("t", new HlMap().Add("trigger", new HlMap()
                    .Add("isMarket", true)
                    .Add("triggerPx", Fmt(trigger))
                    .Add("tpsl", "sl")))
                .Add("c", ToExchangeStopCloid(clientId));

            HlMap action = new HlMap()
                .Add("type", "order")
                .Add("orders", new List<object> { wire })
                .Add("grouping", "na");

            JObject answer;

            lock (_lockOrder)
            {
                answer = Exchange(action);
            }

            if (answer == null || answer["status"] == null || answer["status"].ToString() != "ok")
            {
                message = answer == null ? "no answer" : answer.ToString(Formatting.None);
                return false;
            }

            JToken status = answer["response"]?["data"]?["statuses"]?[0];

            if (status == null || status["error"] != null)
            {
                message = status == null ? answer.ToString(Formatting.None) : status["error"].ToString();
                return false;
            }

            exchangeId = status["resting"]?["oid"]?.ToString() ?? status["filled"]?["oid"]?.ToString();

            if (string.IsNullOrEmpty(exchangeId))
            {
                message = "No oid in answer: " + answer.ToString(Formatting.None);
                return false;
            }

            return true;
        }

        public bool CancelExchangeStop(string securityNameCode, string exchangeId, out string message)
        {
            message = null;
            long oid;

            if (_assetIndex.ContainsKey(securityNameCode) == false || long.TryParse(exchangeId, out oid) == false)
            {
                message = "Unknown security or order id";
                return false;
            }

            HlMap action = new HlMap().Add("type", "cancel")
                .Add("cancels", new List<object> { new HlMap().Add("a", _assetIndex[securityNameCode]).Add("o", oid) });

            JObject answer;

            lock (_lockOrder)
            {
                answer = Exchange(action);
            }

            if (answer == null || answer["status"] == null || answer["status"].ToString() != "ok")
            {
                message = answer == null ? "no answer" : answer.ToString(Formatting.None);
                return false;
            }

            JToken status = answer["response"]?["data"]?["statuses"]?[0];

            if (status != null && status.Type == JTokenType.String && status.ToString() == "success")
            {
                return true;
            }

            message = status == null ? answer.ToString(Formatting.None) : status.ToString(Formatting.None);

            // уже сработал или снят
            return message.Contains("already canceled") || message.Contains("never placed") || message.Contains("filled");
        }

        public List<ExchangeStopOrder> GetExchangeStops(string securityNameCode, out string message)
        {
            message = null;
            JArray open;

            try
            {
                open = GetOpenOrdersJson();
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return null;
            }

            if (open == null)
            {
                message = "no answer";
                return null;
            }

            List<ExchangeStopOrder> result = new List<ExchangeStopOrder>();

            for (int i = 0; i < open.Count; i++)
            {
                JToken o = open[i];

                if (o["isTrigger"] == null || o["isTrigger"].Value<bool>() == false)
                {
                    continue;
                }

                if (o["reduceOnly"] != null && o["reduceOnly"].Value<bool>() == false)
                {
                    continue;
                }

                string type = o["orderType"]?.ToString() ?? "";

                if (type.Contains("Stop") == false || type.Contains("Market") == false)
                {
                    continue;
                }

                string coin = o["coin"]?.ToString();

                if (string.IsNullOrEmpty(securityNameCode) == false && coin != securityNameCode)
                {
                    continue;
                }

                string cloid = o["cloid"] != null && o["cloid"].Type != JTokenType.Null ? o["cloid"].ToString() : null;

                ExchangeStopOrder stop = new ExchangeStopOrder();
                stop.ExchangeId = o["oid"]?.ToString();
                stop.ClientId = FromExchangeStopCloid(cloid);
                stop.SecurityNameCode = coin;
                stop.PositionDirection = o["side"]?.ToString() == "A" ? Side.Buy : Side.Sell;
                stop.TriggerPrice = ExchangeStopOrder.ParseDecimal(o["triggerPx"]?.ToString());
                stop.Volume = ExchangeStopOrder.ParseDecimal(o["sz"]?.ToString());
                result.Add(stop);
            }

            return result;
        }

        #endregion

        public void SendOrder(Order order)
        {
            try
            {
                if (ServerStatus == ServerConnectStatus.Disconnect)
                {
                    return;
                }

                string coin = order.SecurityNameCode;

                if (_assetIndex.ContainsKey(coin) == false)
                {
                    SendLogMessage("Hyperliquid: unknown security " + coin, LogMessageType.Error);
                    FailOrder(order);
                    return;
                }

                bool isBuy = order.Side == Side.Buy;
                decimal volume = RoundVolume(coin, order.Volume);

                if (volume <= 0)
                {
                    SendLogMessage("Hyperliquid: volume " + order.Volume + " is less than the volume step of " + coin, LogMessageType.Error);
                    FailOrder(order);
                    return;
                }

                decimal price;
                string tif;

                if (order.TypeOrder == OrderPriceType.Market)
                {
                    // рыночных ордеров нет: IOC-лимит с проскальзыванием от лучшей цены противоположной стороны
                    decimal reference = GetReferencePrice(coin, isBuy);

                    if (reference <= 0)
                    {
                        SendLogMessage("Hyperliquid: no price to send a market order for " + coin, LogMessageType.Error);
                        FailOrder(order);
                        return;
                    }

                    decimal slippage = ((ServerParameterInt)ServerParameters[ParamSlippage]).Value / 100m;
                    price = RoundPrice(coin, reference * (isBuy ? 1 + slippage : 1 - slippage), isBuy ? 1 : -1);
                    tif = "Ioc";
                }
                else
                {
                    price = RoundPrice(coin, order.Price, 0);
                    tif = "Gtc";
                }

                _orderTypes[order.NumberUser] = order.TypeOrder;

                bool reduceOnly = order.PositionConditionType == OrderPositionConditionType.Close;

                HlMap wire = new HlMap()
                    .Add("a", _assetIndex[coin])
                    .Add("b", isBuy)
                    .Add("p", Fmt(price))
                    .Add("s", Fmt(volume))
                    .Add("r", reduceOnly)
                    .Add("t", new HlMap().Add("limit", new HlMap().Add("tif", tif)))
                    .Add("c", ToCloid(order.NumberUser));

                HlMap action = new HlMap()
                    .Add("type", "order")
                    .Add("orders", new List<object> { wire })
                    .Add("grouping", "na");

                JObject answer;

                lock (_lockOrder)
                {
                    answer = Exchange(action);
                }

                if (answer == null)
                {
                    FailOrder(order);
                    return;
                }

                if (answer["status"] == null || answer["status"].ToString() != "ok")
                {
                    SendLogMessage("Hyperliquid: order rejected: " + answer.ToString(Formatting.None), LogMessageType.Error);
                    FailOrder(order);
                    return;
                }

                JToken status = answer["response"]["data"]["statuses"][0];

                if (status["error"] != null)
                {
                    SendLogMessage("Hyperliquid: order " + order.NumberUser + " error: " + status["error"], LogMessageType.Error);

                    if (TryCloseOnFlatPosition(order, coin, status["error"].ToString()))
                    {
                        return;
                    }

                    FailOrder(order);
                    return;
                }

                SendLogMessage(answer.ToString(Formatting.None), LogMessageType.Trade);

                string oid = null;

                if (status["resting"] != null)
                {
                    oid = status["resting"]["oid"].ToString();
                }
                else if (status["filled"] != null)
                {
                    oid = status["filled"]["oid"].ToString();
                }

                if (oid != null)
                {
                    // регистрируем биржевой номер; дальнейшие состояния придут по WebSocket (orderUpdates)
                    order.NumberMarket = oid;
                    order.State = OrderStateType.Active;
                    order.TimeCallBack = DateTime.UtcNow;

                    if (status["filled"] != null)
                    {
                        // ордер исполнился сразу (IOC / пересёк стакан): средняя цена - по ответу биржи; Done - только если
                        // сделки из userFills уже пришли, иначе ордер Active, и Done его сделает сама сделка (см. DoneOnlyWhenFilled)
                        order.Price = D(status["filled"]["avgPx"].ToString());
                        order.Volume = volume;
                        order.State = DoneOnlyWhenFilled(oid, volume, OrderStateType.Done);

                        if (order.State == OrderStateType.Done)
                        {
                            order.TimeDone = order.TimeCallBack;
                        }
                    }

                    if (MyOrderEvent != null)
                    {
                        MyOrderEvent(order);
                    }

                    if (status["filled"] != null && order.State != OrderStateType.Done)
                    {
                        RecoverMissedFill(order, volume);
                    }
                }
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
            }
        }

        // Ответ биржи «filled» есть, а сделок из userFills нет: сокет мог переподключаться, и сообщения об исполнении потерялись
        // (23.11.2026 закрытие JUP Hyper161: ордер 674680 исполнен на бирже в 14:01:32, остался Active, робот через минуту отозвал его и
        // выставил второй, позиция застряла в Closing). Через несколько секунд, если сделок всё ещё нет, берём исполнения по REST
        // (userFills + orderStatus, как при сверке после переподключения). Сделки дублируются безопасно: ядро различает их по номеру сделки.
        private static readonly int[] _missedFillCheckDelaysMs = new int[] { 3000, 7000, 20000, 60000 };

        private void RecoverMissedFill(Order order, decimal volume)
        {
            string oid = order.NumberMarket;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    for (int i = 0; i < _missedFillCheckDelaysMs.Length; i++)
                    {
                        Thread.Sleep(_missedFillCheckDelaysMs[i]);

                        if (ServerStatus == ServerConnectStatus.Disconnect || IsCompletelyDeleted)
                        {
                            return;
                        }

                        decimal filled;
                        _filledByOid.TryGetValue(oid, out filled);

                        if (filled >= volume)
                        {
                            return; // сделки пришли по сокету
                        }

                        GetOrderStatus(order);

                        _filledByOid.TryGetValue(oid, out filled);

                        if (filled >= volume)
                        {
                            SendLogMessage("Hyperliquid: fills of order " + order.NumberUser + " (" + order.SecurityNameCode +
                                ") did not come by the WebSocket, restored by REST after " + _missedFillCheckDelaysMs[i] / 1000 + " s",
                                LogMessageType.Error);
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    SendLogMessage("Hyperliquid: missed fill check failed: " + ex.Message, LogMessageType.Error);
                }
            });
        }

        // Закрывающий ордер (reduceOnly) отклонён, потому что позиции по монете на бирже уже нет: на Hyperliquid одна нетто-позиция,
        // и её мог погасить встречный ордер (робот отправил вход раньше закрытия, R163). Без этой проверки терминал повторяет закрытие
        // (ClosingFail), а позиция в журнале робота остаётся навсегда. Если позиция на бирже ровно нулевая, закрытие считается исполненным:
        // ордер Done и условная сделка по средней цене (в журнале она приблизительная, в лог пишется предупреждение). Любой остаток на
        // бирже - настоящее расхождение, его не маскируем.
        private bool TryCloseOnFlatPosition(Order order, string coin, string error)
        {
            try
            {
                if (order.PositionConditionType != OrderPositionConditionType.Close ||
                    error == null ||
                    error.IndexOf("would increase position", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return false;
                }

                string res = Info(new JObject { { "type", "clearinghouseState" }, { "user", _account } }, 2);

                if (string.IsNullOrEmpty(res))
                {
                    return false;
                }

                JArray assetPositions = (JArray)JObject.Parse(res)["assetPositions"];
                decimal size = 0;

                for (int i = 0; assetPositions != null && i < assetPositions.Count; i++)
                {
                    JToken position = assetPositions[i]["position"];

                    if (position["coin"].ToString() == coin)
                    {
                        size = D(position["szi"].ToString());
                    }
                }

                if (size != 0)
                {
                    SendLogMessage("Hyperliquid: closing order " + order.NumberUser + " rejected, " + coin + " position on the exchange is " +
                        size + " - journal and exchange differ, check positions", LogMessageType.Error);
                    return false;
                }

                decimal price;
                Dictionary<string, decimal> mids = GetAllMids();

                if (mids == null || mids.TryGetValue(coin, out price) == false || price <= 0)
                {
                    price = GetReferencePrice(coin, order.Side == Side.Buy);
                }

                if (price <= 0)
                {
                    return false;
                }

                DateTime now = DateTime.UtcNow;

                order.NumberMarket = "flat-" + order.NumberUser;
                order.State = OrderStateType.Done;
                order.TimeCallBack = now;
                order.TimeDone = now;
                order.Price = price;

                if (MyOrderEvent != null)
                {
                    MyOrderEvent(order);
                }

                MyTrade trade = new MyTrade();
                trade.Time = now;
                trade.NumberOrderParent = order.NumberMarket;
                trade.NumberTrade = "flat-" + order.NumberUser + "-" + now.Ticks;
                trade.Volume = order.Volume;
                trade.Price = price;
                trade.SecurityNameCode = coin;
                trade.Side = order.Side;

                if (MyTradeEvent != null)
                {
                    MyTradeEvent(trade);
                }

                SendLogMessage("Hyperliquid: " + coin + " position is already flat on the exchange, closing order " + order.NumberUser +
                    " is counted as done at the mid price " + price + " (no real fill)", LogMessageType.Error);

                return true;
            }
            catch (Exception ex)
            {
                SendLogMessage("Hyperliquid: flat position check failed: " + ex.Message, LogMessageType.Error);
                return false;
            }
        }

        private void FailOrder(Order order)
        {
            order.State = OrderStateType.Fail;

            if (MyOrderEvent != null)
            {
                MyOrderEvent(order);
            }
        }

        private decimal GetReferencePrice(string coin, bool isBuy)
        {
            KeyValuePair<decimal, decimal> best;

            if (_bestPrices.TryGetValue(coin, out best))
            {
                return isBuy ? best.Value : best.Key;
            }

            Dictionary<string, decimal> mids = GetAllMids();
            decimal mid;
            mids.TryGetValue(coin, out mid);
            return mid;
        }

        public void ChangeOrderPrice(Order order, decimal newPrice)
        {
            // не поддерживается: терминал снимает и выставляет ордер заново
        }

        public bool CancelOrder(Order order)
        {
            lock (_lockOrder)
            {
                try
                {
                    if (_assetIndex.ContainsKey(order.SecurityNameCode) == false)
                    {
                        return false;
                    }

                    int asset = _assetIndex[order.SecurityNameCode];
                    HlMap action;

                    long oid;

                    if (long.TryParse(order.NumberMarket, out oid))
                    {
                        action = new HlMap().Add("type", "cancel")
                            .Add("cancels", new List<object> { new HlMap().Add("a", asset).Add("o", oid) });
                    }
                    else
                    {
                        action = new HlMap().Add("type", "cancelByCloid")
                            .Add("cancels", new List<object> { new HlMap().Add("asset", asset).Add("cloid", ToCloid(order.NumberUser)) });
                    }

                    JObject answer = Exchange(action);

                    if (answer == null || answer["status"] == null || answer["status"].ToString() != "ok")
                    {
                        SendLogMessage("Hyperliquid: cancel failed: " + (answer == null ? "no answer" : answer.ToString(Formatting.None)), LogMessageType.Error);
                        return false;
                    }

                    JToken status = answer["response"]["data"]["statuses"][0];

                    if (status.Type == JTokenType.String && status.ToString() == "success")
                    {
                        return true; // состояние Cancel придёт по WebSocket
                    }

                    // уже исполнен или снят: реальное состояние придёт из orderUpdates / запроса статуса
                    SendLogMessage("Hyperliquid: cancel of order " + order.NumberUser + ": " + status.ToString(Formatting.None), LogMessageType.System);
                    return false;
                }
                catch (Exception ex)
                {
                    SendLogMessage(ex.ToString(), LogMessageType.Error);
                    return false;
                }
            }
        }

        public void CancelAllOrders()
        {
            CancelOrdersInternal(null);
        }

        public void CancelAllOrdersToSecurity(Security security)
        {
            CancelOrdersInternal(security.Name);
        }

        private void CancelOrdersInternal(string coin)
        {
            try
            {
                JArray open = GetOpenOrdersJson();

                if (open == null)
                {
                    return;
                }

                List<object> cancels = new List<object>();

                for (int i = 0; i < open.Count; i++)
                {
                    string orderCoin = open[i]["coin"].ToString();

                    if (coin != null && orderCoin != coin)
                    {
                        continue;
                    }

                    if (_assetIndex.ContainsKey(orderCoin) == false)
                    {
                        continue;
                    }

                    cancels.Add(new HlMap().Add("a", _assetIndex[orderCoin]).Add("o", open[i]["oid"].Value<long>()));
                }

                if (cancels.Count == 0)
                {
                    return;
                }

                lock (_lockOrder)
                {
                    Exchange(new HlMap().Add("type", "cancel").Add("cancels", cancels));
                }
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
            }
        }

        private JArray GetOpenOrdersJson()
        {
            string res = Info(new JObject { { "type", "frontendOpenOrders" }, { "user", _account } }, 20);

            if (string.IsNullOrEmpty(res))
            {
                return null;
            }

            return JArray.Parse(res);
        }

        public void GetAllActivOrders()
        {
            List<Order> orders = GetActiveOrders(0, 1000);

            for (int i = 0; orders != null && i < orders.Count; i++)
            {
                if (MyOrderEvent != null)
                {
                    MyOrderEvent(orders[i]);
                }
            }
        }

        public List<Order> GetActiveOrders(int startIndex, int count)
        {
            try
            {
                JArray open = GetOpenOrdersJson();

                if (open == null)
                {
                    return null;
                }

                List<Order> result = new List<Order>();

                for (int i = 0; i < open.Count; i++)
                {
                    if (open[i]["isTrigger"] != null && open[i]["isTrigger"].Value<bool>())
                    {
                        continue;
                    }

                    string oid = open[i]["oid"].ToString();
                    string cloid = open[i]["cloid"] != null && open[i]["cloid"].Type != JTokenType.Null ? open[i]["cloid"].ToString() : null;

                    decimal size = D(open[i]["sz"].ToString());
                    decimal origSize = open[i]["origSz"] != null ? D(open[i]["origSz"].ToString()) : size;

                    Order order = new Order();
                    order.SecurityNameCode = open[i]["coin"].ToString();
                    order.NumberMarket = oid;
                    order.NumberUser = cloid != null ? FromCloid(cloid, oid) : FindUserNumberByOid(oid);
                    order.Side = open[i]["side"].ToString() == "B" ? Side.Buy : Side.Sell;
                    order.Volume = origSize;
                    order.Price = D(open[i]["limitPx"].ToString());
                    order.State = size < origSize ? OrderStateType.Partial : OrderStateType.Active;
                    order.TypeOrder = GetOrderType(order.NumberUser);
                    order.ServerType = ServerType.HyperliquidFutures;
                    order.PortfolioNumber = PortfolioNumber;
                    order.TimeCallBack = FromMs(open[i]["timestamp"].Value<long>());
                    result.Add(order);
                }

                if (startIndex >= result.Count)
                {
                    return new List<Order>();
                }

                return result.Skip(startIndex).Take(count).ToList();
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
                return null;
            }
        }

        private int FindUserNumberByOid(string oid)
        {
            // в списке открытых ордеров cloid нет: берём его из orderStatus
            try
            {
                string res = Info(new JObject { { "type", "orderStatus" }, { "user", _account }, { "oid", long.Parse(oid) } }, 2);

                if (string.IsNullOrEmpty(res))
                {
                    return oid.GetHashCode();
                }

                JObject status = JObject.Parse(res);

                if (status["status"].ToString() == "order")
                {
                    JToken cloid = status["order"]["order"]["cloid"];
                    return FromCloid(cloid != null && cloid.Type != JTokenType.Null ? cloid.ToString() : null, oid);
                }
            }
            catch
            {
                // ниже берём номер от oid
            }

            return oid.GetHashCode();
        }

        public List<Order> GetHistoricalOrders(int startIndex, int count)
        {
            return null;
        }

        public OrderStateType GetOrderStatus(Order order)
        {
            try
            {
                JObject request = new JObject { { "type", "orderStatus" }, { "user", _account } };

                long oid;

                if (long.TryParse(order.NumberMarket, out oid))
                {
                    request["oid"] = oid;
                }
                else
                {
                    request["oid"] = ToCloid(order.NumberUser);
                }

                string res = Info(request, 2);

                if (string.IsNullOrEmpty(res))
                {
                    return OrderStateType.None;
                }

                JObject answer = JObject.Parse(res);

                if (answer["status"].ToString() != "order")
                {
                    return OrderStateType.None;
                }

                JToken info = answer["order"];
                JToken body = info["order"];

                decimal size = D(body["sz"].ToString());
                decimal origSize = D(body["origSz"].ToString());

                OrderStateType state = ConvertStatus(info["status"].ToString(), size < origSize && size > 0);

                if (state == OrderStateType.None)
                {
                    return OrderStateType.None;
                }

                Order myOrder = new Order();
                myOrder.SecurityNameCode = body["coin"].ToString();
                myOrder.NumberMarket = body["oid"].ToString();
                myOrder.NumberUser = order.NumberUser;
                myOrder.Side = body["side"].ToString() == "B" ? Side.Buy : Side.Sell;

                // сделки запрашиваем до извещения о статусе: они регистрируют исполненный объём (RegisterFill),
                // а в ядро уходят после ордера - иначе им не к чему привязаться
                List<MyTrade> trades = null;

                if (state == OrderStateType.Done || state == OrderStateType.Partial)
                {
                    trades = GetMyTradesByOrder(myOrder);
                }

                OrderStateType reported = DoneOnlyWhenFilled(myOrder.NumberMarket, origSize, state);
                myOrder.State = reported;
                myOrder.Volume = origSize;
                myOrder.Price = D(body["limitPx"].ToString());
                myOrder.TypeOrder = order.TypeOrder;
                myOrder.ServerType = ServerType.HyperliquidFutures;
                myOrder.PortfolioNumber = PortfolioNumber;
                myOrder.TimeCallBack = FromMs(info["statusTimestamp"].Value<long>());

                if (state == OrderStateType.Cancel)
                {
                    myOrder.TimeCancel = myOrder.TimeCallBack;
                }

                if (reported == OrderStateType.Done)
                {
                    myOrder.TimeDone = myOrder.TimeCallBack;
                }

                if (MyOrderEvent != null)
                {
                    MyOrderEvent(myOrder);
                }

                for (int i = 0; trades != null && i < trades.Count; i++)
                {
                    if (MyTradeEvent != null)
                    {
                        MyTradeEvent(trades[i]);
                    }
                }

                return state;
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
                return OrderStateType.None;
            }
        }

        private List<MyTrade> GetMyTradesByOrder(Order order)
        {
            string res = Info(new JObject { { "type", "userFills" }, { "user", _account } }, 20);

            if (string.IsNullOrEmpty(res))
            {
                return null;
            }

            JArray fills = JArray.Parse(res);
            List<MyTrade> trades = new List<MyTrade>();

            for (int i = 0; i < fills.Count; i++)
            {
                if (fills[i]["oid"].ToString() == order.NumberMarket)
                {
                    trades.Add(CreateMyTrade(fills[i]));
                }
            }

            return trades;
        }

        public event Action<Order> MyOrderEvent;

        public event Action<MyTrade> MyTradeEvent;

        public event Action<OptionMarketDataForConnector> AdditionalMarketDataEvent { add { } remove { } }

        #endregion

        #region 10 Queries

        private RestClient _restClient;

        private string _restClientBaseUrl;

        private object _queryLocker = new object();

        // лимит REST: 1200 веса в минуту на IP; тормозим от 1000
        private List<KeyValuePair<DateTime, int>> _weights = new List<KeyValuePair<DateTime, int>>();

        private object _weightLocker = new object();

        private void WaitWeight(int weight)
        {
            while (true)
            {
                lock (_weightLocker)
                {
                    DateTime now = DateTime.UtcNow;
                    _weights.RemoveAll(w => (now - w.Key).TotalSeconds >= 60);

                    int used = _weights.Sum(w => w.Value);

                    if (used + weight <= 1000)
                    {
                        _weights.Add(new KeyValuePair<DateTime, int>(now, weight));
                        return;
                    }
                }

                Thread.Sleep(500);
            }
        }

        private string Info(JObject request, int weight)
        {
            return Post("/info", request.ToString(Formatting.None), weight);
        }

        private string Post(string path, string json, int weight)
        {
            try
            {
                WaitWeight(weight);

                lock (_queryLocker)
                {
                    if (_restClient == null || _restClientBaseUrl != _baseUrl || _restClient.Proxy != _myProxy)
                    {
                        _restClient = new RestClient(_baseUrl);
                        _restClientBaseUrl = _baseUrl;

                        if (_myProxy != null)
                        {
                            _restClient.Proxy = _myProxy;
                        }
                    }
                }

                RestRequest request = new RestRequest(path, Method.POST);
                request.AddParameter("application/json", json, ParameterType.RequestBody);

                IRestResponse response = _restClient.Execute(request);

                if (response.StatusCode == (HttpStatusCode)429)
                {
                    SendLogMessage("Hyperliquid: 429 Too Many Requests. Waiting 10 seconds", LogMessageType.System);
                    Thread.Sleep(10000);
                    return null;
                }

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    SendLogMessage("Hyperliquid: " + path + " HTTP " + (int)response.StatusCode + " " + response.Content, LogMessageType.Error);
                    return null;
                }

                return response.Content;
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
                return null;
            }
        }

        #endregion

        #region 11 Log

        private void SendLogMessage(string message, LogMessageType type)
        {
            if (LogMessageEvent != null)
            {
                LogMessageEvent(message, type);
            }
        }

        public event Action<string, LogMessageType> LogMessageEvent;

        #endregion
    }
}
