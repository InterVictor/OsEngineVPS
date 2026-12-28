/*
 *Your rights to use the code are governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 *Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using OsEngine.Entity;
using OsEngine.Language;
using OsEngine.Logging;
using OsEngine.Market.Servers.Binance.Futures.Entity;
using OsEngine.Market.Servers.Entity;
using RestSharp;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Nethereum.Util;
using OsEngine.Entity.WebSocketOsEngine;
using TradeResponse = OsEngine.Market.Servers.Binance.Spot.BinanceSpotEntity.TradeResponse;
using System.Net;
using System.Linq;


namespace OsEngine.Market.Servers.Aster.Futures
{
    public class AsterServerFutures : AServer
    {
        public AsterServerFutures(int uniqueNumber)
        {
            ServerNum = uniqueNumber;

            AsterServerFuturesRealization realization = new AsterServerFuturesRealization();
            ServerRealization = realization;

            // порядок параметров важен: realization читает их по индексам AsterServerFuturesRealization.Param*
            CreateParameterString("User wallet address", "");
            CreateParameterString("API wallet address (signer)", "");
            CreateParameterPassword("API wallet private key", "");
            CreateParameterBoolean("HedgeMode", false);
            ServerParameters[3].ValueChange += AsterServerFutures_ValueChange;
            CreateParameterBoolean("Testnet", false);
            CreateParameterBoolean("Block margin and leverage changes", true);

            ServerParameters[0].Comment = "Main wallet address (the account that owns the funds), 0x...";
            ServerParameters[1].Comment = "API wallet address created on asterdex.com/en/api-wallet (Pro API), 0x...";
            ServerParameters[2].Comment = "Private key of the API wallet. It signs requests only and cannot withdraw funds";
            ServerParameters[3].Comment = OsLocalization.Market.Label250;
            ServerParameters[4].Comment = "On: www.asterdex-testnet.com (signature chainId 714), off: asterdex.com (chainId 1666)";
            ServerParameters[5].Comment = "On: the terminal never changes margin mode and leverage on the exchange (use it for accounts managed elsewhere). Off: allowed";
        }

        private void AsterServerFutures_ValueChange()
        {
            ((AsterServerFuturesRealization)ServerRealization).HedgeMode = ((ServerParameterBool)ServerParameters[3]).Value;
        }
    }

    public class AsterServerFuturesRealization : IServerRealization, IServerMarginInfo, IServerMarginControl, IServerExchangeStop
    {
        #region 1 Constructor, Status, Connection

        public AsterServerFuturesRealization()
        {
            ServerStatus = ServerConnectStatus.Disconnect;

            Thread worker1 = new Thread(PortfolioUpdater);
            worker1.Name = "AsterFutThread_PortfolioUpdater";
            worker1.IsBackground = true;
            worker1.Start();

            Thread worker2 = new Thread(KeepaliveUserDataStream);
            worker2.Name = "AsterFutThread_KeepaliveUserDataStream";
            worker2.IsBackground = true;
            worker2.Start();

            Thread worker3 = new Thread(ConverterPublicMessagesAll);
            worker3.Name = "AsterFutThread_ConverterPublicMessages";
            worker3.IsBackground = true;
            worker3.Start();

            Thread worker4 = new Thread(ConverterUserData);
            worker4.Name = "AsterFutThread_ConverterUserData";
            worker4.IsBackground = true;
            worker4.Start();

            Thread worker6 = new Thread(ConverterPublicMessagesMarketDepths);
            worker6.Name = "AsterFutThread_MarketDepthParse";
            worker6.IsBackground = true;
            worker6.Start();
        }

        private WebProxy _myProxy;

        public void Connect(WebProxy proxy = null)
        {
            _myProxy = proxy;
            UserAddress = ((ServerParameterString)ServerParameters[ParamUser]).Value.Trim();
            SignerAddress = ((ServerParameterString)ServerParameters[ParamSigner]).Value.Trim();

            try
            {
                // адреса уходят в запрос и в подпись в формате EIP-55 (с контрольным регистром), как в документации Aster
                AddressUtil addressUtil = new AddressUtil();
                UserAddress = addressUtil.ConvertToChecksumAddress(UserAddress);
                SignerAddress = addressUtil.ConvertToChecksumAddress(SignerAddress);
            }
            catch (Exception ex)
            {
                SendLogMessage("Can`t run Aster Futures connector. Wrong wallet address format: " + ex.Message, LogMessageType.Error);
                return;
            }
            string privateKey = ((ServerParameterPassword)ServerParameters[ParamPrivateKey]).Value.Trim();
            HedgeMode = ((ServerParameterBool)ServerParameters[ParamHedgeMode]).Value;

            if (string.IsNullOrEmpty(UserAddress) ||
                string.IsNullOrEmpty(SignerAddress) ||
                string.IsNullOrEmpty(privateKey))
            {
                SendLogMessage("Can`t run Aster Futures connector. Fill user wallet, API wallet and its private key", LogMessageType.Error);
                return;
            }

            try
            {
                _signer = new AsterSigner(privateKey,
                    ((ServerParameterBool)ServerParameters[ParamTestnet]).Value ? AsterSigner.ChainIdTestnet : AsterSigner.ChainIdMainnet);
            }
            catch (Exception ex)
            {
                SendLogMessage("Can`t run Aster Futures connector. Wrong API wallet private key: " + ex.Message, LogMessageType.Error);
                return;
            }

            if (string.Equals(_signer.SignerAddress, SignerAddress, StringComparison.OrdinalIgnoreCase) == false)
            {
                SendLogMessage("Can`t run Aster Futures connector. The private key belongs to " + _signer.SignerAddress
                    + ", but API wallet address is " + SignerAddress, LogMessageType.Error);
                return;
            }

            if (((ServerParameterBool)ServerParameters[ParamTestnet]).Value == true)
            {
                _baseUrl = "https://fapi.asterdex-testnet.com";
                wss_point = "wss://fstream.asterdex-testnet.com";
            }
            else
            {
                _baseUrl = "https://fapi.asterdex.com";
                wss_point = "wss://fstream.asterdex.com";
            }

            try
            {
                RestRequest requestRest = new RestRequest("/fapi/v3/time", Method.GET);
                RestClient client = new RestClient(_baseUrl);

                if (_myProxy != null)
                {
                    client.Proxy = _myProxy;
                }

                IRestResponse response = client.Execute(requestRest);

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    SendLogMessage("Can`t run Aster Futures connector. No internet connection", LogMessageType.Error);

                    if (ServerStatus != ServerConnectStatus.Disconnect)
                    {
                        ServerStatus = ServerConnectStatus.Disconnect;
                        DisconnectEvent();
                    }

                    return;
                }
            }
            catch
            {
                SendLogMessage("Can`t run Aster Futures connector. No internet connection", LogMessageType.Error);
                return;
            }

            ActivateSockets();
            SetPositionMode();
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

            DisposeSockets();

            _subscribedSecurities.Clear();
            _securities = new List<Security>();
            _queuePrivateMessages = new ConcurrentQueue<BinanceUserMessage>();
            _queuePublicMessagesAll = new ConcurrentQueue<string>();
            _queuePublicMessagesMarketDepths = new ConcurrentQueue<string>();
        }

        public ServerType ServerType
        {
            get { return ServerType.AsterFutures; }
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

        // индексы собственных параметров, см. конструктор AsterServerFutures
        private const int ParamUser = 0;
        private const int ParamSigner = 1;
        private const int ParamPrivateKey = 2;
        private const int ParamHedgeMode = 3;
        private const int ParamTestnet = 4;
        private const int ParamBlockMargin = 5;

        // префикс клиентского id ордера (допустимы A-Za-z0-9 . : / _ -, до 36 символов)
        private const string ClientOrderIdPrefix = "osa";

        public string _baseUrl = "https://fapi.asterdex.com";

        public string wss_point = "wss://fstream.asterdex.com";

        public string UserAddress;

        public string SignerAddress;

        private AsterSigner _signer;


        private bool IsFullMarketDepth()
        {
            if (ServerParameters == null)
            {
                return false;
            }

            for (int i = 0; i < ServerParameters.Count; i++)
            {
                if (ServerParameters[i].Name == OsLocalization.Market.ServerParam10)
                {
                    ServerParameterBool full = ServerParameters[i] as ServerParameterBool;
                    return full != null && full.Value;
                }
            }

            return false;
        }

        public bool HedgeMode
        {
            get { return _hedgeMode; }
            set
            {
                if (value == _hedgeMode)
                {
                    return;
                }
                _hedgeMode = value;

                SetPositionMode();
            }
        }

        private bool _hedgeMode;

        public void SetPositionMode()
        {
            try
            {
                if (ServerStatus == ServerConnectStatus.Disconnect)
                {
                    return;
                }

                var rs = CreateQuery(Method.GET, "/fapi/v3/positionSide/dual", new Dictionary<string, string>(), true);

                if (rs != null)
                {
                    var modeNow = JsonConvert.DeserializeAnonymousType(rs, new HedgeModeResponse());
                    if (modeNow.dualSidePosition != HedgeMode)
                    {
                        var param = new Dictionary<string, string>();
                        param.Add("dualSidePosition=", HedgeMode.ToString().ToLower());
                        CreateQuery(Method.POST, "/fapi/v3/positionSide/dual", param, true);
                    }
                }
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);

            }
        }

        #endregion

        #region 3 Securities

        public void GetSecurities()
        {

            try
            {
                //Get All Margin Pairs (MARKET_DATA)
                //GET /sapi/v1/margin/allPairs

                string res = CreateQuery(Method.GET, "/fapi/v3/exchangeInfo", null, false);
                SecurityResponse secResp = JsonConvert.DeserializeAnonymousType(res, new SecurityResponse());
                UpdateRateLimits(secResp);
                UpdatePairs(secResp);
            }
            catch (Exception ex)
            {
                if (LogMessageEvent != null)
                {
                    LogMessageEvent(ex.ToString(), LogMessageType.Error);
                }
            }
        }

        private List<Security> _securities = new List<Security>();

        private int _requestWeightLimitPerMinute = 2400;

        private void UpdateRateLimits(SecurityResponse response)
        {
            // реальный лимит REQUEST_WEIGHT приходит в exchangeInfo, не зашиваем его константой

            if (response == null
                || response.rateLimits == null)
            {
                return;
            }

            for (int i = 0; i < response.rateLimits.Count; i++)
            {
                OsEngine.Market.Servers.Binance.Spot.BinanceSpotEntity.RateLimit limit = response.rateLimits[i];

                if (limit.rateLimitType == "REQUEST_WEIGHT"
                    && limit.interval == "MINUTE"
                    && limit.intervalNum == "1")
                {
                    int parsedLimit;

                    if (int.TryParse(limit.limit, out parsedLimit)
                        && parsedLimit > 0)
                    {
                        _requestWeightLimitPerMinute = parsedLimit;

                        SendLogMessage("Aster Futures: REQUEST_WEIGHT limit is " + parsedLimit + " per minute", LogMessageType.System);
                    }
                }
            }
        }

        private void UpdatePairs(SecurityResponse pairs)
        {
            foreach (var sec in pairs.symbols)
            {
                string status = sec.status == null ? sec.contractStatus : sec.status.ToString();

                if (status != "TRADING"
                && status != "HALT"
                && status != "BREAK")
                {
                    continue;
                }

                Security security = new Security();
                security.Name = sec.symbol;
                security.NameFull = sec.symbol;
                security.NameClass = sec.quoteAsset;

                if (sec.contractType == "CURRENT_QUARTER"
                    || sec.contractType == "NEXT_QUARTER")
                {
                    security.NameFull = sec.symbol + "_" + sec.contractType;
                    security.NameClass = "DeliverableFutures";
                }

                security.NameId = sec.symbol + sec.quoteAsset;
                security.SecurityType = SecurityType.Futures;
                security.Exchange = ServerType.AsterFutures.ToString();
                security.Lot = 1;
                security.PriceStep = sec.filters[0].tickSize.ToDecimal();
                security.PriceStepCost = security.PriceStep;

                security.PriceLimitLow = sec.filters[0].minPrice.ToDecimal();
                security.PriceLimitHigh = sec.filters[0].maxPrice.ToDecimal();

                if (security.PriceStep < 1)
                {
                    string prStep = security.PriceStep.ToString(CultureInfo.InvariantCulture);
                    security.Decimals = Convert.ToString(prStep).Split('.')[1].Split('1')[0].Length + 1;
                }
                else
                {
                    security.Decimals = 0;
                }

                if (sec.filters.Count > 1 &&
                    sec.filters[1] != null)
                {
                    if (sec.filters[1].minQty != null)
                    {
                        decimal minQty = sec.filters[1].minQty.ToDecimal();
                        string qtyInStr = minQty.ToStringWithNoEndZero().Replace(",", ".");
                        if (qtyInStr.Replace(",", ".").Split('.').Length > 1)
                        {
                            security.DecimalsVolume = qtyInStr.Replace(",", ".").Split('.')[1].Length;
                        }
                    }

                    if (sec.filters[1].stepSize != null)
                    {
                        security.VolumeStep = sec.filters[1].stepSize.ToDecimal();
                    }
                }

                if (sec.filters.Count > 1 &&
                    sec.filters[5] != null &&
                    sec.filters[5].notional != null)
                {
                    security.MinTradeAmount = sec.filters[5].notional.ToDecimal();
                }

                security.MinTradeAmountType = MinTradeAmountType.C_Currency;

                security.State = SecurityStateType.Activ;
                _securities.Add(security);
            }

            List<Security> secNonPerp = new List<Security>();

            for (int i = 0; i < _securities.Count; i++)
            {
                string[] str = _securities[i].Name.Split('_');

                if (str.Length > 1 &&
                    str[1] != "PERP")
                {
                    secNonPerp.Add(_securities[i]);
                }
            }

            //List<Security> securitiesHistorical = CreateHistoricalSecurities(secNonPerp);

            //_securities.AddRange(securitiesHistorical);

            if (_securities.Count > 0)
            {
                _securities = _securities.OrderBy(s => s.Name).ToList();
            }

            if (SecurityEvent != null)
            {
                SecurityEvent(_securities);
            }
        }

        private List<Security> CreateHistoricalSecurities(List<Security> securities)
        {
            List<Security> secHistorical = new List<Security>();

            for (int i = 0; i < securities.Count; i++)
            {
                if (secHistorical.Find(s => s.Name.Split('_')[0] == securities[i].Name.Split('_')[0]) != null)
                {
                    continue;
                }

                secHistorical.AddRange(GetHistoricalSecBySec(securities[i]));
            }

            return secHistorical;
        }

        private List<Security> GetHistoricalSecBySec(Security sec)
        {
            List<Security> secHistorical = new List<Security>();

            string name = sec.Name.Split('_')[0];

            secHistorical.Add(GetHistoryOneSecurity(name + "_201225", sec));
            secHistorical.Add(GetHistoryOneSecurity(name + "_210326", sec));
            secHistorical.Add(GetHistoryOneSecurity(name + "_210625", sec));
            secHistorical.Add(GetHistoryOneSecurity(name + "_210924", sec));
            secHistorical.Add(GetHistoryOneSecurity(name + "_211231", sec));
            secHistorical.Add(GetHistoryOneSecurity(name + "_220325", sec));
            secHistorical.Add(GetHistoryOneSecurity(name + "_220624", sec));

            return secHistorical;
        }

        private Security GetHistoryOneSecurity(string secName, Security sec)
        {
            Security security = new Security();
            security.Name = secName;
            security.NameFull = secName;
            security.NameClass = "FutHistory";
            security.Exchange = ServerType.AsterFutures.ToString();
            security.NameId = secName;
            security.SecurityType = SecurityType.Futures;
            security.Lot = sec.Lot;
            security.PriceStep = sec.PriceStep;
            security.PriceStepCost = sec.PriceStepCost;

            security.PriceLimitLow = sec.PriceLimitLow;
            security.PriceLimitHigh = sec.PriceLimitHigh;

            security.Decimals = sec.Decimals;
            security.DecimalsVolume = sec.DecimalsVolume;

            security.State = SecurityStateType.Activ;

            return security;
        }

        public event Action<List<Security>> SecurityEvent;

        #endregion

        #region 4 Portfolios

        public void GetPortfolios()
        {
            AccountResponseFutures response = GetAccountInfo();

            if (response != null)
            {
                UpdatePortfolio(response, true);
            }
        }

        private void PortfolioUpdater()
        {
            while (true)
            {
                try
                {
                    Thread.Sleep(30000);

                    if (IsCompletelyDeleted == true)
                    {
                        return;
                    }

                    if (this.ServerStatus == ServerConnectStatus.Disconnect)
                    {
                        continue;
                    }

                    AccountResponseFutures resp = GetAccountInfo();

                    if (resp != null)
                    {
                        UpdatePortfolio(resp, false);
                    }
                }
                catch (Exception ex)
                {
                    SendLogMessage(ex.ToString(), LogMessageType.Error);
                }
            }
        }

        private object _getAccountLocker = "getAccountLocker";

        public AccountResponseFutures GetAccountInfo()
        {
            lock (_getAccountLocker)
            {
                try
                {
                    string res = null;

                    res = CreateQuery(Method.GET, "/fapi/v3/account", null, true);

                    if (res == null)
                    {
                        return null;
                    }

                    AccountResponseFutures resp = JsonConvert.DeserializeAnonymousType(res, new AccountResponseFutures());
                    return resp;
                }
                catch (Exception ex)
                {
                    SendLogMessage(ex.ToString(), LogMessageType.Error);
                    return null;
                }
            }
        }

        #region Exchange emergency stop (IServerExchangeStop)

        // Aster v3 keeps STOP_MARKET on the ordinary /fapi/v3/order (no algo service): stopPrice + closePosition=true
        // closes the whole position; quantity and reduceOnly cannot be sent with closePosition.

        private string ExchangeStopQuery(Method method, string endpoint, Dictionary<string, string> param, out string error)
        {
            error = null;

            if (IsIpBanned())
            {
                error = "REST requests are paused (IP ban / 429)";
                return null;
            }

            try
            {
                lock (_queryHttpLocker)
                {
                    GetRateGate().WaitToProceed();
                    WaitIfWeightNearLimit();
                    return PerformHttpRequest(method, endpoint, param, true);
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        public bool PlaceExchangeStop(string securityNameCode, Side positionDirection, decimal triggerPrice, decimal volume,
            string clientId, out string exchangeId, out string message)
        {
            exchangeId = null;
            message = null;

            if (triggerPrice <= 0)
            {
                message = "Trigger price is zero";
                return false;
            }

            Dictionary<string, string> param = new Dictionary<string, string>();
            param.Add("symbol=", securityNameCode.ToUpper());
            param.Add("&side=", positionDirection == Side.Buy ? "SELL" : "BUY");

            if (HedgeMode)
            {
                param.Add("&positionSide=", positionDirection == Side.Buy ? "LONG" : "SHORT");
            }

            param.Add("&type=", "STOP_MARKET");
            param.Add("&stopPrice=", triggerPrice.ToString(CultureInfo.InvariantCulture));
            param.Add("&closePosition=", "true");
            param.Add("&workingType=", "CONTRACT_PRICE");

            if (string.IsNullOrEmpty(clientId) == false)
            {
                param.Add("&newClientOrderId=", clientId);
            }

            string error;
            string res = ExchangeStopQuery(Method.POST, "/fapi/v3/order", param, out error);

            if (res == null)
            {
                message = error ?? "no response";
                return false;
            }

            try
            {
                JObject obj = JObject.Parse(res);
                exchangeId = obj["orderId"]?.ToString();
            }
            catch (Exception ex)
            {
                message = "Bad answer: " + res + " " + ex.Message;
                return false;
            }

            if (string.IsNullOrEmpty(exchangeId))
            {
                message = "No orderId in answer: " + res;
                return false;
            }

            return true;
        }

        public bool CancelExchangeStop(string securityNameCode, string exchangeId, out string message)
        {
            message = null;

            Dictionary<string, string> param = new Dictionary<string, string>();
            param.Add("symbol=", securityNameCode.ToUpper());
            param.Add("&orderId=", exchangeId);

            string error;
            string res = ExchangeStopQuery(Method.DELETE, "/fapi/v3/order", param, out error);

            if (res != null)
            {
                return true;
            }

            if (error != null && (error.Contains("Unknown order") || error.Contains("-2011") || error.Contains("not exist")))
            {
                message = error;
                return true;
            }

            message = error ?? "no response";
            return false;
        }

        public List<ExchangeStopOrder> GetExchangeStops(string securityNameCode, out string message)
        {
            message = null;

            Dictionary<string, string> param = null;

            if (string.IsNullOrEmpty(securityNameCode) == false)
            {
                param = new Dictionary<string, string>();
                param.Add("symbol=", securityNameCode.ToUpper());
            }

            string error;
            string res = ExchangeStopQuery(Method.GET, "/fapi/v3/openOrders", param, out error);

            if (res == null)
            {
                message = error ?? "no response";
                return null;
            }

            List<ExchangeStopOrder> result = new List<ExchangeStopOrder>();

            try
            {
                JArray arr = JArray.Parse(res);

                foreach (JToken o in arr)
                {
                    string type = o["origType"]?.ToString() ?? o["type"]?.ToString();

                    if (type != "STOP_MARKET")
                    {
                        continue;
                    }

                    ExchangeStopOrder stop = new ExchangeStopOrder();
                    stop.ExchangeId = o["orderId"]?.ToString();
                    stop.ClientId = o["clientOrderId"]?.ToString();
                    stop.SecurityNameCode = o["symbol"]?.ToString();
                    stop.PositionDirection = o["side"]?.ToString() == "SELL" ? Side.Buy : Side.Sell;
                    stop.TriggerPrice = ExchangeStopOrder.ParseDecimal(o["stopPrice"]?.ToString());
                    stop.Volume = ExchangeStopOrder.ParseDecimal(o["origQty"]?.ToString());
                    result.Add(stop);
                }
            }
            catch (Exception ex)
            {
                message = "Bad answer: " + res + " " + ex.Message;
                return null;
            }

            return result;
        }

        #endregion

        private List<Portfolio> _portfolios = new List<Portfolio>();

        private Dictionary<string, SecurityMarginInfo> _marginInfo = new Dictionary<string, SecurityMarginInfo>();

        public SecurityMarginInfo GetMarginInfo(string securityNameCode)
        {
            // the dictionary is replaced as a whole on every update, so readers need no lock
            Dictionary<string, SecurityMarginInfo> info = _marginInfo;

            if (securityNameCode != null
                && info.TryGetValue(securityNameCode, out SecurityMarginInfo result))
            {
                return result;
            }

            return null;
        }

        // the switch is a server parameter (index 7); a server without it is treated as blocked
        private bool MarginChangesBlocked
        {
            get
            {
                if (ServerParameters == null || ServerParameters.Count <= ParamBlockMargin)
                {
                    return true;
                }

                ServerParameterBool parameter = ServerParameters[ParamBlockMargin] as ServerParameterBool;

                return parameter == null || parameter.Value;
            }
        }

        public bool SetMarginInfo(string securityNameCode, bool isolated, decimal leverage, out string message)
        {
            message = null;

            if (MarginChangesBlocked)
            {
                message = "Changes are blocked for this server: server parameter \"Block margin and leverage changes\" is on";
                return false;
            }

            if (string.IsNullOrEmpty(securityNameCode))
            {
                message = "Security name is empty";
                return false;
            }

            if (leverage < 1 || leverage != decimal.Truncate(leverage))
            {
                message = "Leverage must be a whole number, 1 or more";
                return false;
            }

            if (ServerStatus != ServerConnectStatus.Connect)
            {
                message = "Server is not connected";
                return false;
            }

            string done = "";

            SecurityMarginInfo current = GetMarginInfo(securityNameCode);

            if (current == null || current.IsIsolated != isolated)
            {
                Dictionary<string, string> modeParam = new Dictionary<string, string>();
                modeParam.Add("symbol=", securityNameCode);
                modeParam.Add("&marginType=", isolated ? "ISOLATED" : "CROSSED");
                // the connection from a VPS to the exchange sometimes takes ~5 s to open; the timestamp is already set by then
                modeParam.Add("&recvWindow=", "60000");

                string answer = PostSettingQuery("/fapi/v3/marginType", modeParam, out string error);

                // "No need to change margin type" - the exchange already has this mode, that is what we want
                if (answer == null && (error == null || !error.Contains("No need to change margin type")))
                {
                    message = "Margin mode was not changed: " + error;
                    return false;
                }

                done = isolated ? "Isolated" : "Cross";
            }

            Dictionary<string, string> levParam = new Dictionary<string, string>();
            levParam.Add("symbol=", securityNameCode);
            levParam.Add("&leverage=", decimal.Truncate(leverage).ToString(CultureInfo.InvariantCulture));
            levParam.Add("&recvWindow=", "60000");

            string levAnswer = PostSettingQuery("/fapi/v3/leverage", levParam, out string levError);

            if (levAnswer == null)
            {
                message = (done != "" ? "Margin mode is now " + done + ", but " : "") + "leverage was not changed: " + levError;
                return false;
            }

            decimal actual = leverage;

            try
            {
                JToken token = JToken.Parse(levAnswer)["leverage"];

                if (token != null)
                {
                    actual = token.Value<decimal>();
                }
            }
            catch
            {
                // the answer is not needed for anything but the message
            }

            // show the new values at once, the next account update (every 30 seconds) brings the same
            Dictionary<string, SecurityMarginInfo> copy = new Dictionary<string, SecurityMarginInfo>(_marginInfo);
            SecurityMarginInfo item = new SecurityMarginInfo();
            item.SecurityNameCode = securityNameCode;
            item.Leverage = actual;
            item.IsIsolated = isolated;
            item.TimeUpdate = DateTime.UtcNow;
            copy[securityNameCode] = item;
            _marginInfo = copy;

            message = securityNameCode + ": " + (isolated ? "Isolated" : "Cross") + ", leverage " + actual.ToString(CultureInfo.InvariantCulture) + "x";

            if (actual != leverage)
            {
                message += " (the maximum for this symbol, requested " + leverage.ToString(CultureInfo.InvariantCulture) + "x)";
            }

            SendLogMessage("Margin settings changed from the terminal: " + message, LogMessageType.System);
            return true;
        }

        // like CreateQuery, but gives the error text of the exchange back instead of only logging it
        private string PostSettingQuery(string endpoint, Dictionary<string, string> param, out string error)
        {
            error = null;

            if (IsIpBanned())
            {
                error = "REST requests are paused because of the exchange limit, try later";
                return null;
            }

            // the settings are idempotent, so a request that the exchange refused only because of its timestamp
            // ("outside of the recvWindow") is repeated after the clock offset to the exchange is measured again
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    lock (_queryHttpLocker)
                    {
                        GetRateGate().WaitToProceed();
                        WaitIfWeightNearLimit();
                        error = null;
                        return PerformHttpRequest(Method.POST, endpoint, param, true);
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message;

                    if (attempt < 3 && error.Contains("recvWindow"))
                    {
                        SendLogMessage("Margin settings request: timestamp refused (attempt " + attempt + ", offset to the exchange "
                            + (int)_serverTimeOffset.TotalMilliseconds + " ms), time is synchronized again", LogMessageType.System);

                        try
                        {
                            SyncServerTime();
                        }
                        catch
                        {
                            // the next attempt shows the real reason
                        }

                        Thread.Sleep(300);
                        continue;
                    }

                    return null;
                }
            }

            return null;
        }

        private void UpdateMarginInfo(List<PositionFutures> positions)
        {
            // leverage and isolated flag come with every account response, there is no need for an additional request
            if (positions == null)
            {
                return;
            }

            Dictionary<string, SecurityMarginInfo> info = new Dictionary<string, SecurityMarginInfo>();
            DateTime now = DateTime.UtcNow;

            for (int i = 0; i < positions.Count; i++)
            {
                PositionFutures position = positions[i];

                if (string.IsNullOrEmpty(position.symbol)
                    || string.IsNullOrEmpty(position.leverage)
                    || info.ContainsKey(position.symbol))
                {
                    continue;
                }

                // in Hedge mode a symbol has several entries (BOTH, LONG, SHORT) with the same settings
                SecurityMarginInfo item = new SecurityMarginInfo();
                item.SecurityNameCode = position.symbol;
                item.Leverage = position.leverage.ToDecimal();
                item.IsIsolated = string.Equals(position.isolated, "true", StringComparison.OrdinalIgnoreCase);
                item.TimeUpdate = now;
                info[position.symbol] = item;
            }

            if (info.Count > 0)
            {
                _marginInfo = info;
            }
        }

        private void UpdatePortfolio(AccountResponseFutures portfs, bool IsUpdateValueBegin)
        {
            try
            {
                UpdateMarginInfo(portfs.positions);

                Portfolio myPortfolio = _portfolios.Find(p => p.Number == "AsterFutures");

                if (myPortfolio == null)
                {
                    Portfolio newPortf = new Portfolio();
                    newPortf.Number = "AsterFutures";
                    newPortf.ValueBegin = 1;
                    newPortf.ValueCurrent = 1;
                    _portfolios.Add(newPortf);
                    myPortfolio = newPortf;
                }

                if (portfs.assets == null)
                {
                    return;
                }

                decimal positionInUSDT = 0;
                decimal sizeUSDT = 0;
                decimal resultPnL = 0;

                foreach (var onePortf in portfs.assets)
                {
                    PositionOnBoard newPortf = new PositionOnBoard();
                    newPortf.SecurityNameCode = onePortf.asset;
                    newPortf.ValueBegin =
                        onePortf.marginBalance.ToDecimal();
                    newPortf.ValueCurrent =
                        onePortf.marginBalance.ToDecimal();
                    newPortf.PortfolioName = "AsterFutures";
                    newPortf.UnrealizedPnl =
                        onePortf.unrealizedProfit.ToDecimal();

                    newPortf.ValueBlocked = onePortf.initialMargin.ToDecimal() + onePortf.maintMargin.ToDecimal();

                    myPortfolio.SetNewPosition(newPortf);

                    if (true)
                    {
                        if (onePortf.asset.Equals("USDT"))
                        {
                            sizeUSDT = onePortf.marginBalance.ToDecimal();
                        }
                        else if ((onePortf.asset.Equals("USDC")
                            || onePortf.asset.Equals("BTC")
                            || onePortf.asset.Equals("BNB")
                            || onePortf.asset.Equals("ETH"))
                            && onePortf.marginBalance.ToDecimal() != 0)
                        {
                            positionInUSDT += GetPriceSecurity(onePortf.asset + "USDT") * onePortf.marginBalance.ToDecimal();
                        }

                        resultPnL += onePortf.unrealizedProfit.ToDecimal();
                    }
                }

                foreach (var onePortf in portfs.positions)
                {
                    if (string.IsNullOrEmpty(onePortf.positionAmt))
                    {
                        continue;
                    }

                    PositionOnBoard newPortf = new PositionOnBoard();

                    string name = onePortf.symbol + "_" + onePortf.positionSide;

                    newPortf.SecurityNameCode = name;
                    newPortf.ValueBegin =
                        onePortf.positionAmt.ToDecimal();

                    newPortf.ValueCurrent =
                        onePortf.positionAmt.ToDecimal();

                    newPortf.PortfolioName = "AsterFutures";

                    newPortf.UnrealizedPnl =
                        onePortf.unrealizedProfit.ToDecimal();

                    myPortfolio.SetNewPosition(newPortf);
                }

                if (true)
                {
                    if (IsUpdateValueBegin)
                    {
                        myPortfolio.ValueBegin = Math.Round(sizeUSDT + positionInUSDT, 4);
                    }

                    myPortfolio.ValueCurrent = Math.Round(sizeUSDT + positionInUSDT, 4);
                    myPortfolio.UnrealizedPnl = resultPnL;

                    if (myPortfolio.ValueCurrent == 0)
                    {
                        myPortfolio.ValueCurrent = 1;
                        myPortfolio.ValueBegin = 1;
                    }
                }

                if (PortfolioEvent != null)
                {
                    PortfolioEvent(_portfolios);
                }
            }
            catch (Exception error)
            {
                SendLogMessage(error.ToString(), LogMessageType.Error);
            }
        }

        private decimal GetPriceSecurity(string security)
        {
            try
            {
                string res = null;
                decimal price = 0;

                Dictionary<string, string> param = new Dictionary<string, string>();
                param.Add("symbol=", security);

                res = CreateQuery(Method.GET, "/fapi/v3/ticker/price", param, true);

                if (res == null
                    || res == "")
                {
                    return 0;
                }

                PriceTicker resp = JsonConvert.DeserializeAnonymousType(res, new PriceTicker());

                if (resp.price == null
                    || resp.symbol == null)
                {
                    return 0;
                }

                price = resp.price.ToDecimal();

                return price;
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
            }

            return 0;
        }

        public event Action<List<Portfolio>> PortfolioEvent;

        #endregion

        #region 5 Data

        public PremiumIndex GetPremiumIndex(string symbol)
        {
            try
            {
                var res = CreateQuery(
                    Method.GET,
                    "/fapi/v3/premiumIndex",
                    new Dictionary<string, string>() { { "symbol=", symbol } },
                    true);

                PremiumIndex resp = JsonConvert.DeserializeAnonymousType(res, new PremiumIndex());
                return resp;
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
                return null;
            }
        }

        public List<Candle> GetLastCandleHistory(Security security, TimeFrameBuilder timeFrameBuilder, int candleCount)
        {
            int tfTotalMinutes = (int)timeFrameBuilder.TimeFrameTimeSpan.TotalMinutes;
            DateTime endTime = DateTime.UtcNow;
            DateTime startTime = endTime.AddMinutes(-tfTotalMinutes * candleCount);

            return GetCandleDataToSecurityWithCount(security, timeFrameBuilder, startTime, endTime, startTime, candleCount);
        }

        public List<Candle> GetCandleDataToSecurity(Security security, TimeFrameBuilder timeFrameBuilder,
            DateTime startTime, DateTime endTime, DateTime actualTime)
        {
            return GetCandleDataToSecurityWithCount(security, timeFrameBuilder, startTime, endTime, actualTime, 0);
        }

        private List<Candle> GetCandleDataToSecurityWithCount(Security security, TimeFrameBuilder timeFrameBuilder,
            DateTime startTime, DateTime endTime, DateTime actualTime, int candleCount)
        {
            if (actualTime > endTime)
            {
                return null;
            }

            if (endTime > DateTime.Now - new TimeSpan(0, 0, 1, 0))
                endTime = DateTime.Now - new TimeSpan(0, 0, 1, 0);

            int interval = 1000 * (int)timeFrameBuilder.TimeFrameTimeSpan.TotalMinutes;

            int tfMinutes = (int)timeFrameBuilder.TimeFrameTimeSpan.TotalMinutes;

            List<Candle> candles = new List<Candle>();

            var startTimeStep = startTime;
            var endTimeStep = startTime;

            while (endTime > endTimeStep)
            {
                endTimeStep = endTimeStep + new TimeSpan(0, 0, interval, 0);

                DateTime realEndTime = endTimeStep;

                if (realEndTime > DateTime.Now - new TimeSpan(0, 0, (int)timeFrameBuilder.TimeFrameTimeSpan.TotalMinutes, 0))
                    realEndTime = DateTime.Now - new TimeSpan(0, 0, (int)timeFrameBuilder.TimeFrameTimeSpan.TotalMinutes, 0);

                // считаем limit по реальной потребности: вес klines 1-2 при limit < 500, 5 при limit <= 1000 против 10 при limit > 1000

                int chunkLimit = (int)((realEndTime - startTimeStep).TotalMinutes / tfMinutes) + 2;

                if (candleCount > 0)
                {
                    int remaining = candleCount - candles.Count + 2;

                    if (remaining < chunkLimit)
                    {
                        chunkLimit = remaining;
                    }
                }

                if (chunkLimit < 1)
                {
                    chunkLimit = 1;
                }

                if (chunkLimit > 1000)
                {
                    chunkLimit = 1000;
                }

                List<Candle> stepCandles = GetCandlesForTimes(security.Name, timeFrameBuilder.TimeFrameTimeSpan, startTimeStep, realEndTime, chunkLimit);

                if (stepCandles != null)
                {
                    if (stepCandles.Count == 1 &&
                        candles.Count > 1 &&
                        stepCandles[0].TimeStart == candles[candles.Count - 1].TimeStart)
                    {
                        break;
                    }

                    candles.AddRange(stepCandles);
                    endTimeStep = stepCandles[stepCandles.Count - 1].TimeStart;
                }

                startTimeStep = endTimeStep;

                if (endTime < endTimeStep)
                {
                    break;
                }

                if (startTimeStep > endTime)
                {
                    break;
                }

                Thread.Sleep(30);
            }

            if (candles.Count == 0)
            {
                return null;
            }

            for (int i = 0; i < candles.Count; i++)
            {
                if (candles[i].TimeStart > endTime)
                {
                    candles.RemoveAt(i);
                    i--;
                }
            }

            for (int i = 1; i < candles.Count; i++)
            {
                if (candles[i - 1].TimeStart == candles[i].TimeStart)
                {
                    candles.RemoveAt(i);
                    i--;
                }
            }

            return candles;
        }

        private List<Candle> GetCandlesForTimes(string nameSec, TimeSpan tf, DateTime timeStart, DateTime timeEnd, int limit)
        {
            DateTime yearBegin = new DateTime(1970, 1, 1);

            var timeStampStart = timeStart - yearBegin;
            var r = timeStampStart.TotalMilliseconds;
            string startTime = Convert.ToInt64(r).ToString();

            var timeStampEnd = timeEnd - yearBegin;
            var rEnd = timeStampEnd.TotalMilliseconds;
            string endTime = Convert.ToInt64(rEnd).ToString();


            string needTf = "";

            switch ((int)tf.TotalMinutes)
            {
                case 1:
                    needTf = "1m";
                    break;
                case 2:
                    needTf = "2m";
                    break;
                case 3:
                    needTf = "3m";
                    break;
                case 5:
                    needTf = "5m";
                    break;
                case 10:
                    needTf = "10m";
                    break;
                case 15:
                    needTf = "15m";
                    break;
                case 20:
                    needTf = "20m";
                    break;
                case 30:
                    needTf = "30m";
                    break;
                case 45:
                    needTf = "45m";
                    break;
                case 60:
                    needTf = "1h";
                    break;
                case 120:
                    needTf = "2h";
                    break;
                case 240:
                    needTf = "4h";
                    break;
                case 1440:
                    needTf = "1d";
                    break;
            }

            string endPoint = "/fapi/v3/klines";

            if (needTf != "2m" && needTf != "10m" && needTf != "20m" && needTf != "45m")
            {
                var param = new Dictionary<string, string>();
                param.Add("symbol=" + nameSec.ToUpper(), "&interval=" + needTf + "&startTime=" + startTime + "&endTime=" + endTime + "&limit=" + limit);

                string res = CreateQuery(Method.GET, endPoint, param, false);

                if (string.IsNullOrEmpty(res))
                {
                    return null;
                }

                var candles = _deserializeCandles(res);
                return candles;

            }
            else
            {
                // для составных таймфреймов limit умножаем на коэффициент базового ТФ

                int baseLimit2 = Math.Min(limit * 2, 1000);
                int baseLimit4 = Math.Min(limit * 4, 1000);
                int baseLimit3 = Math.Min(limit * 3, 1000);

                if (needTf == "2m")
                {
                    var param = new Dictionary<string, string>();
                    param.Add("symbol=" + nameSec.ToUpper(), "&interval=1m" + "&startTime=" + startTime + "&endTime=" + endTime + "&limit=" + baseLimit2);
                    var res = CreateQuery(Method.GET, endPoint, param, false);

                    if (string.IsNullOrEmpty(res))
                    {
                        return null;
                    }

                    var candles = _deserializeCandles(res);

                    var newCandles = BuildCandles(candles, 2, 1);
                    return newCandles;
                }
                else if (needTf == "10m")
                {
                    var param = new Dictionary<string, string>();
                    param.Add("symbol=" + nameSec.ToUpper(), "&interval=5m" + "&startTime=" + startTime + "&endTime=" + endTime + "&limit=" + baseLimit2);
                    var res = CreateQuery(Method.GET, endPoint, param, false);

                    if (string.IsNullOrEmpty(res))
                    {
                        return null;
                    }

                    var candles = _deserializeCandles(res);
                    var newCandles = BuildCandles(candles, 10, 5);
                    return newCandles;
                }
                else if (needTf == "20m")
                {
                    var param = new Dictionary<string, string>();
                    param.Add("symbol=" + nameSec.ToUpper(), "&interval=5m" + "&startTime=" + startTime + "&endTime=" + endTime + "&limit=" + baseLimit4);
                    var res = CreateQuery(Method.GET, endPoint, param, false);

                    if (string.IsNullOrEmpty(res))
                    {
                        return null;
                    }

                    var candles = _deserializeCandles(res);
                    var newCandles = BuildCandles(candles, 20, 5);
                    return newCandles;
                }
                else if (needTf == "45m")
                {
                    var param = new Dictionary<string, string>();
                    param.Add("symbol=" + nameSec.ToUpper(), "&interval=15m" + "&startTime=" + startTime + "&endTime=" + endTime + "&limit=" + baseLimit3);
                    var res = CreateQuery(Method.GET, endPoint, param, false);

                    if (string.IsNullOrEmpty(res))
                    {
                        return null;
                    }

                    var candles = _deserializeCandles(res);
                    var newCandles = BuildCandles(candles, 45, 15);
                    return newCandles;
                }
            }

            return null;
        }

        private string _candleLocker = "candleLocker";

        private List<Candle> GetCandles(string nameSec, TimeSpan tf)
        {
            string needTf = "";

            switch ((int)tf.TotalMinutes)
            {
                case 1:
                    needTf = "1m";
                    break;
                case 2:
                    needTf = "2m";
                    break;
                case 3:
                    needTf = "3m";
                    break;
                case 5:
                    needTf = "5m";
                    break;
                case 10:
                    needTf = "10m";
                    break;
                case 15:
                    needTf = "15m";
                    break;
                case 20:
                    needTf = "20m";
                    break;
                case 30:
                    needTf = "30m";
                    break;
                case 45:
                    needTf = "45m";
                    break;
                case 60:
                    needTf = "1h";
                    break;
                case 120:
                    needTf = "2h";
                    break;
                case 240:
                    needTf = "4h";
                    break;
                case 1440:
                    needTf = "1d";
                    break;
            }

            string endPoint = "/fapi/v3/klines";

            if (needTf != "2m" && needTf != "10m" && needTf != "20m" && needTf != "45m")
            {
                var param = new Dictionary<string, string>();
                param.Add("symbol=" + nameSec.ToUpper(), "&interval=" + needTf);

                var res = CreateQuery(Method.GET, endPoint, param, false);

                var candles = _deserializeCandles(res);
                return candles;

            }
            else
            {
                if (needTf == "2m")
                {
                    var param = new Dictionary<string, string>();
                    param.Add("symbol=" + nameSec.ToUpper(), "&interval=1m");
                    var res = CreateQuery(Method.GET, endPoint, param, false);
                    var candles = _deserializeCandles(res);

                    var newCandles = BuildCandles(candles, 2, 1);
                    return newCandles;
                }
                else if (needTf == "10m")
                {
                    var param = new Dictionary<string, string>();
                    param.Add("symbol=" + nameSec.ToUpper(), "&interval=5m");
                    var res = CreateQuery(Method.GET, endPoint, param, false);
                    var candles = _deserializeCandles(res);
                    var newCandles = BuildCandles(candles, 10, 5);
                    return newCandles;
                }
                else if (needTf == "20m")
                {
                    var param = new Dictionary<string, string>();
                    param.Add("symbol=" + nameSec.ToUpper(), "&interval=5m");
                    var res = CreateQuery(Method.GET, endPoint, param, false);
                    var candles = _deserializeCandles(res);
                    var newCandles = BuildCandles(candles, 20, 5);
                    return newCandles;
                }
                else if (needTf == "45m")
                {
                    var param = new Dictionary<string, string>();
                    param.Add("symbol=" + nameSec.ToUpper(), "&interval=15m");
                    var res = CreateQuery(Method.GET, endPoint, param, false);
                    var candles = _deserializeCandles(res);
                    var newCandles = BuildCandles(candles, 45, 15);
                    return newCandles;
                }
            }

            return null;
        }

        private List<Candle> _deserializeCandles(string jsonCandles)
        {
            try
            {
                lock (_candleLocker)
                {
                    if (jsonCandles == null ||
                        jsonCandles == "[]")
                        return null;

                    string res = jsonCandles.Trim(new char[] { '[', ']' });

                    if (string.IsNullOrEmpty(res) == true)
                    {
                        return null;
                    }

                    var res2 = res.Split(new char[] { ']' });

                    List<Candle> _candles = new List<Candle>();

                    Candle newCandle;

                    for (int i = 0; i < res2.Length; i++)
                    {
                        if (i != 0)
                        {
                            string upd = res2[i].Substring(2);
                            upd = upd.Replace("\"", "");
                            string[] param = upd.Split(',');

                            newCandle = new Candle();
                            newCandle.TimeStart = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(param[0]));
                            newCandle.Low = param[3].ToDecimal();
                            newCandle.High = param[2].ToDecimal();
                            newCandle.Open = param[1].ToDecimal();
                            newCandle.Close = param[4].ToDecimal();
                            newCandle.Volume = param[5].ToDecimal();
                            _candles.Add(newCandle);
                        }
                        else
                        {
                            string[] param = res2[i].Replace("\"", "").Split(',');

                            newCandle = new Candle();
                            newCandle.TimeStart = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(param[0]));
                            newCandle.Low = param[3].ToDecimal();
                            newCandle.High = param[2].ToDecimal();
                            newCandle.Open = param[1].ToDecimal();
                            newCandle.Close = param[4].ToDecimal();
                            newCandle.Volume = param[5].ToDecimal();

                            _candles.Add(newCandle);
                        }
                    }

                    return _candles;
                }
            }
            catch (Exception error)
            {
                SendLogMessage(error.ToString(), LogMessageType.Error);
                return null;
            }
        }

        private List<Candle> BuildCandles(List<Candle> oldCandles, int needTf, int oldTf)
        {
            if (oldCandles == null)
            {
                return null;
            }

            List<Candle> newCandles = new List<Candle>();

            int index = oldCandles.FindIndex(can => can.TimeStart.Minute % needTf == 0);

            int count = needTf / oldTf;

            int counter = 0;

            Candle newCandle = new Candle();

            for (int i = index; i < oldCandles.Count; i++)
            {
                counter++;

                if (counter == 1)
                {
                    newCandle = new Candle();
                    newCandle.Open = oldCandles[i].Open;
                    newCandle.TimeStart = oldCandles[i].TimeStart;
                    newCandle.Low = Decimal.MaxValue;
                }

                newCandle.High = oldCandles[i].High > newCandle.High
                    ? oldCandles[i].High
                    : newCandle.High;

                newCandle.Low = oldCandles[i].Low < newCandle.Low
                    ? oldCandles[i].Low
                    : newCandle.Low;

                newCandle.Volume += oldCandles[i].Volume;

                if (counter == count)
                {
                    newCandle.Close = oldCandles[i].Close;
                    newCandle.State = CandleState.Finished;
                    newCandles.Add(newCandle);
                    counter = 0;
                }

                if (i == oldCandles.Count - 1 && counter != count)
                {
                    newCandle.Close = oldCandles[i].Close;
                    newCandle.State = CandleState.None;
                    newCandles.Add(newCandle);
                }
            }

            for (int i = 1; newCandles != null && i < newCandles.Count; i++)
            {
                if (newCandles[i - 1].TimeStart == newCandles[i].TimeStart)
                {
                    newCandles.RemoveAt(i);
                    i--;
                }
            }

            return newCandles;
        }

        public List<Trade> GetTickDataToSecurity(Security security, DateTime startTime, DateTime endTime, DateTime lastDate)
        {
            if (lastDate > startTime ||
                startTime > endTime)
            {
                return null;
            }

            //endTime = endTime.AddDays(1);
            string markerDateTime = "";
            List<Trade> trades = new List<Trade>();
            DateTime startOver = startTime;

            if (endTime > DateTime.Now - new TimeSpan(0, 0, 1, 0))
            {
                endTime = DateTime.Now - new TimeSpan(0, 0, 1, 0);
            }

            while (true)
            {
                if (startOver >= endTime)
                {
                    break;
                }

                List<Trade> newTrades = GetTickHistoryToSecurity(security.Name, startOver);

                if (newTrades != null && newTrades.Count != 0)
                {
                    trades.AddRange(newTrades);
                }
                else
                {
                    startOver.AddDays(1);
                    break;
                }

                startOver = trades[trades.Count - 1].Time.AddMilliseconds(1);

                if (markerDateTime != startOver.ToShortDateString())
                {
                    if (startOver >= endTime)
                    {
                        break;
                    }
                    markerDateTime = startOver.ToShortDateString();
                    SendLogMessage(security.Name + " Aster Futures trades start loading: " + markerDateTime, LogMessageType.System);
                }
            }

            if (trades.Count == 0)
            {
                return null;
            }

            for (int i = 0; i < trades.Count; i++)
            {
                if (trades[i].Time >= endTime)
                {
                    trades.RemoveAt(i);
                    i--;
                }
            }

            for (int i = 1; i < trades.Count; i++)
            {
                if (trades[i - 1].Time == trades[i].Time)
                {
                    trades.RemoveAt(i);
                    i--;
                }
            }

            if (trades.Count == 0)
            {
                return null;
            }

            return trades;
        }

        private string _lockerTrades = "lockerTrades";

        private List<Trade> GetTickHistoryToSecurity(string security, DateTime startTime)
        {
            lock (_lockerTrades)
            {
                try
                {
                    Thread.Sleep(1000); // не убирать RateGate не помогает в CreateQuery

                    long from = TimeManager.GetTimeStampMilliSecondsToDateTime(startTime);

                    string timeStamp = TimeManager.GetUnixTimeStampMilliseconds().ToString();
                    Dictionary<string, string> param = new Dictionary<string, string>();

                    param.Add("symbol=" + security, "&limit=1000" + "&startTime=" + from);

                    string endPoint = "/fapi/v3/aggTrades";

                    var res2 = CreateQuery(Method.GET, endPoint, param, false);

                    AgregatedHistoryTrade[] tradeHistory = JsonConvert.DeserializeObject<AgregatedHistoryTrade[]>(res2);

                    var oldTrades = CreateTradesFromJson(security, tradeHistory);

                    return oldTrades;
                }
                catch
                {
                    SendLogMessage(OsLocalization.Market.Message95 + security, LogMessageType.Error);

                    return null;
                }
            }
        }

        private List<Trade> CreateTradesFromJson(string secName, AgregatedHistoryTrade[] binTrades)
        {
            if (binTrades == null)
            {
                return null;
            }

            List<Trade> trades = new List<Trade>();

            foreach (var jtTrade in binTrades)
            {
                var trade = new Trade();

                trade.Time = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(jtTrade.T));
                trade.Price = jtTrade.P.ToDecimal();
                trade.MicroSeconds = 0;
                trade.Id = jtTrade.A.ToString();
                trade.Volume = Math.Abs(jtTrade.Q.ToDecimal());
                trade.SecurityNameCode = secName;

                if (!jtTrade.m)
                {
                    trade.Side = Side.Buy;
                    trade.Ask = 0;
                    trade.AsksVolume = 0;
                    trade.Bid = trade.Price;
                    trade.BidsVolume = trade.Volume;
                }
                else
                {
                    trade.Side = Side.Sell;
                    trade.Ask = trade.Price;
                    trade.AsksVolume = trade.Volume;
                    trade.Bid = 0;
                    trade.BidsVolume = 0;
                }

                trades.Add(trade);
            }

            return trades;
        }

        #endregion

        #region 6 WebSocket creation

        private string _listenKey = "";

        private WebSocket _socketPrivateData;

        private Dictionary<string, WebSocket> _socketsArray = new Dictionary<string, WebSocket>();

        public void RenewListenKey()
        {
            try
            {
                _listenKey = CreateListenKey();
            }
            catch (Exception exception)
            {
                SendLogMessage(exception.Message, LogMessageType.Connect);
            }
        }

        private string CreateListenKey()
        {
            string createListenKeyUrl = "/fapi/v3/listenKey";
            var createListenKeyResult = CreateQueryNoLock(Method.POST, createListenKeyUrl, null, true);

            if (string.IsNullOrEmpty(createListenKeyResult))
            {
                return null;
            }

            ListenKey responseKey = JsonConvert.DeserializeAnonymousType(createListenKeyResult, new ListenKey());

            if (responseKey == null)
            {
                return null;
            }

            return responseKey.listenKey;
        }

        private void ActivateSockets()
        {
            try
            {
                _listenKey = CreateListenKey();

                if (string.IsNullOrEmpty(_listenKey))
                {
                    SendLogMessage("Aster Futures: the user data stream (listenKey) was not created, so the connector can not connect. "
                        + "Usual reasons: no deposit on the main wallet (error -5050), wrong API wallet or no trade permission. "
                        + "See the previous error message.", LogMessageType.Error);
                    return;
                }

                string urlStr = wss_point + "/ws/" + _listenKey;

                _socketPrivateData = new WebSocket(urlStr);

                if (_myProxy != null)
                {
                    _socketPrivateData.SetProxy(_myProxy);
                }

                _socketPrivateData.EmitOnPing = true;
                _socketPrivateData.OnOpen += _socketClient_Opened;
                _socketPrivateData.OnMessage += _socketClient_PrivateMessage;
                _socketPrivateData.OnError += _socketClient_Error;
                _socketPrivateData.OnClose += _socketClient_Closed;
                _socketPrivateData.ConnectAsync();

                _socketsArray.Add("userDataStream", _socketPrivateData);

            }
            catch (Exception exception)
            {
                SendLogMessage(exception.Message, LogMessageType.Connect);
            }
        }

        private void DisposeSockets()
        {
            try
            {
                if (_socketPrivateData != null)
                {
                    _socketPrivateData.OnOpen -= _socketClient_Opened;
                    _socketPrivateData.OnMessage -= _socketClient_PrivateMessage;
                    _socketPrivateData.OnError -= _socketClient_Error;
                    _socketPrivateData.OnClose -= _socketClient_Closed;
                }
            }
            catch
            {
                // ignore
            }

            _socketPrivateData = null;

            try
            {
                if (_socketsArray != null)
                {
                    foreach (var ws in _socketsArray)
                    {
                        ws.Value.OnMessage -= _socket_PublicMessage;
                        ws.Value.OnError -= _socketClient_Error;
                        ws.Value.OnClose -= _socketClient_Closed;

                        try
                        {
                            ws.Value.CloseAsync();
                        }
                        catch
                        {
                            // ignore
                        }
                    }
                }
            }
            catch
            {
                // ignore
            }

            try
            {
                if (_socketsArray != null)
                {
                    _socketsArray.Clear();
                }
            }
            catch
            {
                // ignore
            }
        }

        #endregion

        #region 7 WebSocket events

        private ConcurrentQueue<BinanceUserMessage> _queuePrivateMessages = new ConcurrentQueue<BinanceUserMessage>();

        private ConcurrentQueue<string> _queuePublicMessagesAll = new ConcurrentQueue<string>();

        private ConcurrentQueue<string> _queuePublicMessagesMarketDepths = new ConcurrentQueue<string>();

        private void _socketClient_Opened(object sender, EventArgs e)
        {
            if (ServerStatus != ServerConnectStatus.Connect)
            {
                SendLogMessage("Websockets activate. Connection status", LogMessageType.System);

                ServerStatus = ServerConnectStatus.Connect;

                if (ConnectEvent != null)
                {
                    ConnectEvent();
                }

                SetPositionMode();
            }
        }

        private void _socketClient_Closed(object sender, CloseEventArgs e)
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

        private void _socketClient_Error(object sender, ErrorEventArgs e)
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

                    if (message.Contains("The remote party closed the WebSocket connection"))
                    {
                        // ignore
                    }
                    else
                    {
                        SendLogMessage(e.Exception.ToString(), LogMessageType.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                SendLogMessage("Data socket error" + ex.ToString(), LogMessageType.Error);
            }
        }

        private void _socketClient_PrivateMessage(object sender, MessageEventArgs e)
        {
            if (ServerStatus == ServerConnectStatus.Disconnect)
            {
                return;
            }
            BinanceUserMessage message = new BinanceUserMessage();
            message.MessageStr = e.Data;
            _queuePrivateMessages.Enqueue(message);
        }

        private void _socket_PublicMessage(object sender, MessageEventArgs e)
        {
            if (ServerStatus == ServerConnectStatus.Disconnect)
            {
                return;
            }
            if (e.Data.Contains("\"depthUpdate\""))
            {
                _queuePublicMessagesMarketDepths.Enqueue(e.Data);
            }
            else
            {
                _queuePublicMessagesAll.Enqueue(e.Data);
            }
        }

        #endregion

        #region 8 WebSocket check alive

        private void KeepaliveUserDataStream()
        {
            _timeStart = DateTime.Now;

            while (true)
            {
                try
                {
                    Thread.Sleep(10000);

                    if (IsCompletelyDeleted == true)
                    {
                        return;
                    }

                    if (_listenKey == "")
                    {
                        continue;
                    }

                    if (ServerStatus == ServerConnectStatus.Disconnect)
                    {
                        _timeStart = DateTime.Now;
                        continue;
                    }

                    if (_timeStart.AddMinutes(25) < DateTime.Now)
                    {
                        _timeStart = DateTime.Now;

                        CreateQueryNoLock(Method.PUT,
                            "/fapi/v3/listenKey", new Dictionary<string, string>()
                                { { "listenKey=", _listenKey } }, true);

                    }
                }
                catch (Exception ex)
                {
                    SendLogMessage(ex.ToString(), LogMessageType.Error);
                    Thread.Sleep(5000);
                }
            }
        }

        private DateTime _timeStart;

        #endregion

        #region 9 Security subscribe

        private List<Security> _subscribedSecurities = new List<Security>();

        private RateGate _rateGateSubscribe = new RateGate(1, TimeSpan.FromMilliseconds(50));

        public void Subscribe(Security security)
        {
            _rateGateSubscribe.WaitToProceed();

            try
            {
                if (ServerStatus == ServerConnectStatus.Disconnect)
                {
                    return;
                }

                for (int i = 0; i < _subscribedSecurities.Count; i++)
                {
                    if (_subscribedSecurities[i].NameClass == security.NameClass
                        && _subscribedSecurities[i].Name == security.Name)
                    {
                        return;
                    }
                }

                _subscribedSecurities.Add(security);

                string urlStrDepth = null;

                // полный стакан: 20 уровней вместо 5 (параметр AServer "Use Full Market Depth", ищем по имени,
                // индекс зависит от числа собственных параметров коннектора)
                int depthLevels = IsFullMarketDepth() ? 20 : 5;

                urlStrDepth = wss_point + "/stream?streams="
                    + security.Name.ToLower() + "@depth" + depthLevels
                    + "/" + security.Name.ToLower() + "@aggTrade";

                WebSocket wsClientDepth = new WebSocket(urlStrDepth);

                if (_myProxy != null)
                {
                    wsClientDepth.SetProxy(_myProxy);
                }

                wsClientDepth.EmitOnPing = true;
                wsClientDepth.OnMessage += _socket_PublicMessage;
                wsClientDepth.OnError += _socketClient_Error;
                wsClientDepth.OnClose += _socketClient_Closed;
                wsClientDepth.ConnectAsync();

                _socketsArray.Add(security.Name + "_depth20", wsClientDepth);
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.Message, LogMessageType.Error);
            }
        }

        public bool SubscribeNews()
        {
            return false;
        }

        public event Action<News> NewsEvent { add { } remove { } }

        #endregion

        #region 10 WebSocket parsing the messages

        public void ConverterPublicMessagesAll()
        {
            while (true)
            {
                try
                {
                    if (_queuePublicMessagesAll.IsEmpty)
                    {
                        if (IsCompletelyDeleted == true)
                        {
                            return;
                        }
                        Thread.Sleep(1);
                    }
                    else
                    {
                        string mes;

                        if (_queuePublicMessagesAll.TryDequeue(out mes))
                        {
                            if (mes.Contains("\"e\":\"aggTrade\""))
                            {
                                var quotes = JsonConvert.DeserializeAnonymousType(mes, new TradeResponse());

                                UpdateTrades(quotes);
                            }
                            else if (mes.Contains("error"))
                            {
                                SendLogMessage(mes, LogMessageType.Error);
                            }
                        }
                    }
                }
                catch (Exception exception)
                {
                    SendLogMessage(exception.ToString(), LogMessageType.Error);
                    Thread.Sleep(5000);
                }
            }
        }

        public void ConverterPublicMessagesMarketDepths()
        {
            while (true)
            {
                try
                {
                    if (_queuePublicMessagesMarketDepths.IsEmpty)
                    {
                        if (IsCompletelyDeleted == true)
                        {
                            return;
                        }
                        Thread.Sleep(1);
                    }
                    else
                    {
                        string mes;

                        if (_queuePublicMessagesMarketDepths.TryDequeue(out mes))
                        {
                            var quotes = JsonConvert.DeserializeAnonymousType(mes, new DepthResponseFutures());
                            UpdateMarketDepth(quotes);
                        }
                    }
                }
                catch (Exception exception)
                {
                    SendLogMessage(exception.ToString(), LogMessageType.Error);
                    Thread.Sleep(5000);
                }
            }
        }

        public void ConverterUserData()
        {
            while (true)
            {
                try
                {
                    if (_queuePrivateMessages.IsEmpty == true)
                    {
                        if (IsCompletelyDeleted == true)
                        {
                            return;
                        }
                        Thread.Sleep(1);
                    }
                    else
                    {
                        BinanceUserMessage messsage;

                        if (_queuePrivateMessages.TryDequeue(out messsage))
                        {
                            string mes = messsage.MessageStr;

                            if (mes.Contains("code"))
                            {
                                // если есть code ошибки, то пытаемся распарсить
                                ErrorMessage _err = new ErrorMessage();

                                try
                                {
                                    _err = JsonConvert.DeserializeAnonymousType(mes, new ErrorMessage());
                                }
                                catch
                                {
                                    // если не смогли распарсить, то просто покажем что пришло
                                    _err.code = 9999;
                                    _err.msg = mes;
                                }
                                SendLogMessage("ConverterUserData ERORR. Code: " + _err.code.ToString() + ", msg: " + _err.msg, LogMessageType.Error);
                            }

                            else if (mes.Contains("\"e\"" + ":" + "\"ORDER_TRADE_UPDATE\""))
                            {
                                UpdateMyOrderAndMyOrders(mes);
                            }
                            else if (mes.Contains("\"e\"" + ":" + "\"ACCOUNT_UPDATE\""))
                            {
                                var portfolios = JsonConvert.DeserializeAnonymousType(mes, new AccountResponseFuturesFromWebSocket());
                                UpdatePortfolio(portfolios);
                            }
                            else if (IsListenKeyExpiredEvent(mes))
                            {
                                RenewListenKey();
                            }
                            else
                            {

                            }

                            //ORDER_TRADE_UPDATE
                            // "{\"e\":\"ORDER_TRADE_UPDATE\",\"T\":1579688850841,\"E\":1579688850846,\"o\":{\"s\":\"BTCUSDT\",\"c\":\"1998\",\"S\":\"BUY\",\"o\":\"LIMIT\",\"f\":\"GTC\",\"q\":\"0.001\",\"p\":\"8671.86\",\"ap\":\"0.00000\",\"sp\":\"0.00\",\"x\":\"NEW\",\"X\":\"NEW\",\"i\":760799835,\"l\":\"0.000\",\"z\":\"0.000\",\"L\":\"0.00\",\"T\":1579688850841,\"t\":0,\"b\":\"0.00000\",\"a\":\"0.00000\",\"m\":false,\"R\":false,\"wt\":\"CONTRACT_PRICE\",\"ot\":\"LIMIT\"}}"

                            //ACCOUNT_UPDATE
                            //"{\"e\":\"ACCOUNT_UPDATE\",\"T\":1579688850841,\"E\":1579688850846,\"a\":{\"B\":[{\"a\":\"USDT\",\"wb\":\"29.88018817\",\"cw\":\"29.88018817\"},{\"a\":\"BNB\",\"wb\":\"0.00000000\",\"cw\":\"0.00000000\"}],\"P\":[{\"s\":\"BTCUSDT\",\"pa\":\"0.000\",\"ep\":\"0.00000\",\"cr\":\"-0.05040000\",\"up\":\"0.00000000\",\"mt\":\"cross\",\"iw\":\"0.00000000\"},{\"s\":\"ETHUSDT\",\"pa\":\"0.000\",\"ep\":\"0.00000\",\"cr\":\"0.00000000\",\"up\":\"0.00000000\",\"mt\":\"cross\",\"iw\":\"0.00000000\"},{\"s\":\"BCHUSDT\",\"pa\":\"0.000\",\"ep\":\"0.00000\",\"cr\":\"0.00000000\",\"up\":\"0.00000000\",\"mt\":\"cross\",\"iw\":\"0.00000000\"},{\"s\":\"XRPUSDT\",\"pa\":\"0.0\",\"ep\":\"0.00000\",\"cr\":\"0.00000000\",\"up\":\"0.000000\",\"mt\":\"cross\",\"iw\":\"0.00000000\"},{\"s\":\"EOSUSDT\",\"pa\":\"0.0\",\"ep\":\"0.0000\",\"cr\":\"0.00000000\",\"up\":\"0.00000\",\"mt\":\"cross\",\"iw\":\"0.00000000\"},{\"s\":\"LTCUSDT\",\"pa\":\"0.000\",\"ep\":\"0.00000\",\"cr\":\"0.00000000\",\"up\":\"0.00000000\",\"mt\":\"cross\",\"iw\":\"0.00000000\"},{\"s\":\"TRXUSDT\",\"pa\":\"0\",\"ep\":\"0.00000\",\"cr\":\"0.00000000\",\"up\":\"0.00000\",\"mt\":\"cross\",\"iw\":\"0.00000000\"},{\"s\":\"ETCUSDT\",\"pa\":\"0.00\",\"ep\":\"0.00000\",\"cr\":\"0.00000000\",\"up\":\"0.0000000\",\"mt\":\"cross\",\"iw\":\"0.00000000\"},{\"s\":\"LINKUSDT\",\"pa\":\"0.00\",\"ep\":\"0.00000\",\"cr\":\"0.00000000\",\"up\":\"0.0000000\",\"mt\":\"cross\",\"iw\":\"0.00000000\"},{\"s\":\"XLMUSDT\",\"pa\":\"0\",\"ep\":\"0.00000\",\"cr\":\"0.00000000\",\"up\":\"0.00000\",\"mt\":\"cross\",\"iw\":\"0.00000000\"}]}}"

                            //LISTEN_KEY_EXPIRED
                            //"{\"e\": \"listenKeyExpired\", \"E\": 1653994245400}
                        }
                    }
                }
                catch (Exception exception)
                {
                    SendLogMessage(exception.ToString(), LogMessageType.Error);
                    Thread.Sleep(5000);
                }
            }
        }

        private static bool IsListenKeyExpiredEvent(string userDataMsg)
        {
            const string EVENT_NAME_KEY = "e";
            const string LISTEN_KEY_EXPIRED_EVENT_NAME = "listenKeyExpired";

            try
            {
                JObject userDataMsgJSON = JObject.Parse(userDataMsg);

                if (userDataMsgJSON != null && userDataMsgJSON.Property(EVENT_NAME_KEY) != null)
                {
                    string eventName = userDataMsgJSON.Value<string>(EVENT_NAME_KEY);
                    return String.Equals(eventName, LISTEN_KEY_EXPIRED_EVENT_NAME, StringComparison.OrdinalIgnoreCase);
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private void UpdatePortfolio(AccountResponseFuturesFromWebSocket portfs)
        {
            try
            {
                return;

                /*   if (portfs == null)
                   {
                       return;
                   }

                   if (_portfolios == null)
                   {
                       return;
                   }

                   Portfolio portfolio = null;

                   portfolio = _portfolios.Find(p => p.Number == "AsterFutures");


                   if (portfolio == null)
                   {
                       return;
                   }

                   foreach (var onePortf in portfs.a.B)
                   {
                       if (onePortf == null ||
                           onePortf.a == null ||
                           onePortf.wb == null)
                       {
                           continue;
                       }

                       PositionOnBoard neeedPortf =
                           portfolio.GetPositionOnBoard().Find(p => p.SecurityNameCode == onePortf.a);

                       if (neeedPortf == null)
                       {
                           continue;
                       }

                       neeedPortf.ValueCurrent =
                           onePortf.wb.ToDecimal();
                   }

                   bool allPosesIsNull = true;

                   foreach (var onePortf in portfs.a.P)
                   {
                       if (onePortf == null ||
                           onePortf.s == null ||
                           onePortf.pa == null)
                       {
                           continue;
                       }

                       if (onePortf.ep.ToDecimal() == 0)
                       {
                           continue;
                       }

                       allPosesIsNull = false;

                       string name = onePortf.s;

                       if (onePortf.pa.ToDecimal() > 0)
                       {
                           name += "_LONG";
                       }
                       else
                       {
                           name += "_SHORT";
                       }

                       PositionOnBoard neeedPortf =
                           portfolio.GetPositionOnBoard().Find(p => p.SecurityNameCode == name);

                       if (neeedPortf == null)
                       {
                           PositionOnBoard newPositionOnBoard = new PositionOnBoard();
                           newPositionOnBoard.SecurityNameCode = name;
                           newPositionOnBoard.PortfolioName = portfolio.Number;
                           newPositionOnBoard.ValueBegin =
                               onePortf.pa.ToDecimal();
                           portfolio.SetNewPosition(newPositionOnBoard);
                           neeedPortf = newPositionOnBoard;
                       }

                       neeedPortf.ValueCurrent =
                           onePortf.pa.ToDecimal();
                   }

                   if (allPosesIsNull == true)
                   {
                       foreach (var onePortf in portfs.a.P)
                       {
                           if (onePortf == null ||
                               onePortf.s == null ||
                               onePortf.pa == null)
                           {
                               continue;
                           }

                           PositionOnBoard neeedPortf =
                               portfolio.GetPositionOnBoard().Find(p => p.SecurityNameCode == onePortf.s);

                           if (neeedPortf == null)
                           {
                               PositionOnBoard newPositionOnBoard = new PositionOnBoard();
                               newPositionOnBoard.SecurityNameCode = onePortf.s;
                               newPositionOnBoard.PortfolioName = portfolio.Number;
                               newPositionOnBoard.ValueBegin = 0;
                               portfolio.SetNewPosition(newPositionOnBoard);
                               neeedPortf = newPositionOnBoard;
                           }

                           neeedPortf.ValueCurrent = 0;
                           break;
                       }
                   }

                   if (PortfolioEvent != null)
                   {
                       PortfolioEvent(_portfolios);
                   }*/
            }
            catch (Exception error)
            {
                SendLogMessage(error.ToString(), LogMessageType.Error);
            }
        }

        private void UpdateMyOrderAndMyOrders(string mes)
        {
            // если ошибки в ответе ордера
            OrderUpdResponse ord = new OrderUpdResponse();
            try
            {
                ord = JsonConvert.DeserializeAnonymousType(mes, new OrderUpdResponse());
            }
            catch (Exception)
            {
                SendLogMessage("error in order update:" + mes, LogMessageType.Error);
                return;
            }

            var order = ord.o;

            // события ордеров из потока пользователя - в лог коннектора: без них не восстановить, какие статусы
            // пришли по ордеру (разбор ZEC 17.10.2026: закрывающий ордер остался в статусе None)
            SendLogMessage("WS order " + order.c + " id " + order.i + " " + order.s + " " + order.S +
                " x=" + order.x + " X=" + order.X + " l=" + order.l + " z=" + order.z + " L=" + order.L,
                LogMessageType.System);

            Int32 orderNumUser;

            try
            {
                orderNumUser = Convert.ToInt32(order.c.ToString().Replace(ClientOrderIdPrefix, ""));
            }
            catch (Exception)
            {
                orderNumUser = Convert.ToInt32(order.c.GetHashCode());
            }

            if (order.x == "NEW")
            {
                Order newOrder = new Order();
                newOrder.SecurityNameCode = order.s;
                newOrder.TimeCallBack = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(ord.T));
                newOrder.NumberUser = orderNumUser;

                newOrder.NumberMarket = order.i.ToString();
                //newOrder.PortfolioNumber = order.PortfolioNumber; добавить в сервере
                newOrder.Side = order.S == "BUY" ? Side.Buy : Side.Sell;
                newOrder.State = OrderStateType.Active;
                newOrder.Volume = order.q.ToDecimal();
                newOrder.Price = order.p.ToDecimal();
                newOrder.ServerType = ServerType.AsterFutures;
                newOrder.PortfolioNumber = "AsterFutures";

                if (order.o == "MARKET")
                {
                    newOrder.TypeOrder = OrderPriceType.Market;
                }
                else
                {
                    newOrder.TypeOrder = OrderPriceType.Limit;
                }

                if (MyOrderEvent != null)
                {
                    MyOrderEvent(newOrder);
                }
            }
            else if (order.x == "CANCELED")
            {
                Order newOrder = new Order();
                newOrder.SecurityNameCode = order.s;
                newOrder.TimeCallBack = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(ord.T));
                newOrder.TimeCancel = newOrder.TimeCallBack;
                newOrder.NumberUser = orderNumUser;
                newOrder.NumberMarket = order.i.ToString();
                newOrder.Side = order.S == "BUY" ? Side.Buy : Side.Sell;
                newOrder.State = OrderStateType.Cancel;
                newOrder.Volume = order.q.ToDecimal();
                newOrder.Price = order.p.ToDecimal();
                newOrder.ServerType = ServerType.AsterFutures;
                newOrder.PortfolioNumber = "AsterFutures";

                if (order.o == "MARKET")
                {
                    newOrder.TypeOrder = OrderPriceType.Market;
                }
                else
                {
                    newOrder.TypeOrder = OrderPriceType.Limit;
                }

                if (MyOrderEvent != null)
                {
                    MyOrderEvent(newOrder);
                }
            }
            else if (order.x == "REJECTED")
            {
                Order newOrder = new Order();
                newOrder.SecurityNameCode = order.s;
                newOrder.TimeCallBack = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(ord.T));
                newOrder.NumberUser = orderNumUser;
                newOrder.NumberMarket = order.i.ToString();
                newOrder.Side = order.S == "BUY" ? Side.Buy : Side.Sell;
                newOrder.State = OrderStateType.Fail;
                newOrder.Volume = order.q.ToDecimal();
                newOrder.Price = order.p.ToDecimal();
                newOrder.ServerType = ServerType.AsterFutures;
                newOrder.PortfolioNumber = "AsterFutures";

                if (order.o == "MARKET")
                {
                    newOrder.TypeOrder = OrderPriceType.Market;
                }
                else
                {
                    newOrder.TypeOrder = OrderPriceType.Limit;
                }

                if (MyOrderEvent != null)
                {
                    MyOrderEvent(newOrder);
                }
            }
            else if (order.x == "TRADE")
            {

                MyTrade trade = new MyTrade();
                trade.Time = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(order.T));
                trade.NumberOrderParent = order.i;
                trade.NumberTrade = order.t;
                trade.Volume = order.l.ToDecimal();
                trade.Price = order.L.ToDecimal();
                trade.SecurityNameCode = order.s;
                trade.Side = order.S == "BUY" ? Side.Buy : Side.Sell;

                if (MyTradeEvent != null)
                {
                    MyTradeEvent(trade);
                }

                if (order.X == "FILLED"
                    || order.X == "PARTIALLY_FILLED")
                {
                    Order newOrder = new Order();
                    newOrder.SecurityNameCode = order.s;
                    newOrder.TimeCallBack = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(ord.T));
                    newOrder.NumberUser = orderNumUser;
                    newOrder.NumberMarket = order.i.ToString();
                    newOrder.Side = order.S == "BUY" ? Side.Buy : Side.Sell;
                    // частичное исполнение - Partial, а не Done (в коде Binance, откуда взят коннектор, было Done для обоих)
                    newOrder.State = order.X == "FILLED" ? OrderStateType.Done : OrderStateType.Partial;
                    newOrder.Volume = order.q.ToDecimal();
                    newOrder.Price = trade.Price;
                    newOrder.ServerType = ServerType.AsterFutures;
                    newOrder.PortfolioNumber = "AsterFutures";

                    if (order.o == "MARKET")
                    {
                        newOrder.TypeOrder = OrderPriceType.Market;
                    }
                    else
                    {
                        newOrder.TypeOrder = OrderPriceType.Limit;
                    }

                    if (MyOrderEvent != null)
                    {
                        MyOrderEvent(newOrder);
                    }
                }
            }
            else if (order.x == "EXPIRED")
            {
                Order newOrder = new Order();
                newOrder.SecurityNameCode = order.s;
                newOrder.TimeCallBack = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(ord.T));
                newOrder.TimeCancel = newOrder.TimeCallBack;
                newOrder.NumberUser = orderNumUser;
                newOrder.NumberMarket = order.i.ToString();
                newOrder.Side = order.S == "BUY" ? Side.Buy : Side.Sell;
                newOrder.State = OrderStateType.Cancel;
                newOrder.Volume = order.q.ToDecimal();
                newOrder.Price = order.p.ToDecimal();
                newOrder.ServerType = ServerType.AsterFutures;
                newOrder.PortfolioNumber = "AsterFutures";

                if (order.o == "MARKET")
                {
                    newOrder.TypeOrder = OrderPriceType.Market;
                }
                else
                {
                    newOrder.TypeOrder = OrderPriceType.Limit;
                }

                if (MyOrderEvent != null)
                {
                    MyOrderEvent(newOrder);
                }
            }
            else
            {
                SendLogMessage(order.x, LogMessageType.Error);
            }
        }

        private void UpdateTrades(TradeResponse trades)
        {
            if (trades.data == null)
            {
                return;
            }
            Trade trade = new Trade();
            trade.SecurityNameCode = trades.stream.ToString().ToUpper().Split('@')[0];

            if (trade.SecurityNameCode != trades.data.s)
            {
                return;
            }

            trade.Price =
                    trades.data.p.ToDecimal();
            trade.Id = trades.data.a.ToString();
            trade.Time = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(trades.data.T));
            trade.Volume =
                    trades.data.q.ToDecimal();
            trade.Side = trades.data.m == true ? Side.Sell : Side.Buy;

            NewTradesEvent?.Invoke(trade);
        }

        private readonly object _depthLocker = new object();

        private void UpdateMarketDepth(DepthResponseFutures myDepth)
        {
            try
            {

                if (myDepth.data.a == null || myDepth.data.a.Count == 0 ||
                    myDepth.data.b == null || myDepth.data.b.Count == 0)
                {
                    return;
                }

                string secName = myDepth.stream.Split('@')[0].ToUpper();

                MarketDepth needDepth = new MarketDepth();
                needDepth.SecurityNameCode = secName;

                List<MarketDepthLevel> ascs = new List<MarketDepthLevel>();
                List<MarketDepthLevel> bids = new List<MarketDepthLevel>();

                for (int i = 0; i < myDepth.data.a.Count; i++)
                {
                    ascs.Add(new MarketDepthLevel()
                    {
                        Ask = myDepth.data.a[i][1].ToString().ToDouble(),
                        Price = myDepth.data.a[i][0].ToString().ToDouble()
                    });
                }

                for (int i = 0; i < myDepth.data.b.Count; i++)
                {
                    bids.Add(new MarketDepthLevel()
                    {
                        Bid = myDepth.data.b[i][1].ToString().ToDouble(),
                        Price = myDepth.data.b[i][0].ToString().ToDouble()
                    });
                }

                needDepth.Asks = ascs;
                needDepth.Bids = bids;

                needDepth.Time = new DateTime(1970, 1, 1).AddMilliseconds(myDepth.data.T.ToDouble());

                if (needDepth.Time == DateTime.MinValue)
                {
                    return;
                }

                if (needDepth.Time <= _lastTimeMd)
                {
                    needDepth.Time = _lastTimeMd.AddTicks(1);
                }

                _lastTimeMd = needDepth.Time;

                if (MarketDepthEvent != null)
                {
                    MarketDepthEvent(needDepth);
                }
            }
            catch (Exception error)
            {
                SendLogMessage(error.ToString(), LogMessageType.Error);
            }
        }

        private DateTime _lastTimeMd = DateTime.MinValue;


        public event Action<MarketDepth> MarketDepthEvent;

        public event Action<Trade> NewTradesEvent;

        public event Action<Order> MyOrderEvent;

        public event Action<MyTrade> MyTradeEvent;

        public event Action<OptionMarketDataForConnector> AdditionalMarketDataEvent { add { } remove { } }

        #endregion

        #region 11 Trade

        private object _lockOrder = new object();

        // номера закрывающих ордеров, уже переотправленных на фактический объём - второй раз не переотправляем
        private HashSet<int> _closeOrdersResent = new HashSet<int>();

        // Закрывающий ордер отклонён, а позиция на бирже меньше объёма ордера или её нет: часть позиции закрыла сама биржа
        // (вывод вкладчика из хранилища с Auto Close on Redeem уменьшает все позиции на его долю), а робот закрывает
        // прежний объём из журнала. Без этой проверки позиция уходит в ClosingFail, робот повторяет тот же отказ.
        // - на бирже 0: закрытие считается исполненным (ордер Done, условная сделка по текущей цене, предупреждение в лог);
        // - на бирже меньше: ордер переотправляется один раз на фактический объём; остаток в журнале робот закроет следующей
        //   попыткой (уже по нулевой позиции) или его выровняет модуль сверки позиций.
        // Если на бирже не меньше объёма ордера - отказ настоящий, обычный Fail.
        private bool TryCloseOnSmallerPosition(Order order)
        {
            try
            {
                if (order.PositionConditionType != OrderPositionConditionType.Close
                    || order.Volume <= 0)
                {
                    return false;
                }

                AccountResponseFutures account = GetAccountInfo();

                if (account == null || account.positions == null)
                {
                    return false;
                }

                // закрытие лонга - продажа, шорта - покупка
                string side = order.Side == Side.Sell ? "LONG" : "SHORT";
                decimal onExchange = 0;
                bool found = false;

                for (int i = 0; i < account.positions.Count; i++)
                {
                    PositionFutures pos = account.positions[i];

                    if (pos == null || pos.symbol != order.SecurityNameCode || string.IsNullOrEmpty(pos.positionAmt))
                    {
                        continue;
                    }

                    decimal amount = pos.positionAmt.ToDecimal();

                    if (pos.positionSide == side)
                    {
                        onExchange = Math.Abs(amount);
                        found = true;
                        break;
                    }

                    if (pos.positionSide == "BOTH")
                    { // режим одной позиции: берём сторону, которую закрываем
                        onExchange = order.Side == Side.Sell ? Math.Max(amount, 0) : Math.Max(-amount, 0);
                        found = true;
                        break;
                    }
                }

                if (found == false)
                {
                    onExchange = 0; // биржа не вернула строку по бумаге - позиции нет
                }

                if (onExchange >= order.Volume)
                {
                    return false;
                }

                if (onExchange > 0)
                {
                    if (_closeOrdersResent.Contains(order.NumberUser))
                    {
                        return false;
                    }

                    _closeOrdersResent.Add(order.NumberUser);

                    SendLogMessage("AsterFutures: closing order " + order.NumberUser + " " + order.SecurityNameCode + " " + order.Side +
                        " rejected, the exchange position is " + onExchange + " instead of " + order.Volume +
                        " - resending for the actual volume", LogMessageType.Error);

                    order.Volume = onExchange;
                    SendOrder(order);
                    return true;
                }

                decimal price = GetPriceSecurity(order.SecurityNameCode);

                if (price <= 0)
                {
                    price = order.Price;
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
                trade.SecurityNameCode = order.SecurityNameCode;
                trade.Side = order.Side;

                if (MyTradeEvent != null)
                {
                    MyTradeEvent(trade);
                }

                SendLogMessage("AsterFutures: " + order.SecurityNameCode + " " + side + " position is already flat on the exchange, closing order " +
                    order.NumberUser + " is counted as done at " + price + " (no real fill)", LogMessageType.Error);

                return true;
            }
            catch (Exception ex)
            {
                SendLogMessage("AsterFutures: closing order check failed: " + ex.Message, LogMessageType.Error);
                return false;
            }
        }

        public void SendOrder(Order order)
        {
            try
            {
                if (ServerStatus == ServerConnectStatus.Disconnect)
                {
                    return;
                }

                Dictionary<string, string> param = new Dictionary<string, string>();

                param.Add("symbol=", order.SecurityNameCode.ToUpper());
                param.Add("&side=", order.Side == Side.Buy ? "BUY" : "SELL");
                if (HedgeMode)
                {
                    if (order.PositionConditionType == OrderPositionConditionType.Close)
                    {
                        param.Add("&positionSide=", order.Side == Side.Buy ? "SHORT" : "LONG");
                    }
                    else
                    {
                        param.Add("&positionSide=", order.Side == Side.Buy ? "LONG" : "SHORT");
                    }
                }
                param.Add("&type=", order.TypeOrder == OrderPriceType.Limit ? "LIMIT" : "MARKET");
                param.Add("&newClientOrderId=", ClientOrderIdPrefix + order.NumberUser.ToString());
                param.Add("&quantity=",
                    order.Volume.ToString(CultureInfo.InvariantCulture)
                        .Replace(CultureInfo.InvariantCulture.NumberFormat.NumberDecimalSeparator, "."));

                if (!HedgeMode && order.PositionConditionType == OrderPositionConditionType.Close)
                {
                    param.Add("&reduceOnly=", "false");
                    // param.Add("&closePosition=", "false");
                }

                if (order.TypeOrder == OrderPriceType.Limit)
                {
                    if (order.OrderTypeTime == OrderTypeTime.GTC)
                    {
                        param.Add("&timeInForce=", "GTC");
                    }
                    else
                    {
                        param.Add("&timeInForce=", "GTC");
                    }

                    param.Add("&price=", order.Price.ToString(CultureInfo.InvariantCulture)
                            .Replace(CultureInfo.InvariantCulture.NumberFormat.NumberDecimalSeparator, "."));
                }

                var res = CreateQuery(Method.POST, "/fapi/v3/order", param, true);

                if (res != null
                    && res.Contains("clientOrderId"))
                {
                    OrderActionResponse orderResponse =
                    JsonConvert.DeserializeAnonymousType(res, new OrderActionResponse());

                    if (orderResponse.status == "NEW"
                        || orderResponse.status == "PARTIALLY_FILLED"
                        || orderResponse.status == "FILLED")
                    {
                        SendLogMessage(res, LogMessageType.Trade);
                    }
                    else
                    {
                        if (TryCloseOnSmallerPosition(order))
                        {
                            return;
                        }

                        order.State = OrderStateType.Fail;

                        if (MyOrderEvent != null)
                        {
                            MyOrderEvent(order);
                        }
                    }
                }
                else
                {
                    if (TryCloseOnSmallerPosition(order))
                    {
                        return;
                    }

                    order.State = OrderStateType.Fail;

                    if (MyOrderEvent != null)
                    {
                        MyOrderEvent(order);
                    }
                }
            }
            catch (Exception ex)
            {
                SendLogMessage(ex.ToString(), LogMessageType.Error);
            }
        }

        public bool CancelOrder(Order order)
        {
            lock (_lockOrder)
            {
                try
                {
                    if (string.IsNullOrEmpty(order.NumberMarket))
                    {
                        Order onBoard = GetActualOrderQuery(order);

                        if (onBoard == null)
                        {
                            order.State = OrderStateType.Cancel;
                            SendLogMessage("When revoking an order, we didn't find it on the exchange. we think it's already been revoked.",
                                LogMessageType.Error);
                            if (MyOrderEvent != null)
                            {
                                MyOrderEvent(order);
                            }
                            return true;
                        }
                        else if (onBoard.State == OrderStateType.Cancel)
                        {
                            order.TimeCancel = onBoard.TimeCallBack;
                            order.State = OrderStateType.Cancel;
                            if (MyOrderEvent != null)
                            {
                                MyOrderEvent(order);
                            }
                            return true;
                        }
                        else if (onBoard.State == OrderStateType.Fail)
                        {
                            order.State = OrderStateType.Fail;

                            if (MyOrderEvent != null)
                            {
                                MyOrderEvent(order);
                            }
                            return true;
                        }

                        order.NumberMarket = onBoard.NumberMarket;
                        order = onBoard;
                    }

                    Dictionary<string, string> param = new Dictionary<string, string>();

                    param.Add("symbol=", order.SecurityNameCode.ToUpper());
                    param.Add("&orderId=", order.NumberMarket);

                    CreateQuery(Method.DELETE, "/fapi/v3/order", param, true);

                }
                catch (Exception ex)
                {
                    SendLogMessage(ex.ToString(), LogMessageType.Error);
                }
            }
            return true;
        }

        public void ChangeOrderPrice(Order order, decimal newPrice)
        {
            return;
            /* if (string.IsNullOrEmpty(order.NumberMarket))
             {
                 SendLogMessage("Can`t change order price. Market Num order is null. "
                     + " SecName: " + order.SecurityNameCode
                     + " NumberUser: " + order.NumberUser
                     , LogMessageType.Error);
                 return;
             }

             var param = new Dictionary<string, string>();
             param.Add("orderId=", order.NumberMarket);
             param.Add("origClientOrderId=", order.NumberUser.ToString());
             param.Add("symbol=", order.SecurityNameCode.ToUpper());
             param.Add("side=", order.Side.ToString().ToUpper());
             param.Add("quantity=", order.Volume.ToString());
             param.Add("price=", newPrice.ToString());

             var res = CreateQuery(
                        Method.PUT,
                        "/fapi/v3/order",
                        param,
                        true);

             if (res == null)
             {
                 return;
             }*/
        }

        public void CancelAllOrders()
        {
            try
            {
                List<Order> ordersOnBoard = GetAllActivOrdersArray(100);

                if (ordersOnBoard == null)
                {
                    return;
                }

                for (int i = 0; i < ordersOnBoard.Count; i++)
                {
                    CancelOrder(ordersOnBoard[i]);
                }
            }
            catch (Exception e)
            {
                SendLogMessage(e.ToString(), LogMessageType.Error);
            }
        }

        public void GetAllActivOrders()
        {
            List<Order> ordersOnBoard = GetAllActivOrdersArray(100);

            if (ordersOnBoard == null)
            {
                return;
            }

            for (int i = 0; i < ordersOnBoard.Count; i++)
            {
                if (MyOrderEvent != null)
                {
                    MyOrderEvent(ordersOnBoard[i]);
                }
            }
        }

        private List<Order> GetAllActivOrdersArray(int maxCountByCategory)
        {
            List<Order> ordersOpenAll = new List<Order>();

            List<Order> orders = new List<Order>();

            GetAllActivOrdersQuery(orders, 100);

            if (orders != null
                && orders.Count > 0)
            {
                ordersOpenAll.AddRange(orders);
            }

            return ordersOpenAll;
        }

        public void CancelAllOrdersToSecurity(Security security)
        {
            try
            {
                Dictionary<string, string> param = new Dictionary<string, string>();

                param.Add("symbol=", security.Name.ToUpper());

                CreateQuery(Method.DELETE, "/fapi/v3/allOpenOrders", param, true);
            }
            catch (Exception exception)
            {
                SendLogMessage(exception.Message, LogMessageType.Error);
            }
        }

        public OrderStateType GetOrderStatus(Order order)
        {
            Order myOrder = GetActualOrderQuery(order);

            if (myOrder == null)
            {
                return OrderStateType.None;
            }

            if (MyOrderEvent != null)
            {
                MyOrderEvent(myOrder);
            }

            if (myOrder.State == OrderStateType.Done ||
                myOrder.State == OrderStateType.Partial)
            {
                List<MyTrade> myTrades = GetMyTradesByOrderQuery(myOrder);

                for (int i = 0; myTrades != null && i < myTrades.Count; i++)
                {
                    if (MyTradeEvent != null)
                    {
                        MyTradeEvent(myTrades[i]);
                    }
                }
            }
            return myOrder.State;
        }

        public List<MyTrade> GetMyTradesByOrderQuery(Order order)
        {
            try
            {
                var param = new Dictionary<string, string>();
                param.Add("symbol=", order.SecurityNameCode.ToUpper());

                var res = CreateQuery(
                           Method.GET,
                           "/fapi/v3/userTrades",
                           param,
                           true);

                if (res == null)
                {
                    return null;
                }

                List<TradesResponseReserches> responseTrades =
                    JsonConvert.DeserializeAnonymousType(res, new List<TradesResponseReserches>());

                List<MyTrade> trades = new List<MyTrade>();

                for (int j = 0; j < responseTrades.Count; j++)
                {
                    if (order.NumberMarket == Convert.ToString(responseTrades[j].orderid))
                    {
                        TradesResponseReserches item = responseTrades[j];

                        MyTrade trade = new MyTrade();
                        trade.Time = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(item.time));
                        trade.NumberOrderParent = item.orderid.ToString();
                        trade.NumberTrade = item.id.ToString();
                        trade.Volume = item.qty.ToDecimal();
                        trade.Price = item.price.ToDecimal();
                        trade.SecurityNameCode = item.symbol;
                        trade.Side = item.side == "BUY" ? Side.Buy : Side.Sell;

                        trades.Add(trade);
                    }
                }

                return trades;
            }
            catch (Exception)
            {
                //ignore
            }
            return null;
        }

        private void GetAllActivOrdersQuery(List<Order> array, int maxCount)
        {
            try
            {
                string res = CreateQuery(Method.GET, "/fapi/v3/openOrders", null, true);

                if (res == null
                    || res == "[]")
                {
                    return;
                }

                List<OrderOpenRestRespFut> respOrders = JsonConvert.DeserializeAnonymousType(res, new List<OrderOpenRestRespFut>());

                if (respOrders == null)
                {
                    return;
                }

                List<Order> orderOnBoard = new List<Order>();

                for (int i = 0; i < respOrders.Count; i++)
                {
                    OrderOpenRestRespFut orderOnBoardResp = respOrders[i];

                    Order newOrder = new Order();

                    newOrder.PortfolioNumber = "AsterFutures";
                    newOrder.NumberMarket = orderOnBoardResp.orderId;

                    if (string.IsNullOrEmpty(orderOnBoardResp.clientOrderId) == false)
                    {
                        try
                        {
                            newOrder.NumberUser =
                                Convert.ToInt32(orderOnBoardResp.clientOrderId.Replace(ClientOrderIdPrefix, ""));
                        }
                        catch
                        {
                            // ignore
                        }
                    }

                    newOrder.Price = orderOnBoardResp.price.ToDecimal();
                    newOrder.Volume = orderOnBoardResp.origQty.ToDecimal();
                    newOrder.TypeOrder = OrderPriceType.Limit;

                    // аварийный стоп на бирже (IServerExchangeStop): STOP_MARKET без цены, не лимитка
                    if (orderOnBoardResp.origType == "STOP_MARKET" || orderOnBoardResp.type == "STOP_MARKET")
                    {
                        newOrder.TypeOrder = OrderPriceType.StopMarket;
                        newOrder.StopPrice = (orderOnBoardResp.stopPrice ?? "0").ToDecimal();
                    }

                    newOrder.State = OrderStateType.Active;

                    if (string.IsNullOrEmpty(orderOnBoardResp.executedQty) == false &&
                        orderOnBoardResp.executedQty != "0")
                    {
                        newOrder.VolumeExecute = orderOnBoardResp.executedQty.ToDecimal();
                        newOrder.State = OrderStateType.Partial;
                    }
                    newOrder.ServerType = ServerType.AsterFutures;
                    newOrder.SecurityNameCode = orderOnBoardResp.symbol;
                    newOrder.TimeCreate = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(orderOnBoardResp.time));
                    newOrder.TimeCallBack = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(orderOnBoardResp.updateTime));

                    if (orderOnBoardResp.side == "BUY")
                    {
                        newOrder.Side = Side.Buy;
                    }
                    else
                    {
                        newOrder.Side = Side.Sell;
                    }

                    orderOnBoard.Add(newOrder);
                }

                if (orderOnBoard.Count > 0)
                {
                    array.AddRange(orderOnBoard);

                    if (array.Count > maxCount)
                    {
                        while (array.Count > maxCount)
                        {
                            array.RemoveAt(array.Count - 1);
                        }
                        return;
                    }
                    else if (array.Count < 40)
                    {
                        return;
                    }
                }
                else
                {
                    return;
                }

                return;
            }
            catch (Exception exception)
            {
                SendLogMessage(exception.Message, LogMessageType.Error);
                return;
            }
        }

        private Order GetActualOrderQuery(Order oldOrder)
        {
            try
            {
                string endPoint = "/fapi/v3/allOrders";

                var param = new Dictionary<string, string>();
                param.Add("symbol=", oldOrder.SecurityNameCode.ToUpper());
                //param.Add("&recvWindow=" , "100");
                //param.Add("&limit=", GetNonce());

                if (true)
                {
                    param.Add("&limit=", "500");
                }

                //"symbol={symbol.ToUpper()}&recvWindow={recvWindow}"

                string res = CreateQuery(Method.GET, endPoint, param, true);

                if (string.IsNullOrEmpty(res))
                {
                    return null;
                }

                List<HistoryOrderReport> allOrders =
                    JsonConvert.DeserializeAnonymousType(res, new List<HistoryOrderReport>());

                HistoryOrderReport orderOnBoard = null;

                for (int i = 0; allOrders != null && i < allOrders.Count; i++)
                {
                    if (allOrders[i] == null)
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(allOrders[i].clientOrderId) == false)
                    {
                        try
                        {
                            if (allOrders[i].clientOrderId.Replace(ClientOrderIdPrefix, "") == oldOrder.NumberUser.ToString())
                            {
                                orderOnBoard = allOrders[i];
                                break;
                            }
                        }
                        catch
                        {
                            // ignore
                        }
                    }
                    else
                    {
                        continue;
                    }
                }

                if (orderOnBoard == null)
                {
                    return null;
                }

                Order newOrder = new Order();
                newOrder.NumberMarket = orderOnBoard.orderId;
                newOrder.NumberUser = oldOrder.NumberUser;
                newOrder.SecurityNameCode = oldOrder.SecurityNameCode;
                // newOrder.State = OrderStateType.Cancel;

                newOrder.Volume = oldOrder.Volume;
                newOrder.VolumeExecute = oldOrder.VolumeExecute;
                newOrder.Price = oldOrder.Price;
                newOrder.TypeOrder = oldOrder.TypeOrder;

                newOrder.TimeCreate = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(orderOnBoard.time));
                newOrder.TimeCallBack = new DateTime(1970, 1, 1).AddMilliseconds(Convert.ToDouble(orderOnBoard.updateTime));

                newOrder.ServerType = ServerType.AsterFutures;
                newOrder.PortfolioNumber = oldOrder.PortfolioNumber;

                newOrder.Side = oldOrder.Side;

                if (orderOnBoard.status == "NEW" ||
                    orderOnBoard.status == "PARTIALLY_FILLED")
                { // order is active. Do nothing
                    newOrder.State = OrderStateType.Active;
                }
                else if (orderOnBoard.status == "FILLED")
                {
                    newOrder.State = OrderStateType.Done;
                }
                else
                {
                    newOrder.State = OrderStateType.Cancel;
                    newOrder.TimeCancel = newOrder.TimeCallBack;
                }

                return newOrder;
            }
            catch (Exception exception)
            {
                SendLogMessage(exception.Message, LogMessageType.Error);
                return null;
            }
        }

        public List<Order> GetActiveOrders(int startIndex, int count)
        {
            int countToMethod = startIndex + count;

            List<Order> result = GetAllActivOrdersArray(countToMethod);

            List<Order> resultExit = new List<Order>();

            if (result != null
                && startIndex < result.Count)
            {
                if (startIndex + count < result.Count)
                {
                    resultExit = result.GetRange(startIndex, count);
                }
                else
                {
                    resultExit = result.GetRange(startIndex, result.Count - startIndex);
                }
            }

            return resultExit;
        }

        public List<Order> GetHistoricalOrders(int startIndex, int count)
        {
            return null;
        }

        #endregion

        #region 12 Queries

        private string _queryHttpLocker = "queryHttpLocker";

        RateGate _rateGate = new RateGate(1, TimeSpan.FromMilliseconds(100));

        private RateGate GetRateGate()
        {
            return _rateGate;
        }

        private RestClient _restClient;

        private string _restClientBaseUrl;

        private DateTime _ipBannedUntil = DateTime.MinValue;

        private int _lastUsedWeight = 0;

        private DateTime _lastUsedWeightTime = DateTime.MinValue;

        private bool IsIpBanned()
        {
            return DateTime.UtcNow < _ipBannedUntil;
        }

        private void UpdateUsedWeight(IRestResponse response)
        {
            // Binance присылает текущий расход лимита в заголовке X-MBX-USED-WEIGHT-1M

            for (int i = 0; i < response.Headers.Count; i++)
            {
                if (response.Headers[i].Name == "X-MBX-USED-WEIGHT-1M")
                {
                    int weight;

                    if (int.TryParse(Convert.ToString(response.Headers[i].Value), out weight))
                    {
                        _lastUsedWeight = weight;
                        _lastUsedWeightTime = DateTime.UtcNow;
                    }

                    return;
                }
            }
        }

        private void WaitIfWeightNearLimit()
        {
            // жёсткий лимит Aster Futures приходит из exchangeInfo, тормозим заранее от 75%
            // вес в скользящем окне Binance живёт полные 60 секунд: затухание не считаем,
            // иначе недооцениваем окно и долетаем до 429

            if (_lastUsedWeightTime == DateTime.MinValue)
            {
                return;
            }

            double secondsPassed = (DateTime.UtcNow - _lastUsedWeightTime).TotalSeconds;

            if (secondsPassed >= 60)
            {
                return;
            }

            double softLimit = _requestWeightLimitPerMinute * 0.75;

            if (_lastUsedWeight <= softLimit)
            {
                return;
            }

            // ждём до гарантированной очистки окна: запросы под lock'ом, новых ответов не будет

            Thread.Sleep(TimeSpan.FromSeconds(60 - secondsPassed));
        }

        private void TryRegisterIpBan(string response)
        {
            // формат сообщения: "Way too many requests; IP(1.2.3.4) banned until 1786092758447. Please use the websocket..."

            if (string.IsNullOrEmpty(response))
            {
                return;
            }

            int bannedIndex = response.IndexOf("banned until ", StringComparison.Ordinal);

            if (bannedIndex < 0)
            {
                return;
            }

            int start = bannedIndex + "banned until ".Length;
            int end = start;

            while (end < response.Length && char.IsDigit(response[end]))
            {
                end++;
            }

            long banMs;

            if (end == start
                || long.TryParse(response.Substring(start, end - start), out banMs) == false)
            {
                return;
            }

            DateTime banUntil = new DateTime(1970, 1, 1).AddMilliseconds(banMs);

            if (banUntil > _ipBannedUntil)
            {
                _ipBannedUntil = banUntil;

                SendLogMessage("Aster Futures: IP banned until " + _ipBannedUntil.ToString("yyyy.MM.dd HH:mm:ss")
                    + " UTC. REST requests are paused until that time.", LogMessageType.System);
            }
        }

        public string CreateQuery(Method method, string endpoint, Dictionary<string, string> param = null, bool auth = false)
        {
            if (IsIpBanned())
            {
                return null;
            }

            try
            {
                lock (_queryHttpLocker)
                {
                    GetRateGate().WaitToProceed();
                    WaitIfWeightNearLimit();
                    return PerformHttpRequest(method, endpoint, param, auth);
                }
            }
            catch (Exception ex)
            {
                if (ex.Message == "The operation of cancel all open order is done.")
                {
                    return null;
                }

                return HandleHttpRequestException(ex);
            }
        }

        public string CreateQueryNoLock(Method method, string endpoint, Dictionary<string, string> param = null, bool auth = false)
        {
            if (IsIpBanned())
            {
                return null;
            }

            try
            {
                return PerformHttpRequest(method, endpoint, param, auth);
            }
            catch (Exception ex)
            {
                return HandleHttpRequestException(ex);
            }
        }

        private string PerformHttpRequest(Method method, string endpoint, Dictionary<string, string> param = null, bool auth = false)
        {
            string fullUrl = "";

            if (param != null)
            {
                fullUrl += "?";

                foreach (var onePar in param)
                {
                    fullUrl += onePar.Key + onePar.Value;
                }
            }

            if (auth)
            {
                // V3: к параметрам добавляются nonce (микросекунды), user и signer,
                // вся строка подписывается EIP-712 ключом API-кошелька
                string authParams = "nonce=" + GetNonce()
                    + "&user=" + UserAddress
                    + "&signer=" + SignerAddress;

                string message = fullUrl == "" ? authParams : fullUrl.Trim('?') + "&" + authParams;

                fullUrl = "?" + message + "&signature=" + _signer.Sign(message);
            }

            var request = new RestRequest(endpoint + fullUrl, method);
            request.AddHeader("Content-Type", "application/x-www-form-urlencoded");

            string baseUrl = _baseUrl;

            // один RestClient на базовый адрес: keep-alive, без нового TLS-handshake на каждый запрос

            if (_restClient == null
                || _restClientBaseUrl != baseUrl
                || _restClient.Proxy != _myProxy)
            {
                _restClient = new RestClient(baseUrl);
                _restClientBaseUrl = baseUrl;

                if (_myProxy != null)
                {
                    _restClient.Proxy = _myProxy;
                }
            }

            IRestResponse restResponse = _restClient.Execute(request);

            UpdateUsedWeight(restResponse);

            var response = restResponse.Content;

            if (restResponse.StatusCode == (HttpStatusCode)429)
            {
                // превышен лимит без бана: ждём Retry-After, чтобы не получить 418

                DateTime pauseUntil = DateTime.UtcNow.AddSeconds(10);

                for (int i = 0; i < restResponse.Headers.Count; i++)
                {
                    if (restResponse.Headers[i].Name == "Retry-After")
                    {
                        int retrySeconds;

                        if (int.TryParse(Convert.ToString(restResponse.Headers[i].Value), out retrySeconds))
                        {
                            pauseUntil = DateTime.UtcNow.AddSeconds(retrySeconds);
                        }
                    }
                }

                if (pauseUntil > _ipBannedUntil)
                {
                    _ipBannedUntil = pauseUntil;

                    SendLogMessage("Aster Futures: 429 Too Many Requests. REST requests are paused until "
                        + pauseUntil.ToString("yyyy.MM.dd HH:mm:ss") + " UTC", LogMessageType.System);
                }
            }

            if (string.IsNullOrEmpty(response))
            {
                throw new Exception("Empty response, HTTP status " + restResponse.StatusCode + " " + restResponse.ErrorMessage);
            }

            if (response.StartsWith("<!DOCTYPE") || response.StartsWith("<html"))
            {
                throw new Exception(response);
            }

            ErrorMessage error;

            if (TryParseErrorResponse(response, out error))
            {
                TryRegisterIpBan(response);
                throw new Exception(error.msg);
            }

            return response;
        }

        /// <summary>
        /// Ответ-ошибка Aster: объект с полем code, не равным 200 (успех приходит как {"code": 200, "msg": "success"})
        /// </summary>
        private static bool TryParseErrorResponse(string response, out ErrorMessage error)
        {
            error = null;

            if (response[0] != '{' || response.Contains("\"code\"") == false)
            {
                return false;
            }

            try
            {
                JObject obj = JObject.Parse(response);
                JToken codeToken = obj["code"];

                if (codeToken == null || codeToken.Type != JTokenType.Integer)
                {
                    return false;
                }

                int code = codeToken.Value<int>();

                if (code == 200 || code == 0)
                {
                    return false;
                }

                error = new ErrorMessage();
                error.code = code;
                error.msg = obj["msg"] != null ? obj["msg"].ToString() : response;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private string HandleHttpRequestException(Exception ex)
        {
            if (ex.ToString().Contains("This listenKey does not exist"))
            {
                RenewListenKey();
                return null;
            }
            if (ex.ToString().Contains("Unknown order sent"))
            {
                //SendLogMessage(ex.ToString(), LogMessageType.System);
                return null;
            }

            SendLogMessage(ex.ToString(), LogMessageType.Error);
            return null;
        }

        private TimeSpan _serverTimeOffset = TimeSpan.Zero;

        private DateTime _lastServerTimeSync = DateTime.MinValue;

        private object _nonceLocker = new object();

        private long _lastNonce;

        /// <summary>
        /// Nonce в микросекундах по времени сервера. Строго возрастает: Aster помнит только последние 100 nonce
        /// агента, дубликат или значение меньше минимального отвергается ("Nonce Expired").
        /// Окно допустимого времени: ±60 секунд от серверного.
        /// </summary>
        private string GetNonce()
        {
            if (_lastServerTimeSync == DateTime.MinValue
                || _lastServerTimeSync.AddMinutes(5) < DateTime.UtcNow)
            {
                SyncServerTime();
            }

            DateTime serverNow = DateTime.UtcNow + _serverTimeOffset;

            long micro = (serverNow - new DateTime(1970, 1, 1)).Ticks / 10;

            lock (_nonceLocker)
            {
                if (micro <= _lastNonce)
                {
                    micro = _lastNonce + 1;
                }

                _lastNonce = micro;
            }

            return micro.ToString();
        }

        private void SyncServerTime()
        {
            string resTime = CreateQuery(Method.GET, "/fapi/v3/time", null, false);

            if (string.IsNullOrEmpty(resTime))
            {
                return;
            }

            var result = JsonConvert.DeserializeAnonymousType(resTime, new BinanceTime());

            DateTime serverTime = new DateTime(1970, 1, 1).AddMilliseconds(result.serverTime);

            _serverTimeOffset = serverTime - DateTime.UtcNow;
            _lastServerTimeSync = DateTime.UtcNow;
        }

        public void SetLeverage(Security security, decimal leverage) { }

        #endregion

        #region 13 Log

        private void SendLogMessage(string message, LogMessageType type)
        {
            if (LogMessageEvent != null)
            {
                LogMessageEvent(message, type);
            }
        }

        public event Action<string, LogMessageType> LogMessageEvent;

        public event Action<Funding> FundingUpdateEvent { add { } remove { } }

        public event Action<SecurityVolumes> Volume24hUpdateEvent { add { } remove { } }

        #endregion
    }
}
