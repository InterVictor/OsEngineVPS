/*
 *Your rights to use the code are governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 *Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

using OsEngine.Logging;
using OsEngine.OsTrader.Panels;
using OsEngine.OsTrader;
using System;
using System.Collections.Generic;
using System.Threading;
using OsEngine.Entity;
using System.IO;
using OsEngine.OsTrader.Panels.Tab.Internal;
using OsEngine.OsTrader.Panels.Tab;
using OsEngine.Alerts;

namespace OsEngine.Market.Servers
{
    public class ComparePositionsModule
    {
        public ComparePositionsModule(AServer server)
        {
            Server = server;

            Load();

            LoadIgnoredSecurities();

            Thread worker = new Thread(UpdaterThreadWorker);
            worker.IsBackground = true;
            worker.Start();
        }

        public AServer Server;

        public ComparePositionsVerificationPeriod VerificationPeriod
        {
            get
            {
                return _verificationPeriod;
            }
            set
            {
                if (_verificationPeriod == value)
                {
                    return;
                }

                _verificationPeriod = value;
                Save();
            }
        }
        private ComparePositionsVerificationPeriod _verificationPeriod;

        public int TimeDelaySeconds = 20;

        /// <summary>
        /// align robots accounting to the exchange when the exchange position became smaller
        /// (e.g. a vault investor's redemption closed part of the positions). No orders are sent
        /// </summary>
        public bool AlignRobotsToPortfolio
        {
            get
            {
                return _alignRobotsToPortfolio;
            }
            set
            {
                if (_alignRobotsToPortfolio == value)
                {
                    return;
                }

                _alignRobotsToPortfolio = value;
                Save();
            }
        }
        private bool _alignRobotsToPortfolio;

        public List<string> PortfoliosToWatch = new List<string>();

        public void Save()
        {
            try
            {
                using (StreamWriter writer = new StreamWriter(@"Engine\" + Server.ServerNameUnique + @"CompareModule.txt", false))
                {
                    writer.WriteLine(_verificationPeriod + "#" + TimeDelaySeconds + "#" + _alignRobotsToPortfolio);

                    for (int i = 0; i < PortfoliosToWatch.Count; i++)
                    {
                        writer.WriteLine(PortfoliosToWatch[i]);
                    }

                    writer.Close();
                }
            }
            catch
            {
                // ignore
            }
        }

        private void Load()
        {
            if (!File.Exists(@"Engine\" + Server.ServerNameUnique + @"CompareModule.txt"))
            {
                return;
            }
            try
            {
                using (StreamReader reader = new StreamReader(@"Engine\" + Server.ServerNameUnique + @"CompareModule.txt"))
                {
                    string[] firstSaveStr = reader.ReadLine().Split('#');

                    Enum.TryParse(firstSaveStr[0], out _verificationPeriod);

                    if (firstSaveStr.Length > 1
                        && string.IsNullOrEmpty(firstSaveStr[1]) == false)
                    {
                        TimeDelaySeconds = Convert.ToInt32(firstSaveStr[1]);
                    }

                    if (firstSaveStr.Length > 2)
                    {
                        bool.TryParse(firstSaveStr[2], out _alignRobotsToPortfolio);
                    }

                    while (reader.EndOfStream == false)
                    {
                        string portfolio = reader.ReadLine();

                        if (string.IsNullOrEmpty(portfolio) == false)
                        {
                            PortfoliosToWatch.Add(portfolio);
                        }
                    }

                    reader.Close();
                }
            }
            catch
            {
                // ignore
            }
        }

        public List<ComparePositionsPortfolio> ComparePortfolios = new List<ComparePositionsPortfolio>();

        private DateTime _lastCheckTime = DateTime.MinValue;

        private void UpdaterThreadWorker()
        {
            while (true)
            {
                try
                {
                    Thread.Sleep(3000);

                    if (MainWindow.ProccesIsWorked == false)
                    {
                        return;
                    }

                    if (Server.ServerStatus == ServerConnectStatus.Disconnect)
                    {
                        continue;
                    }

                    if (PortfoliosToWatch.Count == 0)
                    {
                        continue;
                    }

                    if (Server.LastStartServerTime.AddMinutes(1) > DateTime.Now)
                    {
                        continue;
                    }

                    int minutesAwait = 1;

                    if (_verificationPeriod == ComparePositionsVerificationPeriod.Min5)
                    {
                        minutesAwait = 5;
                    }
                    else if (_verificationPeriod == ComparePositionsVerificationPeriod.Min10)
                    {
                        minutesAwait = 10;
                    }
                    else if (_verificationPeriod == ComparePositionsVerificationPeriod.Min30)
                    {
                        minutesAwait = 30;
                    }

                    if (_lastCheckTime.AddMinutes(minutesAwait) > DateTime.Now)
                    {
                        continue;
                    }

                    _lastCheckTime = DateTime.Now;

                    // 1 первая проверка. Пока не высылаем ошибку.

                    bool haveErrorInSomePortfolio = false;

                    List<ComparePositionsPortfolio> portfolios = UpdateCompareData();

                    for (int i = 0; portfolios != null && i < portfolios.Count; i++)
                    {
                        for (int j = 0; j < PortfoliosToWatch.Count; j++)
                        {
                            if (PortfoliosToWatch[j] == portfolios[i].PortfolioName)
                            {
                                bool haveError = HaveErrorInPortfolio(portfolios[i], false);

                                if (haveError)
                                {
                                    haveErrorInSomePortfolio = true;
                                }
                            }
                        }
                    }

                    // 2 вторая проверка. Через N секунд. Если и тут ошибка - то высылаем

                    if (haveErrorInSomePortfolio == true)
                    {
                        Thread.Sleep(TimeDelaySeconds * 1000);

                        portfolios = UpdateCompareData();

                        for (int i = 0; portfolios != null && i < portfolios.Count; i++)
                        {
                            for (int j = 0; j < PortfoliosToWatch.Count; j++)
                            {
                                if (PortfoliosToWatch[j] == portfolios[i].PortfolioName)
                                {
                                    bool haveError = HaveErrorInPortfolio(portfolios[i], true);

                                    if (haveError)
                                    {
                                        haveErrorInSomePortfolio = true;

                                        if (_alignRobotsToPortfolio)
                                        {
                                            AlignRobotsInPortfolio(portfolios[i]);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    SendLogMessage(e.ToString(), LogMessageType.Error);
                    Thread.Sleep(10000);
                }
            }
        }

        private bool HaveErrorInPortfolio(ComparePositionsPortfolio portfolio, bool canSendErrorMessage)
        {
            if (portfolio == null)
            {
                return false;
            }

            if (portfolio.CompareSecurities == null
                || portfolio.CompareSecurities.Count == 0)
            {
                return false;
            }

            string message = Server.ServerNameUnique + ". Error on compare securities in robot and portfolio \n";
            bool haveError = false;

            for (int i = 0; i < portfolio.CompareSecurities.Count; i++)
            {
                ComparePositionsSecurity security = portfolio.CompareSecurities[i];

                if (security.Status == ComparePositionsStatus.Normal)
                {
                    continue;
                }

                if (security.IsIgnored == true)
                {
                    continue;
                }

                haveError = true;

                string securityError = "Security: " + security.Security + "\n";
                securityError += "botsLong: " + security.RobotsLong;
                securityError += " botsShort: " + security.RobotsShort;
                securityError += " botsCommon: " + security.RobotsCommon + "\n";
                securityError += "portfolioLong: " + security.PortfolioLong;
                securityError += " portfolioShort: " + security.PortfolioShort;
                securityError += " portfolioCommon: " + security.PortfolioCommon;

                message += securityError;
            }

            if (haveError)
            {
                if (canSendErrorMessage)
                {
                    SendLogMessage(message, LogMessageType.Error);
                    AlertMessageManager.ThrowAlert(null, portfolio.PortfolioName, message);
                }

                return true;
            }

            return false;
        }

        public List<ComparePositionsPortfolio> UpdateCompareData()
        {
            try
            {
                List<ComparePositionsPortfolio> result = new List<ComparePositionsPortfolio>();

                List<string> portfolios = GetPortfolios();

                if (portfolios.Count == 0)
                {
                    return result;
                }

                for (int i = 0; i < portfolios.Count; i++)
                {
                    ComparePositionsPortfolio newPortfolio = new ComparePositionsPortfolio();
                    newPortfolio.PortfolioName = portfolios[i];
                    newPortfolio.CompareSecurities = GetSecuritiesToPortfolio(newPortfolio.PortfolioName);

                    result.Add(newPortfolio);
                }

                return result;

            }
            catch (Exception e)
            {
                SendLogMessage(e.ToString(), LogMessageType.Error);
                return null;
            }
        }

        private List<string> GetPortfolios()
        {
            List<string> result = new List<string>();

            List<Portfolio> portfolios = Server.Portfolios;

            if (portfolios == null ||
                portfolios.Count == 0)
            {
                return result;
            }

            for (int i = 0; i < portfolios.Count; i++)
            {
                result.Add(portfolios[i].Number);
            }

            return result;
        }

        private List<ComparePositionsSecurity> GetSecuritiesToPortfolio(string portfolioName)
        {
            List<ComparePositionsSecurity> result = new List<ComparePositionsSecurity>();

            List<string> securities = GetSecuritiesWithPositions(portfolioName, Server.ServerNameUnique);

            IServerPermission permission = ServerMaster.GetServerPermission(Server.ServerType);

            if (permission != null)
            {
                string[] ignoreNames = permission.ManuallyClosePositionOnBoard_ExceptionPositionNames;

                for (int i = 0; ignoreNames != null && i < ignoreNames.Length; i++)
                {
                    for (int j = 0; j < securities.Count; j++)
                    {
                        if (securities[j] == ignoreNames[i])
                        {
                            securities.RemoveAt(j);
                            break;
                        }
                    }
                }
            }

            for (int i = 0; i < securities.Count; i++)
            {
                ComparePositionsSecurity newSecurity = CompareSecurity(securities[i], portfolioName);

                if (newSecurity.RobotsLong == 0 &&
                    newSecurity.RobotsShort == 0 &&
                    newSecurity.RobotsCommon == 0 &&
                    newSecurity.PortfolioLong == 0 &&
                    newSecurity.PortfolioShort == 0 &&
                    newSecurity.PortfolioCommon == 0)
                {
                    continue;
                }

                for (int j = 0; j < IgnoredSecurities.Count; j++)
                {
                    if (IgnoredSecurities[j].Security == newSecurity.Security)
                    {
                        newSecurity.IsIgnored = IgnoredSecurities[j].IsIgnored;
                    }
                }

                result.Add(newSecurity);
            }

            return result;
        }

        private ComparePositionsSecurity CompareSecurity(string securityName, string portfolioName)
        {
            ComparePositionsSecurity newSecurity = new ComparePositionsSecurity();
            newSecurity.Security = securityName;

            // 1 считаем позиции по роботам

            if (OsTraderMaster.Master == null)
            {
                return newSecurity;
            }

            List<BotPanel> bots = OsTraderMaster.Master.PanelsArray;

            List<Position> openPositions = new List<Position>();

            for (int i = 0; i < bots.Count; i++)
            {
                List<Position> curPositions = bots[i].OpenPositions;

                if (curPositions == null
                    || curPositions.Count == 0)
                {
                    continue;
                }

                for (int j = 0; j < curPositions.Count; j++)
                {
                    string pName = curPositions[j].PortfolioName;

                    if (string.IsNullOrEmpty(pName))
                    {
                        continue;
                    }

                    if (curPositions[j].SecurityName != securityName)
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(curPositions[j].ServerName) == false
                        && curPositions[j].ServerName.Contains(Server.ServerNameUnique) == false)
                    {
                        continue;
                    }

                    if (pName == portfolioName
                        || portfolioName.Contains(pName))
                    {
                        openPositions.Add(curPositions[j]);
                    }
                }
            }

            decimal botsLongPoses = 0;
            decimal botsShortPoses = 0;

            for (int i = 0; i < openPositions.Count; i++)
            {
                if (openPositions[i].OpenVolume == 0)
                {
                    continue;
                }

                if (openPositions[i].Direction == Side.Buy)
                {
                    botsLongPoses += openPositions[i].OpenVolume;
                }
                else //if (openPositions[i].Direction == Side.Sell)
                {
                    botsShortPoses -= openPositions[i].OpenVolume;
                }
            }

            newSecurity.RobotsLong = botsLongPoses;
            newSecurity.RobotsShort = botsShortPoses;
            newSecurity.RobotsCommon = botsLongPoses - Math.Abs(botsShortPoses);

            // 2 считаем позиции по портфелям

            Portfolio myPortfolio = Server.GetPortfolioForName(portfolioName);

            decimal portfolioLongPoses = 0;
            decimal portfolioShortPoses = 0;
            decimal portfolioCommon = 0;

            if (myPortfolio != null)
            {
                List<PositionOnBoard> marketPositions = myPortfolio.GetPositionOnBoard();

                for (int i = 0; marketPositions != null && i < marketPositions.Count; i++)
                {
                    string curSecurity = marketPositions[i].SecurityNameCode;

                    if (curSecurity == securityName)
                    {
                        portfolioCommon = marketPositions[i].ValueCurrent;
                    }
                    else if (curSecurity.Replace("_SHORT", "") == securityName ||
                        curSecurity.Replace("_Short", "") == securityName)
                    {
                        portfolioShortPoses = marketPositions[i].ValueCurrent;
                    }
                    else if (curSecurity.Replace("_LONG", "") == securityName ||
                        curSecurity.Replace("_Long", "") == securityName)
                    {
                        portfolioLongPoses = marketPositions[i].ValueCurrent;
                    }
                    else if (curSecurity.Replace("_BOTH", "") == securityName ||
                         curSecurity.Replace("_Both", "") == securityName)
                    {
                        portfolioCommon = marketPositions[i].ValueCurrent;
                    }
                }

                newSecurity.PortfolioLong = portfolioLongPoses;
                newSecurity.PortfolioShort = portfolioShortPoses;
                newSecurity.PortfolioCommon = portfolioCommon;
            }

            // 3 сравниваем. Устанавливаем статусы

            if (newSecurity.PortfolioLong != 0
                || newSecurity.PortfolioShort != 0)
            { // биржа имеет внутри режим хеджирования, сверяем позиции учитывая это
                if (newSecurity.PortfolioShort != newSecurity.RobotsShort
                    || newSecurity.PortfolioLong != newSecurity.RobotsLong)
                {
                    newSecurity.Status = ComparePositionsStatus.Error;
                }
            }
            else
            {
                if (newSecurity.PortfolioCommon != newSecurity.RobotsCommon
                    || newSecurity.PortfolioCommon != newSecurity.RobotsCommon)
                {
                    newSecurity.Status = ComparePositionsStatus.Error;
                }
            }

            return newSecurity;
        }

        private List<string> GetSecuritiesWithPositions(string portfolioName, string serverName)
        {
            List<string> result = new List<string>();

            // 1 берём бумаги по которым есть позиции у роботов

            List<Position> botsPositions = GetPositionsInPortfolioByRobots(portfolioName, serverName);

            for (int i = 0; i < botsPositions.Count; i++)
            {
                bool isInArray = false;

                for (int j = 0; j < result.Count; j++)
                {
                    if (result[j] == botsPositions[i].SecurityName)
                    {
                        isInArray = true;
                    }
                }

                if (isInArray == false)
                {
                    result.Add(botsPositions[i].SecurityName);
                }
            }

            // 2 берём бумаги по которым есть позиции на бирже

            Portfolio myPortfolio = Server.GetPortfolioForName(portfolioName);

            if (myPortfolio != null)
            {
                List<PositionOnBoard> marketPositions = myPortfolio.GetPositionOnBoard();

                for (int i = 0; marketPositions != null && i < marketPositions.Count; i++)
                {
                    string curSecurity = marketPositions[i].SecurityNameCode;

                    curSecurity = curSecurity.Replace("_SHORT", "");
                    curSecurity = curSecurity.Replace("_Short", "");
                    curSecurity = curSecurity.Replace("_LONG", "");
                    curSecurity = curSecurity.Replace("_Long", "");
                    curSecurity = curSecurity.Replace("_Both", "");
                    curSecurity = curSecurity.Replace("_BOTH", "");

                    bool isInArray = false;

                    for (int j = 0; j < result.Count; j++)
                    {
                        if (result[j] == curSecurity)
                        {
                            isInArray = true;
                        }
                    }

                    if (isInArray == false)
                    {
                        result.Add(curSecurity);
                    }
                }
            }

            return result;
        }

        private List<Position> GetPositionsInPortfolioByRobots(string portfolioName, string serverName)
        {
            List<Position> openPositions = new List<Position>();

            if (OsTraderMaster.Master == null)
            {
                return openPositions;
            }

            List<BotPanel> bots = OsTraderMaster.Master.PanelsArray;

            if (bots == null)
            {
                return openPositions;
            }

            for (int i = 0; i < bots.Count; i++)
            {
                if (bots[i] == null)
                {
                    continue;
                }

                List<Position> curPositions = bots[i].OpenPositions;

                if (curPositions == null)
                {
                    continue;
                }

                for (int j = 0; j < curPositions.Count; j++)
                {
                    if (curPositions[j] == null)
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(curPositions[j].ServerName) == true)
                    {
                        continue;
                    }

                    if (curPositions[j].ServerName.Contains(serverName) == false)
                    {
                        continue;
                    }

                    string pName = curPositions[j].PortfolioName;

                    if (string.IsNullOrEmpty(pName) == false
                        &&
                        (pName == portfolioName
                        || portfolioName.Contains(pName))
                        )
                    {
                        openPositions.Add(curPositions[j]);
                    }
                }
            }

            return openPositions;
        }

        #region Ignored securities selected by the user

        public List<ComparePositionsSecurity> IgnoredSecurities = new List<ComparePositionsSecurity>();

        public void SaveIgnoredSecurities()
        {
            try
            {
                using (StreamWriter writer = new StreamWriter(@"Engine\" + Server.ServerNameUnique + @"CompareModule_IgnoreSec.txt", false))
                {
                    for (int i = 0; i < IgnoredSecurities.Count; i++)
                    {
                        writer.WriteLine(IgnoredSecurities[i].GetSaveString());
                    }

                    writer.Close();
                }
            }
            catch
            {
                // ignore
            }
        }

        public void LoadIgnoredSecurities()
        {
            if (!File.Exists(@"Engine\" + Server.ServerNameUnique + @"CompareModule_IgnoreSec.txt"))
            {
                return;
            }

            try
            {
                using (StreamReader reader = new StreamReader(@"Engine\" + Server.ServerNameUnique + @"CompareModule_IgnoreSec.txt"))
                {
                    while (reader.EndOfStream == false)
                    {
                        string sec = reader.ReadLine();

                        if (string.IsNullOrEmpty(sec) == true)
                        {
                            continue;
                        }

                        ComparePositionsSecurity newCompareSecurity = new ComparePositionsSecurity();
                        newCompareSecurity.LoadFromString(sec);
                        IgnoredSecurities.Add(newCompareSecurity);
                    }

                    reader.Close();
                }
            }
            catch
            {
                // ignore
            }
        }

        #endregion

        #region Positions synchronization

        private readonly PositionCreator _dealCreator = new PositionCreator();

        /// <summary>
        /// market orders that align the portfolio to robots accounting.
        /// The exchange in hedge mode (long / short are separate rows, there is no net row) is compared by sides,
        /// like the status in CompareSecurity; otherwise by the net position
        /// </summary>
        public List<ComparePositionsSyncOrder> GetSyncOrders(ComparePositionsSecurity security)
        {
            List<ComparePositionsSyncOrder> result = new List<ComparePositionsSyncOrder>();

            Security sec = Server.GetSecurityForName(security.Security, string.Empty);
            int decimals = sec != null ? sec.DecimalsVolume : 8;

            if (security.PortfolioLong != 0 || security.PortfolioShort != 0)
            {
                decimal longDiff = Math.Round(security.RobotsLong - security.PortfolioLong, decimals);
                decimal shortDiff = Math.Round(Math.Abs(security.RobotsShort) - Math.Abs(security.PortfolioShort), decimals);

                if (longDiff > 0)
                {
                    result.Add(new ComparePositionsSyncOrder(Side.Buy, longDiff, OrderPositionConditionType.Open));
                }
                else if (longDiff < 0)
                {
                    result.Add(new ComparePositionsSyncOrder(Side.Sell, -longDiff, OrderPositionConditionType.Close));
                }

                if (shortDiff > 0)
                {
                    result.Add(new ComparePositionsSyncOrder(Side.Sell, shortDiff, OrderPositionConditionType.Open));
                }
                else if (shortDiff < 0)
                {
                    result.Add(new ComparePositionsSyncOrder(Side.Buy, -shortDiff, OrderPositionConditionType.Close));
                }

                return result;
            }

            decimal difference = Math.Round(security.RobotsCommon - security.PortfolioCommon, decimals);

            if (difference != 0)
            {
                result.Add(new ComparePositionsSyncOrder(
                    difference > 0 ? Side.Buy : Side.Sell,
                    Math.Abs(difference),
                    GetConditionType(difference, security.PortfolioCommon)));
            }

            return result;
        }

        /// <summary>
        /// leaves only the orders that reduce the exchange position, each not larger than the exchange volume of that side
        /// (a net order that would flip the position is cut to the exchange volume)
        /// </summary>
        private List<ComparePositionsSyncOrder> LimitToClosing(List<ComparePositionsSyncOrder> orders, ComparePositionsSecurity security)
        {
            List<ComparePositionsSyncOrder> result = new List<ComparePositionsSyncOrder>();
            bool hedge = security.PortfolioLong != 0 || security.PortfolioShort != 0;

            for (int i = 0; i < orders.Count; i++)
            {
                ComparePositionsSyncOrder order = orders[i];

                if (order.Condition != OrderPositionConditionType.Close)
                {
                    continue;
                }

                decimal exchangeVolume;

                if (hedge)
                {
                    // Sell Close reduces the long, Buy Close reduces the short
                    exchangeVolume = order.Side == Side.Sell ? Math.Abs(security.PortfolioLong) : Math.Abs(security.PortfolioShort);
                }
                else
                {
                    exchangeVolume = Math.Abs(security.PortfolioCommon);
                }

                decimal volume = Math.Min(order.Volume, exchangeVolume);

                if (volume > 0)
                {
                    result.Add(new ComparePositionsSyncOrder(order.Side, volume, order.Condition));
                }
            }

            return result;
        }

        public List<ComparePositionsSecurity> GetOutOfSyncSecurities(string portfolioName)
        {
            List<ComparePositionsSecurity> result = new List<ComparePositionsSecurity>();
            List<ComparePositionsSecurity> securities = GetSecuritiesToPortfolio(portfolioName);

            for (int i = 0; i < securities.Count; i++)
            {
                if (securities[i].Status == ComparePositionsStatus.Error
                    && securities[i].IsIgnored == false)
                {
                    result.Add(securities[i]);
                }
            }

            return result;
        }

        public int SynchronizePortfolio(string portfolioName)
        {
            int sentCount = 0;
            List<ComparePositionsSecurity> outOfSync = GetOutOfSyncSecurities(portfolioName);

            for (int i = 0; i < outOfSync.Count; i++)
            {
                if (SendSynchronizationOrder(portfolioName, outOfSync[i]))
                {
                    sentCount++;
                }
            }

            return sentCount;
        }

        /// <param name="closeOnly">
        /// only orders that reduce the exchange position (Condition Close) and never more than the exchange has;
        /// missing positions are not opened. Used by the automatic alignment
        /// </param>
        public bool SynchronizeSecurity(string portfolioName, string securityName, bool closeOnly = false)
        {
            List<ComparePositionsSecurity> securities = GetSecuritiesToPortfolio(portfolioName);

            for (int i = 0; i < securities.Count; i++)
            {
                if (securities[i].Security == securityName)
                {
                    return SendSynchronizationOrder(portfolioName, securities[i], closeOnly);
                }
            }

            SendLogMessage("Synchronization canceled. Security " + securityName + " not found in compare list", LogMessageType.Error);
            return false;
        }

        private bool SendSynchronizationOrder(string portfolioName, ComparePositionsSecurity security, bool closeOnly = false)
        {
            try
            {
                if (Server.ServerStatus != ServerConnectStatus.Connect)
                {
                    SendLogMessage("Synchronization canceled. Server is not connected.", LogMessageType.Error);
                    return false;
                }

                Security sec = Server.GetSecurityForName(security.Security, string.Empty);

                if (sec == null)
                {
                    SendLogMessage("Synchronization canceled. Security " + security.Security + " not found on the server", LogMessageType.Error);
                    return false;
                }

                List<ComparePositionsSyncOrder> syncOrders = GetSyncOrders(security);

                if (closeOnly)
                {
                    syncOrders = LimitToClosing(syncOrders, security);
                }

                if (syncOrders.Count == 0)
                {
                    SendLogMessage("Synchronization skipped. Nothing to trade after rounding. Security " + security.Security, LogMessageType.System);
                    return false;
                }

                for (int i = 0; i < syncOrders.Count; i++)
                {
                    ComparePositionsSyncOrder syncOrder = syncOrders[i];

                    Order order = _dealCreator.CreateOrder(
                        sec, syncOrder.Side, 0, syncOrder.Volume,
                        OrderPriceType.Market, TimeSpan.FromSeconds(60),
                        StartProgram.IsOsTrader, syncOrder.Condition,
                        OrderTypeTime.GTC, Server.ServerNameUnique, false, 0);

                    order.PortfolioNumber = portfolioName;

                    Server.ExecuteOrder(order);

                    SendLogMessage(
                        "Synchronization order sent. Security " + security.Security +
                        ", direction " + syncOrder.Side + ", " + syncOrder.Condition + ", volume " + syncOrder.Volume +
                        ", robots long " + security.RobotsLong + " short " + security.RobotsShort + " common " + security.RobotsCommon +
                        ", portfolio long " + security.PortfolioLong + " short " + security.PortfolioShort + " common " + security.PortfolioCommon,
                        LogMessageType.System);
                }

                return true;
            }
            catch (Exception error)
            {
                SendLogMessage(error.ToString(), LogMessageType.Error);
                return false;
            }
        }

        private OrderPositionConditionType GetConditionType(decimal volumeOrder, decimal volumeInPortfolio)
        {
            if (volumeInPortfolio == 0)
            {
                return OrderPositionConditionType.Open;
            }

            if (volumeOrder > 0 && volumeInPortfolio > 0)
            {
                return OrderPositionConditionType.Open;
            }

            if (volumeOrder > 0 && volumeInPortfolio < 0)
            {
                return OrderPositionConditionType.Close;
            }

            if (volumeOrder < 0 && volumeInPortfolio < 0)
            {
                return OrderPositionConditionType.Open;
            }

            if (volumeOrder < 0 && volumeInPortfolio > 0)
            {
                return OrderPositionConditionType.Close;
            }

            return OrderPositionConditionType.Close;
        }

        #endregion

        #region Align robots to the exchange

        // Обратное направление к синхронизации выше: учёт роботов приводится к бирже, ордера не отправляются.
        // Нужно, когда позицию на бирже уменьшил не робот: например, вывод вкладчика из хранилища (vault) Aster
        // с Auto Close on Redeem закрывает долю всех позиций. Уменьшаем только в сторону биржи и только при
        // той же стороне: если на бирже больше или позиция обратная - это не вывод, а сбой, его оставляем на человека.

        private void AlignRobotsInPortfolio(ComparePositionsPortfolio portfolio)
        {
            // защита от пустого портфеля (сбой запроса, переподключение): на бирже нет ни одной позиции,
            // а у роботов позиции по нескольким бумагам - не «закрываем» всё, а зовём человека
            int robotsSecurities = 0;
            bool exchangeHasAny = false;

            for (int i = 0; i < portfolio.CompareSecurities.Count; i++)
            {
                ComparePositionsSecurity s = portfolio.CompareSecurities[i];

                if (s.RobotsLong != 0 || s.RobotsShort != 0)
                {
                    robotsSecurities++;
                }

                if (s.PortfolioLong != 0 || s.PortfolioShort != 0 || s.PortfolioCommon != 0)
                {
                    exchangeHasAny = true;
                }
            }

            if (exchangeHasAny == false && robotsSecurities > 1)
            {
                string message = Server.ServerNameUnique + ". Align skipped: the exchange shows no positions at all, robots hold " +
                    robotsSecurities + " securities. Check the portfolio manually";
                SendLogMessage(message, LogMessageType.Error);
                AlertMessageManager.ThrowAlert(null, "ComparePositions", message);
                return;
            }

            for (int i = 0; i < portfolio.CompareSecurities.Count; i++)
            {
                ComparePositionsSecurity security = portfolio.CompareSecurities[i];

                if (security.Status != ComparePositionsStatus.Error
                    || security.IsIgnored)
                {
                    continue;
                }

                try
                {
                    AlignRobotsInSecurity(portfolio.PortfolioName, security);
                }
                catch (Exception error)
                {
                    SendLogMessage(error.ToString(), LogMessageType.Error);
                }
            }
        }

        private void AlignRobotsInSecurity(string portfolioName, ComparePositionsSecurity security)
        {
            List<Position> positions = GetRobotsPositionsToSecurity(portfolioName, security.Security);

            if (positions.Count == 0)
            {
                return;
            }

            // по бумаге идёт работа робота (вход, выход, заявка в пути) - не вмешиваемся, сверим в следующий раз
            for (int i = 0; i < positions.Count; i++)
            {
                if (positions[i].State != PositionStateType.Open
                    || positions[i].OpenActive
                    || positions[i].CloseActive)
                {
                    SendLogMessage("Align skipped. Security " + security.Security +
                        " has robot orders in progress, position " + positions[i].Number, LogMessageType.System);
                    return;
                }
            }

            bool hedgeOnExchange = security.PortfolioLong != 0 || security.PortfolioShort != 0;

            decimal targetLong;
            decimal targetShort;

            if (hedgeOnExchange)
            {
                targetLong = security.PortfolioLong;
                targetShort = security.PortfolioShort;
            }
            else
            {
                if (security.RobotsLong != 0 && security.RobotsShort != 0
                    && security.PortfolioCommon != 0)
                { // на бирже одна нетто-позиция, у роботов обе стороны - какую уменьшать, не определить
                    SendLogMessage("Align skipped. Security " + security.Security +
                        ": robots hold both sides and the exchange has a net position", LogMessageType.Error);
                    return;
                }

                targetLong = security.PortfolioCommon > 0 ? security.PortfolioCommon : 0;
                targetShort = security.PortfolioCommon < 0 ? security.PortfolioCommon : 0;

                if (security.PortfolioCommon > 0 && security.RobotsLong == 0
                    || security.PortfolioCommon < 0 && security.RobotsShort == 0)
                { // на бирже позиция стороны, которой у роботов нет
                    SendLogMessage("Align skipped. Security " + security.Security +
                        ": exchange position side differs from robots", LogMessageType.Error);
                    return;
                }
            }

            // лонг: у роботов RobotsLong > 0, на бирже меньше
            if (security.RobotsLong > 0
                && targetLong >= 0
                && targetLong < security.RobotsLong)
            {
                ReducePositions(positions, Side.Buy, security.RobotsLong - targetLong, security);
            }

            // шорт: объёмы отрицательные, на бирже по модулю меньше
            if (security.RobotsShort < 0
                && targetShort <= 0
                && Math.Abs(targetShort) < Math.Abs(security.RobotsShort))
            {
                ReducePositions(positions, Side.Sell, Math.Abs(security.RobotsShort) - Math.Abs(targetShort), security);
            }
        }

        private List<Position> GetRobotsPositionsToSecurity(string portfolioName, string securityName)
        {
            List<Position> result = new List<Position>();
            List<Position> all = GetPositionsInPortfolioByRobots(portfolioName, Server.ServerNameUnique);

            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].SecurityName == securityName
                    && all[i].OpenVolume != 0)
                {
                    result.Add(all[i]);
                }
            }

            return result;
        }

        private void ReducePositions(List<Position> allPositions, Side side, decimal deficit, ComparePositionsSecurity security)
        {
            List<Position> positions = allPositions.FindAll(p => p.Direction == side);

            decimal robotsVolume = 0;

            for (int i = 0; i < positions.Count; i++)
            {
                robotsVolume += positions[i].OpenVolume;
            }

            if (robotsVolume <= 0 || deficit <= 0)
            {
                return;
            }

            if (deficit > robotsVolume)
            {
                deficit = robotsVolume;
            }

            Security sec = Server.GetSecurityForName(security.Security, string.Empty);
            int decimals = sec != null ? sec.DecimalsVolume : 8;

            // делим недостачу между позициями пропорционально объёму, остаток округления - самой крупной
            decimal[] pieces = new decimal[positions.Count];
            decimal distributed = 0;
            int largest = 0;

            for (int i = 0; i < positions.Count; i++)
            {
                if (positions[i].OpenVolume > positions[largest].OpenVolume)
                {
                    largest = i;
                }

                pieces[i] = RoundDown(deficit * positions[i].OpenVolume / robotsVolume, decimals);
                distributed += pieces[i];
            }

            pieces[largest] = Math.Min(positions[largest].OpenVolume, pieces[largest] + (deficit - distributed));

            for (int i = 0; i < positions.Count; i++)
            {
                if (pieces[i] <= 0)
                {
                    continue;
                }

                CloseVirtually(positions[i], pieces[i]);
            }

            string message = Server.ServerNameUnique + ". Robots aligned to the exchange. Security " + security.Security +
                ", side " + side + ", reduced by " + deficit +
                ", robots long " + security.RobotsLong + " short " + security.RobotsShort +
                ", exchange long " + security.PortfolioLong + " short " + security.PortfolioShort + " common " + security.PortfolioCommon;

            SendLogMessage(message, LogMessageType.System);
            AlertMessageManager.ThrowAlert(null, "ComparePositions", message);
        }

        private static decimal RoundDown(decimal value, int decimals)
        {
            decimal factor = 1;

            for (int i = 0; i < decimals; i++)
            {
                factor *= 10;
            }

            return Math.Floor(value * factor) / factor;
        }

        private void CloseVirtually(Position position, decimal volume)
        {
            Journal.Journal journal = null;
            BotTabSimple tab = null;

            FindJournalAndTab(position, out journal, out tab);

            if (journal == null)
            {
                SendLogMessage("Align canceled. Journal not found for position " + position.Number, LogMessageType.Error);
                return;
            }

            // цена «закрытия» - лучшая цена стакана со стороны выхода; реальную цену, по которой биржа
            // закрыла долю при выводе, терминал не знает
            decimal price = 0;

            if (tab != null)
            {
                price = position.Direction == Side.Buy ? tab.PriceBestBid : tab.PriceBestAsk;

                if (price == 0)
                {
                    price = tab.PriceCenterMarketDepth;
                }
            }

            if (price == 0)
            {
                price = position.EntryPrice;
                SendLogMessage("Align: no market price for " + position.SecurityName + ", entry price used", LogMessageType.System);
            }

            DateTime time = Server.ServerTime != DateTime.MinValue ? Server.ServerTime : DateTime.Now;
            int numberUser = NumberGen.GetNumberOrder(StartProgram.IsOsTrader);

            Order order = new Order();
            order.NumberUser = numberUser;
            order.NumberMarket = "align" + numberUser;
            order.SecurityNameCode = position.SecurityName;
            order.Side = position.Direction == Side.Buy ? Side.Sell : Side.Buy;
            order.Volume = volume;
            order.Price = price;
            order.TypeOrder = OrderPriceType.Market;
            order.PositionConditionType = OrderPositionConditionType.Close;
            order.PortfolioNumber = position.PortfolioName;
            order.ServerType = Server.ServerType;
            order.ServerName = Server.ServerNameUnique;
            order.TimeCreate = time;
            order.TimeCallBack = time;
            order.State = OrderStateType.Active;
            order.Comment = "ExchangeAlign";

            bool fullClose = volume >= position.OpenVolume;

            if (fullClose)
            {
                position.SignalTypeClose = "ExchangeAlign";
            }

            position.AddNewCloseOrder(order);

            MyTrade trade = new MyTrade();
            trade.SecurityNameCode = position.SecurityName;
            trade.Side = order.Side;
            trade.Volume = volume;
            trade.Price = price;
            trade.Time = time;
            trade.NumberOrderParent = order.NumberMarket;
            trade.NumberTrade = "align" + numberUser;
            trade.NumberPosition = position.Number.ToString();

            // через журнал: он пересчитает состояние позиции, известит робота и сохранит
            journal.SetNewMyTrade(trade);

            SendLogMessage("Align: position " + position.Number + " " + position.SecurityName +
                " reduced by " + volume + " at " + price + (fullClose ? ", closed" : ", open volume " + position.OpenVolume),
                LogMessageType.System);
        }

        private void FindJournalAndTab(Position position, out Journal.Journal journal, out BotTabSimple tab)
        {
            journal = null;
            tab = null;

            if (OsTraderMaster.Master == null)
            {
                return;
            }

            List<BotPanel> bots = OsTraderMaster.Master.PanelsArray;

            for (int i = 0; bots != null && i < bots.Count; i++)
            {
                if (bots[i] == null)
                {
                    continue;
                }

                List<BotTabSimple> tabs = new List<BotTabSimple>(bots[i].TabsSimple);
                List<BotTabScreener> screeners = bots[i].TabsScreener;

                for (int s = 0; screeners != null && s < screeners.Count; s++)
                {
                    if (screeners[s] != null && screeners[s].Tabs != null)
                    {
                        tabs.AddRange(screeners[s].Tabs);
                    }
                }

                for (int t = 0; t < tabs.Count; t++)
                {
                    if (tabs[t] == null || tabs[t]._journal == null)
                    {
                        continue;
                    }

                    List<Position> open = tabs[t]._journal.OpenPositions;

                    if (open != null && open.Contains(position))
                    {
                        journal = tabs[t]._journal;
                        tab = tabs[t];
                        return;
                    }
                }
            }
        }

        #endregion

        #region Log

        /// <summary>
        /// add a new message in the log
        /// </summary>
        private void SendLogMessage(string message, LogMessageType type)
        {
            string messageUpdated = "ComparePositionsModule: " + message;

            LogMessageEvent?.Invoke(messageUpdated, type);
        }

        /// <summary>
        /// outgoing messages for the log event
        /// </summary>
        public event Action<string, LogMessageType> LogMessageEvent;

        #endregion
    }

    public class ComparePositionsPortfolio
    {
        public string PortfolioName;

        public List<ComparePositionsSecurity> CompareSecurities = new List<ComparePositionsSecurity>();

    }

    public class ComparePositionsSyncOrder
    {
        public ComparePositionsSyncOrder(Side side, decimal volume, OrderPositionConditionType condition)
        {
            Side = side;
            Volume = volume;
            Condition = condition;
        }

        public Side Side;

        public decimal Volume;

        public OrderPositionConditionType Condition;
    }

    public class ComparePositionsSecurity
    {
        public ComparePositionsStatus Status;

        public string Security;

        public decimal RobotsLong;

        public decimal RobotsShort;

        public decimal RobotsCommon;

        public decimal PortfolioLong;

        public decimal PortfolioShort;

        public decimal PortfolioCommon;

        public bool IsIgnored;

        public string GetSaveString()
        {
            string result = "";

            result += Security + "%";
            result += IsIgnored + "%";

            return result;
        }

        public void LoadFromString(string str)
        {
            string[] array = str.Split('%');

            Security = array[0];
            IsIgnored = Convert.ToBoolean(array[1]);
        }
    }

    public enum ComparePositionsStatus
    {
        Normal,

        Error
    }

    public enum ComparePositionsVerificationPeriod
    {
        Min5,
        Min1,
        Min10,
        Min30
    }
}
