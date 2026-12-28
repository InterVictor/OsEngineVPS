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
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OsEngine.Entity;
using OsEngine.Entity.WebSocketOsEngine;
using OsEngine.Language;
using OsEngine.Logging;
using OsEngine.Market.Servers.Entity;
using RestSharp;

namespace OsEngine.Market.Servers.Lighter.Futures
{
    /// <summary>
    /// Lighter (zk-rollup), бессрочные фьючерсы в USDC. Этап 1: данные (бумаги, свечи, стакан, сделки) и чтение портфеля.
    /// Торговля (подпись ордеров нативной библиотекой lighter-signer) пока не реализована: SendOrder возвращает ордер со статусом Fail.
    /// На бирже одна нетто-позиция по рынку (режима hedge нет): позиции портфеля называются COIN_LONG / COIN_SHORT.
    /// </summary>
    public class LighterServerFutures : AServer
    {
        public LighterServerFutures(int uniqueNumber)
        {
            ServerNum = uniqueNumber;

            LighterServerFuturesRealization realization = new LighterServerFuturesRealization();
            ServerRealization = realization;

            // порядок параметров важен: realization читает их по индексам LighterServerFuturesRealization.Param*
            CreateParameterInt("Account index", 0);
            CreateParameterInt("API key index", 4);
            CreateParameterPassword("API key private key", "");
            CreateParameterBoolean("Testnet", false);

            ServerParameters[0].Comment = "Account index on Lighter (number). Find it by the wallet address: /api/v1/accountsByL1Address. 0 - portfolio is not read";
            ServerParameters[1].Comment = "Index of the API key registered on the account (4..254). Used for signing orders (trading is not implemented yet)";
            ServerParameters[2].Comment = "Private key of the API key (80 hex characters). Not used in the data-only version";
            ServerParameters[3].Comment = "On: testnet.zklighter.elliot.ai, off: mainnet.zklighter.elliot.ai";
        }
    }

    public class LighterServerFuturesRealization : IServerRealization
    {
        #region 1 Constructor, Status, Connection

        public LighterServerFuturesRealization()
        {
            ServerStatus = ServerConnectStatus.Disconnect;

            Thread worker1 = new Thread(PortfolioUpdater);
            worker1.Name = "LighterFutThread_PortfolioUpdater";
            worker1.IsBackground = true;
            worker1.Start();

            Thread worker2 = new Thread(PingSender);
            worker2.Name = "LighterFutThread_Ping";
            worker2.IsBackground = true;
            worker2.Start();

            Thread worker3 = new Thread(MessagesConverter);
            worker3.Name = "LighterFutThread_MessagesConverter";
            worker3.IsBackground = true;
            worker3.Start();
        }

        private WebProxy _myProxy;

        public void Connect(WebProxy proxy = null)
        {
            _myProxy = proxy;

            _accountIndex = ((ServerParameterInt)ServerParameters[ParamAccountIndex]).Value;
            bool testnet = ((ServerParameterBool)ServerParameters[ParamTestnet]).Value;

            _baseUrl = testnet ? "https://testnet.zklighter.elliot.ai" : "https://mainnet.zklighter.elliot.ai";
            _wsUrl = testnet ? "wss://testnet.zklighter.elliot.ai/stream" : "wss://mainnet.zklighter.elliot.ai/stream";

            if (LoadMarkets() == false)
            {
                SendLogMessage("Can`t run Lighter connector. No answer to the orderBookDetails request: check internet connection", LogMessageType.Error);
                return;
            }

            if (_accountIndex <= 0)
            {
                SendLogMessage("Lighter: Account index is not set, the portfolio will not be read", LogMessageType.System);
            }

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

            _books.Clear();
            _securities = new List<Security>();
            _queueMessages = new ConcurrentQueue<string>();
        }

        public ServerType ServerType
        {
            get { return ServerType.LighterFutures; }
        }

        public ServerConnectStatus ServerStatus { get; set; }

        public DateTime ServerTime { get; set; }

        public event Action ConnectEvent;

        public event Action DisconnectEvent;

        public event Action ForceCheckOrdersAfterReconnectEvent { add { } remove { } }

        public bool IsCompletelyDeleted { get; set; }

        #endregion

        #region 2 Properties

        public List<IServerParameter> ServerParameters { get; set; }

        // индексы собственных параметров, см. конструктор LighterServerFutures
        private const int ParamAccountIndex = 0;
        private const int ParamApiKeyIndex = 1;
        private const int ParamApiKey = 2;
        private const int ParamTestnet = 3;

        private const string PortfolioNumber = "LighterFutures";

        private string _baseUrl = "https://mainnet.zklighter.elliot.ai";

        private string _wsUrl = "wss://mainnet.zklighter.elliot.ai/stream";

        private long _accountIndex;

        private static decimal D(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return 0;
            }

            return decimal.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static DateTime FromMs(long ms)
        {
            return new DateTime(1970, 1, 1).AddMilliseconds(ms);
        }

        private static long ToSeconds(DateTime time)
        {
            return (long)(time - new DateTime(1970, 1, 1)).TotalSeconds;
        }

        #endregion

        #region 3 Securities

        // рынок Lighter (market_id) по имени бумаги и обратно
        private ConcurrentDictionary<string, int> _marketIds = new ConcurrentDictionary<string, int>();

        private ConcurrentDictionary<int, string> _marketNames = new ConcurrentDictionary<int, string>();

        private List<Security> _securities = new List<Security>();

        private JArray _marketsJson;

        private bool LoadMarkets()
        {
            try
            {
                string res = Get("/api/v1/orderBookDetails");

                if (string.IsNullOrEmpty(res))
                {
                    return false;
                }

                JObject root = JObject.Parse(res);
                JArray details = (JArray)root["order_book_details"];

                if (details == null)
                {
                    return false;
                }

                _marketsJson = details;

                ConcurrentDictionary<string, int> marketIds = new ConcurrentDictionary<string, int>();
                ConcurrentDictionary<int, string> marketNames = new ConcurrentDictionary<int, string>();

                for (int i = 0; i < details.Count; i++)
                {
                    if (details[i]["market_type"].ToString() != "perp" || details[i]["status"].ToString() != "active")
                    {
                        continue;
                    }

                    string name = details[i]["symbol"].ToString();
                    int id = details[i]["market_id"].Value<int>();

                    marketIds[name] = id;
                    marketNames[id] = name;
                }

                _marketIds = marketIds;
                _marketNames = marketNames;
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
                if (_marketsJson == null && LoadMarkets() == false)
                {
                    return;
                }

                List<Security> securities = new List<Security>();

                for (int i = 0; i < _marketsJson.Count; i++)
                {
                    JToken market = _marketsJson[i];

                    if (market["market_type"].ToString() != "perp" || market["status"].ToString() != "active")
                    {
                        continue;
                    }

                    int priceDecimals = market["supported_price_decimals"].Value<int>();
                    int sizeDecimals = market["supported_size_decimals"].Value<int>();

                    Security security = new Security();
                    security.Name = market["symbol"].ToString();
                    security.NameFull = security.Name;
                    security.NameClass = "USDC";
                    security.NameId = market["market_id"].ToString();
                    security.SecurityType = SecurityType.Futures;
                    security.Exchange = ServerType.LighterFutures.ToString();
                    security.Lot = 1;

                    security.Decimals = priceDecimals;
                    security.PriceStep = (decimal)Math.Pow(10, -priceDecimals);
                    security.PriceStepCost = security.PriceStep;

                    security.DecimalsVolume = sizeDecimals;
                    security.VolumeStep = (decimal)Math.Pow(10, -sizeDecimals);

                    security.MinTradeAmount = D(market["min_quote_amount"].ToString());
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

        public void SetLeverage(Security security, decimal leverage) { }

        public event Action<List<Security>> SecurityEvent;

        #endregion

        #region 4 Portfolios

        private List<Portfolio> _portfolios = new List<Portfolio>();

        public void GetPortfolios()
        {
            UpdatePortfolio(true);
        }

        private void PortfolioUpdater()
        {
            // лимит REST у стандартного аккаунта 60 запросов в минуту: портфель читаем раз в 20 секунд (3 запроса в минуту)
            while (true)
            {
                try
                {
                    Thread.Sleep(20000);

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
            if (_accountIndex <= 0)
            {
                return;
            }

            lock (_portfolioLocker)
            {
                try
                {
                    string res = Get("/api/v1/account?by=index&value=" + _accountIndex);

                    if (string.IsNullOrEmpty(res))
                    {
                        return;
                    }

                    JObject root = JObject.Parse(res);
                    JArray accounts = (JArray)root["accounts"];

                    if (accounts == null || accounts.Count == 0)
                    {
                        return;
                    }

                    JToken account = accounts[0];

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

                    decimal accountValue = D(account["total_asset_value"].ToString());
                    decimal marginUsed = D(account["cross_initial_margin_requirement"].ToString());

                    decimal unrealizedPnl = 0;

                    HashSet<string> openNames = new HashSet<string>();

                    JArray positions = (JArray)account["positions"];

                    for (int i = 0; positions != null && i < positions.Count; i++)
                    {
                        string coin = positions[i]["symbol"].ToString();
                        decimal size = D(positions[i]["position"].ToString());

                        if (size == 0)
                        {
                            continue;
                        }

                        if (positions[i]["sign"].Value<int>() < 0)
                        {
                            size = -size;
                        }

                        decimal pnl = D(positions[i]["unrealized_pnl"].ToString());
                        unrealizedPnl += pnl;

                        string name = coin + (size > 0 ? "_LONG" : "_SHORT");
                        openNames.Add(name);

                        SetPositionOnBoard(portfolio, name, size, pnl, D(positions[i]["allocated_margin"].ToString()));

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

        #endregion

        #region 5 Data

        // интервалы свечей Lighter в минутах; остальные собираются из более мелких
        private static readonly Dictionary<int, string> _intervals = new Dictionary<int, string>()
        {
            { 1, "1m" }, { 5, "5m" }, { 15, "15m" }, { 30, "30m" }, { 60, "1h" }, { 240, "4h" }, { 720, "12h" }, { 1440, "1d" }
        };

        // за один запрос биржа отдаёт не более 500 свечей
        private const int CandlesPerRequest = 450;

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
                    return null; // секундных свечей у Lighter нет
                }

                int marketId;

                if (_marketIds.TryGetValue(security.Name, out marketId) == false)
                {
                    return null;
                }

                int baseMinutes = tfMinutes;

                if (_intervals.ContainsKey(tfMinutes) == false)
                {
                    // Min2, Min3, Min10, Min20, Min45, Hour2 и т.п.: собираем из ближайшего меньшего интервала, на который делится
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
                TimeSpan chunk = TimeSpan.FromMinutes((double)baseMinutes * CandlesPerRequest);

                while (chunkStart < endTime)
                {
                    DateTime chunkEnd = chunkStart + chunk;

                    if (chunkEnd > endTime)
                    {
                        chunkEnd = endTime;
                    }

                    List<Candle> part = GetCandlesChunk(marketId, baseMinutes, chunkStart, chunkEnd);

                    if (part != null)
                    {
                        // count_back отдаёт свечи и раньше начала диапазона: лишнее убираем
                        DateTime minStart = startTime.AddMinutes(-baseMinutes);
                        part = part.Where(c => c.TimeStart > minStart).ToList();
                    }

                    if (part != null && part.Count > 0)
                    {
                        if (candles.Count > 0)
                        {
                            part = part.Where(c => c.TimeStart > candles[candles.Count - 1].TimeStart).ToList();
                        }

                        candles.AddRange(part);
                    }

                    if (chunkEnd >= endTime)
                    {
                        break;
                    }

                    chunkStart = chunkEnd;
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

        private List<Candle> GetCandlesChunk(int marketId, int baseMinutes, DateTime start, DateTime end)
        {
            string path = "/api/v1/candles?market_id=" + marketId
                + "&resolution=" + _intervals[baseMinutes]
                + "&start_timestamp=" + ToSeconds(start)
                + "&end_timestamp=" + ToSeconds(end)
                + "&count_back=" + (CandlesPerRequest + 10);

            string res = Get(path);

            if (string.IsNullOrEmpty(res))
            {
                return null;
            }

            JObject root = JObject.Parse(res);
            JArray array = root["c"] as JArray;

            if (array == null)
            {
                return null;
            }

            List<Candle> candles = new List<Candle>();

            for (int i = 0; i < array.Count; i++)
            {
                Candle candle = new Candle();
                candle.TimeStart = FromMs(array[i]["t"].Value<long>());
                candle.Open = array[i]["o"].Value<decimal>();
                candle.High = array[i]["h"].Value<decimal>();
                candle.Low = array[i]["l"].Value<decimal>();
                candle.Close = array[i]["c"].Value<decimal>();
                candle.Volume = array[i]["v"].Value<decimal>();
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
                long bucket = (long)(oldCandles[i].TimeStart - new DateTime(1970, 1, 1)).TotalMilliseconds / bucketMs * bucketMs;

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
            // публичной истории сделок за период у Lighter через REST для нас нет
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

        private void SendChannel(string type, string channel)
        {
            SendSocket(new JObject { { "type", type }, { "channel", channel } });
        }

        private void _socket_Opened(object sender, EventArgs e)
        {
            try
            {
                lock (_subscribeLocker)
                {
                    _books.Clear();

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
            // сервер закрывает соединение, если от клиента нет сообщений 2 минуты: шлём ping каждые 30 секунд
            while (true)
            {
                try
                {
                    Thread.Sleep(30000);

                    if (IsCompletelyDeleted == true)
                    {
                        return;
                    }

                    if (ServerStatus == ServerConnectStatus.Disconnect)
                    {
                        continue;
                    }

                    SendSocket(new JObject { { "type", "ping" } });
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

        public void Unsubscribe(Security security)
        {
            try
            {
                lock (_subscribeLocker)
                {
                    _subscribedSecurities.RemoveAll(s => s.Name == security.Name);
                }

                int marketId;

                if (_marketIds.TryGetValue(security.Name, out marketId))
                {
                    SendChannel("unsubscribe", "order_book/" + marketId);
                    SendChannel("unsubscribe", "trade/" + marketId);
                    _books.TryRemove(marketId, out _);
                }
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.Message, LogMessageType.Error);
            }
        }

        private void SubscribeMarketData(string name)
        {
            int marketId;

            if (_marketIds.TryGetValue(name, out marketId) == false)
            {
                SendLogMessage("Lighter: no market for security " + name, LogMessageType.Error);
                return;
            }

            SendChannel("subscribe", "order_book/" + marketId);
            SendChannel("subscribe", "trade/" + marketId);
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
                    string type = root["type"] != null ? root["type"].ToString() : "";

                    if (type == "pong" || type == "connected")
                    {
                        continue;
                    }

                    string channel = root["channel"] != null ? root["channel"].ToString() : "";

                    if (channel.StartsWith("order_book:"))
                    {
                        UpdateMarketDepth(root, type == "subscribed/order_book");
                    }
                    else if (channel.StartsWith("trade:"))
                    {
                        // при подписке биржа присылает снимок последних сделок: это не новые сделки, пропускаем
                        if (type == "update/trade")
                        {
                            UpdateTrades(root);
                        }
                    }
                    else if (type == "error" || root["error"] != null)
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

        private class LighterBook
        {
            public string Name;
            public SortedDictionary<decimal, decimal> Asks = new SortedDictionary<decimal, decimal>();
            public SortedDictionary<decimal, decimal> Bids = new SortedDictionary<decimal, decimal>(Comparer<decimal>.Create((a, b) => b.CompareTo(a)));
            public long Nonce;
            public DateTime LastEmit = DateTime.MinValue;
        }

        private ConcurrentDictionary<int, LighterBook> _books = new ConcurrentDictionary<int, LighterBook>();

        // стакан отдаём не чаще, чем раз в 100 мс на бумагу, и не глубже 25 уровней
        private const int DepthLevels = 25;
        private const int DepthMinMs = 100;

        private DateTime _lastTimeMd = DateTime.MinValue;

        private static void ApplyLevels(SortedDictionary<decimal, decimal> side, JToken levels)
        {
            JArray array = levels as JArray;

            if (array == null)
            {
                return;
            }

            for (int i = 0; i < array.Count; i++)
            {
                decimal price = D(array[i]["price"].ToString());
                decimal size = D(array[i]["size"].ToString());

                if (size == 0)
                {
                    side.Remove(price);
                }
                else
                {
                    side[price] = size;
                }
            }
        }

        private void UpdateMarketDepth(JObject root, bool isSnapshot)
        {
            string channel = root["channel"].ToString();
            int marketId = int.Parse(channel.Substring(channel.IndexOf(':') + 1), CultureInfo.InvariantCulture);

            string name;

            if (_marketNames.TryGetValue(marketId, out name) == false)
            {
                return;
            }

            JToken data = root["order_book"];

            if (data == null)
            {
                return;
            }

            LighterBook book;

            if (isSnapshot || _books.TryGetValue(marketId, out book) == false)
            {
                if (isSnapshot == false)
                {
                    // обновление без снимка: просим снимок заново
                    SendChannel("unsubscribe", "order_book/" + marketId);
                    SendChannel("subscribe", "order_book/" + marketId);
                    return;
                }

                book = new LighterBook();
                book.Name = name;
                _books[marketId] = book;
            }
            else
            {
                long beginNonce = data["begin_nonce"] != null ? data["begin_nonce"].Value<long>() : 0;

                if (book.Nonce != 0 && beginNonce != 0 && beginNonce != book.Nonce)
                {
                    // пропущено обновление: стакан недостоверен, запрашиваем снимок заново
                    SendLogMessage("Lighter: order book gap on " + name + ", resubscribe", LogMessageType.System);
                    _books.TryRemove(marketId, out _);
                    SendChannel("unsubscribe", "order_book/" + marketId);
                    SendChannel("subscribe", "order_book/" + marketId);
                    return;
                }
            }

            if (isSnapshot)
            {
                book.Asks.Clear();
                book.Bids.Clear();
            }

            ApplyLevels(book.Asks, data["asks"]);
            ApplyLevels(book.Bids, data["bids"]);

            if (data["nonce"] != null)
            {
                book.Nonce = data["nonce"].Value<long>();
            }

            DateTime now = DateTime.UtcNow;

            if ((now - book.LastEmit).TotalMilliseconds < DepthMinMs && isSnapshot == false)
            {
                return;
            }

            if (book.Asks.Count == 0 || book.Bids.Count == 0)
            {
                return;
            }

            book.LastEmit = now;

            MarketDepth depth = new MarketDepth();
            depth.SecurityNameCode = name;

            List<MarketDepthLevel> asks = new List<MarketDepthLevel>();
            List<MarketDepthLevel> bids = new List<MarketDepthLevel>();

            foreach (KeyValuePair<decimal, decimal> level in book.Asks)
            {
                asks.Add(new MarketDepthLevel() { Price = (double)level.Key, Ask = (double)level.Value });

                if (asks.Count >= DepthLevels)
                {
                    break;
                }
            }

            foreach (KeyValuePair<decimal, decimal> level in book.Bids)
            {
                bids.Add(new MarketDepthLevel() { Price = (double)level.Key, Bid = (double)level.Value });

                if (bids.Count >= DepthLevels)
                {
                    break;
                }
            }

            depth.Asks = asks;
            depth.Bids = bids;

            long updatedMicro = root["last_updated_at"] != null ? root["last_updated_at"].Value<long>() : 0;
            depth.Time = updatedMicro > 0 ? FromMs(updatedMicro / 1000) : now;

            if (depth.Time <= _lastTimeMd)
            {
                depth.Time = _lastTimeMd.AddTicks(1);
            }

            _lastTimeMd = depth.Time;

            ServerTime = depth.Time;

            if (MarketDepthEvent != null)
            {
                MarketDepthEvent(depth);
            }
        }

        private void UpdateTrades(JObject root)
        {
            string channel = root["channel"].ToString();
            int marketId = int.Parse(channel.Substring(channel.IndexOf(':') + 1), CultureInfo.InvariantCulture);

            string name;

            if (_marketNames.TryGetValue(marketId, out name) == false)
            {
                return;
            }

            SendTrades(name, root["trades"] as JArray);
            SendTrades(name, root["liquidation_trades"] as JArray);
        }

        private void SendTrades(string name, JArray trades)
        {
            if (trades == null)
            {
                return;
            }

            for (int i = 0; i < trades.Count; i++)
            {
                Trade trade = new Trade();
                trade.SecurityNameCode = name;
                trade.Price = D(trades[i]["price"].ToString());
                trade.Volume = D(trades[i]["size"].ToString());
                // is_maker_ask: покупатель забрал заявку из продаж, то есть агрессор покупает
                trade.Side = trades[i]["is_maker_ask"].Value<bool>() ? Side.Buy : Side.Sell;
                trade.Time = FromMs(trades[i]["timestamp"].Value<long>());
                trade.Id = trades[i]["trade_id_str"] != null ? trades[i]["trade_id_str"].ToString() : trades[i]["trade_id"].ToString();

                if (NewTradesEvent != null)
                {
                    NewTradesEvent(trade);
                }
            }
        }

        public event Action<MarketDepth> MarketDepthEvent;

        public event Action<Trade> NewTradesEvent;

        public event Action<Funding> FundingUpdateEvent { add { } remove { } }

        public event Action<SecurityVolumes> Volume24hUpdateEvent { add { } remove { } }

        #endregion

        #region 9 Trade (этап 2, пока не реализовано)

        public void SendOrder(Order order)
        {
            order.State = OrderStateType.Fail;

            SendLogMessage("Lighter: trading is not implemented yet (data-only version). Order " + order.NumberUser + " rejected", LogMessageType.Error);

            if (MyOrderEvent != null)
            {
                MyOrderEvent(order);
            }
        }

        public void ChangeOrderPrice(Order order, decimal newPrice)
        {
        }

        public bool CancelOrder(Order order)
        {
            return false;
        }

        public void CancelAllOrders()
        {
        }

        public void CancelAllOrdersToSecurity(Security security)
        {
        }

        public void GetAllActivOrders()
        {
        }

        public List<Order> GetActiveOrders(int startIndex, int count)
        {
            return new List<Order>();
        }

        public List<Order> GetHistoricalOrders(int startIndex, int count)
        {
            return new List<Order>();
        }

        public OrderStateType GetOrderStatus(Order order)
        {
            return OrderStateType.None;
        }

        public event Action<Order> MyOrderEvent;

        public event Action<MyTrade> MyTradeEvent;

        public event Action<OptionMarketDataForConnector> AdditionalMarketDataEvent { add { } remove { } }

        #endregion

        #region 10 Queries

        private RestClient _restClient;

        private string _restClientBaseUrl;

        private object _queryLocker = new object();

        // лимит REST стандартного аккаунта: 60 запросов в минуту; тормозим от 50, остальное оставляем на ордера
        private const int RequestsPerMinute = 50;

        private List<DateTime> _requestTimes = new List<DateTime>();

        private object _requestsLocker = new object();

        private void WaitRequestSlot()
        {
            while (true)
            {
                lock (_requestsLocker)
                {
                    DateTime now = DateTime.UtcNow;
                    _requestTimes.RemoveAll(t => (now - t).TotalSeconds >= 60);

                    if (_requestTimes.Count < RequestsPerMinute)
                    {
                        _requestTimes.Add(now);
                        return;
                    }
                }

                Thread.Sleep(500);
            }
        }

        private string Get(string path)
        {
            try
            {
                WaitRequestSlot();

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

                RestRequest request = new RestRequest(path, Method.GET);

                IRestResponse response = _restClient.Execute(request);

                if (response.StatusCode == (HttpStatusCode)429)
                {
                    SendLogMessage("Lighter: 429 Too Many Requests. Waiting 60 seconds", LogMessageType.System);
                    Thread.Sleep(60000);
                    return null;
                }

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    SendLogMessage("Lighter: " + path.Split('?')[0] + " HTTP " + (int)response.StatusCode + " " + response.Content, LogMessageType.Error);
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
