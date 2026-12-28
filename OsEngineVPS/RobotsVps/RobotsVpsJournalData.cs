using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using OsEngine.Entity;
using OsEngine.Journal;
using OsEngine.MCP.Client;

namespace OsEngine.OsTrader.Gui.RobotsVps
{
    // Builds the same List<BotPanelJournal> that OsTraderMaster.ShowCommunityJournal / BotPanel.ShowJournal
    // pass to JournalUi2, but from the VPS: bot_journal_get_panels returns every position in its native
    // save format, and each one is rebuilt here into a real Position via SetDealFromString. The journal
    // windows (verbatim JournalUi2 clones) then render it with the parent's own code, unchanged.
    internal static class RobotsVpsJournalData
    {
        private sealed class RemoteTab
        {
            public int TabNum;
            public string TabName;
            public List<Position> Positions = new List<Position>();
        }

        private sealed class RemoteBot
        {
            public string BotName;
            public string BotClass;
            public List<RemoteTab> Tabs = new List<RemoteTab>();
        }

        // botName == null -> all robots (community journal).
        // tabName: only the journal of that tab — BotTabScreener.ShowJournal (one security of a screener), where the
        // panel is named after the tab as in the parent.
        public static async Task<List<BotPanelJournal>> LoadAsync(RemoteMcpClient client, string botName, string tabName = null)
        {
            List<RemoteBot> bots = await FetchAsync(client, botName).ConfigureAwait(true);
            List<BotPanelJournal> panels = new List<BotPanelJournal>();

            foreach (RemoteBot bot in bots)
            {
                BotPanelJournal panel = new BotPanelJournal();
                panel.BotName = tabName ?? bot.BotName;
                panel.BotClass = bot.BotClass;
                panel._Tabs = new List<BotTabJournal>();

                foreach (RemoteTab tab in bot.Tabs)
                {
                    if (tabName != null && tab.TabName != tabName)
                    {
                        continue;
                    }

                    // IsOsOptimizer: PositionController neither loads from nor saves to local disk in this mode,
                    // so this journal is a pure in-memory copy of the remote one.
                    Journal.Journal journal = new Journal.Journal("RobotsVps_" + bot.BotName + "_" + tab.TabNum, StartProgram.IsOsOptimizer);
                    FillJournal(journal, tab.Positions);
                    panel._Tabs.Add(new BotTabJournal { TabNum = tab.TabNum, Journal = journal });
                }

                panels.Add(panel);
            }

            return panels;
        }

        // Re-reads positions from the VPS into the journals the window already holds, so the parent's own
        // Reload button / auto-reload (both just call RePaint, which re-reads Journal.AllPosition) show fresh
        // data. Like the parent, the set of robots and tabs stays as it was when the window was opened.
        // tabName: the panels came from LoadAsync(client, botName, tabName) and are named after the tab
        public static async Task RefreshAsync(RemoteMcpClient client, string botName, List<BotPanelJournal> panels, string tabName = null)
        {
            if (client == null || !client.IsConnected || panels == null)
            {
                return;
            }

            List<RemoteBot> bots = await FetchAsync(client, botName).ConfigureAwait(true);

            foreach (BotPanelJournal panel in panels)
            {
                RemoteBot bot = bots.Find(b => b.BotName == (tabName != null ? botName : panel.BotName));

                if (bot == null || panel._Tabs == null)
                {
                    continue;
                }

                foreach (BotTabJournal tab in panel._Tabs)
                {
                    RemoteTab remoteTab = bot.Tabs.Find(t => t.TabNum == tab.TabNum);

                    if (remoteTab == null || tab.Journal == null)
                    {
                        continue;
                    }

                    tab.Journal.Clear();
                    FillJournal(tab.Journal, remoteTab.Positions);
                }
            }
        }

        // The window has already removed the position from its local copy (as the parent does); mirror that
        // on the VPS. On failure the next reload brings the position back, so the user sees it wasn't deleted.
        // Удаление нескольких позиций (выделение, "удалить все") окно вызывает подряд без ожидания: раньше это были
        // сотни одновременных запросов через SSH-туннель, часть падала с "An error occurred while sending the
        // request", и на каждую ошибку всплывало окно. Теперь запросы идут по одному, сбой сети повторяется
        // до трёх раз, а об оставшихся ошибках - одно сообщение, когда очередь удалений опустеет.
        private static readonly System.Threading.SemaphoreSlim _deleteLock = new System.Threading.SemaphoreSlim(1, 1);
        private static readonly object _deleteStateLock = new object();
        private static int _deletePending;
        private static readonly List<int> _deleteFailed = new List<int>();
        private static string _deleteLastError = string.Empty;

        public static async void DeleteOnServer(RemoteMcpClient client, string botName, int tabNum, int positionNumber)
        {
            if (tabNum >= ArchiveTabBase)
            {
                System.Windows.MessageBox.Show("Роботы.VPS: позиция " + positionNumber + " из архива Universe (бумага уже убрана из скринера) — на сервере не удаляется.",
                    "VPS", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                return;
            }

            lock (_deleteStateLock)
            {
                _deletePending++;
            }

            string error = null;

            await _deleteLock.WaitAsync().ConfigureAwait(true);

            try
            {
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        await client.CallToolAsync("bot_journal_delete_position",
                            new { bot_name = botName, tab_num = tabNum, position_number = positionNumber }).ConfigureAwait(true);
                        error = null;
                        break;
                    }
                    catch (System.Net.Http.HttpRequestException ex) when (attempt < 3)
                    {
                        // сеть / туннель: подождать и повторить
                        error = ex.Message;
                        await Task.Delay(1000 * attempt).ConfigureAwait(true);
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                        break;
                    }
                }
            }
            finally
            {
                _deleteLock.Release();
            }

            List<int> failed = null;
            string lastError = null;

            lock (_deleteStateLock)
            {
                _deletePending--;

                if (error != null)
                {
                    _deleteFailed.Add(positionNumber);
                    _deleteLastError = error;
                }

                if (_deletePending == 0 && _deleteFailed.Count > 0)
                {
                    failed = new List<int>(_deleteFailed);
                    lastError = _deleteLastError;
                    _deleteFailed.Clear();
                }
            }

            if (failed != null)
            {
                string numbers = string.Join(", ", failed.Take(20)) + (failed.Count > 20 ? " и ещё " + (failed.Count - 20) : "");
                System.Windows.MessageBox.Show("Роботы.VPS: не удалось удалить на сервере позиций: " + failed.Count + " (" + numbers + "): "
                    + lastError + "\nПосле обновления журнала они вернутся; удаление можно повторить.",
                    "VPS", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }

        private static void FillJournal(Journal.Journal journal, List<Position> positions)
        {
            foreach (Position position in positions)
            {
                // SetNewDeal overwrites the position's commission with the journal's own settings,
                // so hand it the position's values first to keep them as they are on the server.
                journal.CommissionType = position.CommissionType;
                journal.CommissionValue = position.CommissionValue;
                journal.SetNewDeal(position);
            }
        }

        private static async Task<List<RemoteBot>> FetchAsync(RemoteMcpClient client, string botName)
        {
            object args = botName == null ? null : new { bot_name = botName };
            JsonElement response = await client.CallToolAsync("bot_journal_get_panels", args).ConfigureAwait(true);

            List<RemoteBot> result = new List<RemoteBot>();

            if (!response.TryGetProperty("bots", out JsonElement bots) || bots.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (JsonElement bot in bots.EnumerateArray())
            {
                RemoteBot remoteBot = new RemoteBot
                {
                    BotName = ReadString(bot, "bot_name"),
                    BotClass = ReadString(bot, "bot_class")
                };

                if (bot.TryGetProperty("tabs", out JsonElement tabs) && tabs.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement tab in tabs.EnumerateArray())
                    {
                        RemoteTab remoteTab = new RemoteTab
                        {
                            TabNum = tab.TryGetProperty("tab_num", out JsonElement num) && num.TryGetInt32(out int n) ? n : remoteBot.Tabs.Count,
                            TabName = ReadString(tab, "tab_name")
                        };

                        if (tab.TryGetProperty("positions", out JsonElement positions) && positions.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement saved in positions.EnumerateArray())
                            {
                                string saveString = saved.GetString();

                                if (string.IsNullOrEmpty(saveString))
                                {
                                    continue;
                                }

                                Position position = new Position();
                                position.SetDealFromString(saveString);
                                remoteTab.Positions.Add(position);
                            }
                        }

                        remoteBot.Tabs.Add(remoteTab);
                    }
                }

                result.Add(remoteBot);
            }

            await AddArchiveAsync(client, result).ConfigureAwait(true);
            return result;
        }

        // Архив Universe (robots/FF147Universe.cs, ArchiveRemovedTabs): скринер на сервере при удалении бумаги стирает журнал
        // её вкладки, и сделки пропадают из журнала бота и кривой эквити. Universe перед удалением копирует файлы журналов в
        // <data>/Custom/Robots/FF147Universe*/archive/<месяц>/<бумага>__<имя вкладки>DealController.txt; здесь они читаются по SSH
        // и добавляются к своему боту отдельными вкладками (номера от ArchiveTabBase), так что журнал и эквити снова полные.
        // Без SSH к серверу архив просто не показывается. Позиции, которые есть в живых вкладках, не дублируются (номера сквозные).
        public const int ArchiveTabBase = 100000;

        // архивы всех экземпляров Universe: у каждого своя папка данных (FF147Universe, FF147Universe152, ...), архив - <папка>/archive
        private const string RobotsDir = "Custom/Robots";

        private static readonly TimeSpan ArchiveCacheTime = TimeSpan.FromMinutes(10);

        private static readonly Dictionary<string, (DateTime Time, string Text)> ArchiveCache = new Dictionary<string, (DateTime, string)>();

        private static async Task AddArchiveAsync(RemoteMcpClient client, List<RemoteBot> bots)
        {
            try
            {
                string key = VpsRemoteSession.GetInstanceName(client);
                Func<string, Task<string>> run = key == null ? null : VpsRemoteSession.SshRunFor(key);
                VpsInstance instance = key == null ? null : VpsRemoteSession.InstanceOf(key);

                if (run == null || instance == null || string.IsNullOrEmpty(instance.DataRoot) || bots.Count == 0)
                {
                    return;
                }

                string text;
                lock (ArchiveCache)
                {
                    text = ArchiveCache.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.Time < ArchiveCacheTime ? cached.Text : null;
                }

                if (text == null)
                {
                    string dir = instance.DataRoot.TrimEnd('/') + "/" + RobotsDir;
                    text = await run("for f in '" + dir.Replace("'", "'\\''") + "'/FF147Universe*/archive/*/*DealController.txt; do [ -f \"$f\" ] || continue; " +
                        "echo \"@@FILE $(basename \"$f\")\"; cat \"$f\"; echo; done; true").ConfigureAwait(true) ?? "";
                    lock (ArchiveCache)
                    {
                        ArchiveCache[key] = (DateTime.UtcNow, text);
                    }
                }

                HashSet<int> have = new HashSet<int>(bots.SelectMany(b => b.Tabs).SelectMany(t => t.Positions).Select(p => p.Number));
                RemoteTab tab = null;
                int lineInFile = 0;

                foreach (string raw in text.Split('\n'))
                {
                    string line = raw.TrimEnd('\r');

                    if (line.StartsWith("@@FILE ", StringComparison.Ordinal))
                    {
                        // <бумага>__<N> <бот>tab<M>DealController.txt
                        string file = line.Substring("@@FILE ".Length);
                        int sep = file.IndexOf("__", StringComparison.Ordinal);
                        string security = sep > 0 ? file.Substring(0, sep) : file;
                        string tabName = sep > 0 ? file.Substring(sep + 2, file.Length - sep - 2 - "DealController.txt".Length) : "";
                        string botName = Regex.Replace(Regex.Replace(tabName, @"^\d+\s+", ""), @"tab\d+$", "");
                        RemoteBot bot = bots.Find(b => b.BotName == botName);
                        tab = null;
                        lineInFile = 0;

                        if (bot != null)
                        {
                            tab = new RemoteTab
                            {
                                TabNum = ArchiveTabBase + bot.Tabs.Count(t => t.TabNum >= ArchiveTabBase),
                                TabName = "архив " + security
                            };
                            bot.Tabs.Add(tab);
                        }

                        continue;
                    }

                    // первые две строки файла - тип и размер комиссии журнала, дальше по позиции на строку
                    if (tab == null || ++lineInFile <= 2 || line.Length == 0)
                    {
                        continue;
                    }

                    try
                    {
                        Position position = new Position();
                        position.SetDealFromString(line);

                        if (have.Add(position.Number))
                        {
                            tab.Positions.Add(position);
                        }
                    }
                    catch
                    {
                        // повреждённая строка архива - пропустить
                    }
                }

                foreach (RemoteBot bot in bots)
                {
                    bot.Tabs.RemoveAll(t => t.TabNum >= ArchiveTabBase && t.Positions.Count == 0);
                }
            }
            catch
            {
                // архив - дополнение: без него журнал показывается как раньше
            }
        }

        private static string ReadString(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : string.Empty;
        }
    }
}
