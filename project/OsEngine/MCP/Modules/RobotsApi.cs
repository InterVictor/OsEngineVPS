/*
 * Your rights to use code governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 * Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;
using OsEngine.Alerts;
using OsEngine.Candles;
using OsEngine.Candles.Factory;
using OsEngine.Candles.Series;
using OsEngine.Entity;
using OsEngine.Journal.Internal;
using OsEngine.Logging;
using JournalClass = OsEngine.Journal.Journal;
using OsEngine.Market;
using OsEngine.Market.Connectors;
using OsEngine.Market.Servers;
using OsEngine.MCP.Json;
using OsEngine.OsTrader;
using OsEngine.OsTrader.Panels;
using OsEngine.OsTrader.Panels.Tab;
using OsEngine.OsTrader.Panels.Tab.Internal;
using OsEngine.OsTrader.Grids;
using OsEngine.Robots;
using OsEngine.Indicators;

namespace OsEngine.MCP.Modules
{
    /// <summary>
    /// MCP API module for robot management.
    /// Works in any mode that has a robot list: IsTester, IsOsTrader, IsOsOptimizer.
    /// </summary>
    public class RobotsApi : IMcpToolProvider
    {
        #region Fields

        private readonly Action<string, object> _publishEvent;

        private readonly object _botLogLocker = new object();

        private readonly Dictionary<string, BotLogBuffer> _botLogBuffers = new Dictionary<string, BotLogBuffer>();

        #endregion

        #region Events

        public event Action<string, LogMessageType> NewLogMessageEvent;

        #endregion

        #region Constructors

        public RobotsApi(Action<string, object> publishEvent)
        {
            _publishEvent = publishEvent;
        }

        #endregion

        #region Public methods

        public McpJsonRpcResponse Handle(McpJsonRpcRequest request)
        {
            McpJsonRpcResponse response = new McpJsonRpcResponse
            {
                JsonRpc = "2.0",
                Id = request.Id
            };

            try
            {
                switch (request.Method)
                {
                    case "bot_get_list":
                        response.Result = GetBots();
                        break;

                    case "bot_set_state":
                        response.Result = SetBotState(request.Params);
                        break;

                    case "bot_create":
                        response.Result = CreateBot(request.Params);
                        break;

                    case "bot_delete":
                        response.Result = DeleteBot(request.Params);
                        break;

                    case "bot_get_params":
                        response.Result = GetBotParams(request.Params);
                        break;

                    case "bot_set_params":
                        response.Result = SetBotParams(request.Params);
                        break;

                    case "bot_click_param_button":
                        response.Result = ClickBotParamButton(request.Params);
                        break;

                    case "bot_wait_message":
                        response.Result = WaitBotMessage(request.Params);
                        break;

                    case "bot_get_sources":
                        response.Result = GetBotSources(request.Params);
                        break;

                    case "bot_chart_get_snapshot":
                        response.Result = GetBotChartSnapshot(request.Params);
                        break;

                    case "bot_chart_get_indicators":
                        response.Result = GetBotChartIndicators(request.Params);
                        break;

                    case "bot_chart_get_market_depth":
                        response.Result = GetBotChartMarketDepth(request.Params);
                        break;

                    case "bot_chart_execute_action":
                        response.Result = ExecuteBotChartAction(request.Params);
                        break;

                    case "bot_chart_change_alert":
                        response.Result = ChangeBotChartAlert(request.Params);
                        break;

                    case "bot_chart_get_alerts":
                        response.Result = GetBotChartAlerts(request.Params);
                        break;

                    case "bot_chart_get_log":
                        response.Result = GetBotChartLog(request.Params);
                        break;

                    case "bot_get_data_freshness":
                        response.Result = GetDataFreshness(request.Params);
                        break;

                    case "bot_get_config_tab_simple":
                        response.Result = GetBotConfigTabSimple(request.Params);
                        break;

                    case "bot_set_config_tab_simple":
                        response.Result = SetBotConfigTabSimple(request.Params);
                        break;

                    case "bot_get_config_tab_screener":
                        response.Result = GetBotConfigTabScreener(request.Params);
                        break;

                    case "bot_set_config_tab_screener":
                        response.Result = SetBotConfigTabScreener(request.Params);
                        break;

                    case "bot_screener_get_tabs":
                        response.Result = GetScreenerTabs(request.Params);
                        break;

                    case "bot_screener_get_margin_policy":
                        response.Result = GetScreenerMarginPolicy(request.Params);
                        break;

                    case "bot_screener_set_margin_policy":
                        response.Result = SetScreenerMarginPolicy(request.Params);
                        break;

                    case "bot_screener_set_tab_state":
                        response.Result = SetScreenerTabState(request.Params);
                        break;

                    case "bot_get_config_tab_index":
                        response.Result = GetBotConfigTabIndex(request.Params);
                        break;

                    case "bot_set_config_tab_index":
                        response.Result = SetBotConfigTabIndex(request.Params);
                        break;

                    case "bot_get_config_tab_pair":
                        response.Result = GetBotConfigTabPair(request.Params);
                        break;

                    case "bot_set_config_tab_pair":
                        response.Result = SetBotConfigTabPair(request.Params);
                        break;

                    case "bot_get_position_support":
                        response.Result = GetBotPositionSupport(request.Params);
                        break;

                    case "bot_set_position_support":
                        response.Result = SetBotPositionSupport(request.Params);
                        break;

                    case "bot_grid_get":
                        response.Result = GetBotGrid(request.Params);
                        break;

                    case "bot_grids_state":
                        response.Result = GetBotGridsState(request.Params);
                        break;

                    case "bot_grid_create":
                        response.Result = CreateBotGrid(request.Params);
                        break;

                    case "bot_grid_set_settings":
                        response.Result = SetBotGridSettings(request.Params);
                        break;

                    case "bot_grid_set_regime":
                        response.Result = SetBotGridRegime(request.Params);
                        break;

                    case "bot_grid_delete":
                        response.Result = DeleteBotGrid(request.Params);
                        break;

                    case "bot_position_get_open":
                        response.Result = GetBotPositionOpen(request.Params);
                        break;

                    case "bot_position_open_at_market":
                        response.Result = OpenBotPositionAtMarket(request.Params);
                        break;

                    case "bot_position_close_at_market":
                        response.Result = CloseBotPositionAtMarket(request.Params);
                        break;

                    case "bot_position_delete":
                        response.Result = DeleteBotPosition(request.Params);
                        break;

                    case "bot_position_close_at_limit":
                        response.Result = CloseBotPositionAtLimit(request.Params);
                        break;

                    case "bot_risk_manager_get":
                        response.Result = GetBotRiskManager(request.Params);
                        break;

                    case "bot_risk_manager_set":
                        response.Result = SetBotRiskManager(request.Params);
                        break;

                    case "bot_position_add":
                        response.Result = AddToBotPosition(request.Params);
                        break;

                    case "bot_position_close_at_stop":
                        response.Result = CloseBotPositionAtStop(request.Params);
                        break;

                    case "bot_position_close_at_stop_market":
                        response.Result = CloseBotPositionAtStopMarket(request.Params);
                        break;

                    case "bot_position_close_at_profit":
                        response.Result = CloseBotPositionAtProfit(request.Params);
                        break;

                    case "bot_position_revoke_stop":
                        response.Result = RevokeBotPositionStop(request.Params);
                        break;

                    case "bot_position_revoke_profit":
                        response.Result = RevokeBotPositionProfit(request.Params);
                        break;

                    case "bot_position_revoke_close_orders":
                        response.Result = RevokeBotPositionCloseOrders(request.Params);
                        break;

                    case "bot_position_cancel_orders":
                        response.Result = CancelBotPositionOrders(request.Params);
                        break;

                    case "bot_journal_get_settings":
                        response.Result = GetJournalSettings(request.Params);
                        break;

                    case "bot_journal_set_settings":
                        response.Result = SetJournalSettings(request.Params);
                        break;

                    case "bots_migration_export":
                        response.Result = ExportBotsMigrationPreset(request.Params);
                        break;

                    case "bots_migration_import":
                        response.Result = ImportBotsMigrationPreset(request.Params);
                        break;

                    case "bot_journal_get_summary":
                        response.Result = GetJournalSummary(request.Params);
                        break;

                    case "bot_journal_get_equity":
                        response.Result = GetJournalEquity(request.Params);
                        break;

                    case "bot_journal_get_statistics":
                        response.Result = GetJournalStatistics(request.Params);
                        break;

                    case "bot_journal_get_drawdown":
                        response.Result = GetJournalDrawdown(request.Params);
                        break;

                    case "bot_journal_get_volume":
                        response.Result = GetJournalVolume(request.Params);
                        break;

                    case "bot_journal_get_open_positions":
                        response.Result = GetJournalOpenPositions(request.Params);
                        break;

                    case "bot_journal_get_closed_positions":
                        response.Result = GetJournalClosedPositions(request.Params);
                        break;

                    case "bot_journal_get_stop_limit_positions":
                        response.Result = GetJournalStopLimitPositions(request.Params);
                        break;

                    case "bot_stop_limit_cancel":
                        response.Result = CancelStopLimits(request.Params);
                        break;

                    case "bot_journal_get_panels":
                        response.Result = GetJournalPanels(request.Params);
                        break;

                    case "bot_journal_delete_position":
                        response.Result = DeleteJournalPosition(request.Params);
                        break;

                    default:
                        response.Error = new McpJsonRpcError
                        {
                            Code = -32601,
                            Message = $"Method '{request.Method}' not found in robots API"
                        };
                        break;
                }
            }
            catch (Exception error)
            {
                response.Error = new McpJsonRpcError
                {
                    Code = -32603,
                    Message = error.Message
                };
            }

            return response;
        }

        public List<McpTool> GetTools()
        {
            return new List<McpTool>
            {
                new McpTool
                {
                    Name = "bot_get_list",
                    Description = "Get list of robots loaded in the terminal",
                    InputSchema = new { type = "object", properties = new { }, required = new string[0] }
                },
                new McpTool
                {
                    Name = "bot_set_state",
                    Description = "Set robot trading and emulator on/off state",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            is_on = new { type = "boolean", description = "Whether robot trading is enabled" },
                            emulator_is_on = new { type = "boolean", description = "Whether emulator mode is enabled" }
                        },
                        required = new[] { "bot_id" }
                    }
                },
                new McpTool
                {
                    Name = "bot_create",
                    Description = "Create a new robot",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            strategy_name = new { type = "string", description = "Strategy class name from wiki_robots_list" },
                            name = new { type = "string", description = "Optional unique robot name. Generated automatically if not provided" }
                        },
                        required = new[] { "strategy_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_delete",
                    Description = "Delete a robot by name or number",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" }
                        },
                        required = new[] { "bot_id" }
                    }
                },
                new McpTool
                {
                    Name = "bot_get_params",
                    Description = "Get robot strategy parameters",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" }
                        },
                        required = new[] { "bot_id" }
                    }
                },
                new McpTool
                {
                    Name = "bot_set_params",
                    Description = "Set robot strategy parameters",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            parameters = new
                            {
                                type = "object",
                                additionalProperties = true,
                                description = "Dictionary of parameter names to values"
                            }
                        },
                        required = new[] { "bot_id", "parameters" }
                    }
                },
                new McpTool
                {
                    Name = "bot_click_param_button",
                    Description = "Click a Button-type strategy parameter of a robot (emulates user click in the parameters window)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            param_name = new { type = "string", description = "Button parameter name from bot_get_params" }
                        },
                        required = new[] { "bot_id", "param_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_wait_message",
                    Description = "Wait for a robot log message containing the marker and return it (timeout_seconds 0 or omitted = wait indefinitely)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            marker = new { type = "string", description = "Case-insensitive substring to wait for in the robot log" },
                            timeout_seconds = new { type = "integer", description = "Max seconds to wait. 0 or omitted = wait indefinitely" }
                        },
                        required = new[] { "bot_id", "marker" }
                    }
                },
                new McpTool
                {
                    Name = "bot_get_sources",
                    Description = "Get list of robot tabs (sources) with types and names",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" }
                        },
                        required = new[] { "bot_id" }
                    }
                },
                new McpTool
                {
                    Name = "bot_chart_get_snapshot",
                    Description = "Get a read-only snapshot of recent OHLCV candles for a Simple robot tab",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot unique name" },
                            tab_name = new { type = "string", description = "Simple tab name from bot_get_sources" },
                            candle_count = new { type = "integer", description = "Number of most recent candles (1..2000; default 500)", minimum = 1, maximum = 2000 }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_chart_get_indicators",
                    Description = "Get indicators configured on a robot's Simple chart tab (strategy-added or user-added), with enough detail (type, chart area, parameters) for a remote client to reconstruct and paint them locally against its own streamed candles. Legacy (non-script) indicator types are reported with is_supported=false and no parameters, since only script-based (Aindicator) indicators can be reconstructed by class name via IndicatorsFactory. Also returns each data series' actual current values (aligned to the same trailing candle_count as bot_chart_get_snapshot) for indicators whose values a client cannot recompute locally from candles alone, e.g. EmptyIndicator-style indicators fed directly by the robot's own strategy code",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Simple tab name from bot_get_sources" },
                            candle_count = new { type = "integer", description = "Number of trailing data-series values to return per series, aligned with bot_chart_get_snapshot's candle_count (1..2000; default 500)", minimum = 1, maximum = 2000 }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_chart_get_market_depth",
                    Description = "Get a read-only market-depth snapshot for a Simple robot tab",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot unique name" },
                            tab_name = new { type = "string", description = "Simple tab name from bot_get_sources" },
                            level_count = new { type = "integer", description = "Levels per side (1..50; default 25)" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_chart_execute_action",
                    Description = "Execute a native manual order-entry or cancel action from the Robots.VPS chart depth panel",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string" },
                            tab_name = new { type = "string" },
                            action = new { type = "string", description = "BuyAtMarket, SellAtMarket, BuyAtLimit, SellAtLimit, BuyAtStop, SellAtStop, BuyAtStopMarket, SellAtStopMarket, BuyAtFake, SellAtFake, CancelOrders, SetEmulator, SetServerStopOrders" },
                            volume = new { type = "number" },
                            price = new { type = "number", description = "Limit price or fake price" },
                            activation_price = new { type = "number" },
                            stop_activate_type = new { type = "string", description = "HigherOrEqual or LowerOrEqual" },
                            lifetime_bars = new { type = "integer" },
                            lifetime_type = new { type = "string", description = "CandlesCount or NoLifeTime" },
                            server_stop = new { type = "boolean" },
                            emulator_is_on = new { type = "boolean" },
                            time_local = new { type = "string", description = "Local DateTime in round-trip format for fake entries" }
                        },
                        required = new[] { "bot_id", "tab_name", "action" }
                    }
                },
                new McpTool
                {
                    Name = "bot_chart_change_alert",
                    Description = "Create, update or delete a native price/chart alert. Settings use the bot_chart_get_alerts format. Updates/deletes require the previous settings JSON as expected to reject stale edits.",
                    InputSchema = new {
                        type = "object",
                        properties = new {
                            bot_id = new { type = "string" }, tab_name = new { type = "string" },
                            operation = new { type = "string", @enum = new[] { "create", "update", "delete" } },
                            name = new { type = "string" }, expected = new { type = "string" },
                            alert_type = new { type = "string", @enum = new[] { "PriceAlert", "ChartAlert" } },
                            settings = new { type = "object" }
                        }, required = new[] { "bot_id", "tab_name", "operation" }
                    }
                },
                new McpTool
                {
                    Name = "bot_chart_get_alerts",
                    Description = "Get read-only alert rows for a Simple robot tab",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot unique name" },
                            tab_name = new { type = "string", description = "Simple tab name from bot_get_sources" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_chart_get_log",
                    Description = "Get recent log messages for a Simple robot tab",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot unique name" },
                            tab_name = new { type = "string", description = "Simple tab name from bot_get_sources" },
                            count = new { type = "integer", description = "Number of entries (1..500)" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_get_data_freshness",
                    Description = "Data freshness of a robot's Simple tabs: last tick, last candle, age against server time",
                    InputSchema = new { type = "object", properties = new { bot_id = new { type = "string", description = "Robot number or unique name" }, tab_name = new { type = "string", description = "Optional Simple tab name from bot_get_sources. If omitted, all Simple tabs" } }, required = new[] { "bot_id" } }
                },
                new McpTool
                {
                    Name = "bot_get_config_tab_simple",
                    Description = "Get BotTabSimple connector configuration",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_set_config_tab_simple",
                    Description = "Set BotTabSimple connector configuration",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            server_type = new { type = "string" },
                            server_full_name = new { type = "string" },
                            portfolio_name = new { type = "string" },
                            emulator_is_on = new { type = "boolean" },
                            commission_type = new { type = "string", description = "None, Percent, OneLotFix" },
                            commission_value = new { type = "number" },
                            security_class = new { type = "string" },
                            security_name = new { type = "string" },
                            events_is_on = new { type = "boolean" },
                            candle_market_data_type = new { type = "string", description = "Tick, MarketDepth" },
                            candle_create_method_type = new { type = "string", description = "Simple, Renko, Volume, Ticks, Delta, HeikenAshi, Revers, Range" },
                            time_frame = new { type = "string", description = "TimeFrame enum value" },
                            save_trades_in_candles = new { type = "boolean" },
                            build_non_trading_candles = new { type = "boolean" },
                            candle_series_parameters = new { type = "array", description = "Candle builder parameters: [{sys_name,value}]" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_get_config_tab_screener",
                    Description = "Get BotTabScreener configuration",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Screener tab name from bot_get_sources" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_set_config_tab_screener",
                    Description = "Set BotTabScreener configuration (server, portfolio, time frame, candle builder parameters, securities)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Screener tab name from bot_get_sources" },
                            server_type = new { type = "string" },
                            server_name = new { type = "string" },
                            portfolio_name = new { type = "string" },
                            emulator_is_on = new { type = "boolean" },
                            candle_market_data_type = new { type = "string", description = "Tick, MarketDepth" },
                            candle_create_method_type = new { type = "string", description = "Simple, Renko, Volume, Ticks, Delta, HeikenAshi, Revers, Range" },
                            commission_type = new { type = "string", description = "None, Percent, OneLotFix" },
                            commission_value = new { type = "number" },
                            save_trades_in_candles = new { type = "boolean" },
                            time_frame = new { type = "string", description = "TimeFrame enum value" },
                            securities_class = new { type = "string" },
                            events_is_on = new { type = "boolean" },
                            candle_series_parameters = new { type = "array", description = "Candle builder parameters of the current candle type: [{sys_name,value}], e.g. SecondsShift of TimeShiftCandle" },
                            securities = new
                            {
                                type = "array",
                                description = "List of ActivatedSecurity objects: name, class, is_on",
                                items = new
                                {
                                    type = "object",
                                    properties = new
                                    {
                                        name = new { type = "string" },
                                        class_name = new { type = "string" },
                                        is_on = new { type = "boolean" }
                                    }
                                }
                            }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_screener_get_tabs",
                    Description = "Rows of the BotTabScreener securities table: child tab name, class, security, last/bid/ask, "
                        + "positions (open/total), whether the child tab is on. Child tab names work as tab_name in bot_chart_* tools",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Screener tab name from bot_get_sources" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_screener_set_tab_state",
                    Description = "Turn one security (child tab) of a BotTabScreener on or off, like the On/Off box of the screener table",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Screener tab name from bot_get_sources" },
                            child_tab_name = new { type = "string", description = "Child tab name from bot_screener_get_tabs" },
                            is_on = new { type = "boolean" }
                        },
                        required = new[] { "bot_id", "tab_name", "child_tab_name", "is_on" }
                    }
                },
                new McpTool
                {
                    Name = "bot_screener_get_margin_policy",
                    Description = "Read the margin policy of a screener: the margin mode and leverage that every NEW security of the screener gets on the exchange (set automatically once a minute through the connector; the connector's block switch is respected). The policy is stored by the terminal, it does not write to the exchange by itself when read",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Screener tab name from bot_get_sources" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_screener_set_margin_policy",
                    Description = "Switch on/off and configure the margin policy of a screener. Changes only the policy (nothing is sent to the exchange now): later, each security that gets into the screener is set to margin_mode and leverage by the terminal. When the policy is switched on, the securities that are in the screener now are left alone (use server_instance_set_margin_info for them)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Screener tab name from bot_get_sources" },
                            enabled = new { type = "boolean" },
                            margin_mode = new { type = "string", description = "Isolated or Cross (default Cross)" },
                            leverage = new { type = "integer", description = "Whole number, 1 or more (default 3)" }
                        },
                        required = new[] { "bot_id", "tab_name", "enabled" }
                    }
                },
                new McpTool
                {
                    Name = "bot_get_config_tab_index",
                    Description = "Get BotTabIndex configuration (formula, securities, time frame)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Index tab name from bot_get_sources" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_set_config_tab_index",
                    Description = "Set BotTabIndex configuration (formula, securities, time frame, calculation depth, auto-formula)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Index tab name from bot_get_sources" },
                            server_type = new { type = "string" },
                            server_name = new { type = "string" },
                            portfolio_name = new { type = "string" },
                            emulator_is_on = new { type = "boolean" },
                            candle_market_data_type = new { type = "string", description = "Tick, MarketDepth" },
                            candle_create_method_type = new { type = "string", description = "Simple, Renko, Volume, Ticks, Delta, HeikenAshi, Revers, Range" },
                            commission_type = new { type = "string", description = "None, Percent, OneLotFix" },
                            commission_value = new { type = "number" },
                            save_trades_in_candles = new { type = "boolean" },
                            time_frame = new { type = "string", description = "TimeFrame enum value" },
                            securities_class = new { type = "string" },
                            events_is_on = new { type = "boolean" },
                            user_formula = new { type = "string", description = "Index formula, e.g. A0+A1" },
                            calculation_depth = new { type = "integer", description = "Number of candles used for index calculation" },
                            percent_normalization = new { type = "boolean", description = "Normalize candles in percent before calculation" },
                            auto_formula = new
                            {
                                type = "object",
                                description = "Auto-formula builder settings",
                                properties = new
                                {
                                    regime = new { type = "string", description = "Off, OncePerHour, OncePerDay, OncePerWeek" },
                                    day_of_week = new { type = "string", description = "Monday..Sunday" },
                                    hour = new { type = "integer", description = "Hour of day to rebuild formula" },
                                    sec_count = new { type = "integer", description = "Number of securities to include in auto formula" },
                                    days_look_back = new { type = "integer", description = "Days to look back when selecting securities" },
                                    sort_type = new { type = "string", description = "FirstInArray, VolumeWeighted, MaxVolatilityWeighted, MinVolatilityWeighted" },
                                    mult_type = new { type = "string", description = "PriceWeighted, VolumeWeighted, EqualWeighted, Cointegration" },
                                    write_log_on_rebuild = new { type = "boolean" }
                                }
                            },
                            securities = new
                            {
                                type = "array",
                                description = "List of ActivatedSecurity objects: name, class, is_on",
                                items = new
                                {
                                    type = "object",
                                    properties = new
                                    {
                                        name = new { type = "string" },
                                        class_name = new { type = "string" },
                                        is_on = new { type = "boolean" }
                                    }
                                }
                            }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_get_config_tab_pair",
                    Description = "Get BotTabPair configuration: tab standard and all trading pairs. Each pair has pair_num (key), pair_name, security_key (read-only identifier), pair-level events_is_on/emulator_is_on (one flag for both legs) and sec1_/sec2_ leg fields",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Pair tab name from bot_get_sources" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_set_config_tab_pair",
                    Description = "Set BotTabPair configuration (partial update). Address a pair by pair_num or create one with create_pair=true (pair_name is generated by the engine, not accepted; security_key is read-only). Without a key the fields apply to the tab standard and cascade to existing pairs. events_is_on=false is rejected for Tester robots. Pair-level flags apply to both legs. Limits: on the optimizer nothing persists (engine SaveStandartSettings and ConnectorCandles.Save are no-ops there); Tester forces leg PortfolioName to GodMode when the robot loads; data-field changes restart the subscription only outside the 1s reconnect throttle, so configure before tester_start; the engine silently ignores emulator_is_on while a leg has open positions",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Pair tab name from bot_get_sources" },
                            pair_num = new { type = "integer", description = "Existing pair key, exclusive with create_pair" },
                            create_pair = new { type = "boolean", description = "Create a new pair, exclusive with pair_num" },
                            sec1_server_type = new { type = "string", description = "ServerType enum value (leg 1)" },
                            sec2_server_type = new { type = "string", description = "ServerType enum value (leg 2)" },
                            sec1_server_full_name = new { type = "string" },
                            sec2_server_full_name = new { type = "string" },
                            sec1_portfolio_name = new { type = "string" },
                            sec2_portfolio_name = new { type = "string" },
                            sec1_security_name = new { type = "string" },
                            sec2_security_name = new { type = "string" },
                            sec1_security_class = new { type = "string" },
                            sec2_security_class = new { type = "string" },
                            sec1_time_frame = new { type = "string", description = "TimeFrame enum value. Written through the connector so builder and connector stay in sync" },
                            sec2_time_frame = new { type = "string", description = "TimeFrame enum value" },
                            sec1_commission_type = new { type = "string", description = "None, Percent, OneLotFix" },
                            sec2_commission_type = new { type = "string", description = "None, Percent, OneLotFix" },
                            sec1_commission_value = new { type = "number" },
                            sec2_commission_value = new { type = "number" },
                            events_is_on = new { type = "boolean", description = "Pair-level flag for both legs. false is rejected on Tester" },
                            emulator_is_on = new { type = "boolean", description = "Pair-level flag for both legs" },
                            sec1_trade_regime = new { type = "string", description = "Off, Market, Limit, Second" },
                            sec2_trade_regime = new { type = "string", description = "Off, Market, Limit, Second" },
                            sec1_volume_type = new { type = "string", description = "Currency, Contract" },
                            sec2_volume_type = new { type = "string", description = "Currency, Contract" },
                            sec1_slippage_type = new { type = "string", description = "Percent, Absolute" },
                            sec2_slippage_type = new { type = "string", description = "Percent, Absolute" },
                            sec1_slippage = new { type = "number", description = ">= 0" },
                            sec2_slippage = new { type = "number", description = ">= 0" },
                            sec1_volume = new { type = "number", description = "> 0" },
                            sec2_volume = new { type = "number", description = "> 0" },
                            correlation_look_back = new { type = "integer", description = ">= 2" },
                            cointegration_look_back = new { type = "integer", description = ">= 2" },
                            cointegration_deviation = new { type = "number", description = "> 0" },
                            auto_rebuild_correlation = new { type = "boolean" },
                            auto_rebuild_cointegration = new { type = "boolean" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_get_position_support",
                    Description = "Get position support settings (BotManualControl) for a robot tab. Supported tab types: Simple, Screener (returns settings of the first internal tab). Other tab types return an error. second_to_open/second_to_close are in seconds",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_set_position_support",
                    Description = "Set position support settings (BotManualControl) for a robot tab. All settings are optional. Supported tab types: Simple, Screener (settings are applied to the first internal tab and synced to all internal tabs). second_to_open/second_to_close are in seconds",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            stop_is_on = new { type = "boolean" },
                            stop_distance = new { type = "number" },
                            stop_slippage = new { type = "number" },
                            profit_is_on = new { type = "boolean" },
                            profit_distance = new { type = "number" },
                            profit_slippage = new { type = "number" },
                            second_to_open_is_on = new { type = "boolean" },
                            second_to_open = new { type = "number", description = "Seconds" },
                            second_to_close_is_on = new { type = "boolean" },
                            second_to_close = new { type = "number", description = "Seconds" },
                            setback_to_open_is_on = new { type = "boolean" },
                            setback_to_open_position = new { type = "number" },
                            setback_to_close_is_on = new { type = "boolean" },
                            setback_to_close_position = new { type = "number" },
                            double_exit_is_on = new { type = "boolean" },
                            type_double_exit_order = new { type = "string", description = "Limit, Market, Iceberg" },
                            double_exit_slippage = new { type = "number" },
                            values_type = new { type = "string", description = "MinPriceStep, Absolute, Percent" },
                            order_type_time = new { type = "string", description = "Specified, GTC, Day" },
                            limits_maker_only = new { type = "boolean" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_grid_get",
                    Description = "Get trade grids of a robot tab (Simple tabs only). Without grid_number returns the list of grids; with grid_number returns full grid settings and lines",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            grid_number = new { type = "integer", description = "Grid number on the tab" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_grids_state",
                    Description = "State of all trade grids of a robot in one call (simple tabs and screener tabs): regime, filled levels, active and partially filled orders, orders stuck in cancelling, and orphan positions (open volume or active orders, not referenced by any grid line). For supervision of grid robots",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" }
                        },
                        required = new[] { "bot_id" }
                    }
                },
                new McpTool
                {
                    Name = "bot_grid_create",
                    Description = "Create a trade grid on a robot tab (Simple tabs only). Lines are generated from first_price, line_count_start, line_step and start_volume",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            grid_type = new { type = "string", description = "MarketMaking, OpenPosition" },
                            grid_side = new { type = "string", description = "Buy (default), Sell" },
                            first_price = new { type = "number", description = "Price of the first line (> 0)" },
                            line_count_start = new { type = "integer", description = "Number of lines (> 0)" },
                            type_step = new { type = "string", description = "Absolute (default), Percent" },
                            line_step = new { type = "number", description = "Distance between lines (> 0)" },
                            step_multiplicator = new { type = "number" },
                            type_profit = new { type = "string", description = "Absolute, Percent (default)" },
                            profit_step = new { type = "number" },
                            profit_multiplicator = new { type = "number" },
                            type_volume = new { type = "string", description = "Contracts (default), ContractCurrency, DepositPercent" },
                            start_volume = new { type = "number", description = "Volume of the first line (> 0)" },
                            martingale_multiplicator = new { type = "number" },
                            trade_asset_in_portfolio = new { type = "string", description = "Prime (default)" }
                        },
                        required = new[] { "bot_id", "tab_name", "grid_type", "first_price", "line_count_start", "line_step", "start_volume" }
                    }
                },
                new McpTool
                {
                    Name = "bot_grid_set_settings",
                    Description = "Set trade grid settings (prime settings, grid creator, stop and profit, trailing up). All fields are optional. Grid creator fields can be changed only when regime is Off",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            grid_number = new { type = "integer", description = "Grid number on the tab" },
                            auto_clear_journal_is_on = new { type = "boolean" },
                            max_close_positions_in_journal = new { type = "integer" },
                            max_open_orders_in_market = new { type = "integer" },
                            max_close_orders_in_market = new { type = "integer" },
                            delay_in_real = new { type = "integer" },
                            check_micro_volumes = new { type = "boolean" },
                            max_distance_to_orders_percent = new { type = "number" },
                            open_orders_maker_only = new { type = "boolean" },
                            close_forced_regime_order_type = new { type = "string", description = "Limit, Market, Iceberg" },
                            grid_side = new { type = "string", description = "Buy, Sell" },
                            first_price = new { type = "number" },
                            line_count_start = new { type = "integer" },
                            type_step = new { type = "string", description = "Absolute, Percent" },
                            line_step = new { type = "number" },
                            step_multiplicator = new { type = "number" },
                            type_profit = new { type = "string", description = "Absolute, Percent" },
                            profit_step = new { type = "number" },
                            profit_multiplicator = new { type = "number" },
                            type_volume = new { type = "string", description = "Contracts, ContractCurrency, DepositPercent" },
                            start_volume = new { type = "number" },
                            martingale_multiplicator = new { type = "number" },
                            trade_asset_in_portfolio = new { type = "string" },
                            profit_regime = new { type = "string", description = "On, Off" },
                            profit_value_type = new { type = "string", description = "Absolute, Percent" },
                            profit_value = new { type = "number" },
                            stop_trading_after_profit = new { type = "boolean" },
                            stop_regime = new { type = "string", description = "On, Off" },
                            stop_value_type = new { type = "string", description = "Absolute, Percent" },
                            stop_value = new { type = "number" },
                            trail_stop_regime = new { type = "string", description = "On, Off" },
                            trail_stop_value_type = new { type = "string", description = "Absolute, Percent" },
                            trail_stop_value = new { type = "number" },
                            trailing_up_is_on = new { type = "boolean" },
                            trailing_up_step = new { type = "number" },
                            trailing_up_limit = new { type = "number" },
                            trailing_up_can_move_exit_order = new { type = "boolean" },
                            trailing_down_is_on = new { type = "boolean" },
                            trailing_down_step = new { type = "number" },
                            trailing_down_limit = new { type = "number" },
                            trailing_down_can_move_exit_order = new { type = "boolean" }
                        },
                        required = new[] { "bot_id", "tab_name", "grid_number" }
                    }
                },
                new McpTool
                {
                    Name = "bot_grid_set_regime",
                    Description = "Set trade grid regime. CloseForced closes all grid positions and switches back to Off automatically",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            grid_number = new { type = "integer", description = "Grid number on the tab" },
                            regime = new { type = "string", description = "On, Off, OffAndCancelOrders, CloseOnly, CloseForced" }
                        },
                        required = new[] { "bot_id", "tab_name", "grid_number", "regime" }
                    }
                },
                new McpTool
                {
                    Name = "bot_grid_delete",
                    Description = "Delete a trade grid from a robot tab. Fails if the grid has open positions or orders in market; close them first (bot_grid_set_regime with CloseForced)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            grid_number = new { type = "integer", description = "Grid number on the tab" }
                        },
                        required = new[] { "bot_id", "tab_name", "grid_number" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_get_open",
                    Description = "Get open positions of a robot tab. For Screener tabs without security_name returns positions of all internal tabs; with security_name - of the specified one",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            security_name = new { type = "string", description = "Security name (internal tab of a Screener)" }
                        },
                        required = new[] { "bot_id", "tab_name" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_open_at_market",
                    Description = "Open a position at market on a robot tab. Real mode sends an order through the tab connector; fake mode (is_fake=true) only writes to the robot journal and requires a price (price parameter or last known price)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            side = new { type = "string", description = "Buy, Sell" },
                            volume = new { type = "number", description = "> 0" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" },
                            is_fake = new { type = "boolean", description = "Journal-only position, no order (default false)" },
                            price = new { type = "number", description = "Price for fake open (only with is_fake=true)" }
                        },
                        required = new[] { "bot_id", "tab_name", "side", "volume" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_close_at_market",
                    Description = "Close a position at market on a robot tab. Without volume closes the whole position. Fake mode (is_fake=true) only writes to the robot journal",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            position_number = new { type = "integer", description = "Position number from bot_position_get_open" },
                            volume = new { type = "number", description = "Whole position if omitted" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" },
                            is_fake = new { type = "boolean", description = "Journal-only close, no order (default false)" },
                            price = new { type = "number", description = "Price for fake close (only with is_fake=true)" }
                        },
                        required = new[] { "bot_id", "tab_name", "position_number" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_delete",
                    Description = "Remove a position from the robot's journal without sending any order (matches the Bot Station 'Delete position' context-menu action). Use only to clear a stale/erroneous record; it does not touch the exchange",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            position_number = new { type = "integer", description = "Position number from bot_position_get_open" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" }
                        },
                        required = new[] { "bot_id", "tab_name", "position_number" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_close_at_limit",
                    Description = "Place a limit order closing part or all of a position (Bot Station position-close dialog, Limit tab)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            position_number = new { type = "integer", description = "Position number from bot_position_get_open" },
                            price = new { type = "number", description = "Limit price" },
                            volume = new { type = "number", description = "Volume to close. Whole position if omitted" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" }
                        },
                        required = new[] { "bot_id", "tab_name", "position_number", "price" }
                    }
                },
                new McpTool
                {
                    Name = "bot_risk_manager_get",
                    Description = "Risk manager of a robot (Bot Station chart -> Risk manager): is_active, max_drawdown_to_day_percent (maximum loss per day in %), reaction_type (ShowDialog, CloseAndOff, None)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" }
                        },
                        required = new[] { "bot_id" }
                    }
                },
                new McpTool
                {
                    Name = "bot_risk_manager_set",
                    Description = "Change the risk manager of a robot and save it (RiskManagerUi Accept). Omitted fields keep their values. CloseAndOff closes all the robot's positions at market and turns it off when the daily loss limit is exceeded",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            is_active = new { type = "boolean", description = "Risk manager on/off" },
                            max_drawdown_to_day_percent = new { type = "number", description = "Maximum loss per day in %" },
                            reaction_type = new { type = "string", description = "ShowDialog, CloseAndOff or None" }
                        },
                        required = new[] { "bot_id" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_add",
                    Description = "Add volume to an open position in its own direction (Bot Station \"Add to position\" dialog, PositionAddingUi2): order_type Limit, Market, Stop (stop-limit; server_stop=true places it on the exchange), StopMarket (server_stop the same) or Fake",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            position_number = new { type = "integer", description = "Position number from bot_position_get_open" },
                            order_type = new { type = "string", description = "Limit, Market, Stop, StopMarket or Fake" },
                            volume = new { type = "number", description = "Volume to add" },
                            price = new { type = "number", description = "Limit / Stop order price / Fake price" },
                            activation_price = new { type = "number", description = "Stop and StopMarket activation price" },
                            server_stop = new { type = "boolean", description = "Stop / StopMarket: place a real stop order on the exchange instead of local tracking (default false)" },
                            stop_activate_type = new { type = "string", description = "Local stop: HigherOrEqual or LowerOrEqual (default HigherOrEqual)" },
                            lifetime_type = new { type = "string", description = "Local stop: CandlesCount or NoLifeTime (default CandlesCount)" },
                            lifetime_bars = new { type = "integer", description = "Local stop: lifetime in candles (default 1)" },
                            time_local = new { type = "string", description = "Fake: time of the trade, round-trip DateTime (default now)" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" }
                        },
                        required = new[] { "bot_id", "tab_name", "position_number", "order_type", "volume" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_close_at_stop",
                    Description = "Arm a stop-limit close for a position (Bot Station position-close dialog, Stop tab). By default the stop is tracked locally (fires a limit close when price crosses the activation level); server_side=true places a real stop order on the exchange (requires volume)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            position_number = new { type = "integer", description = "Position number from bot_position_get_open" },
                            activation_price = new { type = "number", description = "Price at which the stop activates" },
                            price = new { type = "number", description = "Limit price sent once activated" },
                            server_side = new { type = "boolean", description = "Place a real server-side stop order instead of local tracking (default false)" },
                            volume = new { type = "number", description = "Required when server_side=true. Whole position if omitted" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" }
                        },
                        required = new[] { "bot_id", "tab_name", "position_number", "activation_price", "price" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_close_at_stop_market",
                    Description = "Arm a stop-market close for a position (Bot Station position-close dialog, Stop-Market tab). By default tracked locally (fires a market close when price crosses); server_side=true places a real stop-market order on the exchange (requires volume)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            position_number = new { type = "integer", description = "Position number from bot_position_get_open" },
                            activation_price = new { type = "number", description = "Price at which the stop activates" },
                            server_side = new { type = "boolean", description = "Place a real server-side stop order instead of local tracking (default false)" },
                            volume = new { type = "number", description = "Required when server_side=true. Whole position if omitted" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" }
                        },
                        required = new[] { "bot_id", "tab_name", "position_number", "activation_price" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_close_at_profit",
                    Description = "Arm a take-profit close for a position (Bot Station position-close dialog, Profit tab). Tracked locally: fires a limit close when price crosses the activation level",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            position_number = new { type = "integer", description = "Position number from bot_position_get_open" },
                            activation_price = new { type = "number", description = "Price at which the profit target activates" },
                            price = new { type = "number", description = "Limit price sent once activated" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" }
                        },
                        required = new[] { "bot_id", "tab_name", "position_number", "activation_price", "price" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_revoke_stop",
                    Description = "Cancel a position's armed stop-loss (Bot Station position-close dialog, Revoke on Stop/Stop-Market tab). Clears local tracking, or cancels the real server-side stop order if one was placed",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            position_number = new { type = "integer", description = "Position number from bot_position_get_open" },
                            server_side = new { type = "boolean", description = "Cancel the real server-side stop order instead of clearing local tracking (default false)" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" }
                        },
                        required = new[] { "bot_id", "tab_name", "position_number" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_revoke_profit",
                    Description = "Cancel a position's armed take-profit (Bot Station position-close dialog, Revoke on Profit tab). Local tracking only — there is no server-side profit order",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            position_number = new { type = "integer", description = "Position number from bot_position_get_open" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" }
                        },
                        required = new[] { "bot_id", "tab_name", "position_number" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_revoke_close_orders",
                    Description = "Cancel every active close order of a position (Bot Station position-close dialog, Revoke on Limit tab)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            position_number = new { type = "integer", description = "Position number from bot_position_get_open" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" }
                        },
                        required = new[] { "bot_id", "tab_name", "position_number" }
                    }
                },
                new McpTool
                {
                    Name = "bot_position_cancel_orders",
                    Description = "Cancel live (Active/Partial) exchange orders of a position in any state, including a closed (Done) one: " +
                                  "e.g. the remainder of a partly filled entry order left after the position was closed. " +
                                  "order_number limits it to one order (NumberUser or NumberMarket); otherwise every live open and close order is cancelled",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = "string", description = "Robot number or unique name" },
                            tab_name = new { type = "string", description = "Tab name from bot_get_sources" },
                            position_number = new { type = "integer", description = "Position number (open or closed) from bot_journal_get_positions" },
                            order_number = new { type = "string", description = "Optional: NumberUser or NumberMarket of one order" },
                            security_name = new { type = "string", description = "Security name (required for Screener tabs)" }
                        },
                        required = new[] { "bot_id", "tab_name", "position_number" }
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_get_settings",
                    Description = "Get journal settings (robot group, multiplier and on/off state)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = new[] { "string", "integer" }, description = "Optional robot number or unique name. If omitted, returns settings for all robots" },
                            bot_name = new { type = "string", description = "Optional unique robot name (alias for bot_id). If omitted, returns settings for all robots" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_set_settings",
                    Description = "Set journal settings (robot group, multiplier and on/off state)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = new[] { "string", "integer" }, description = "Optional robot number or unique name. If omitted, settings apply to all listed robots" },
                            bot_name = new { type = "string", description = "Optional unique robot name (alias for bot_id). If omitted, settings apply to all listed robots" },
                            settings = new
                            {
                                type = "array",
                                description = "Array of {bot_name or bot_id, group, mult, is_on}",
                                items = new
                                {
                                    type = "object",
                                    properties = new
                                    {
                                        bot_id = new { type = new[] { "string", "integer" } },
                                        bot_name = new { type = "string" },
                                        group = new { type = "string" },
                                        mult = new { type = "number" },
                                        is_on = new { type = "boolean" }
                                    },
                                    required = new string[0]
                                }
                            }
                        },
                        required = new[] { "settings" }
                    }
                },
                new McpTool
                {
                    Name = "bots_migration_export",
                    Description = "Export all robots (and their saved parameter files) as a portable text preset — same content OsTraderMaster.SaveBotsPreset writes to a file locally on the desktop app, but returned as text here since the remote client is expected to save it on its own machine, not on this server",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            prefix = new { type = "string", description = "Optional suffix appended to every robot's unique name in the exported preset. Must not contain '@' or ':'" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bots_migration_import",
                    Description = "Import robots from a preset previously produced by bots_migration_export (or the desktop app's own Migration/Save) — same format OsTraderMaster.LoadBotsPreset reads from a file locally, but the preset text is supplied directly here since the remote client reads its own local file",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            content = new { type = "string", description = "Full text content of the preset file, unmodified" }
                        },
                        required = new[] { "content" }
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_get_summary",
                    Description = "Get journal summary: total profit and period",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = new[] { "string", "integer" }, description = "Optional robot number or unique name. If omitted, returns summary for all robots" },
                            bot_name = new { type = "string", description = "Optional unique robot name (alias for bot_id). If omitted, returns summary for all robots" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_get_equity",
                    Description = "Get equity curve",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = new[] { "string", "integer" }, description = "Optional robot number or unique name. If omitted, returns equity for all robots" },
                            bot_name = new { type = "string", description = "Optional unique robot name (alias for bot_id). If omitted, returns equity for all robots" },
                            chart_type = new { type = "string", description = "Absolute, Percent1Contract, DepositPercent" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_get_statistics",
                    Description = "Get journal statistics table",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = new[] { "string", "integer" }, description = "Optional robot number or unique name. If omitted, returns statistics for all robots" },
                            bot_name = new { type = "string", description = "Optional unique robot name (alias for bot_id). If omitted, returns statistics for all robots" },
                            side = new { type = "string", description = "All, Long, Short" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_get_drawdown",
                    Description = "Get drawdown curve",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = new[] { "string", "integer" }, description = "Optional robot number or unique name. If omitted, returns drawdown for all robots" },
                            bot_name = new { type = "string", description = "Optional unique robot name (alias for bot_id). If omitted, returns drawdown for all robots" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_get_volume",
                    Description = "Get volume and leverage per security",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = new[] { "string", "integer" }, description = "Optional robot number or unique name. If omitted, returns volumes for all robots" },
                            bot_name = new { type = "string", description = "Optional unique robot name (alias for bot_id). If omitted, returns volumes for all robots" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_get_open_positions",
                    Description = "Get open positions",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = new[] { "string", "integer" }, description = "Optional robot number or unique name. If omitted, returns open positions for all robots" },
                            bot_name = new { type = "string", description = "Optional unique robot name (alias for bot_id). If omitted, returns open positions for all robots" },
                            limit = new { type = "integer" },
                            offset = new { type = "integer" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_get_closed_positions",
                    Description = "Get closed positions",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_id = new { type = new[] { "string", "integer" }, description = "Optional robot number or unique name. If omitted, returns closed positions for all robots" },
                            bot_name = new { type = "string", description = "Optional unique robot name (alias for bot_id). If omitted, returns closed positions for all robots" },
                            include_failed = new { type = "boolean" },
                            limit = new { type = "integer" },
                            offset = new { type = "integer" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_get_stop_limit_positions",
                    Description = "Get active stop-limit position openers across all robots or one robot",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_name = new { type = "string", description = "Optional unique robot name" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bot_stop_limit_cancel",
                    Description = "The Stop Limit table menu of Bot Station: with number — removes that stop-limit position opener from whichever robot tab holds it (\"Delete selected\"); without number — cancels all buy and sell stop-limit openers on every tab of every robot (\"Delete all\"). No exchange order is involved",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            number = new { type = "integer", description = "Opener number from bot_journal_get_stop_limit_positions; omit to cancel all" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_get_panels",
                    Description = "Get robot journals in the same shape the Journal window receives them locally (BotPanelJournal): bot name, class and, per journal tab, all positions serialized with Position.GetStringForSave()",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_name = new { type = "string", description = "Optional unique robot name. If omitted, returns journals of all robots" }
                        },
                        required = new string[0]
                    }
                },
                new McpTool
                {
                    Name = "bot_journal_delete_position",
                    Description = "Remove a position (open or closed) from a robot's journal without sending any order — the Journal window's 'Delete selected' / 'Delete all' context-menu action. Does not touch the exchange",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            bot_name = new { type = "string", description = "Unique robot name" },
                            tab_num = new { type = "integer", description = "Journal index as returned by bot_journal_get_panels" },
                            position_number = new { type = "integer", description = "Position number" }
                        },
                        required = new[] { "bot_name", "tab_num", "position_number" }
                    }
                }
            };
        }

        #endregion

        #region Private methods

        private OsTraderMaster GetMaster()
        {
            return OsTraderMaster.Master;
        }

        private OsTraderMaster GetMasterRequired()
        {
            OsTraderMaster master = GetMaster();
            if (master == null)
            {
                throw new InvalidOperationException("Robot master is not available. Open a mode that supports robots first.");
            }
            return master;
        }

        public object GetBots()
        {
            OsTraderMaster master = GetMasterRequired();
            List<object> bots = new List<object>();

            if (master.PanelsArray != null)
            {
                for (int i = 0; i < master.PanelsArray.Count; i++)
                {
                    BotPanel bot = master.PanelsArray[i];
                    string firstSecurity = string.Empty;
                    if (bot.TabsSimple != null && bot.TabsSimple.Count > 0
                        && bot.TabsSimple[0] != null && bot.TabsSimple[0].Security != null)
                    {
                        firstSecurity = bot.TabsSimple[0].Security.Name;
                    }

                    int closedPositions = 0;
                    List<JournalClass> journals = bot.GetJournals();
                    for (int j = 0; journals != null && j < journals.Count; j++)
                    {
                        List<Position> closed = journals[j]?.CloseAllPositions;
                        if (closed == null) continue;
                        for (int k = 0; k < closed.Count; k++)
                        {
                            if (closed[k] != null && closed[k].State == PositionStateType.Done)
                                closedPositions++;
                        }
                    }

                    bots.Add(new
                    {
                        number = i + 1,
                        class_name = bot.GetNameStrategyType(),
                        name = bot.NameStrategyUniq,
                        public_name = bot.PublicName ?? string.Empty,
                        first_security = firstSecurity,
                        open_positions_count = bot.PositionsCount,
                        closed_positions_count = closedPositions,
                        is_on = bot.OnOffEventsInTabs,
                        emulator_is_on = bot.OnOffEmulatorsInTabs
                    });
                }
            }

            return new { bots = bots, count = bots.Count };
        }

        public BotPanel CreateBotPanel(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("strategy_name", out JsonElement strategyNameElement)
                || strategyNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("strategy_name is required");
            }

            string strategyName = strategyNameElement.GetString();

            string instanceName = null;
            if (parameters.TryGetProperty("name", out JsonElement nameElement)
                && nameElement.ValueKind == JsonValueKind.String)
            {
                instanceName = nameElement.GetString();
            }

            List<string> includeNames = BotFactory.GetIncludeNamesStrategy();
            List<string> scriptNames = BotFactory.GetScriptsNamesStrategy();
            bool isScript = scriptNames.Contains(strategyName);

            if (!includeNames.Contains(strategyName) && !isScript)
            {
                throw new ArgumentException($"Unknown strategy: {strategyName}");
            }

            if (string.IsNullOrWhiteSpace(instanceName))
            {
                instanceName = GenerateUniqueBotName(strategyName, master);
            }
            else
            {
                instanceName = SanitizeBotName(instanceName);
            }

            if (BotNameExists(instanceName, master))
            {
                throw new ArgumentException($"Robot name '{instanceName}' already exists");
            }

            // The bot constructor can create WPF/WinForms controls (WindowsFormsHost), so it must run on the UI thread (STA)
            BotPanel bot = null;
            if (MainWindow.GetDispatcher.CheckAccess())
            {
                bot = BotFactory.GetStrategyForName(strategyName, instanceName, master._startProgram, isScript);
            }
            else
            {
                bot = MainWindow.GetDispatcher.Invoke(() =>
                    BotFactory.GetStrategyForName(strategyName, instanceName, master._startProgram, isScript));
            }

            if (bot == null)
            {
                throw new InvalidOperationException($"Failed to create robot '{strategyName}'");
            }

            try
            {
                if (MainWindow.GetDispatcher.CheckAccess())
                {
                    master.CreateNewBot(bot);
                }
                else
                {
                    MainWindow.GetDispatcher.Invoke(() => master.CreateNewBot(bot));
                }
            }
            catch
            {
                bot.Delete();
                throw;
            }

            AttachBotLog(bot);

            return bot;
        }

        private object CreateBot(JsonElement parameters)
        {
            BotPanel bot = CreateBotPanel(parameters);

            OsTraderMaster master = GetMaster();
            int number = 1;
            if (master?.PanelsArray != null)
            {
                for (int i = 0; i < master.PanelsArray.Count; i++)
                {
                    if (master.PanelsArray[i].NameStrategyUniq == bot.NameStrategyUniq)
                    {
                        number = i + 1;
                        break;
                    }
                }
            }

            return new
            {
                number = number,
                class_name = bot.GetNameStrategyType(),
                name = bot.NameStrategyUniq
            };
        }

        public object DeleteBot(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel botToDelete = null;
            int? number = null;

            if (botIdElement.ValueKind == JsonValueKind.Number && botIdElement.TryGetInt32(out int num))
            {
                number = num;
                if (num < 1 || master.PanelsArray == null || num > master.PanelsArray.Count)
                {
                    throw new ArgumentException($"Bot number {num} is out of range");
                }
                botToDelete = master.PanelsArray[num - 1];
            }
            else if (botIdElement.ValueKind == JsonValueKind.String)
            {
                string name = botIdElement.GetString();
                if (master.PanelsArray != null)
                {
                    for (int i = 0; i < master.PanelsArray.Count; i++)
                    {
                        if (master.PanelsArray[i].NameStrategyUniq == name)
                        {
                            botToDelete = master.PanelsArray[i];
                            number = i + 1;
                            break;
                        }
                    }
                }
                if (botToDelete == null)
                {
                    throw new ArgumentException($"Robot with name '{name}' not found");
                }
            }
            else
            {
                throw new ArgumentException("bot_id must be a number or string");
            }

            string deletedName = botToDelete.NameStrategyUniq;
            int deletedNumber = number.Value;
            string botIdString = botIdElement.ToString();

            DetachBotLog(botToDelete);

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                master.DeleteRobotByInstance(botToDelete);
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(() => master.DeleteRobotByInstance(botToDelete));
            }

            return new
            {
                deleted = true,
                bot_id = botIdString,
                number = deletedNumber,
                name = deletedName
            };
        }

        private string GenerateUniqueBotName(string baseName, OsTraderMaster master)
        {
            string sanitized = SanitizeBotName(baseName);
            if (string.IsNullOrWhiteSpace(sanitized))
            {
                sanitized = "Bot";
            }

            if (!BotNameExists(sanitized, master))
            {
                return sanitized;
            }

            int counter = 1;
            while (BotNameExists($"{sanitized}_{counter}", master))
            {
                counter++;
            }

            return $"{sanitized}_{counter}";
        }

        private string SanitizeBotName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            return name
                .Replace("/", "").Replace("\\", "").Replace("*", "").Replace("-", "")
                .Replace("+", "").Replace(":", "").Replace("@", "").Replace(";", "")
                .Replace("%", "").Replace(">", "").Replace("<", "").Replace("^", "")
                .Replace("{", "").Replace("}", "").Replace("[", "").Replace("]", "")
                .Replace("`", "").Replace("(", "").Replace(")", "")
                .Replace("$", "").Replace("#", "").Replace("!", "").Replace("&", "")
                .Replace("?", "").Replace("=", "").Replace(",", "").Replace(".", "")
                .Replace("'", "").Replace("|", "").Replace("~", "").Replace("№", "")
                .Replace("\"", "")
                .Trim();
        }

        private bool BotNameExists(string name, OsTraderMaster master)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return true;
            }

            if (master.PanelsArray != null)
            {
                for (int i = 0; i < master.PanelsArray.Count; i++)
                {
                    if (master.PanelsArray[i].NameStrategyUniq == name)
                    {
                        return true;
                    }
                }
            }

            string realFile = @"Engine\SettingsRealKeeper.txt";
            string testerFile = @"Engine\SettingsTesterKeeper.txt";

            return NameExistsInFile(name, realFile) || NameExistsInFile(name, testerFile);
        }

        private bool NameExistsInFile(string name, string path)
        {
            if (!File.Exists(path))
            {
                return false;
            }

            try
            {
                using (StreamReader reader = new StreamReader(path))
                {
                    while (!reader.EndOfStream)
                    {
                        string line = reader.ReadLine();
                        if (string.IsNullOrWhiteSpace(line))
                        {
                            continue;
                        }

                        string[] parts = line.Split('@');
                        if (parts.Length > 0 && parts[0] == name)
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // ignore file read errors
            }

            return false;
        }

        private BotPanel FindBot(OsTraderMaster master, JsonElement botIdElement)
        {
            if (botIdElement.ValueKind == JsonValueKind.Number && botIdElement.TryGetInt32(out int num))
            {
                if (num < 1 || master.PanelsArray == null || num > master.PanelsArray.Count)
                {
                    throw new ArgumentException($"Bot number {num} is out of range");
                }
                return master.PanelsArray[num - 1];
            }
            else if (botIdElement.ValueKind == JsonValueKind.String)
            {
                string name = botIdElement.GetString();
                if (master.PanelsArray != null)
                {
                    for (int i = 0; i < master.PanelsArray.Count; i++)
                    {
                        if (master.PanelsArray[i].NameStrategyUniq == name)
                        {
                            return master.PanelsArray[i];
                        }
                    }
                }
                throw new ArgumentException($"Robot with name '{name}' not found");
            }
            else
            {
                throw new ArgumentException("bot_id must be a number or string");
            }
        }

        private object GetBotParams(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            List<object> result = new List<object>();

            if (bot.Parameters != null)
            {
                for (int i = 0; i < bot.Parameters.Count; i++)
                {
                    IIStrategyParameter param = bot.Parameters[i];
                    object paramObj = SerializeParameter(param);
                    if (paramObj != null)
                    {
                        Dictionary<string, object> parameter = new Dictionary<string, object>();
                        using (JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(paramObj)))
                        {
                            foreach (JsonProperty property in serialized.RootElement.EnumerateObject())
                                parameter[property.Name] = property.Value.Clone();
                        }
                        parameter["tab_name"] = param.TabName;
                        result.Add(parameter);
                    }
                }
            }

            return new
            {
                parameters = result,
                count = result.Count,
                first_tab_label = bot.ParamGuiSettings?.FirstTabLabel,
                window_title = bot.ParamGuiSettings?.Title,
                window_width = bot.ParamGuiSettings?.Width,
                window_height = bot.ParamGuiSettings?.Height,
                custom_tabs = bot.ParamGuiSettings?.CustomTabs?.Select(tab => tab.Label).ToList(),
                parameter_designs = bot.ParamGuiSettings?.ParameterDesigns?.Values.Select(design => new
                {
                    design_type = design.DesignType.ToString(),
                    parameter_name = design.ParameterName,
                    color = design.Color.ToArgb(),
                    thickness = design.Thickness
                }).ToList()
            };
        }

        private object SetBotState(JsonElement parameters)
        {
            if (parameters.ValueKind != JsonValueKind.Object
                || !parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
                throw new ArgumentException("bot_id is required");

            BotPanel bot = FindBot(GetMasterRequired(), botIdElement);
            Action update = () =>
            {
                if (parameters.TryGetProperty("is_on", out JsonElement isOn)
                    && (isOn.ValueKind == JsonValueKind.True || isOn.ValueKind == JsonValueKind.False))
                    bot.OnOffEventsInTabs = isOn.GetBoolean();
                if (parameters.TryGetProperty("emulator_is_on", out JsonElement emulatorIsOn)
                    && (emulatorIsOn.ValueKind == JsonValueKind.True || emulatorIsOn.ValueKind == JsonValueKind.False))
                    bot.OnOffEmulatorsInTabs = emulatorIsOn.GetBoolean();
            };

            if (System.Windows.Application.Current?.Dispatcher != null
                && !System.Windows.Application.Current.Dispatcher.CheckAccess())
                System.Windows.Application.Current.Dispatcher.Invoke(update);
            else
                update();

            return new { bot = bot.NameStrategyUniq, is_on = bot.OnOffEventsInTabs, emulator_is_on = bot.OnOffEmulatorsInTabs };
        }

        private object SerializeParameter(IIStrategyParameter param)
        {
            switch (param.Type)
            {
                case StrategyParameterType.Int:
                    StrategyParameterInt intParam = (StrategyParameterInt)param;
                    return new
                    {
                        name = intParam.Name,
                        type = "Int",
                        value = intParam.ValueInt,
                        default_value = intParam.ValueIntDefolt,
                        start = intParam.ValueIntStart,
                        stop = intParam.ValueIntStop,
                        step = intParam.ValueIntStep,
                        step_type = intParam.StepType.ToString()
                    };

                case StrategyParameterType.Decimal:
                    StrategyParameterDecimal decimalParam = (StrategyParameterDecimal)param;
                    return new
                    {
                        name = decimalParam.Name,
                        type = "Decimal",
                        value = decimalParam.ValueDecimal,
                        default_value = decimalParam.ValueDecimalDefolt,
                        start = decimalParam.ValueDecimalStart,
                        stop = decimalParam.ValueDecimalStop,
                        step = decimalParam.ValueDecimalStep,
                        step_type = decimalParam.StepType.ToString()
                    };

                case StrategyParameterType.String:
                    StrategyParameterString stringParam = (StrategyParameterString)param;
                    return new
                    {
                        name = stringParam.Name,
                        type = "String",
                        value = stringParam.ValueString,
                        values = stringParam.ValuesString
                    };

                case StrategyParameterType.Bool:
                    StrategyParameterBool boolParam = (StrategyParameterBool)param;
                    return new
                    {
                        name = boolParam.Name,
                        type = "Bool",
                        value = boolParam.ValueBool,
                        default_value = boolParam.ValueBoolDefolt
                    };

                case StrategyParameterType.TimeOfDay:
                    StrategyParameterTimeOfDay timeParam = (StrategyParameterTimeOfDay)param;
                    return new
                    {
                        name = timeParam.Name,
                        type = "TimeOfDay",
                        value = $"{timeParam.Value.Hour:D2}:{timeParam.Value.Minute:D2}:{timeParam.Value.Second:D2}"
                    };

                case StrategyParameterType.CheckBox:
                    StrategyParameterCheckBox checkParam = (StrategyParameterCheckBox)param;
                    return new
                    {
                        name = checkParam.Name,
                        type = "CheckBox",
                        value = checkParam.CheckState.ToString()
                    };

                case StrategyParameterType.DecimalCheckBox:
                    StrategyParameterDecimalCheckBox decimalCheckParam = (StrategyParameterDecimalCheckBox)param;
                    return new
                    {
                        name = decimalCheckParam.Name,
                        type = "DecimalCheckBox",
                        value = decimalCheckParam.ValueDecimal,
                        check_state = decimalCheckParam.CheckState.ToString(),
                        default_value = decimalCheckParam.ValueDecimalDefolt,
                        start = decimalCheckParam.ValueDecimalStart,
                        stop = decimalCheckParam.ValueDecimalStop,
                        step = decimalCheckParam.ValueDecimalStep,
                        step_type = decimalCheckParam.StepType.ToString()
                    };

                case StrategyParameterType.Label:
                    StrategyParameterLabel labelParam = (StrategyParameterLabel)param;
                    return new
                    {
                        name = labelParam.Name,
                        type = "Label",
                        label = labelParam.Label,
                        value = labelParam.Value,
                        row_height = labelParam.RowHeight,
                        text_height = labelParam.TextHeight,
                        color = labelParam.Color.ToArgb()
                    };

                case StrategyParameterType.Button:
                    return new
                    {
                        name = param.Name,
                        type = "Button"
                    };

                default:
                    return null;
            }
        }

        private object SetBotParams(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            if (!parameters.TryGetProperty("parameters", out JsonElement paramsToSetElement)
                || paramsToSetElement.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("parameters is required and must be an object");
            }

            BotPanel bot = FindBot(master, botIdElement);
            List<string> updated = new List<string>();
            List<string> notFound = new List<string>();

            foreach (JsonProperty property in paramsToSetElement.EnumerateObject())
            {
                string paramName = property.Name;
                IIStrategyParameter targetParam = bot.Parameters?.Find(p => p.Name == paramName);

                if (targetParam == null)
                {
                    notFound.Add(paramName);
                    continue;
                }

                SetParameterValue(targetParam, property.Value);
                updated.Add(paramName);
            }

            // BotPanel не пишет параметры в файл первые 3 с после их загрузки; bot_create + bot_set_params подряд
            // попадали в эту паузу, и после перезапуска робот поднимался с умолчаниями (BybitCopy150, 21-22.10.2026)
            if (updated.Count > 0)
            {
                bot.SaveParameters(true);
            }

            return new
            {
                updated = updated,
                updated_count = updated.Count,
                not_found = notFound,
                not_found_count = notFound.Count
            };
        }

        private object ClickBotParamButton(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            if (!parameters.TryGetProperty("param_name", out JsonElement paramNameElement)
                || paramNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("param_name is required and must be a string");
            }

            string paramName = paramNameElement.GetString();

            BotPanel bot = FindBot(master, botIdElement);

            IIStrategyParameter param = bot.Parameters?.Find(p => p.Name == paramName);

            if (param == null)
            {
                throw new ArgumentException($"Parameter '{paramName}' not found in robot '{bot.NameStrategyUniq}'");
            }

            if (param.Type != StrategyParameterType.Button)
            {
                throw new ArgumentException($"Parameter '{paramName}' of robot '{bot.NameStrategyUniq}' is not a button (type: {param.Type})");
            }

            StrategyParameterButton button = (StrategyParameterButton)param;

            try
            {
                if (MainWindow.GetDispatcher.CheckAccess())
                {
                    button.Click();
                }
                else
                {
                    MainWindow.GetDispatcher.Invoke(() => button.Click());
                }
            }
            catch (Exception error)
            {
                throw new InvalidOperationException(
                    $"Click on button '{paramName}' of robot '{bot.NameStrategyUniq}' failed: {error.Message}", error);
            }

            return new
            {
                bot = bot.NameStrategyUniq,
                param_name = button.Name,
                clicked = true
            };
        }

        private void SetParameterValue(IIStrategyParameter parameter, JsonElement valueElement)
        {
            switch (parameter.Type)
            {
                case StrategyParameterType.Int:
                    if (valueElement.ValueKind == JsonValueKind.Number && valueElement.TryGetInt32(out int intValue))
                    {
                        ((StrategyParameterInt)parameter).ValueInt = intValue;
                    }
                    else
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' requires an integer value");
                    }
                    break;

                case StrategyParameterType.Decimal:
                    if (valueElement.ValueKind == JsonValueKind.Number && valueElement.TryGetDecimal(out decimal decimalValue))
                    {
                        ((StrategyParameterDecimal)parameter).ValueDecimal = decimalValue;
                    }
                    else
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' requires a decimal value");
                    }
                    break;

                case StrategyParameterType.String:
                    if (valueElement.ValueKind == JsonValueKind.String)
                    {
                        ((StrategyParameterString)parameter).ValueString = valueElement.GetString();
                    }
                    else
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' requires a string value");
                    }
                    break;

                case StrategyParameterType.Bool:
                    if (valueElement.ValueKind == JsonValueKind.True || valueElement.ValueKind == JsonValueKind.False)
                    {
                        ((StrategyParameterBool)parameter).ValueBool = valueElement.GetBoolean();
                    }
                    else
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' requires a boolean value");
                    }
                    break;

                case StrategyParameterType.TimeOfDay:
                    if (valueElement.ValueKind == JsonValueKind.String
                        && TimeSpan.TryParse(valueElement.GetString(), out TimeSpan timeSpan))
                    {
                        StrategyParameterTimeOfDay timeParam = (StrategyParameterTimeOfDay)parameter;

                        // LoadParamFromString поднимает ValueChange, по которому BotPanel
                        // сохраняет параметры в файл. Прямая запись в Value.Hour/Minute/...
                        // событие не поднимает, и изменение теряется при перезапуске терминала.
                        timeParam.LoadParamFromString(new[]
                        {
                            timeParam.Name,
                            $"{timeSpan.Hours}:{timeSpan.Minutes}:{timeSpan.Seconds}:{timeSpan.Milliseconds}"
                        });
                    }
                    else
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' requires a time value in HH:MM:SS format");
                    }
                    break;

                case StrategyParameterType.CheckBox:
                    if (valueElement.ValueKind == JsonValueKind.True || valueElement.ValueKind == JsonValueKind.False)
                    {
                        ((StrategyParameterCheckBox)parameter).CheckState = valueElement.GetBoolean()
                            ? CheckState.Checked
                            : CheckState.Unchecked;
                    }
                    else if (valueElement.ValueKind == JsonValueKind.String && TryParseSingleEnumName<CheckState>(valueElement.GetString(), true, out CheckState checkState))
                    {
                        ((StrategyParameterCheckBox)parameter).CheckState = checkState;
                    }
                    else
                    {
                        // bug-0679 R4: число или список через запятую — новый различимый текст, неизвестное имя — старый
                        if (valueElement.ValueKind == JsonValueKind.String)
                        {
                            string checkStateStr = (valueElement.GetString() ?? string.Empty).Trim();

                            if (checkStateStr.Length > 0 && (!char.IsLetter(checkStateStr[0]) || checkStateStr.Contains(',')))
                            {
                                throw new ArgumentException($"Parameter '{parameter.Name}' must be a single CheckState value, got '{valueElement.GetString()}'");
                            }
                        }

                        throw new ArgumentException($"Parameter '{parameter.Name}' requires a boolean or CheckState value");
                    }
                    break;

                case StrategyParameterType.DecimalCheckBox:
                    if (valueElement.ValueKind == JsonValueKind.Number && valueElement.TryGetDecimal(out decimal decimalCheckValue))
                    {
                        ((StrategyParameterDecimalCheckBox)parameter).ValueDecimal = decimalCheckValue;
                    }
                    else if (valueElement.ValueKind == JsonValueKind.Object
                        && valueElement.TryGetProperty("value", out JsonElement decimalCheckValueElement)
                        && decimalCheckValueElement.TryGetDecimal(out decimal objectDecimalValue))
                    {
                        StrategyParameterDecimalCheckBox decimalCheckBox = (StrategyParameterDecimalCheckBox)parameter;
                        decimalCheckBox.ValueDecimal = objectDecimalValue;
                        if (valueElement.TryGetProperty("checked", out JsonElement checkedValue)
                            && (checkedValue.ValueKind == JsonValueKind.True || checkedValue.ValueKind == JsonValueKind.False))
                            decimalCheckBox.CheckState = checkedValue.GetBoolean() ? CheckState.Checked : CheckState.Unchecked;
                    }
                    else
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' requires a decimal value");
                    }
                    break;

                default:
                    throw new InvalidOperationException($"Parameter type '{parameter.Type}' is not supported for setting");
            }
        }

        private object GetBotSources(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            List<object> sources = new List<object>();

            AddSources(sources, bot.TabsSimple, "Simple");
            AddSources(sources, bot.TabsScreener, "Screener");
            AddSources(sources, bot.TabsIndex, "Index");
            AddSources(sources, bot.TabsCluster, "Cluster");
            AddSources(sources, bot.TabsPair, "Pair");
            AddSources(sources, bot.TabsPolygon, "Polygon");
            AddSources(sources, bot.TabsNews, "News");

            return new { sources = sources, count = sources.Count };
        }

        private object GetBotChartSnapshot(JsonElement parameters)
        {
            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            string tabName = GetRequiredString(parameters, "tab_name");
            int requestedCount = GetOptionalInt(parameters, "candle_count") ?? 500;
            if (requestedCount < 1 || requestedCount > 2000)
            {
                throw new ArgumentOutOfRangeException("candle_count", "candle_count must be between 1 and 2000");
            }

            BotPanel bot = FindBot(GetMasterRequired(), botIdElement);
            BotTabSimple tab = FindBotTabSimple(bot, tabName);
            ConnectorCandles connector = tab.Connector;
            if (connector == null)
            {
                throw new InvalidOperationException($"Simple tab '{tabName}' has no candle connector");
            }

            List<Candle> sourceCandles = tab.CandlesAll;
            Candle[] candleSnapshot = sourceCandles == null ? Array.Empty<Candle>() : sourceCandles.ToArray();
            int startIndex = Math.Max(0, candleSnapshot.Length - requestedCount);
            List<object> candles = new List<object>(candleSnapshot.Length - startIndex);
            string lastBarTimeUtc = null;

            for (int i = startIndex; i < candleSnapshot.Length; i++)
            {
                Candle candle = candleSnapshot[i];
                if (candle == null)
                {
                    continue;
                }

                lastBarTimeUtc = candle.TimeStart.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
                candles.Add(new
                {
                    time_utc = lastBarTimeUtc,
                    open = candle.Open,
                    high = candle.High,
                    low = candle.Low,
                    close = candle.Close,
                    volume = candle.Volume,
                    state = candle.State.ToString(),
                    is_complete = candle.State == CandleState.Finished
                });
            }

            return new
            {
                status = candles.Count == 0 ? "NoData" : "Ok",
                bot_id = bot.NameStrategyUniq,
                bot_class = bot.GetNameStrategyType(),
                tab_name = tab.TabName,
                source_type = "Simple",
                server_type = connector.ServerType.ToString(),
                server_full_name = connector.ServerFullName,
                security_class = connector.SecurityClass,
                security_name = connector.SecurityName,
                time_frame = connector.TimeFrame.ToString(),
                emulator_is_on = connector.EmulatorIsOn,
                server_stop_orders_supported = tab.ServerIsSupportStopOrders,
                server_stop_orders_is_on = tab.ServerStopOrdersIsOn,
                snapshot_time_utc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                last_bar_time_utc = lastBarTimeUtc,
                requested_count = requestedCount,
                count = candles.Count,
                candles = candles
            };
        }

        // Роботы.VPS: удалённое окно графика рисует индикаторы САМО, локально пересчитывая их из уже
        // стримящихся свечей (ChartCandleMaster умеет это без единого лишнего вызова к серверу — расчёт
        // чисто клиентский) — для обычных, формульных индикаторов (Sma/Rsi/...) этого достаточно.
        // Единственное, чего клиент не может знать сам, — ЧТО именно стратегия бота нарисовала на своём
        // графике (тип индикатора/область/параметры). Этот инструмент — "перепись" уже настроенных
        // индикаторов вкладки.
        // Исключение — индикаторы вроде EmptyIndicator, у которых OnProcess ничего не делает: расчёт
        // целиком идёт в коде самого бота, который сам пишет значения прямо в DataSeries. Для них
        // локальный Process(candles) клиента не восстановит историю (и не обновит текущее значение) —
        // взять эти значения можно только с сервера, поэтому data_series отдаётся всегда (клиент сам
        // решает, использовать ли готовые значения или доверять собственному пересчёту).
        // Только Aindicator (скриптовые) реконструируемы по имени класса через IndicatorsFactory — легаси
        // индикаторы (реализующие IIndicator напрямую, не через Aindicator) отдаются с is_supported=false
        // и без parameters/data_series, чтобы клиент не пытался угадать их конструктор.
        private object GetBotChartIndicators(JsonElement parameters)
        {
            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            string tabName = GetRequiredString(parameters, "tab_name");
            int requestedCount = GetOptionalInt(parameters, "candle_count") ?? 500;
            if (requestedCount < 1 || requestedCount > 2000)
            {
                throw new ArgumentOutOfRangeException("candle_count", "candle_count must be between 1 and 2000");
            }

            BotPanel bot = FindBot(GetMasterRequired(), botIdElement);
            BotTabSimple tab = FindBotTabSimple(bot, tabName);

            List<object> result = new List<object>();
            List<IIndicator> indicators = tab.Indicators;

            for (int i = 0; indicators != null && i < indicators.Count; i++)
            {
                IIndicator indicator = indicators[i];
                if (indicator == null)
                {
                    continue;
                }

                bool isSupported = indicator is Aindicator;
                List<object> parameterDtos = new List<object>();
                List<object> dataSeriesDtos = new List<object>();

                if (isSupported)
                {
                    Aindicator aIndicator = (Aindicator)indicator;
                    List<IndicatorParameter> indicatorParameters = aIndicator.Parameters;

                    for (int p = 0; indicatorParameters != null && p < indicatorParameters.Count; p++)
                    {
                        IndicatorParameter param = indicatorParameters[p];
                        if (param == null)
                        {
                            continue;
                        }

                        object dto;
                        if (param.Type == IndicatorParameterType.Int)
                        {
                            dto = new { name = param.Name, type = "Int", value_int = ((IndicatorParameterInt)param).ValueInt };
                        }
                        else if (param.Type == IndicatorParameterType.Decimal)
                        {
                            dto = new { name = param.Name, type = "Decimal", value_decimal = ((IndicatorParameterDecimal)param).ValueDecimal };
                        }
                        else if (param.Type == IndicatorParameterType.Bool)
                        {
                            dto = new { name = param.Name, type = "Bool", value_bool = ((IndicatorParameterBool)param).ValueBool };
                        }
                        else if (param.Type == IndicatorParameterType.String)
                        {
                            dto = new { name = param.Name, type = "String", value_string = ((IndicatorParameterString)param).ValueString };
                        }
                        else
                        {
                            dto = new { name = param.Name, type = param.Type.ToString() };
                        }

                        parameterDtos.Add(dto);
                    }

                    List<IndicatorDataSeries> dataSeries = aIndicator.DataSeries;

                    for (int s = 0; dataSeries != null && s < dataSeries.Count; s++)
                    {
                        IndicatorDataSeries series = dataSeries[s];
                        if (series == null)
                        {
                            continue;
                        }

                        // Индекс s — тот же порядок, что использует клиентский PaintIndicator для имени
                        // серии на графике ("indicator.Name + i"), поэтому data_series отдаётся позиционно,
                        // а не по Name/NameSeries.
                        List<decimal> values = series.Values;
                        int count = values?.Count ?? 0;
                        int startIndex = Math.Max(0, count - requestedCount);
                        List<decimal> tail = new List<decimal>(count - startIndex);

                        for (int v = startIndex; v < count; v++)
                        {
                            tail.Add(values[v]);
                        }

                        // Цвет серии на сервере может отличаться от жёсткого дефолта, заданного в
                        // OnStateChange индикатора (пользователь мог сменить его в настройках индикатора
                        // на самом боте) — отдаём ARGB, чтобы клиент красил линию так же, как сервер.
                        // Толщина линии и режим "ноль - разрыв" тоже задаются роботом (яркая толстая копия
                        // активной зоны у FF144/FF145), поэтому отдаём их клиенту: иначе панель рисует всё
                        // тонким и показывает нули как точки на нуле вместо разрывов
                        dataSeriesDtos.Add(new
                        {
                            values = tail,
                            color_argb = series.Color.ToArgb(),
                            line_width = series.LineWidth,
                            zero_is_gap = series.ZeroIsGap
                        });
                    }
                }

                result.Add(new
                {
                    name = indicator.Name,
                    type_name = indicator.GetType().Name,
                    area = indicator.NameArea,
                    can_delete = indicator.CanDelete,
                    is_supported = isSupported,
                    parameters = parameterDtos,
                    data_series = dataSeriesDtos
                });
            }

            return new { indicators = result, count = result.Count };
        }

        private object GetBotChartMarketDepth(JsonElement parameters)
        {
            if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("bot_id", out JsonElement botId))
            {
                throw new ArgumentException("bot_id is required");
            }

            string tabName = GetRequiredString(parameters, "tab_name");
            int levelCount = GetOptionalInt(parameters, "level_count") ?? 25;
            if (levelCount < 1 || levelCount > 50)
            {
                throw new ArgumentOutOfRangeException("level_count", "level_count must be between 1 and 50");
            }

            Func<object> read = () =>
            {
                BotTabSimple tab = FindBotTabSimple(FindBot(GetMasterRequired(), botId), tabName);
                AServer server = tab.Connector?.MyServer as AServer;
                MarketDepth depth = server?.GetLatestMarketDepthForRemoteView(tab.Security?.Name) ?? tab.MarketDepth;
                bool fullDepthEnabled = server?._needToUseFullMarketDepth?.Value == true;
                if (depth == null)
                {
                    return new
                    {
                        status = "NoData",
                        mode = fullDepthEnabled ? "Full" : "BidAsk",
                        tab_name = tab.TabName,
                        security_name = tab.Security?.Name,
                        server_status = server?.ServerStatus.ToString() ?? "Unavailable",
                        market_depth_updates_received = server?.RemoteMarketDepthUpdateCount ?? 0,
                        last_market_depth_security = server?.RemoteMarketDepthLastSecurity ?? string.Empty,
                        bids = new object[0],
                        asks = new object[0]
                    };
                }

                if (!fullDepthEnabled)
                {
                    return new
                    {
                        status = "Ok",
                        mode = "BidAsk",
                        tab_name = tab.TabName,
                        security_name = tab.Security?.Name ?? string.Empty,
                        time_utc = depth.Time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                        market_depth_updates_received = server?.RemoteMarketDepthUpdateCount ?? 0,
                        best_bid = depth.Bids != null && depth.Bids.Count > 0 ? depth.Bids[0].Price : 0d,
                        best_ask = depth.Asks != null && depth.Asks.Count > 0 ? depth.Asks[0].Price : 0d
                    };
                }

                var bids = (depth.Bids ?? new List<MarketDepthLevel>()).Take(levelCount)
                    .Select(level => new { price = level.Price, volume = level.Bid }).ToArray();
                var asks = (depth.Asks ?? new List<MarketDepthLevel>()).Take(levelCount)
                    .Select(level => new { price = level.Price, volume = level.Ask }).ToArray();
                return new
                {
                    status = "Ok",
                    mode = "Full",
                    tab_name = tab.TabName,
                    security_name = tab.Security?.Name ?? string.Empty,
                    time_utc = depth.Time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                    market_depth_updates_received = server?.RemoteMarketDepthUpdateCount ?? 0,
                    bids,
                    asks
                };
            };

            return MainWindow.GetDispatcher.CheckAccess() ? read() : MainWindow.GetDispatcher.Invoke(read);
        }

        private object ExecuteBotChartAction(JsonElement parameters)
        {
            if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("bot_id", out JsonElement botId))
            {
                throw new ArgumentException("bot_id is required");
            }

            string tabName = GetRequiredString(parameters, "tab_name");
            string action = GetRequiredString(parameters, "action");
            BotTabSimple tab = FindBotTabSimple(FindBot(GetMasterRequired(), botId), tabName);

            decimal ReadDecimal(string name, decimal defaultValue = 0)
            {
                if (!parameters.TryGetProperty(name, out JsonElement value)) return defaultValue;
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out decimal parsed))
                    throw new ArgumentException(name + " must be a number");
                return parsed;
            }

            bool ReadBool(string name, bool defaultValue = false)
            {
                if (!parameters.TryGetProperty(name, out JsonElement value)) return defaultValue;
                if (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False)
                    throw new ArgumentException(name + " must be a boolean");
                return value.GetBoolean();
            }

            Func<object> execute = () =>
            {
                if (action == "CancelOrders")
                {
                    tab.CloseAllOrderInSystem();
                    return new { status = "Dispatched", action, tab_name = tab.TabName };
                }

                if (action == "SetEmulator")
                {
                    tab.EmulatorIsOn = ReadBool("emulator_is_on");
                    return new { status = "Updated", action, emulator_is_on = tab.EmulatorIsOn };
                }

                if (action == "SetServerStopOrders")
                {
                    if (!tab.ServerIsSupportStopOrders && ReadBool("server_stop"))
                        throw new InvalidOperationException("This connector does not support server stop orders");
                    tab.ServerStopOrdersIsOn = ReadBool("server_stop");
                    return new { status = "Updated", action, server_stop_orders_is_on = tab.ServerStopOrdersIsOn };
                }

                decimal volume = ReadDecimal("volume");
                if (volume <= 0) throw new ArgumentOutOfRangeException("volume", "volume must be greater than zero");
                decimal price = ReadDecimal("price");
                decimal activationPrice = ReadDecimal("activation_price");
                Position position = null;

                switch (action)
                {
                    case "BuyAtMarket": position = tab.BuyAtMarket(volume); break;
                    case "SellAtMarket": position = tab.SellAtMarket(volume); break;
                    case "BuyAtLimit":
                        if (price == 0) throw new ArgumentException("price must not be zero");
                        position = tab.BuyAtLimit(volume, price);
                        break;
                    case "SellAtLimit":
                        if (price == 0) throw new ArgumentException("price must not be zero");
                        position = tab.SellAtLimit(volume, price);
                        break;
                    case "BuyAtStop":
                    case "SellAtStop":
                    {
                        if (price == 0 || activationPrice == 0) throw new ArgumentException("price and activation_price must not be zero");
                        StopActivateType activateType = Enum.TryParse(GetOptionalString(parameters, "stop_activate_type"), true, out StopActivateType parsedActivate)
                            ? parsedActivate : StopActivateType.HigherOrEqual;
                        PositionOpenerToStopLifeTimeType lifeType = Enum.TryParse(GetOptionalString(parameters, "lifetime_type"), true, out PositionOpenerToStopLifeTimeType parsedLife)
                            ? parsedLife : PositionOpenerToStopLifeTimeType.CandlesCount;
                        int lifeTime = GetOptionalInt(parameters, "lifetime_bars") ?? 1;
                        bool serverStop = ReadBool("server_stop");
                        if (serverStop && !tab.ServerIsSupportStopOrders) throw new InvalidOperationException("This connector does not support server stop orders");
                        if (action == "BuyAtStop")
                        {
                            if (serverStop) tab.BuyAtStopOnServer(volume, price, activationPrice, "userSendBuyAtStopFromUi");
                            else tab.BuyAtStop(volume, price, activationPrice, activateType, lifeTime, "userSendBuyAtStopFromUi", lifeType);
                        }
                        else
                        {
                            if (serverStop) tab.SellAtStopOnServer(volume, price, activationPrice, "userSendSellAtStopFromUi");
                            else tab.SellAtStop(volume, price, activationPrice, activateType, lifeTime, "userSendSellAtStopFromUi", lifeType);
                        }
                        break;
                    }
                    case "BuyAtStopMarket":
                    case "SellAtStopMarket":
                    {
                        if (activationPrice == 0) throw new ArgumentException("activation_price must not be zero");
                        StopActivateType activateType = Enum.TryParse(GetOptionalString(parameters, "stop_activate_type"), true, out StopActivateType parsedActivate)
                            ? parsedActivate : StopActivateType.HigherOrEqual;
                        PositionOpenerToStopLifeTimeType lifeType = Enum.TryParse(GetOptionalString(parameters, "lifetime_type"), true, out PositionOpenerToStopLifeTimeType parsedLife)
                            ? parsedLife : PositionOpenerToStopLifeTimeType.CandlesCount;
                        int lifeTime = GetOptionalInt(parameters, "lifetime_bars") ?? 1;
                        bool serverStop = ReadBool("server_stop");
                        if (serverStop && !tab.ServerIsSupportStopOrders) throw new InvalidOperationException("This connector does not support server stop orders");
                        if (action == "BuyAtStopMarket")
                        {
                            if (serverStop) tab.BuyAtStopMarketOnServer(volume, activationPrice, "userSendBuyAtStopMarketFromUi");
                            else tab.BuyAtStopMarket(volume, activationPrice, activationPrice, activateType, lifeTime, "userSendBuyAtStopMarketFromUi", lifeType);
                        }
                        else
                        {
                            if (serverStop) tab.SellAtStopMarketOnServer(volume, activationPrice, "userSendSellAtStopMarketFromUi");
                            else tab.SellAtStopMarket(volume, activationPrice, activationPrice, activateType, lifeTime, "userSendSellAtStopMarketFromUi", lifeType);
                        }
                        break;
                    }
                    case "BuyAtFake":
                    case "SellAtFake":
                    {
                        if (price <= 0) throw new ArgumentException("price must be greater than zero");
                        DateTime time = DateTime.Now;
                        string timeText = GetOptionalString(parameters, "time_local");
                        if (!string.IsNullOrWhiteSpace(timeText)
                            && !DateTime.TryParse(timeText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out time))
                            throw new ArgumentException("time_local must be a round-trip DateTime");
                        position = action == "BuyAtFake" ? tab.BuyAtFake(volume, price, time) : tab.SellAtFake(volume, price, time);
                        break;
                    }
                    default:
                        throw new ArgumentException("Unknown chart action: " + action);
                }

                return new
                {
                    status = position == null ? "Dispatched" : "PositionCreated",
                    action,
                    tab_name = tab.TabName,
                    position_number = position?.Number,
                    emulator_is_on = tab.EmulatorIsOn
                };
            };

            return MainWindow.GetDispatcher.CheckAccess() ? execute() : MainWindow.GetDispatcher.Invoke(execute);
        }

        private object ChangeBotChartAlert(JsonElement parameters)
        {
            string operation = GetRequiredString(parameters, "operation");
            if (operation != "create" && operation != "update" && operation != "delete") throw new ArgumentException("Unknown operation");
            string name = operation == "create" ? null : GetRequiredString(parameters, "name");
            string expected = operation == "create" ? null : GetRequiredString(parameters, "expected");
            IIAlert replacement = operation == "delete" ? null : AlertRemoteSettings.Create(
                GetRequiredString(parameters, "alert_type"), parameters.GetProperty("settings"));
            RunOnDispatcher(() => {
                BotTabSimple tab = FindBotTabSimple(FindBot(GetMasterRequired(), parameters.GetProperty("bot_id")), GetRequiredString(parameters, "tab_name"));
                if (tab._alerts == null) throw new InvalidOperationException("Alerts are unavailable on this tab");
                tab._alerts.ChangeRemoteAlert(operation, name, expected, replacement);
            });
            return new { success = true };
        }

        private object GetBotChartAlerts(JsonElement parameters)
        {
            if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("bot_id", out JsonElement botId))
            {
                throw new ArgumentException("bot_id is required");
            }

            string tabName = GetRequiredString(parameters, "tab_name");
            Func<object> read = () =>
            {
                BotTabSimple tab = FindBotTabSimple(FindBot(GetMasterRequired(), botId), tabName);
                List<object> alerts = tab._alerts?.GetAlertStates() ?? new List<object>();
                return new { tab_name = tab.TabName, alerts, count = alerts.Count };
            };

            return MainWindow.GetDispatcher.CheckAccess() ? read() : MainWindow.GetDispatcher.Invoke(read);
        }

        private object GetBotChartLog(JsonElement parameters)
        {
            if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("bot_id", out JsonElement botId))
            {
                throw new ArgumentException("bot_id is required");
            }

            string tabName = GetRequiredString(parameters, "tab_name");
            int count = GetOptionalInt(parameters, "count") ?? 200;
            if (count < 1 || count > 500)
            {
                throw new ArgumentOutOfRangeException("count", "count must be between 1 and 500");
            }

            BotTabSimple tab = FindBotTabSimple(FindBot(GetMasterRequired(), botId), tabName);
            List<LogMessage> messages = tab.GetLastLogMessages(count);
            return new
            {
                tab_name = tab.TabName,
                count = messages.Count,
                messages = messages.Select(message => new
                {
                    time = message.Time.ToString("O", CultureInfo.InvariantCulture),
                    type = message.Type.ToString(),
                    message = message.Message
                }).ToArray()
            };
        }
        private void AddSources<T>(List<object> sources, List<T> tabs, string type)
        {
            if (tabs == null)
            {
                return;
            }

            for (int i = 0; i < tabs.Count; i++)
            {
                T tab = tabs[i];
                string tabName = GetTabName(tab);
                sources.Add(new
                {
                    type = type,
                    name = tabName
                });
            }
        }

        private string GetTabName<T>(T tab)
        {
            if (tab == null)
            {
                return null;
            }

            System.Reflection.PropertyInfo property = typeof(T).GetProperty("TabName");
            if (property != null)
            {
                return property.GetValue(tab) as string;
            }

            return tab.ToString();
        }

        private object GetBotConfigTabSimple(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);

            if (!parameters.TryGetProperty("tab_name", out JsonElement tabNameElement)
                || tabNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("tab_name is required");
            }

            string tabName = tabNameElement.GetString();
            BotTabSimple tab = FindBotTabSimple(bot, tabName);
            ConnectorCandles connector = tab.Connector;

            bool buildNonTradingCandles = false;
            if (connector.TimeFrameBuilder.CandleSeriesRealization is Simple simpleSeries)
            {
                buildNonTradingCandles = simpleSeries.BuildNonTradingCandles.ValueBool;
            }

            List<object> candleSeriesParameters = new List<object>();
            List<ICandleSeriesParameter> seriesParameters = connector.TimeFrameBuilder.CandleSeriesRealization?.Parameters;
            for (int i = 0; seriesParameters != null && i < seriesParameters.Count; i++)
            {
                ICandleSeriesParameter parameter = seriesParameters[i];
                object value = parameter.Type == CandlesParameterType.Int
                    ? (object)((CandlesParameterInt)parameter).ValueInt
                    : parameter.Type == CandlesParameterType.Decimal
                        ? ((CandlesParameterDecimal)parameter).ValueDecimal
                        : parameter.Type == CandlesParameterType.Bool
                            ? ((CandlesParameterBool)parameter).ValueBool
                            : ((CandlesParameterString)parameter).ValueString;
                List<string> values = parameter.Type == CandlesParameterType.StringCollection
                    ? ((CandlesParameterString)parameter).ValuesString
                    : null;
                candleSeriesParameters.Add(new
                {
                    sys_name = parameter.SysName,
                    label = parameter.Label,
                    type = parameter.Type.ToString(),
                    value = value,
                    values = values
                });
            }

            return new
            {
                server_type = connector.ServerType.ToString(),
                server_full_name = connector.ServerFullName,
                portfolio_name = connector.PortfolioName,
                emulator_is_on = connector.EmulatorIsOn,
                commission_type = connector.CommissionType.ToString(),
                commission_value = connector.CommissionValue,
                security_class = connector.SecurityClass,
                security_name = connector.SecurityName,
                events_is_on = connector.EventsIsOn,
                candle_market_data_type = connector.CandleMarketDataType.ToString(),
                candle_create_method_type = connector.CandleCreateMethodType,
                time_frame = connector.TimeFrame.ToString(),
                save_trades_in_candles = connector.SaveTradesInCandles,
                build_non_trading_candles = buildNonTradingCandles,
                candle_series_parameters = candleSeriesParameters,
                candle_create_method_types = CandleFactory.GetCandlesNames()
            };
        }

        private object GetDataFreshness(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }
            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }
            BotPanel bot = FindBot(master, botIdElement);

            List<BotTabSimple> tabs;
            if (parameters.TryGetProperty("tab_name", out JsonElement tabNameElement))
            {
                if (tabNameElement.ValueKind != JsonValueKind.String) { throw new ArgumentException("tab_name must be a string"); }
                tabs = new List<BotTabSimple> { FindBotTabSimple(bot, tabNameElement.GetString()) };
            }
            else
            {
                tabs = new List<BotTabSimple>();
                for (int i = 0; bot.TabsSimple != null && i < bot.TabsSimple.Count; i++)
                {
                    if (bot.TabsSimple[i] != null) { tabs.Add(bot.TabsSimple[i]); }
                }
            }

            List<object> result = new List<object>();
            foreach (BotTabSimple tab in tabs)
            {
                ConnectorCandles connector = tab.Connector;
                bool isConnected = tab.IsConnected;
                // Возраст мерим от ServerTime сервера напрямую: обёртка MarketTime даёт wall-Now без сервера, а у теневых авто-свойств ServerTime штамп не проставляется
                DateTime timeServer = connector?.MyServer?.ServerTime ?? DateTime.MinValue;
                // Live-лента AServer: читаем только под гейтом is_connected, иначе GetAllTradesToSecurity сыпет Error в лог движка
                List<Trade> trades = isConnected ? tab.Trades : null;
                Trade lastTrade = LastTradeSafe(trades);
                List<Candle> candles = tab.CandlesAll;
                Candle lastCandle = LastCandleSafe(candles);
                double? tickAge = AgeSeconds(timeServer, lastTrade?.Time);
                double? candleAge = AgeSeconds(timeServer, lastCandle?.TimeStart);
                double timeFrameSeconds = connector?.TimeFrameTimeSpan.TotalSeconds ?? 0;
                bool timeframeBased = connector != null && connector.TimeFrame != TimeFrame.Tick && timeFrameSeconds > 0;
                DataFreshnessVerdict verdict = ClassifyFreshness(isConnected, tab.IsNonTradePeriodInConnector, timeframeBased, timeFrameSeconds, tickAge, candleAge, out string reason);
                if (!isConnected && reason.Length == 0) { reason = "subscription not active"; }
                else if (verdict == DataFreshnessVerdict.NoData && timeServer <= DateTime.MinValue) { reason = "no server time stamp"; }
                result.Add(new
                {
                    tab_name = tab.TabName,
                    security_name = connector?.SecurityName,
                    security_class = connector?.SecurityClass,
                    server_status = tab.ServerStatus.ToString(),
                    is_connected = isConnected,
                    is_non_trade_period = tab.IsNonTradePeriodInConnector,
                    time_frame = connector?.TimeFrame.ToString(),
                    time_frame_seconds = timeFrameSeconds,
                    timeframe_based = timeframeBased,
                    candle_series = connector?.TimeFrameBuilder?.CandleSeriesRealization?.GetType().Name,
                    time_server = timeServer > DateTime.MinValue ? timeServer.ToString("O") : null,
                    trades_count = isConnected ? trades?.Count : (int?)null,
                    last_trade_time = lastTrade?.Time.ToString("O"),
                    last_trade_price = lastTrade?.Price,
                    last_trade_volume = lastTrade?.Volume,
                    candles_count = candles?.Count,
                    last_candle_time_start = lastCandle?.TimeStart.ToString("O"),
                    last_candle_state = lastCandle?.State.ToString(),
                    tick_age_seconds = tickAge,
                    candle_age_seconds = candleAge,
                    freshness = verdict switch { DataFreshnessVerdict.Disconnected => "disconnected", DataFreshnessVerdict.NoData => "no_data", DataFreshnessVerdict.Stale => "stale", _ => "fresh" },
                    reason = reason
                });
            }
            return new { bot_name = bot.NameStrategyUniq, tabs = result, count = result.Count };
        }

        private object SetBotConfigTabSimple(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            McpConfigPayloadValidator.Validate(parameters, "bot_set_config_tab_simple", SendLog);

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);

            if (!parameters.TryGetProperty("tab_name", out JsonElement tabNameElement)
                || tabNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("tab_name is required");
            }

            string tabName = tabNameElement.GetString();
            BotTabSimple tab = FindBotTabSimple(bot, tabName);

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                ApplyBotConfigTabSimple(tab, parameters);
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(() => ApplyBotConfigTabSimple(tab, parameters));
            }

            return GetBotConfigTabSimple(parameters);
        }

        private void ApplyBotConfigTabSimple(BotTabSimple tab, JsonElement parameters)
        {
            ConnectorCandles connector = tab.Connector;

            if (parameters.TryGetProperty("server_type", out JsonElement serverTypeElement)
                && serverTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleServerType(serverTypeElement.GetString(), out ServerType serverType))
            {
                connector.ServerType = serverType;
            }

            if (parameters.TryGetProperty("server_full_name", out JsonElement serverFullNameElement)
                && serverFullNameElement.ValueKind == JsonValueKind.String)
            {
                connector.ServerFullName = serverFullNameElement.GetString();
            }

            if (parameters.TryGetProperty("portfolio_name", out JsonElement portfolioNameElement)
                && portfolioNameElement.ValueKind == JsonValueKind.String)
            {
                connector.PortfolioName = portfolioNameElement.GetString();
            }

            if (parameters.TryGetProperty("emulator_is_on", out JsonElement emulatorIsOnElement)
                && (emulatorIsOnElement.ValueKind == JsonValueKind.True || emulatorIsOnElement.ValueKind == JsonValueKind.False))
            {
                connector.EmulatorIsOn = emulatorIsOnElement.GetBoolean();
            }

            if (parameters.TryGetProperty("commission_type", out JsonElement commissionTypeElement)
                && commissionTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<CommissionType>(commissionTypeElement.GetString(), true, out CommissionType commissionType))
            {
                // через вкладку: она пишет и в журнал (позиции и файл DealController.txt), и в коннектор;
                // запись только в коннектор не применялась к позициям и терялась после перезапуска
                tab.CommissionType = commissionType;
            }

            if (parameters.TryGetProperty("commission_value", out JsonElement commissionValueElement)
                && commissionValueElement.ValueKind == JsonValueKind.Number
                && commissionValueElement.TryGetDecimal(out decimal commissionValue))
            {
                tab.CommissionValue = commissionValue;   // см. выше
            }

            if (parameters.TryGetProperty("events_is_on", out JsonElement eventsIsOnElement)
                && (eventsIsOnElement.ValueKind == JsonValueKind.True || eventsIsOnElement.ValueKind == JsonValueKind.False))
            {
                connector.EventsIsOn = eventsIsOnElement.GetBoolean();
            }

            if (parameters.TryGetProperty("candle_market_data_type", out JsonElement candleMarketDataTypeElement)
                && candleMarketDataTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<CandleMarketDataType>(candleMarketDataTypeElement.GetString(), true, out CandleMarketDataType candleMarketDataType))
            {
                connector.CandleMarketDataType = candleMarketDataType;
            }

            if (parameters.TryGetProperty("candle_create_method_type", out JsonElement candleCreateMethodTypeElement)
                && candleCreateMethodTypeElement.ValueKind == JsonValueKind.String)
            {
                connector.CandleCreateMethodType = candleCreateMethodTypeElement.GetString();
            }

            if (parameters.TryGetProperty("time_frame", out JsonElement timeFrameElement)
                && timeFrameElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<TimeFrame>(timeFrameElement.GetString(), true, out TimeFrame timeFrame))
            {
                connector.TimeFrame = timeFrame;
            }

            if (parameters.TryGetProperty("save_trades_in_candles", out JsonElement saveTradesElement)
                && (saveTradesElement.ValueKind == JsonValueKind.True || saveTradesElement.ValueKind == JsonValueKind.False))
            {
                connector.SaveTradesInCandles = saveTradesElement.GetBoolean();
            }

            if (parameters.TryGetProperty("build_non_trading_candles", out JsonElement buildNonTradingElement)
                && (buildNonTradingElement.ValueKind == JsonValueKind.True || buildNonTradingElement.ValueKind == JsonValueKind.False))
            {
                if (connector.TimeFrameBuilder.CandleSeriesRealization is Simple simpleSeries)
                {
                    simpleSeries.BuildNonTradingCandles.ValueBool = buildNonTradingElement.GetBoolean();
                }
            }

            if (parameters.TryGetProperty("candle_series_parameters", out JsonElement seriesParametersElement)
                && seriesParametersElement.ValueKind == JsonValueKind.Array
                && connector.TimeFrameBuilder.CandleSeriesRealization?.Parameters != null)
            {
                List<ICandleSeriesParameter> currentParameters = connector.TimeFrameBuilder.CandleSeriesRealization.Parameters;
                foreach (JsonElement parameterElement in seriesParametersElement.EnumerateArray())
                {
                    if (!parameterElement.TryGetProperty("sys_name", out JsonElement nameElement)
                        || nameElement.ValueKind != JsonValueKind.String
                        || !parameterElement.TryGetProperty("value", out JsonElement valueElement))
                    {
                        continue;
                    }

                    string sysName = nameElement.GetString();
                    ICandleSeriesParameter target = currentParameters.Find(p => p.SysName == sysName);
                    if (target == null)
                    {
                        continue;
                    }

                    if (target.Type == CandlesParameterType.Int && valueElement.ValueKind == JsonValueKind.Number
                        && valueElement.TryGetInt32(out int intValue))
                    {
                        ((CandlesParameterInt)target).ValueInt = intValue;
                    }
                    else if (target.Type == CandlesParameterType.Decimal && valueElement.ValueKind == JsonValueKind.Number
                        && valueElement.TryGetDecimal(out decimal decimalValue))
                    {
                        ((CandlesParameterDecimal)target).ValueDecimal = decimalValue;
                    }
                    else if (target.Type == CandlesParameterType.Bool
                        && (valueElement.ValueKind == JsonValueKind.True || valueElement.ValueKind == JsonValueKind.False))
                    {
                        ((CandlesParameterBool)target).ValueBool = valueElement.GetBoolean();
                    }
                    else if (target.Type == CandlesParameterType.StringCollection && valueElement.ValueKind == JsonValueKind.String)
                    {
                        string selectedValue = valueElement.GetString();
                        List<string> allowedValues = ((CandlesParameterString)target).ValuesString;
                        if (allowedValues == null || allowedValues.Contains(selectedValue))
                        {
                            ((CandlesParameterString)target).ValueString = selectedValue;
                        }
                    }
                }
            }

            if (parameters.TryGetProperty("security_class", out JsonElement securityClassElement)
                && securityClassElement.ValueKind == JsonValueKind.String)
            {
                connector.SecurityClass = securityClassElement.GetString();
            }

            if (parameters.TryGetProperty("security_name", out JsonElement securityNameElement)
                && securityNameElement.ValueKind == JsonValueKind.String)
            {
                connector.SecurityName = securityNameElement.GetString();
            }

            connector.TimeFrameBuilder.Save();
            connector.Save();

            // A full config apply must always restart the subscription; no-op setters give no other signal.
            connector.ReconnectHard();
        }

        private BotTabSimple FindBotTabSimple(BotPanel bot, string tabName)
        {
            for (int i = 0; bot.TabsSimple != null && i < bot.TabsSimple.Count; i++)
            {
                if (bot.TabsSimple[i].TabName == tabName)
                {
                    return bot.TabsSimple[i];
                }
            }

            // a security of a screener ("5 Regimetab0") is a Simple tab too — so the chart tools work for it
            BotTabSimple child = FindScreenerChildTab(bot, tabName);

            if (child != null)
            {
                return child;
            }

            throw new ArgumentException($"Simple tab '{tabName}' not found in bot '{bot.NameStrategyUniq}'");
        }

        private static BotTabSimple FindScreenerChildTab(BotPanel bot, string childTabName)
        {
            if (bot.TabsScreener == null)
            {
                return null;
            }

            for (int i = 0; i < bot.TabsScreener.Count; i++)
            {
                List<BotTabSimple> tabs = bot.TabsScreener[i].Tabs;

                if (tabs == null)
                {
                    continue;
                }

                for (int j = 0; j < tabs.Count; j++)
                {
                    if (tabs[j] != null && tabs[j].TabName == childTabName)
                    {
                        return tabs[j];
                    }
                }
            }

            return null;
        }

        private static object MarginPolicyAnswer(ScreenerMarginPolicy.PolicyItem item)
        {
            return new
            {
                bot_id = item.BotId,
                tab_name = item.TabName,
                enabled = item.Enabled,
                margin_mode = item.Isolated ? "Isolated" : "Cross",
                leverage = item.Leverage,
                known_securities = item.Known.Count,
                status = item.Status
            };
        }

        private object GetScreenerMarginPolicy(JsonElement parameters)
        {
            BotPanel bot = FindBot(GetMasterRequired(), parameters.GetProperty("bot_id"));
            BotTabScreener screener = FindBotTabScreener(bot, GetRequiredString(parameters, "tab_name"));

            return MarginPolicyAnswer(ScreenerMarginPolicy.Get(bot.NameStrategyUniq, screener.TabName));
        }

        private object SetScreenerMarginPolicy(JsonElement parameters)
        {
            BotPanel bot = FindBot(GetMasterRequired(), parameters.GetProperty("bot_id"));
            BotTabScreener screener = FindBotTabScreener(bot, GetRequiredString(parameters, "tab_name"));

            if (!parameters.TryGetProperty("enabled", out JsonElement enabledElement)
                || (enabledElement.ValueKind != JsonValueKind.True && enabledElement.ValueKind != JsonValueKind.False))
            {
                throw new ArgumentException("enabled is required (true or false)");
            }

            string mode = parameters.TryGetProperty("margin_mode", out JsonElement modeElement) && modeElement.ValueKind == JsonValueKind.String
                ? modeElement.GetString() : "Cross";
            bool isolated;

            if (string.Equals(mode, "Isolated", StringComparison.OrdinalIgnoreCase))
            {
                isolated = true;
            }
            else if (string.Equals(mode, "Cross", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mode, "Crossed", StringComparison.OrdinalIgnoreCase))
            {
                isolated = false;
            }
            else
            {
                throw new ArgumentException("margin_mode must be Isolated or Cross");
            }

            int leverage = parameters.TryGetProperty("leverage", out JsonElement leverageElement) && leverageElement.ValueKind == JsonValueKind.Number
                ? leverageElement.GetInt32() : 3;

            List<string> current = (screener.Tabs ?? new List<BotTabSimple>()).ToList()
                .Select(t => t?.Connector?.SecurityName).Where(n => !string.IsNullOrEmpty(n)).ToList();

            return MarginPolicyAnswer(ScreenerMarginPolicy.Set(bot.NameStrategyUniq, screener.TabName,
                enabledElement.ValueKind == JsonValueKind.True, isolated, leverage, false, current));
        }

        private object GetScreenerTabs(JsonElement parameters)
        {
            BotPanel bot = FindBot(GetMasterRequired(), parameters.GetProperty("bot_id"));
            BotTabScreener screener = FindBotTabScreener(bot, GetRequiredString(parameters, "tab_name"));

            List<object> rows = new List<object>();
            List<BotTabSimple> tabs = screener.Tabs == null ? new List<BotTabSimple>() : screener.Tabs.ToList();

            for (int i = 0; i < tabs.Count; i++)
            {
                BotTabSimple tab = tabs[i];

                if (tab == null)
                {
                    continue;
                }

                List<Candle> candles = tab.CandlesAll;
                decimal last = candles != null && candles.Count != 0 ? candles[candles.Count - 1].Close : 0;

                rows.Add(new
                {
                    number = i,
                    tab_name = tab.TabName,
                    security_class = tab.Connector?.SecurityClass,
                    security_name = tab.Connector?.SecurityName,
                    last,
                    bid = tab.PriceBestBid,
                    ask = tab.PriceBestAsk,
                    positions_open = tab.PositionsOpenAll?.Count ?? 0,
                    positions_total = tab.PositionsAll?.Count ?? 0,
                    is_on = tab.EventsIsOn
                });
            }

            return new { tab_name = screener.TabName, tabs = rows, count = rows.Count };
        }

        private object SetScreenerTabState(JsonElement parameters)
        {
            BotPanel bot = FindBot(GetMasterRequired(), parameters.GetProperty("bot_id"));
            BotTabScreener screener = FindBotTabScreener(bot, GetRequiredString(parameters, "tab_name"));
            string childName = GetRequiredString(parameters, "child_tab_name");

            if (!parameters.TryGetProperty("is_on", out JsonElement isOnElement)
                || (isOnElement.ValueKind != JsonValueKind.True && isOnElement.ValueKind != JsonValueKind.False))
            {
                throw new ArgumentException("is_on (boolean) is required");
            }

            BotTabSimple child = screener.Tabs?.FirstOrDefault(t => t != null && t.TabName == childName)
                ?? throw new ArgumentException($"Child tab '{childName}' not found in screener '{screener.TabName}'");

            bool isOn = isOnElement.GetBoolean();

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                child.EventsIsOn = isOn;
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(() => child.EventsIsOn = isOn);
            }

            return new { child_tab_name = childName, is_on = child.EventsIsOn };
        }

        // Параметры построителя свечей (SecondsShift у TimeShiftCandle и др.) в виде [{sys_name,label,type,value,values}]
        private static List<object> GetCandleSeriesParametersList(ACandlesSeriesRealization realization)
        {
            List<object> result = new List<object>();
            List<ICandleSeriesParameter> seriesParameters = realization?.Parameters;

            for (int i = 0; seriesParameters != null && i < seriesParameters.Count; i++)
            {
                ICandleSeriesParameter parameter = seriesParameters[i];
                object value = parameter.Type == CandlesParameterType.Int
                    ? (object)((CandlesParameterInt)parameter).ValueInt
                    : parameter.Type == CandlesParameterType.Decimal
                        ? ((CandlesParameterDecimal)parameter).ValueDecimal
                        : parameter.Type == CandlesParameterType.Bool
                            ? ((CandlesParameterBool)parameter).ValueBool
                            : ((CandlesParameterString)parameter).ValueString;
                List<string> values = parameter.Type == CandlesParameterType.StringCollection
                    ? ((CandlesParameterString)parameter).ValuesString
                    : null;
                result.Add(new
                {
                    sys_name = parameter.SysName,
                    label = parameter.Label,
                    type = parameter.Type.ToString(),
                    value = value,
                    values = values
                });
            }

            return result;
        }

        // Записывает значения [{sys_name,value}] в параметры построителя свечей; неизвестные имена и неподходящие значения пропускаются
        private static void ApplyCandleSeriesParameters(ACandlesSeriesRealization realization, JsonElement seriesParametersElement)
        {
            if (realization?.Parameters == null
                || seriesParametersElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            List<ICandleSeriesParameter> currentParameters = realization.Parameters;

            foreach (JsonElement parameterElement in seriesParametersElement.EnumerateArray())
            {
                if (!parameterElement.TryGetProperty("sys_name", out JsonElement nameElement)
                    || nameElement.ValueKind != JsonValueKind.String
                    || !parameterElement.TryGetProperty("value", out JsonElement valueElement))
                {
                    continue;
                }

                string sysName = nameElement.GetString();
                ICandleSeriesParameter target = currentParameters.Find(p => p.SysName == sysName);
                if (target == null)
                {
                    continue;
                }

                if (target.Type == CandlesParameterType.Int && valueElement.ValueKind == JsonValueKind.Number
                    && valueElement.TryGetInt32(out int intValue))
                {
                    ((CandlesParameterInt)target).ValueInt = intValue;
                }
                else if (target.Type == CandlesParameterType.Decimal && valueElement.ValueKind == JsonValueKind.Number
                    && valueElement.TryGetDecimal(out decimal decimalValue))
                {
                    ((CandlesParameterDecimal)target).ValueDecimal = decimalValue;
                }
                else if (target.Type == CandlesParameterType.Bool
                    && (valueElement.ValueKind == JsonValueKind.True || valueElement.ValueKind == JsonValueKind.False))
                {
                    ((CandlesParameterBool)target).ValueBool = valueElement.GetBoolean();
                }
                else if (target.Type == CandlesParameterType.StringCollection && valueElement.ValueKind == JsonValueKind.String)
                {
                    string selectedValue = valueElement.GetString();
                    List<string> allowedValues = ((CandlesParameterString)target).ValuesString;
                    if (allowedValues == null || allowedValues.Contains(selectedValue))
                    {
                        ((CandlesParameterString)target).ValueString = selectedValue;
                    }
                }
            }
        }

        private object GetBotConfigTabScreener(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);

            if (!parameters.TryGetProperty("tab_name", out JsonElement tabNameElement)
                || tabNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("tab_name is required");
            }

            string tabName = tabNameElement.GetString();
            BotTabScreener screener = FindBotTabScreener(bot, tabName);

            List<object> securities = new List<object>();
            if (screener.SecuritiesNames != null)
            {
                for (int i = 0; i < screener.SecuritiesNames.Count; i++)
                {
                    ActivatedSecurity sec = screener.SecuritiesNames[i];
                    securities.Add(new
                    {
                        name = sec.SecurityName,
                        class_name = sec.SecurityClass,
                        is_on = sec.IsOn
                    });
                }
            }

            return new
            {
                tab_name = screener.TabName,
                server_type = screener.ServerType.ToString(),
                server_name = screener.ServerName,
                portfolio_name = screener.PortfolioName,
                emulator_is_on = screener.EmulatorIsOn,
                candle_market_data_type = screener.CandleMarketDataType.ToString(),
                candle_create_method_type = screener.CandleCreateMethodType,
                commission_type = screener.CommissionType.ToString(),
                commission_value = screener.CommissionValue,
                save_trades_in_candles = screener.SaveTradesInCandles,
                time_frame = screener.TimeFrame.ToString(),
                securities_class = screener.SecuritiesClass,
                events_is_on = screener.EventsIsOn,
                candle_series_realization = screener.CandleSeriesRealization?.GetType().Name,
                candle_series_parameters = GetCandleSeriesParametersList(screener.CandleSeriesRealization),
                candle_create_method_types = CandleFactory.GetCandlesNames(),
                securities = securities,
                tabs_count = screener.Tabs?.Count ?? 0
            };
        }

        private object SetBotConfigTabScreener(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            McpConfigPayloadValidator.Validate(parameters, "bot_set_config_tab_screener", SendLog);

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);

            if (!parameters.TryGetProperty("tab_name", out JsonElement tabNameElement)
                || tabNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("tab_name is required");
            }

            string tabName = tabNameElement.GetString();
            BotTabScreener screener = FindBotTabScreener(bot, tabName);

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                ApplyBotConfigTabScreener(screener, parameters);
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(() => ApplyBotConfigTabScreener(screener, parameters));
            }

            return GetBotConfigTabScreener(parameters);
        }

        private void ApplyBotConfigTabScreener(BotTabScreener screener, JsonElement parameters)
        {
            bool needReload = false;

            if (parameters.TryGetProperty("server_type", out JsonElement serverTypeElement)
                && serverTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleServerType(serverTypeElement.GetString(), out ServerType serverType))
            {
                screener.ServerType = serverType;
                needReload = true;
            }

            if (parameters.TryGetProperty("server_name", out JsonElement serverNameElement)
                && serverNameElement.ValueKind == JsonValueKind.String)
            {
                screener.ServerName = serverNameElement.GetString();
                needReload = true;
            }

            if (parameters.TryGetProperty("portfolio_name", out JsonElement portfolioNameElement)
                && portfolioNameElement.ValueKind == JsonValueKind.String)
            {
                screener.PortfolioName = portfolioNameElement.GetString();
                needReload = true;
            }

            if (parameters.TryGetProperty("emulator_is_on", out JsonElement emulatorIsOnElement)
                && (emulatorIsOnElement.ValueKind == JsonValueKind.True || emulatorIsOnElement.ValueKind == JsonValueKind.False))
            {
                screener.EmulatorIsOn = emulatorIsOnElement.GetBoolean();
                needReload = true;
            }

            if (parameters.TryGetProperty("candle_market_data_type", out JsonElement candleMarketDataTypeElement)
                && candleMarketDataTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<CandleMarketDataType>(candleMarketDataTypeElement.GetString(), true, out CandleMarketDataType candleMarketDataType))
            {
                screener.CandleMarketDataType = candleMarketDataType;
                needReload = true;
            }

            if (parameters.TryGetProperty("candle_create_method_type", out JsonElement candleCreateMethodTypeElement)
                && candleCreateMethodTypeElement.ValueKind == JsonValueKind.String)
            {
                screener.CandleCreateMethodType = candleCreateMethodTypeElement.GetString();
                needReload = true;
            }

            if (parameters.TryGetProperty("commission_type", out JsonElement commissionTypeElement)
                && commissionTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<CommissionType>(commissionTypeElement.GetString(), true, out CommissionType commissionType))
            {
                screener.CommissionType = commissionType;
                needReload = true;
            }

            if (parameters.TryGetProperty("commission_value", out JsonElement commissionValueElement)
                && commissionValueElement.ValueKind == JsonValueKind.Number
                && commissionValueElement.TryGetDecimal(out decimal commissionValue))
            {
                screener.CommissionValue = commissionValue;
                needReload = true;
            }

            if (parameters.TryGetProperty("save_trades_in_candles", out JsonElement saveTradesElement)
                && (saveTradesElement.ValueKind == JsonValueKind.True || saveTradesElement.ValueKind == JsonValueKind.False))
            {
                screener.SaveTradesInCandles = saveTradesElement.GetBoolean();
                needReload = true;
            }

            if (parameters.TryGetProperty("events_is_on", out JsonElement eventsIsOnElement)
                && (eventsIsOnElement.ValueKind == JsonValueKind.True || eventsIsOnElement.ValueKind == JsonValueKind.False))
            {
                screener.EventsIsOn = eventsIsOnElement.GetBoolean();
                needReload = true;
            }

            if (parameters.TryGetProperty("securities_class", out JsonElement securitiesClassElement)
                && securitiesClassElement.ValueKind == JsonValueKind.String)
            {
                screener.SecuritiesClass = securitiesClassElement.GetString();
                needReload = true;
            }

            if (parameters.TryGetProperty("time_frame", out JsonElement timeFrameElement)
                && timeFrameElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<TimeFrame>(timeFrameElement.GetString(), true, out TimeFrame timeFrame))
            {
                screener.TimeFrame = timeFrame;

                if (screener.CandleSeriesRealization != null)
                {
                    for (int i = 0; i < screener.CandleSeriesRealization.Parameters.Count; i++)
                    {
                        ICandleSeriesParameter param = screener.CandleSeriesRealization.Parameters[i];
                        if (param.SysName == "TimeFrame" && param.Type == CandlesParameterType.StringCollection)
                        {
                            ((CandlesParameterString)param).ValueString = timeFrame.ToString();
                        }
                    }
                }

                needReload = true;
            }

            // параметры построителя свечей относятся к текущему методу свечей (candle_create_method_type выше уже применён)
            if (parameters.TryGetProperty("candle_series_parameters", out JsonElement seriesParametersElement)
                && seriesParametersElement.ValueKind == JsonValueKind.Array)
            {
                ApplyCandleSeriesParameters(screener.CandleSeriesRealization, seriesParametersElement);
                needReload = true;
            }

            if (parameters.TryGetProperty("securities", out JsonElement securitiesElement)
                && securitiesElement.ValueKind == JsonValueKind.Array)
            {
                List<ActivatedSecurity> newSecurities = new List<ActivatedSecurity>();

                foreach (JsonElement secElement in securitiesElement.EnumerateArray())
                {
                    if (secElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    ActivatedSecurity sec = new ActivatedSecurity();

                    if (secElement.TryGetProperty("name", out JsonElement nameElement)
                        && nameElement.ValueKind == JsonValueKind.String)
                    {
                        sec.SecurityName = nameElement.GetString();
                    }

                    if (secElement.TryGetProperty("class_name", out JsonElement classElement)
                        && classElement.ValueKind == JsonValueKind.String)
                    {
                        sec.SecurityClass = classElement.GetString();
                    }
                    else if (secElement.TryGetProperty("class", out JsonElement classAliasElement)
                        && classAliasElement.ValueKind == JsonValueKind.String)
                    {
                        sec.SecurityClass = classAliasElement.GetString();
                    }

                    if (secElement.TryGetProperty("is_on", out JsonElement isOnElement)
                        && (isOnElement.ValueKind == JsonValueKind.True || isOnElement.ValueKind == JsonValueKind.False))
                    {
                        sec.IsOn = isOnElement.GetBoolean();
                    }
                    else
                    {
                        sec.IsOn = true;
                    }

                    newSecurities.Add(sec);
                }

                screener.SecuritiesNames = newSecurities;
                needReload = true;
            }

            // без портфеля скринер не создаёт внутренние вкладки (TabsReadyToLoad).
            // в тестере портфель эмулируемый — GodMode
            if (string.IsNullOrEmpty(screener.PortfolioName))
            {
                screener.PortfolioName = "GodMode";
                needReload = true;
            }

            screener.SaveSettings();

            if (needReload)
            {
                // внутренние вкладки пересоздаём синхронно — иначе настройки
                // (комиссия и т.п.) не попадут в уже созданные вкладки.
                screener.NeedToReloadTabs = true;
                screener.TryReLoadTabs();
            }
        }

        private BotTabScreener FindBotTabScreener(BotPanel bot, string tabName)
        {
            List<BotTabScreener> screeners = bot.TabsScreener;

            if (screeners == null || screeners.Count == 0)
            {
                throw new InvalidOperationException($"Bot '{bot.NameStrategyUniq}' has no Screener tabs");
            }

            for (int i = 0; i < screeners.Count; i++)
            {
                if (screeners[i].TabName == tabName)
                {
                    return screeners[i];
                }
            }

            throw new ArgumentException($"Screener tab '{tabName}' not found in bot '{bot.NameStrategyUniq}'");
        }

        #endregion

        #region Position support

        private object GetBotPositionSupport(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);

            if (!parameters.TryGetProperty("tab_name", out JsonElement tabNameElement)
                || tabNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("tab_name is required");
            }

            string tabName = tabNameElement.GetString();
            BotTabSimple tab = FindPositionSupportTab(bot, tabName, out BotTabScreener screener);

            return BuildPositionSupportResponse(tab.ManualPositionSupport);
        }

        private object SetBotPositionSupport(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);

            if (!parameters.TryGetProperty("tab_name", out JsonElement tabNameElement)
                || tabNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("tab_name is required");
            }

            string tabName = tabNameElement.GetString();
            BotTabSimple tab = FindPositionSupportTab(bot, tabName, out BotTabScreener screener);

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                ApplyBotPositionSupport(tab, screener, parameters);
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(() => ApplyBotPositionSupport(tab, screener, parameters));
            }

            return GetBotPositionSupport(parameters);
        }

        private BotTabSimple FindPositionSupportTab(BotPanel bot, string tabName, out BotTabScreener screener)
        {
            screener = null;

            if (bot.TabsSimple != null)
            {
                for (int i = 0; i < bot.TabsSimple.Count; i++)
                {
                    if (bot.TabsSimple[i].TabName == tabName)
                    {
                        return bot.TabsSimple[i];
                    }
                }
            }

            // a security of a screener ("6 H2tab0"): its own tab
            BotTabSimple child = FindScreenerChildTab(bot, tabName);

            if (child != null)
            {
                return child;
            }

            if (bot.TabsScreener != null)
            {
                for (int i = 0; i < bot.TabsScreener.Count; i++)
                {
                    if (bot.TabsScreener[i].TabName == tabName)
                    {
                        screener = bot.TabsScreener[i];

                        if (screener.Tabs == null || screener.Tabs.Count == 0)
                        {
                            throw new InvalidOperationException(
                                $"Screener tab '{tabName}' in bot '{bot.NameStrategyUniq}' has no internal tabs yet. " +
                                "Configure the screener securities first (bot_set_config_tab_screener)");
                        }

                        return screener.Tabs[0];
                    }
                }
            }

            string unsupportedType = FindUnsupportedTabType(bot, tabName);

            if (unsupportedType != null)
            {
                throw new ArgumentException(
                    $"Tab '{tabName}' of type '{unsupportedType}' does not support position support. " +
                    "Supported tab types: Simple, Screener");
            }

            throw new ArgumentException($"Tab '{tabName}' not found in bot '{bot.NameStrategyUniq}'");
        }

        private string FindUnsupportedTabType(BotPanel bot, string tabName)
        {
            if (ContainsTabName(bot.TabsIndex, tabName))
            {
                return "Index";
            }

            if (ContainsTabName(bot.TabsCluster, tabName))
            {
                return "Cluster";
            }

            if (ContainsTabName(bot.TabsPair, tabName))
            {
                return "Pair";
            }

            if (ContainsTabName(bot.TabsPolygon, tabName))
            {
                return "Polygon";
            }

            if (ContainsTabName(bot.TabsNews, tabName))
            {
                return "News";
            }

            return null;
        }

        private bool ContainsTabName<T>(List<T> tabs, string tabName)
        {
            if (tabs == null)
            {
                return false;
            }

            for (int i = 0; i < tabs.Count; i++)
            {
                if (GetTabName(tabs[i]) == tabName)
                {
                    return true;
                }
            }

            return false;
        }

        private object BuildPositionSupportResponse(BotManualControl support)
        {
            return new
            {
                stop_is_on = support.StopIsOn,
                stop_distance = support.StopDistance,
                stop_slippage = support.StopSlippage,
                profit_is_on = support.ProfitIsOn,
                profit_distance = support.ProfitDistance,
                profit_slippage = support.ProfitSlippage,
                second_to_open_is_on = support.SecondToOpenIsOn,
                second_to_open = support.SecondToOpen.TotalSeconds,
                second_to_close_is_on = support.SecondToCloseIsOn,
                second_to_close = support.SecondToClose.TotalSeconds,
                setback_to_open_is_on = support.SetbackToOpenIsOn,
                setback_to_open_position = support.SetbackToOpenPosition,
                setback_to_close_is_on = support.SetbackToCloseIsOn,
                setback_to_close_position = support.SetbackToClosePosition,
                double_exit_is_on = support.DoubleExitIsOn,
                type_double_exit_order = support.TypeDoubleExitOrder.ToString(),
                double_exit_slippage = support.DoubleExitSlippage,
                values_type = support.ValuesType.ToString(),
                order_type_time = support.OrderTypeTime.ToString(),
                limits_maker_only = support.LimitsMakerOnly
            };
        }

        private void ApplyBotPositionSupport(BotTabSimple tab, BotTabScreener screener, JsonElement parameters)
        {
            BotManualControl support = tab.ManualPositionSupport;

            if (parameters.TryGetProperty("stop_is_on", out JsonElement stopIsOnElement)
                && (stopIsOnElement.ValueKind == JsonValueKind.True || stopIsOnElement.ValueKind == JsonValueKind.False))
            {
                support.StopIsOn = stopIsOnElement.GetBoolean();
            }

            if (parameters.TryGetProperty("stop_distance", out JsonElement stopDistanceElement)
                && stopDistanceElement.ValueKind == JsonValueKind.Number
                && stopDistanceElement.TryGetDecimal(out decimal stopDistance))
            {
                support.StopDistance = stopDistance;
            }

            if (parameters.TryGetProperty("stop_slippage", out JsonElement stopSlippageElement)
                && stopSlippageElement.ValueKind == JsonValueKind.Number
                && stopSlippageElement.TryGetDecimal(out decimal stopSlippage))
            {
                support.StopSlippage = stopSlippage;
            }

            if (parameters.TryGetProperty("profit_is_on", out JsonElement profitIsOnElement)
                && (profitIsOnElement.ValueKind == JsonValueKind.True || profitIsOnElement.ValueKind == JsonValueKind.False))
            {
                support.ProfitIsOn = profitIsOnElement.GetBoolean();
            }

            if (parameters.TryGetProperty("profit_distance", out JsonElement profitDistanceElement)
                && profitDistanceElement.ValueKind == JsonValueKind.Number
                && profitDistanceElement.TryGetDecimal(out decimal profitDistance))
            {
                support.ProfitDistance = profitDistance;
            }

            if (parameters.TryGetProperty("profit_slippage", out JsonElement profitSlippageElement)
                && profitSlippageElement.ValueKind == JsonValueKind.Number
                && profitSlippageElement.TryGetDecimal(out decimal profitSlippage))
            {
                support.ProfitSlippage = profitSlippage;
            }

            if (parameters.TryGetProperty("second_to_open_is_on", out JsonElement secondToOpenIsOnElement)
                && (secondToOpenIsOnElement.ValueKind == JsonValueKind.True || secondToOpenIsOnElement.ValueKind == JsonValueKind.False))
            {
                support.SecondToOpenIsOn = secondToOpenIsOnElement.GetBoolean();
            }

            if (parameters.TryGetProperty("second_to_open", out JsonElement secondToOpenElement)
                && secondToOpenElement.ValueKind == JsonValueKind.Number
                && secondToOpenElement.TryGetDouble(out double secondToOpen))
            {
                support.SecondToOpen = TimeSpan.FromSeconds(secondToOpen);
            }

            if (parameters.TryGetProperty("second_to_close_is_on", out JsonElement secondToCloseIsOnElement)
                && (secondToCloseIsOnElement.ValueKind == JsonValueKind.True || secondToCloseIsOnElement.ValueKind == JsonValueKind.False))
            {
                support.SecondToCloseIsOn = secondToCloseIsOnElement.GetBoolean();
            }

            if (parameters.TryGetProperty("second_to_close", out JsonElement secondToCloseElement)
                && secondToCloseElement.ValueKind == JsonValueKind.Number
                && secondToCloseElement.TryGetDouble(out double secondToClose))
            {
                support.SecondToClose = TimeSpan.FromSeconds(secondToClose);
            }

            if (parameters.TryGetProperty("setback_to_open_is_on", out JsonElement setbackToOpenIsOnElement)
                && (setbackToOpenIsOnElement.ValueKind == JsonValueKind.True || setbackToOpenIsOnElement.ValueKind == JsonValueKind.False))
            {
                support.SetbackToOpenIsOn = setbackToOpenIsOnElement.GetBoolean();
            }

            if (parameters.TryGetProperty("setback_to_open_position", out JsonElement setbackToOpenPositionElement)
                && setbackToOpenPositionElement.ValueKind == JsonValueKind.Number
                && setbackToOpenPositionElement.TryGetDecimal(out decimal setbackToOpenPosition))
            {
                support.SetbackToOpenPosition = setbackToOpenPosition;
            }

            if (parameters.TryGetProperty("setback_to_close_is_on", out JsonElement setbackToCloseIsOnElement)
                && (setbackToCloseIsOnElement.ValueKind == JsonValueKind.True || setbackToCloseIsOnElement.ValueKind == JsonValueKind.False))
            {
                support.SetbackToCloseIsOn = setbackToCloseIsOnElement.GetBoolean();
            }

            if (parameters.TryGetProperty("setback_to_close_position", out JsonElement setbackToClosePositionElement)
                && setbackToClosePositionElement.ValueKind == JsonValueKind.Number
                && setbackToClosePositionElement.TryGetDecimal(out decimal setbackToClosePosition))
            {
                support.SetbackToClosePosition = setbackToClosePosition;
            }

            if (parameters.TryGetProperty("double_exit_is_on", out JsonElement doubleExitIsOnElement)
                && (doubleExitIsOnElement.ValueKind == JsonValueKind.True || doubleExitIsOnElement.ValueKind == JsonValueKind.False))
            {
                support.DoubleExitIsOn = doubleExitIsOnElement.GetBoolean();
            }

            if (parameters.TryGetProperty("type_double_exit_order", out JsonElement typeDoubleExitOrderElement)
                && typeDoubleExitOrderElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<OrderPriceType>(typeDoubleExitOrderElement.GetString(), true, out OrderPriceType typeDoubleExitOrder))
            {
                support.TypeDoubleExitOrder = typeDoubleExitOrder;
            }

            if (parameters.TryGetProperty("double_exit_slippage", out JsonElement doubleExitSlippageElement)
                && doubleExitSlippageElement.ValueKind == JsonValueKind.Number
                && doubleExitSlippageElement.TryGetDecimal(out decimal doubleExitSlippage))
            {
                support.DoubleExitSlippage = doubleExitSlippage;
            }

            if (parameters.TryGetProperty("values_type", out JsonElement valuesTypeElement)
                && valuesTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<ManualControlValuesType>(valuesTypeElement.GetString(), true, out ManualControlValuesType valuesType))
            {
                support.ValuesType = valuesType;
            }

            if (parameters.TryGetProperty("order_type_time", out JsonElement orderTypeTimeElement)
                && orderTypeTimeElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<OrderTypeTime>(orderTypeTimeElement.GetString(), true, out OrderTypeTime orderTypeTime))
            {
                support.OrderTypeTime = orderTypeTime;
            }

            if (parameters.TryGetProperty("limits_maker_only", out JsonElement limitsMakerOnlyElement)
                && (limitsMakerOnlyElement.ValueKind == JsonValueKind.True || limitsMakerOnlyElement.ValueKind == JsonValueKind.False))
            {
                support.LimitsMakerOnly = limitsMakerOnlyElement.GetBoolean();
            }

            support.Save();

            if (screener != null)
            {
                screener.SynchFirstTab();
            }
        }

        #endregion

        #region Grids

        private static readonly string[] _gridCreatorFieldNames = new[]
        {
            "grid_side", "first_price", "line_count_start", "type_step", "line_step",
            "step_multiplicator", "type_profit", "profit_step", "profit_multiplicator",
            "type_volume", "start_volume", "martingale_multiplicator", "trade_asset_in_portfolio"
        };

        private object GetBotGrid(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            string tabName = GetRequiredString(parameters, "tab_name");
            BotTabSimple tab = FindGridTab(bot, tabName);

            if (parameters.TryGetProperty("grid_number", out JsonElement gridNumberElement)
                && gridNumberElement.ValueKind == JsonValueKind.Number
                && gridNumberElement.TryGetInt32(out int gridNumber))
            {
                TradeGrid grid = FindGrid(tab, gridNumber);
                return BuildGridResponse(grid);
            }

            List<object> grids = new List<object>();
            TradeGrid[] snapshot = SnapshotGrids(tab);

            for (int i = 0; i < snapshot.Length; i++)
            {
                grids.Add(new
                {
                    number = snapshot[i].Number,
                    grid_type = snapshot[i].GridType.ToString(),
                    regime = snapshot[i].Regime.ToString(),
                    lines_count = snapshot[i].GridCreator.Lines.Count,
                    open_positions_count = snapshot[i].OpenPositionsCount
                });
            }

            return new { grids = grids, count = grids.Count };
        }

        // Сопровождение лимиток сеток (2026-12-11): одно обращение на робота для супервайзора n8n. Возраст заявок - по времени
        // сервера вкладки (TimeServerCurrent - Order.TimeCreate), заявка «залипла в отмене» - IsSendToCancel и Active/Partial
        // дольше 60 с после последней попытки отмены (как ShouldSkipCancellingOrder в TradeGrid).
        private object GetBotGridsState(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            List<BotTabSimple> tabs = new List<BotTabSimple>();

            if (bot.TabsSimple != null)
            {
                tabs.AddRange(bot.TabsSimple);
            }

            for (int j = 0; bot.TabsScreener != null && j < bot.TabsScreener.Count; j++)
            {
                if (bot.TabsScreener[j]?.Tabs != null)
                {
                    tabs.AddRange(bot.TabsScreener[j].Tabs.ToArray());
                }
            }

            List<object> grids = new List<object>();
            List<object> orphans = new List<object>();

            for (int t = 0; t < tabs.Count; t++)
            {
                BotTabSimple tab = tabs[t];

                if (tab == null)
                {
                    continue;
                }

                DateTime serverNow = tab.TimeServerCurrent;
                string security = tab.Security != null ? tab.Security.Name : (tab.Connector != null ? tab.Connector.SecurityName : null);
                TradeGrid[] snapshot = SnapshotGrids(tab);
                HashSet<int> inGrids = new HashSet<int>();
                Position[] all;

                try
                {
                    all = tab.PositionsAll != null ? tab.PositionsAll.ToArray() : new Position[0];
                }
                catch
                {
                    all = new Position[0];
                }

                for (int g = 0; g < snapshot.Length; g++)
                {
                    TradeGrid grid = snapshot[g];
                    TradeGridLine[] lines;

                    try
                    {
                        lines = grid.GridCreator.Lines.ToArray();
                    }
                    catch
                    {
                        lines = new TradeGridLine[0];
                    }

                    GridOrdersStat stat = new GridOrdersStat();
                    decimal openVolume = 0;
                    int levelsFilled = 0;
                    List<int> numbers = new List<int>();
                    List<object> stuckPositions = new List<object>();

                    for (int l = 0; l < lines.Length; l++)
                    {
                        if (lines[l] == null || lines[l].PositionNum == -1)
                        {
                            continue;
                        }

                        int num = lines[l].PositionNum;
                        inGrids.Add(num);
                        numbers.Add(num);
                        Position pos = lines[l].Position ?? Array.Find(all, p => p != null && p.Number == num);

                        if (pos == null)
                        {
                            continue;
                        }

                        if (pos.OpenVolume != 0)
                        {
                            levelsFilled++;
                            openVolume += pos.OpenVolume;
                        }

                        int stuckOpenBefore = stat.StuckCancelOpen, stuckCloseBefore = stat.StuckCancelClose;
                        stat.Add(pos, serverNow);

                        if (stat.StuckCancelOpen > stuckOpenBefore || stat.StuckCancelClose > stuckCloseBefore)
                        {
                            stuckPositions.Add(new
                            {
                                position_number = pos.Number,
                                open_orders = stat.StuckCancelOpen - stuckOpenBefore,
                                close_orders = stat.StuckCancelClose - stuckCloseBefore
                            });
                        }
                    }

                    Side side = Side.None;

                    try
                    {
                        side = grid.GridCreator.GridSide;
                    }
                    catch
                    {
                        // ignore
                    }

                    grids.Add(new
                    {
                        tab_name = tab.TabName,
                        security = security,
                        number = grid.Number,
                        grid_type = grid.GridType.ToString(),
                        regime = grid.Regime.ToString(),
                        side = side.ToString(),
                        lines_count = lines.Length,
                        levels_filled = levelsFilled,
                        open_volume = openVolume,
                        open_orders = stat.OpenOrders,
                        close_orders = stat.CloseOrders,
                        partial_open_orders = stat.PartialOpen,
                        partial_close_orders = stat.PartialClose,
                        oldest_close_order_sec = stat.OldestCloseSec,
                        oldest_partial_sec = stat.OldestPartialSec,
                        stuck_cancel_orders = stat.StuckCancel,
                        stuck_cancel_positions = stuckPositions,
                        no_market_number_orders = stat.NoMarketNumber,
                        position_numbers = numbers
                    });
                }

                for (int i = 0; i < all.Length; i++)
                {
                    Position pos = all[i];

                    if (pos == null || inGrids.Contains(pos.Number))
                    {
                        continue;
                    }

                    bool openActive = pos.OpenActive;
                    bool closeActive = pos.CloseActive;

                    if (pos.OpenVolume == 0 && !openActive && !closeActive)
                    {
                        continue;
                    }

                    GridOrdersStat stat = new GridOrdersStat();
                    stat.Add(pos, serverNow);

                    orphans.Add(new
                    {
                        tab_name = tab.TabName,
                        security = security,
                        position_number = pos.Number,
                        state = pos.State.ToString(),
                        direction = pos.Direction.ToString(),
                        open_volume = pos.OpenVolume,
                        open_orders = stat.OpenOrders,
                        close_orders = stat.CloseOrders,
                        stuck_cancel_orders = stat.StuckCancel,
                        can_trade_volume = pos.OpenVolume > 0 && tab.CanTradeThisVolume(pos.OpenVolume),
                        time_create = pos.TimeCreate == DateTime.MinValue ? null : pos.TimeCreate.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                    });
                }
            }

            return new
            {
                bot_name = bot.NameStrategyUniq,
                bot_class = bot.GetNameStrategyType(),
                grids = grids,
                orphans = orphans,
                count = grids.Count
            };
        }

        private class GridOrdersStat
        {
            public int OpenOrders;
            public int CloseOrders;
            public int PartialOpen;
            public int PartialClose;
            public int StuckCancel;
            public int StuckCancelOpen;
            public int StuckCancelClose;
            public int NoMarketNumber;
            public int OldestCloseSec;
            public int OldestPartialSec;

            public void Add(Position pos, DateTime serverNow)
            {
                Count(pos.OpenOrders, false, serverNow);
                Count(pos.CloseOrders, true, serverNow);
            }

            private void Count(List<Order> orders, bool close, DateTime serverNow)
            {
                Order[] arr;

                try
                {
                    arr = orders != null ? orders.ToArray() : new Order[0];
                }
                catch
                {
                    return;
                }

                for (int i = 0; i < arr.Length; i++)
                {
                    Order o = arr[i];

                    if (o == null)
                    {
                        continue;
                    }

                    bool partial = o.State == OrderStateType.Partial;
                    bool active = partial || o.State == OrderStateType.Active || o.State == OrderStateType.Pending || o.State == OrderStateType.None;

                    if (!active)
                    {
                        continue;
                    }

                    int ageSec = serverNow != DateTime.MinValue && o.TimeCreate != DateTime.MinValue && serverNow > o.TimeCreate
                        ? (int)Math.Min(int.MaxValue, (serverNow - o.TimeCreate).TotalSeconds) : 0;

                    if (close)
                    {
                        CloseOrders++;
                        OldestCloseSec = Math.Max(OldestCloseSec, ageSec);
                    }
                    else
                    {
                        OpenOrders++;
                    }

                    if (partial)
                    {
                        if (close) PartialClose++; else PartialOpen++;
                        OldestPartialSec = Math.Max(OldestPartialSec, ageSec);
                    }

                    if (o.IsSendToCancel && o.LastCancelTryLocalTime != DateTime.MinValue
                        && (DateTime.Now - o.LastCancelTryLocalTime).TotalSeconds > 60)
                    {
                        StuckCancel++;
                        if (close) StuckCancelClose++; else StuckCancelOpen++;
                    }

                    if (string.IsNullOrEmpty(o.NumberMarket))
                    {
                        NoMarketNumber++;
                    }
                }
            }
        }

        private object CreateBotGrid(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            string tabName = GetRequiredString(parameters, "tab_name");
            BotTabSimple tab = FindGridTab(bot, tabName);

            // валидация обязательных полей до создания сетки,
            // т.к. штатная валидация CreateNewGridSafe завязана на модальные окна
            string gridTypeStr = GetRequiredString(parameters, "grid_type");

            if (!TryParseSingleEnumName<TradeGridPrimeType>(gridTypeStr, true, out TradeGridPrimeType gridType))
            {
                // bug-0679 R4: число или список через запятую — новый различимый текст, неизвестное имя — старый
                string trimmedGridType = (gridTypeStr ?? string.Empty).Trim();

                if (trimmedGridType.Length > 0 && (!char.IsLetter(trimmedGridType[0]) || trimmedGridType.Contains(',')))
                {
                    throw new ArgumentException($"Parameter 'grid_type' must be a single TradeGridPrimeType value, got '{gridTypeStr}'");
                }

                throw new ArgumentException($"Unknown grid_type '{gridTypeStr}'. Expected: MarketMaking, OpenPosition");
            }

            if (GetRequiredDecimal(parameters, "first_price") <= 0)
            {
                throw new ArgumentException("first_price must be greater than 0");
            }

            if (GetRequiredInt(parameters, "line_count_start") <= 0)
            {
                throw new ArgumentException("line_count_start must be greater than 0");
            }

            if (GetRequiredDecimal(parameters, "line_step") <= 0)
            {
                throw new ArgumentException("line_step must be greater than 0");
            }

            if (GetRequiredDecimal(parameters, "start_volume") <= 0)
            {
                throw new ArgumentException("start_volume must be greater than 0");
            }

            int gridNumber;

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                gridNumber = CreateBotGridInternal(tab, gridType, parameters);
            }
            else
            {
                gridNumber = (int)MainWindow.GetDispatcher.Invoke(
                    new Func<BotTabSimple, TradeGridPrimeType, JsonElement, int>(CreateBotGridInternal),
                    tab, gridType, parameters);
            }

            return BuildGridResponse(FindGrid(tab, gridNumber));
        }

        private int CreateBotGridInternal(BotTabSimple tab, TradeGridPrimeType gridType, JsonElement parameters)
        {
            TradeGrid grid = tab.GridsMaster.CreateNewTradeGrid();
            grid.GridType = gridType;

            ApplyGridCreatorSettings(grid.GridCreator, parameters);

            grid.GridCreator.CreateNewGrid(tab, gridType);
            grid.Save();

            return grid.Number;
        }

        private object SetBotGridSettings(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            string tabName = GetRequiredString(parameters, "tab_name");
            BotTabSimple tab = FindGridTab(bot, tabName);
            int gridNumber = GetRequiredInt(parameters, "grid_number");
            TradeGrid grid = FindGrid(tab, gridNumber);

            if (grid.Regime != TradeGridRegime.Off && HasAnyField(parameters, _gridCreatorFieldNames))
            {
                throw new InvalidOperationException(
                    $"Grid creation settings can be changed only when regime is Off. Current regime: {grid.Regime}");
            }

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                ApplyBotGridSettings(grid, parameters);
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(() => ApplyBotGridSettings(grid, parameters));
            }

            return BuildGridResponse(FindGrid(tab, gridNumber));
        }

        private void ApplyBotGridSettings(TradeGrid grid, JsonElement parameters)
        {
            ApplyBoolField(parameters, "auto_clear_journal_is_on", value => grid.AutoClearJournalIsOn = value);
            ApplyIntField(parameters, "max_close_positions_in_journal", value => grid.MaxClosePositionsInJournal = value);
            ApplyIntField(parameters, "max_open_orders_in_market", value => grid.MaxOpenOrdersInMarket = value);
            ApplyIntField(parameters, "max_close_orders_in_market", value => grid.MaxCloseOrdersInMarket = value);
            ApplyIntField(parameters, "delay_in_real", value => grid.DelayInReal = value);
            ApplyBoolField(parameters, "check_micro_volumes", value => grid.CheckMicroVolumes = value);
            ApplyDecimalField(parameters, "max_distance_to_orders_percent", value => grid.MaxDistanceToOrdersPercent = value);
            ApplyBoolField(parameters, "open_orders_maker_only", value => grid.OpenOrdersMakerOnly = value);
            ApplyEnumField<OrderPriceType>(parameters, "close_forced_regime_order_type", value => grid.CloseForcedRegimeOrderType = value);

            ApplyGridCreatorSettings(grid.GridCreator, parameters);
            ApplyGridStopAndProfit(grid.StopAndProfit, parameters);
            ApplyGridTrailingUp(grid.TrailingUp, parameters);

            grid.Save();
        }

        private object SetBotGridRegime(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            string tabName = GetRequiredString(parameters, "tab_name");
            BotTabSimple tab = FindGridTab(bot, tabName);
            int gridNumber = GetRequiredInt(parameters, "grid_number");
            TradeGrid grid = FindGrid(tab, gridNumber);

            string regimeStr = GetRequiredString(parameters, "regime");

            if (!TryParseSingleEnumName<TradeGridRegime>(regimeStr, true, out TradeGridRegime regime))
            {
                // bug-0679 R4: число или список через запятую — новый различимый текст, неизвестное имя — старый
                string trimmedRegime = (regimeStr ?? string.Empty).Trim();

                if (trimmedRegime.Length > 0 && (!char.IsLetter(trimmedRegime[0]) || trimmedRegime.Contains(',')))
                {
                    throw new ArgumentException($"Parameter 'regime' must be a single TradeGridRegime value, got '{regimeStr}'");
                }

                throw new ArgumentException(
                    $"Unknown regime '{regimeStr}'. Expected: On, Off, OffAndCancelOrders, CloseOnly, CloseForced");
            }

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                ApplyBotGridRegime(grid, regime);
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(() => ApplyBotGridRegime(grid, regime));
            }

            return new { number = gridNumber, regime = grid.Regime.ToString() };
        }

        private void ApplyBotGridRegime(TradeGrid grid, TradeGridRegime regime)
        {
            grid.Regime = regime;
            grid.Save();
        }

        private object DeleteBotGrid(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            string tabName = GetRequiredString(parameters, "tab_name");
            BotTabSimple tab = FindGridTab(bot, tabName);
            int gridNumber = GetRequiredInt(parameters, "grid_number");
            TradeGrid grid = FindGrid(tab, gridNumber);

            if (grid.HaveOpenPositionsByGrid || grid.HaveOrdersInMarketInGrid)
            {
                throw new InvalidOperationException(
                    $"Grid {gridNumber} has open positions or orders in market. " +
                    "Close them first (bot_grid_set_regime with CloseForced)");
            }

            bool deleted;

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                deleted = tab.GridsMaster.DeleteGridByNumber(gridNumber);
            }
            else
            {
                deleted = (bool)MainWindow.GetDispatcher.Invoke(
                    new Func<int, bool>(tab.GridsMaster.DeleteGridByNumber), gridNumber);
            }

            if (!deleted)
            {
                throw new InvalidOperationException($"Grid {gridNumber} was not deleted");
            }

            return new { number = gridNumber, deleted = true };
        }

        private BotTabSimple FindGridTab(BotPanel bot, string tabName)
        {
            return FindBotTabSimple(bot, tabName);
        }

        private TradeGrid FindGrid(BotTabSimple tab, int gridNumber)
        {
            TradeGrid[] snapshot = SnapshotGrids(tab);

            for (int i = 0; i < snapshot.Length; i++)
            {
                if (snapshot[i].Number == gridNumber)
                {
                    return snapshot[i];
                }
            }

            throw new ArgumentException($"Grid number {gridNumber} not found in tab '{tab.TabName}'");
        }

        private TradeGrid[] SnapshotGrids(BotTabSimple tab)
        {
            try
            {
                if (tab.GridsMaster == null || tab.GridsMaster.TradeGrids == null)
                {
                    return new TradeGrid[0];
                }

                // список может меняться из UI-потока во время копирования
                return tab.GridsMaster.TradeGrids.ToArray();
            }
            catch
            {
                return new TradeGrid[0];
            }
        }

        private static Dictionary<string, object> GridViewFields(object source)
        {
            Dictionary<string, object> values = new Dictionary<string, object>();
            foreach (System.Reflection.FieldInfo field in source.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                Type type = field.FieldType;
                if (type != typeof(string) && type != typeof(bool) && type != typeof(int) && type != typeof(decimal) && !type.IsEnum) continue;
                object value = field.GetValue(source);
                values[field.Name] = value is Enum ? value.ToString() : value;
            }
            return values;
        }

        private object BuildGridResponse(TradeGrid grid)
        {
            TradeGridLine[] lines;

            try
            {
                lines = grid.GridCreator.Lines.ToArray();
            }
            catch
            {
                lines = new TradeGridLine[0];
            }

            List<object> linesList = new List<object>();

            for (int i = 0; i < lines.Length; i++)
            {
                linesList.Add(new
                {
                    price_enter = lines[i].PriceEnter,
                    price_exit = lines[i].PriceExit,
                    volume = lines[i].Volume,
                    side = lines[i].Side.ToString(),
                    position_num = lines[i].PositionNum,
                    open_volume = grid.Tab.PositionsAll?.Find(p => p.Number == lines[i].PositionNum)?.OpenVolume ?? 0
                });
            }

            TradeGridCreator creator = grid.GridCreator;
            TradeGridStopAndProfit stopAndProfit = grid.StopAndProfit;
            TrailingUp trailingUp = grid.TrailingUp;

            return new
            {
                view_settings = new {
                    prime = GridViewFields(grid), stop_by = GridViewFields(grid.StopBy),
                    auto_start = GridViewFields(grid.AutoStarter), errors = GridViewFields(grid.ErrorsReaction),
                    non_trade = GridViewFields(grid.NonTradePeriods)
                },
                number = grid.Number,
                grid_type = grid.GridType.ToString(),
                regime = grid.Regime.ToString(),
                auto_clear_journal_is_on = grid.AutoClearJournalIsOn,
                max_close_positions_in_journal = grid.MaxClosePositionsInJournal,
                max_open_orders_in_market = grid.MaxOpenOrdersInMarket,
                max_close_orders_in_market = grid.MaxCloseOrdersInMarket,
                delay_in_real = grid.DelayInReal,
                check_micro_volumes = grid.CheckMicroVolumes,
                max_distance_to_orders_percent = grid.MaxDistanceToOrdersPercent,
                open_orders_maker_only = grid.OpenOrdersMakerOnly,
                close_forced_regime_order_type = grid.CloseForcedRegimeOrderType.ToString(),
                creator = new
                {
                    grid_side = creator.GridSide.ToString(),
                    first_price = creator.FirstPrice,
                    line_count_start = creator.LineCountStart,
                    type_step = creator.TypeStep.ToString(),
                    line_step = creator.LineStep,
                    step_multiplicator = creator.StepMultiplicator,
                    type_profit = creator.TypeProfit.ToString(),
                    profit_step = creator.ProfitStep,
                    profit_multiplicator = creator.ProfitMultiplicator,
                    type_volume = creator.TypeVolume.ToString(),
                    start_volume = creator.StartVolume,
                    martingale_multiplicator = creator.MartingaleMultiplicator,
                    trade_asset_in_portfolio = creator.TradeAssetInPortfolio
                },
                stop_and_profit = new
                {
                    profit_regime = stopAndProfit.ProfitRegime.ToString(),
                    profit_value_type = stopAndProfit.ProfitValueType.ToString(),
                    profit_value = stopAndProfit.ProfitValue,
                    stop_trading_after_profit = stopAndProfit.StopTradingAfterProfit,
                    stop_regime = stopAndProfit.StopRegime.ToString(),
                    stop_value_type = stopAndProfit.StopValueType.ToString(),
                    stop_value = stopAndProfit.StopValue,
                    trail_stop_regime = stopAndProfit.TrailStopRegime.ToString(),
                    trail_stop_value_type = stopAndProfit.TrailStopValueType.ToString(),
                    trail_stop_value = stopAndProfit.TrailStopValue
                },
                trailing_up = new
                {
                    trailing_up_is_on = trailingUp.TrailingUpIsOn,
                    trailing_up_step = trailingUp.TrailingUpStep,
                    trailing_up_limit = trailingUp.TrailingUpLimit,
                    trailing_up_can_move_exit_order = trailingUp.TrailingUpCanMoveExitOrder,
                    trailing_down_is_on = trailingUp.TrailingDownIsOn,
                    trailing_down_step = trailingUp.TrailingDownStep,
                    trailing_down_limit = trailingUp.TrailingDownLimit,
                    trailing_down_can_move_exit_order = trailingUp.TrailingDownCanMoveExitOrder
                },
                lines = linesList,
                lines_count = linesList.Count,
                open_positions_count = grid.OpenPositionsCount
            };
        }

        private void ApplyGridCreatorSettings(TradeGridCreator creator, JsonElement parameters)
        {
            ApplyEnumField<Side>(parameters, "grid_side", value => creator.GridSide = value);
            ApplyDecimalField(parameters, "first_price", value => creator.FirstPrice = value);
            ApplyIntField(parameters, "line_count_start", value => creator.LineCountStart = value);
            ApplyEnumField<TradeGridValueType>(parameters, "type_step", value => creator.TypeStep = value);
            ApplyDecimalField(parameters, "line_step", value => creator.LineStep = value);
            ApplyDecimalField(parameters, "step_multiplicator", value => creator.StepMultiplicator = value);
            ApplyEnumField<TradeGridValueType>(parameters, "type_profit", value => creator.TypeProfit = value);
            ApplyDecimalField(parameters, "profit_step", value => creator.ProfitStep = value);
            ApplyDecimalField(parameters, "profit_multiplicator", value => creator.ProfitMultiplicator = value);
            ApplyEnumField<TradeGridVolumeType>(parameters, "type_volume", value => creator.TypeVolume = value);
            ApplyDecimalField(parameters, "start_volume", value => creator.StartVolume = value);
            ApplyDecimalField(parameters, "martingale_multiplicator", value => creator.MartingaleMultiplicator = value);

            if (parameters.TryGetProperty("trade_asset_in_portfolio", out JsonElement assetElement)
                && assetElement.ValueKind == JsonValueKind.String)
            {
                creator.TradeAssetInPortfolio = assetElement.GetString();
            }
        }

        private void ApplyGridStopAndProfit(TradeGridStopAndProfit stopAndProfit, JsonElement parameters)
        {
            ApplyEnumField<OnOffRegime>(parameters, "profit_regime", value => stopAndProfit.ProfitRegime = value);
            ApplyEnumField<TradeGridValueType>(parameters, "profit_value_type", value => stopAndProfit.ProfitValueType = value);
            ApplyDecimalField(parameters, "profit_value", value => stopAndProfit.ProfitValue = value);
            ApplyBoolField(parameters, "stop_trading_after_profit", value => stopAndProfit.StopTradingAfterProfit = value);
            ApplyEnumField<OnOffRegime>(parameters, "stop_regime", value => stopAndProfit.StopRegime = value);
            ApplyEnumField<TradeGridValueType>(parameters, "stop_value_type", value => stopAndProfit.StopValueType = value);
            ApplyDecimalField(parameters, "stop_value", value => stopAndProfit.StopValue = value);
            ApplyEnumField<OnOffRegime>(parameters, "trail_stop_regime", value => stopAndProfit.TrailStopRegime = value);
            ApplyEnumField<TradeGridValueType>(parameters, "trail_stop_value_type", value => stopAndProfit.TrailStopValueType = value);
            ApplyDecimalField(parameters, "trail_stop_value", value => stopAndProfit.TrailStopValue = value);
        }

        private void ApplyGridTrailingUp(TrailingUp trailingUp, JsonElement parameters)
        {
            ApplyBoolField(parameters, "trailing_up_is_on", value => trailingUp.TrailingUpIsOn = value);
            ApplyDecimalField(parameters, "trailing_up_step", value => trailingUp.TrailingUpStep = value);
            ApplyDecimalField(parameters, "trailing_up_limit", value => trailingUp.TrailingUpLimit = value);
            ApplyBoolField(parameters, "trailing_up_can_move_exit_order", value => trailingUp.TrailingUpCanMoveExitOrder = value);
            ApplyBoolField(parameters, "trailing_down_is_on", value => trailingUp.TrailingDownIsOn = value);
            ApplyDecimalField(parameters, "trailing_down_step", value => trailingUp.TrailingDownStep = value);
            ApplyDecimalField(parameters, "trailing_down_limit", value => trailingUp.TrailingDownLimit = value);
            ApplyBoolField(parameters, "trailing_down_can_move_exit_order", value => trailingUp.TrailingDownCanMoveExitOrder = value);
        }

        private bool HasAnyField(JsonElement parameters, string[] fieldNames)
        {
            for (int i = 0; i < fieldNames.Length; i++)
            {
                if (parameters.TryGetProperty(fieldNames[i], out _))
                {
                    return true;
                }
            }

            return false;
        }

        private string GetRequiredString(JsonElement parameters, string name)
        {
            if (!parameters.TryGetProperty(name, out JsonElement element)
                || element.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException($"{name} is required");
            }

            return element.GetString();
        }

        private decimal GetRequiredDecimal(JsonElement parameters, string name)
        {
            if (!parameters.TryGetProperty(name, out JsonElement element)
                || element.ValueKind != JsonValueKind.Number
                || !element.TryGetDecimal(out decimal value))
            {
                throw new ArgumentException($"{name} is required and must be a number");
            }

            return value;
        }

        private int GetRequiredInt(JsonElement parameters, string name)
        {
            if (!parameters.TryGetProperty(name, out JsonElement element)
                || element.ValueKind != JsonValueKind.Number
                || !element.TryGetInt32(out int value))
            {
                throw new ArgumentException($"{name} is required and must be an integer");
            }

            return value;
        }

        private void ApplyBoolField(JsonElement parameters, string name, Action<bool> apply)
        {
            if (parameters.TryGetProperty(name, out JsonElement element)
                && (element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False))
            {
                apply(element.GetBoolean());
            }
        }

        private void ApplyDecimalField(JsonElement parameters, string name, Action<decimal> apply)
        {
            if (parameters.TryGetProperty(name, out JsonElement element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetDecimal(out decimal value))
            {
                apply(value);
            }
        }

        private void ApplyIntField(JsonElement parameters, string name, Action<int> apply)
        {
            if (parameters.TryGetProperty(name, out JsonElement element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetInt32(out int value))
            {
                apply(value);
            }
        }

        /// <summary>
        /// bug-0679 (BUG-0677): одиночное имя enum на MCP-границе. Enum.TryParse сворачивает списки
        /// через запятую побитово и принимает числовые строки независимо от [Flags] — отвергаем;
        /// остаётся только определённое имя. Обрамляющие пробелы допустимы. Копии хелпера по MCP-
        /// модулям текстово идентичны (R2).
        /// </summary>
        private static bool TryParseSingleEnumName<T>(string s, bool ignoreCase, out T value) where T : struct, Enum
        {
            value = default(T);

            if (string.IsNullOrWhiteSpace(s))
            {
                return false;
            }

            string name = s.Trim();

            if (!char.IsLetter(name[0]) || name.Contains(','))
            {
                return false;
            }

            return Enum.TryParse(name, ignoreCase, out value) && Enum.IsDefined(typeof(T), value);
        }

        private void ApplyEnumField<TEnum>(JsonElement parameters, string name, Action<TEnum> apply) where TEnum : struct, Enum
        {
            if (parameters.TryGetProperty(name, out JsonElement element)
                && element.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<TEnum>(element.GetString(), true, out TEnum value))
            {
                apply(value);
            }
        }

        // Одиночное определённое имя ServerType: Enum.TryParse молча сворачивает списки через запятую и принимает числовые строки
        private static bool TryParseSingleServerType(string typeName, out ServerType serverType)
        {
            serverType = default;

            if (string.IsNullOrWhiteSpace(typeName))
            {
                return false;
            }

            typeName = typeName.Trim(); // обрамляющие пробелы толерантны и раньше

            // Имена enum начинаются с буквы или '_'; цифра/знак = числовая строка, которую TryParse молча принимает
            return (char.IsLetter(typeName[0]) || typeName[0] == '_')
                && !typeName.Contains(',')
                && Enum.TryParse(typeName, true, out serverType)
                && Enum.IsDefined(typeof(ServerType), serverType);
        }

        #endregion

        #region Positions

        private object GetBotPositionOpen(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            string tabName = GetRequiredString(parameters, "tab_name");
            string securityName = GetOptionalString(parameters, "security_name", null);

            List<object> positions = new List<object>();
            BotTabScreener screener = FindScreenerTabOrNull(bot, tabName);

            if (screener != null && securityName == null)
            {
                // без security_name отдаём позиции всех внутренних вкладок скринера
                BotTabSimple[] tabs = SnapshotScreenerTabs(screener);

                for (int i = 0; i < tabs.Length; i++)
                {
                    AddOpenPositions(positions, tabs[i]);
                }
            }
            else
            {
                BotTabSimple tab = FindPositionTab(bot, tabName, securityName, false);
                AddOpenPositions(positions, tab);
            }

            return new { positions = positions, count = positions.Count };
        }

        private object OpenBotPositionAtMarket(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            string tabName = GetRequiredString(parameters, "tab_name");
            string securityName = GetOptionalString(parameters, "security_name", null);
            BotTabSimple tab = FindPositionTab(bot, tabName, securityName, true);

            string sideStr = GetRequiredString(parameters, "side");

            // bug-0679 R3: whitelist Buy/Sell остаётся поверх предиката; предикат отсекает числовые «0»/«1»,
            // которые раньше проходили whitelist как свёрнутое Buy/Sell. Текст ошибки прежний (R4).
            if (!TryParseSingleEnumName<Side>(sideStr, true, out Side side)
                || (side != Side.Buy && side != Side.Sell))
            {
                throw new ArgumentException($"Unknown side '{sideStr}'. Expected: Buy, Sell");
            }

            decimal volume = GetRequiredDecimal(parameters, "volume");

            if (volume <= 0)
            {
                throw new ArgumentException("volume must be greater than 0");
            }

            bool isFake = GetOptionalBool(parameters, "is_fake", false);
            decimal? price = GetOptionalPrice(parameters, isFake);

            Position position = InvokeOnUiThread(() => OpenPositionInternal(tab, side, volume, isFake, price));

            if (position == null)
            {
                throw new InvalidOperationException(
                    $"Position was not created on tab '{tab.TabName}'. " +
                    "Check the tab configuration (security, portfolio) and the robot log");
            }

            return BuildPositionResponse(position, tab);
        }

        private Position OpenPositionInternal(BotTabSimple tab, Side side, decimal volume, bool isFake, decimal? priceParam)
        {
            if (isFake)
            {
                decimal price = priceParam ?? ResolveLastPrice(tab);

                if (price <= 0)
                {
                    throw new InvalidOperationException(
                        $"No price available for fake open on tab '{tab.TabName}'. Pass the price parameter explicitly");
                }

                if (side == Side.Buy)
                {
                    return tab.BuyAtFake(volume, price, DateTime.Now);
                }

                return tab.SellAtFake(volume, price, DateTime.Now);
            }

            if (side == Side.Buy)
            {
                return tab.BuyAtMarket(volume);
            }

            return tab.SellAtMarket(volume);
        }

        private object CloseBotPositionAtMarket(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            string tabName = GetRequiredString(parameters, "tab_name");
            string securityName = GetOptionalString(parameters, "security_name", null);
            BotTabSimple tab = FindPositionTab(bot, tabName, securityName, true);

            int positionNumber = GetRequiredInt(parameters, "position_number");
            Position position = FindOpenPosition(tab, positionNumber);

            decimal volume = position.OpenVolume;

            if (parameters.TryGetProperty("volume", out _))
            {
                volume = GetRequiredDecimal(parameters, "volume");

                if (volume <= 0)
                {
                    throw new ArgumentException("volume must be greater than 0");
                }

                if (volume > position.OpenVolume)
                {
                    throw new ArgumentException(
                        $"volume {volume} exceeds open volume {position.OpenVolume} of position {positionNumber}");
                }
            }

            bool isFake = GetOptionalBool(parameters, "is_fake", false);
            decimal? price = GetOptionalPrice(parameters, isFake);

            InvokeOnUiThread(() => ClosePositionInternal(tab, position, volume, isFake, price));

            return new
            {
                position_number = positionNumber,
                closed_volume = volume,
                is_fake = isFake,
                state = position.State.ToString()
            };
        }

        // "Удалить позицию" в Bot Station: чистая запись в журнале (Journal.DeletePosition), без ордера на биржу —
        // используется, когда позиция уже закрыта вручную/на бирже и надо просто убрать её из учёта OsEngine.
        private object DeleteBotPosition(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            string tabName = GetRequiredString(parameters, "tab_name");
            string securityName = GetOptionalString(parameters, "security_name", null);
            BotTabSimple tab = FindPositionTab(bot, tabName, securityName, true);

            int positionNumber = GetRequiredInt(parameters, "position_number");
            Position position = FindOpenPosition(tab, positionNumber);

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                tab.GetJournal().DeletePosition(position);
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(() => tab.GetJournal().DeletePosition(position));
            }

            return new
            {
                position_number = positionNumber,
                state = position.State.ToString()
            };
        }

        // Volume является необязательным на всех инструментах закрытия позиции (как в PositionCloseUi2:
        // текстовое поле изначально пусто, кнопка "All open volume" подставляет OpenVolume) — если не
        // передан, закрываем целиком; если передан, не даём закрыть больше, чем открыто.
        private decimal ResolveCloseVolume(JsonElement parameters, Position position)
        {
            if (!parameters.TryGetProperty("volume", out _))
            {
                return position.OpenVolume;
            }

            decimal volume = GetRequiredDecimal(parameters, "volume");

            if (volume <= 0)
            {
                throw new ArgumentException("volume must be greater than 0");
            }

            if (volume > position.OpenVolume)
            {
                throw new ArgumentException($"volume {volume} exceeds open volume {position.OpenVolume}");
            }

            return volume;
        }

        private (BotPanel bot, BotTabSimple tab, Position position) ResolveOpenPositionCommand(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            string tabName = GetRequiredString(parameters, "tab_name");
            string securityName = GetOptionalString(parameters, "security_name", null);
            BotTabSimple tab = FindPositionTab(bot, tabName, securityName, true);
            int positionNumber = GetRequiredInt(parameters, "position_number");
            Position position = FindOpenPosition(tab, positionNumber);

            return (bot, tab, position);
        }

        private void RunOnDispatcher(Action action)
        {
            if (MainWindow.GetDispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(action);
            }
        }

        // Bot Station: диалог закрытия позиции, вкладка Limit -> Tab.CloseAtLimit
        private object CloseBotPositionAtLimit(JsonElement parameters)
        {
            (BotPanel _, BotTabSimple tab, Position position) = ResolveOpenPositionCommand(parameters);
            decimal price = GetRequiredDecimal(parameters, "price");
            decimal volume = ResolveCloseVolume(parameters, position);

            RunOnDispatcher(() => tab.CloseAtLimit(position, price, volume));

            return new { position_number = position.Number, price, volume };
        }

        // Bot Station: диалог закрытия позиции, вкладка Stop -> Tab.CloseAtStop / CloseAtStopOnServer
        // RiskManagerUi of a robot (OsTraderMaster.BotShowRiskManager -> BotPanel.ShowPanelRiskManagerDialog):
        // "Is on", maximum loss per day in %, reaction to exceeding it.
        private object GetBotRiskManager(JsonElement parameters)
        {
            BotPanel bot = FindBotForRiskManager(parameters);
            OsEngine.OsTrader.RiskManager.RiskManager risk = bot.PanelRiskManager ?? throw new InvalidOperationException($"Robot '{bot.NameStrategyUniq}' has no risk manager");

            return new
            {
                bot_name = bot.NameStrategyUniq,
                is_active = risk.IsActive,
                max_drawdown_to_day_percent = risk.MaxDrowDownToDayPersent,
                reaction_type = risk.ReactionType.ToString(),
                reaction_types = Enum.GetNames(typeof(OsEngine.OsTrader.RiskManager.RiskManagerReactionType))
            };
        }

        // Same as RiskManagerUi.ButtonAccept_Click: set the three values and RiskManager.Save()
        private object SetBotRiskManager(JsonElement parameters)
        {
            BotPanel bot = FindBotForRiskManager(parameters);
            OsEngine.OsTrader.RiskManager.RiskManager risk = bot.PanelRiskManager ?? throw new InvalidOperationException($"Robot '{bot.NameStrategyUniq}' has no risk manager");

            bool? isActive = GetOptionalBool(parameters, "is_active");
            decimal? maxDrawdown = parameters.TryGetProperty("max_drawdown_to_day_percent", out _)
                ? GetRequiredDecimal(parameters, "max_drawdown_to_day_percent")
                : (decimal?)null;
            string reactionText = GetOptionalString(parameters, "reaction_type");

            OsEngine.OsTrader.RiskManager.RiskManagerReactionType reaction = risk.ReactionType;
            if (!string.IsNullOrWhiteSpace(reactionText) && !Enum.TryParse(reactionText, false, out reaction))
            {
                throw new ArgumentException("reaction_type must be one of: " + string.Join(", ", Enum.GetNames(typeof(OsEngine.OsTrader.RiskManager.RiskManagerReactionType))));
            }

            if (isActive.HasValue) risk.IsActive = isActive.Value;
            if (maxDrawdown.HasValue) risk.MaxDrowDownToDayPersent = maxDrawdown.Value;
            risk.ReactionType = reaction;
            risk.Save();

            return GetBotRiskManager(parameters);
        }

        private BotPanel FindBotForRiskManager(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            return FindBot(master, botIdElement);
        }

        // 1:1 with PositionAddingUi2's buttons: the same BotTabSimple *ToPosition method, Buy* for a long and Sell* for a short.
        private object AddToBotPosition(JsonElement parameters)
        {
            (BotPanel _, BotTabSimple tab, Position position) = ResolveOpenPositionCommand(parameters);
            string orderType = GetOptionalString(parameters, "order_type") ?? "";
            decimal volume = GetRequiredDecimal(parameters, "volume");
            bool buy = position.Direction == Side.Buy;

            if (volume <= 0) throw new ArgumentException("volume must be greater than zero");

            switch (orderType.ToLowerInvariant())
            {
                case "limit":
                {
                    decimal price = GetRequiredDecimal(parameters, "price");
                    if (price == 0) throw new ArgumentException("price must not be zero");
                    RunOnDispatcher(() =>
                    {
                        if (buy) tab.BuyAtLimitToPositionUnsafe(position, price, volume);
                        else tab.SellAtLimitToPositionUnsafe(position, price, volume);
                    });
                    return new { position_number = position.Number, order_type = "Limit", volume, price };
                }
                case "market":
                {
                    RunOnDispatcher(() =>
                    {
                        if (buy) tab.BuyAtMarketToPosition(position, volume);
                        else tab.SellAtMarketToPosition(position, volume);
                    });
                    return new { position_number = position.Number, order_type = "Market", volume };
                }
                case "stop":
                case "stopmarket":
                {
                    bool stopMarket = orderType.Equals("stopmarket", StringComparison.OrdinalIgnoreCase);
                    decimal activationPrice = GetRequiredDecimal(parameters, "activation_price");
                    decimal price = stopMarket ? 0 : GetRequiredDecimal(parameters, "price");
                    if (activationPrice == 0 || (!stopMarket && price == 0)) throw new ArgumentException("price and activation_price must not be zero");

                    bool serverStop = GetOptionalBool(parameters, "server_stop", false);
                    if (serverStop && !tab.ServerIsSupportStopOrders) throw new InvalidOperationException("This connector does not support server stop orders");

                    StopActivateType activateType = Enum.TryParse(GetOptionalString(parameters, "stop_activate_type"), true, out StopActivateType parsedActivate)
                        ? parsedActivate : StopActivateType.HigherOrEqual;
                    PositionOpenerToStopLifeTimeType lifeType = Enum.TryParse(GetOptionalString(parameters, "lifetime_type"), true, out PositionOpenerToStopLifeTimeType parsedLife)
                        ? parsedLife : PositionOpenerToStopLifeTimeType.CandlesCount;
                    int lifeTime = GetOptionalInt(parameters, "lifetime_bars") ?? 1;

                    RunOnDispatcher(() =>
                    {
                        if (stopMarket)
                        {
                            if (serverStop)
                            {
                                if (buy) tab.BuyAtStopMarketOnServerToPosition(position, volume, activationPrice);
                                else tab.SellAtStopMarketOnServerToPosition(position, volume, activationPrice);
                            }
                            else
                            {
                                if (buy) tab.BuyAtStopMarketToPosition(position, volume, activationPrice, activateType, lifeTime, lifeType);
                                else tab.SellAtStopMarketToPosition(position, volume, activationPrice, activateType, lifeTime, lifeType);
                            }
                        }
                        else
                        {
                            if (serverStop)
                            {
                                if (buy) tab.BuyAtStopOnServerToPosition(position, volume, price, activationPrice);
                                else tab.SellAtStopOnServerToPosition(position, volume, price, activationPrice);
                            }
                            else
                            {
                                if (buy) tab.BuyAtStopToPosition(position, volume, price, activationPrice, activateType, lifeTime, lifeType);
                                else tab.SellAtStopToPosition(position, volume, price, activationPrice, activateType, lifeTime, lifeType);
                            }
                        }
                    });

                    return new { position_number = position.Number, order_type = stopMarket ? "StopMarket" : "Stop", volume, price, activation_price = activationPrice, server_stop = serverStop };
                }
                case "fake":
                {
                    decimal price = GetRequiredDecimal(parameters, "price");
                    if (price <= 0) throw new ArgumentException("price must be greater than zero");
                    DateTime time = DateTime.Now;
                    string timeText = GetOptionalString(parameters, "time_local");
                    if (!string.IsNullOrWhiteSpace(timeText)
                        && !DateTime.TryParse(timeText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out time))
                        throw new ArgumentException("time_local must be a round-trip DateTime");

                    RunOnDispatcher(() =>
                    {
                        if (buy) tab.BuyAtFakeToPosition(position, volume, price, time);
                        else tab.SellAtFakeToPosition(position, volume, price, time);
                    });
                    return new { position_number = position.Number, order_type = "Fake", volume, price, time_local = time.ToString("O") };
                }
                default:
                    throw new ArgumentException("order_type must be Limit, Market, Stop, StopMarket or Fake");
            }
        }

        private object CloseBotPositionAtStop(JsonElement parameters)
        {
            (BotPanel _, BotTabSimple tab, Position position) = ResolveOpenPositionCommand(parameters);
            decimal activationPrice = GetRequiredDecimal(parameters, "activation_price");
            decimal price = GetRequiredDecimal(parameters, "price");
            bool serverSide = GetOptionalBool(parameters, "server_side", false);

            if (serverSide)
            {
                decimal volume = ResolveCloseVolume(parameters, position);
                RunOnDispatcher(() => tab.CloseAtStopOnServer(position, activationPrice, price, volume));
                return new { position_number = position.Number, activation_price = activationPrice, price, volume, server_side = true };
            }

            RunOnDispatcher(() => tab.CloseAtStop(position, activationPrice, price));
            return new { position_number = position.Number, activation_price = activationPrice, price, server_side = false };
        }

        // Bot Station: диалог закрытия позиции, вкладка Stop-Market -> Tab.CloseAtStopMarket / CloseAtStopMarketOnServer
        private object CloseBotPositionAtStopMarket(JsonElement parameters)
        {
            (BotPanel _, BotTabSimple tab, Position position) = ResolveOpenPositionCommand(parameters);
            decimal activationPrice = GetRequiredDecimal(parameters, "activation_price");
            bool serverSide = GetOptionalBool(parameters, "server_side", false);

            if (serverSide)
            {
                decimal volume = ResolveCloseVolume(parameters, position);
                RunOnDispatcher(() => tab.CloseAtStopMarketOnServer(position, activationPrice, volume));
                return new { position_number = position.Number, activation_price = activationPrice, volume, server_side = true };
            }

            RunOnDispatcher(() => tab.CloseAtStopMarket(position, activationPrice));
            return new { position_number = position.Number, activation_price = activationPrice, server_side = false };
        }

        // Bot Station: диалог закрытия позиции, вкладка Profit -> Tab.CloseAtProfit (только локальное отслеживание,
        // серверного тейк-профита в оригинале нет — та же вкладка без чекбокса "Server ...")
        private object CloseBotPositionAtProfit(JsonElement parameters)
        {
            (BotPanel _, BotTabSimple tab, Position position) = ResolveOpenPositionCommand(parameters);
            decimal activationPrice = GetRequiredDecimal(parameters, "activation_price");
            decimal price = GetRequiredDecimal(parameters, "price");

            RunOnDispatcher(() => tab.CloseAtProfit(position, activationPrice, price));

            return new { position_number = position.Number, activation_price = activationPrice, price };
        }

        // Bot Station: диалог закрытия позиции, кнопка Revoke на вкладке Stop/Stop-Market
        private object RevokeBotPositionStop(JsonElement parameters)
        {
            (BotPanel _, BotTabSimple tab, Position position) = ResolveOpenPositionCommand(parameters);
            bool serverSide = GetOptionalBool(parameters, "server_side", false);

            RunOnDispatcher(() =>
            {
                if (serverSide)
                {
                    tab.CloseAtStopOnServerCancel(position);
                }
                else
                {
                    position.StopOrderIsActive = false;
                    position.StopOrderPrice = 0;
                    position.StopOrderRedLine = 0;
                }
            });

            return new { position_number = position.Number, server_side = serverSide };
        }

        // Bot Station: диалог закрытия позиции, кнопка Revoke на вкладке Profit (только локальный сброс — как в оригинале)
        private object RevokeBotPositionProfit(JsonElement parameters)
        {
            (BotPanel _, BotTabSimple tab, Position position) = ResolveOpenPositionCommand(parameters);

            RunOnDispatcher(() =>
            {
                position.ProfitOrderIsActive = false;
                position.ProfitOrderPrice = 0;
                position.ProfitOrderRedLine = 0;
            });

            return new { position_number = position.Number };
        }

        // Bot Station: диалог закрытия позиции, кнопка Revoke на вкладке Limit -> отменить все активные close-ордера позиции
        private object RevokeBotPositionCloseOrders(JsonElement parameters)
        {
            (BotPanel _, BotTabSimple tab, Position position) = ResolveOpenPositionCommand(parameters);
            int cancelled = 0;

            RunOnDispatcher(() =>
            {
                if (position.CloseOrders == null)
                {
                    return;
                }

                for (int i = 0; i < position.CloseOrders.Count; i++)
                {
                    Order order = position.CloseOrders[i];

                    if (order.State == OrderStateType.Active)
                    {
                        tab.CloseOrder(order);
                        cancelled++;
                    }
                }
            });

            return new { position_number = position.Number, cancelled_count = cancelled };
        }

        // OsEngineCS 2026-12-18: revoke_close_orders sees only close orders of open positions; the
        // live remainder of a partly filled entry order of a Done position could not be cancelled through MCP
        private object CancelBotPositionOrders(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);
            string tabName = GetRequiredString(parameters, "tab_name");
            string securityName = GetOptionalString(parameters, "security_name", null);
            BotTabSimple tab = FindPositionTab(bot, tabName, securityName, true);
            int positionNumber = GetRequiredInt(parameters, "position_number");
            string orderNumber = GetOptionalString(parameters, "order_number", null);

            Position position = null;
            Position[] all;

            try
            {
                all = tab.PositionsAll != null ? tab.PositionsAll.ToArray() : new Position[0];
            }
            catch
            {
                all = new Position[0];
            }

            for (int i = all.Length - 1; i >= 0; i--)
            {
                if (all[i] != null && all[i].Number == positionNumber)
                {
                    position = all[i];
                    break;
                }
            }

            if (position == null)
            {
                throw new ArgumentException($"Position number {positionNumber} not found in tab '{tab.TabName}'");
            }

            List<object> cancelled = new List<object>();

            RunOnDispatcher(() =>
            {
                List<Order> orders = new List<Order>();

                if (position.OpenOrders != null)
                {
                    orders.AddRange(position.OpenOrders);
                }

                if (position.CloseOrders != null)
                {
                    orders.AddRange(position.CloseOrders);
                }

                for (int i = 0; i < orders.Count; i++)
                {
                    Order order = orders[i];

                    if (order == null
                        || (order.State != OrderStateType.Active && order.State != OrderStateType.Partial))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(orderNumber)
                        && order.NumberUser.ToString() != orderNumber
                        && order.NumberMarket != orderNumber)
                    {
                        continue;
                    }

                    tab.CloseOrder(order);
                    cancelled.Add(new
                    {
                        number_user = order.NumberUser,
                        number_market = order.NumberMarket,
                        state = order.State.ToString(),
                        volume = order.Volume,
                        volume_execute = order.VolumeExecute
                    });
                }
            });

            return new
            {
                position_number = position.Number,
                position_state = position.State.ToString(),
                cancelled_count = cancelled.Count,
                cancelled
            };
        }

        private static T InvokeOnUiThread<T>(Func<T> function)
        {
            if (MainWindow.GetDispatcher.CheckAccess())
            {
                return function();
            }

            Exception error = null;
            T result = default;

            MainWindow.GetDispatcher.Invoke(new Action(delegate
            {
                try
                {
                    result = function();
                }
                // WPF swallows handled callback exceptions; capture and rethrow keeps the error for the caller.
                catch (Exception e)
                {
                    error = e;
                }
            }));

            if (error != null)
            {
                ExceptionDispatchInfo.Capture(error).Throw();
            }

            return result;
        }

        private static void InvokeOnUiThread(Action action)
        {
            if (MainWindow.GetDispatcher.CheckAccess())
            {
                action();
                return;
            }

            Exception error = null;

            MainWindow.GetDispatcher.Invoke(new Action(delegate
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    error = e;
                }
            }));

            if (error != null)
            {
                ExceptionDispatchInfo.Capture(error).Throw();
            }
        }

        private void ClosePositionInternal(BotTabSimple tab, Position position, decimal volume, bool isFake, decimal? priceParam)
        {
            if (isFake)
            {
                decimal price = priceParam ?? ResolveLastPrice(tab);

                if (price <= 0)
                {
                    throw new InvalidOperationException(
                        $"No price available for fake close on tab '{tab.TabName}'. Pass the price parameter explicitly");
                }

                tab.CloseAtFake(position, volume, price, DateTime.Now);
                return;
            }

            tab.CloseAtMarket(position, volume);
        }

        private static string StripTestPaperSuffix(string securityName)
        {
            const string suffix = " TestPaper";

            return securityName != null && securityName.EndsWith(suffix, StringComparison.Ordinal)
                ? securityName.Substring(0, securityName.Length - suffix.Length)
                : securityName;
        }

        private BotTabSimple FindPositionTab(BotPanel bot, string tabName, string securityName, bool securityRequired)
        {
            if (bot.TabsSimple != null)
            {
                for (int i = 0; i < bot.TabsSimple.Count; i++)
                {
                    if (bot.TabsSimple[i].TabName == tabName)
                    {
                        BotTabSimple tab = bot.TabsSimple[i];

                        if (securityName != null
                            && tab.Connector != null
                            && !string.IsNullOrEmpty(tab.Connector.SecurityName)
                            // эмулятор дописывает " TestPaper" к имени инструмента у позиций/ордеров
                            // (OrderExecutionEmulator.cs) — сама вкладка всегда без суффикса, поэтому
                            // сравниваем без него, а не буквально (иначе любой вызов с security_name
                            // от позиции в режиме эмуляции ложно считался бы несовпадением)
                            && StripTestPaperSuffix(tab.Connector.SecurityName) != StripTestPaperSuffix(securityName))
                        {
                            throw new ArgumentException(
                                $"Security mismatch: tab '{tabName}' trades '{tab.Connector.SecurityName}', not '{securityName}'");
                        }

                        return tab;
                    }
                }
            }

            // a security of a screener ("6 H2tab0") — the chart window of that security works with its own tab
            BotTabSimple child = FindScreenerChildTab(bot, tabName);

            if (child != null)
            {
                if (securityName != null
                    && child.Connector != null
                    && !string.IsNullOrEmpty(child.Connector.SecurityName)
                    && StripTestPaperSuffix(child.Connector.SecurityName) != StripTestPaperSuffix(securityName))
                {
                    throw new ArgumentException(
                        $"Security mismatch: tab '{tabName}' trades '{child.Connector.SecurityName}', not '{securityName}'");
                }

                return child;
            }

            BotTabScreener screener = FindScreenerTabOrNull(bot, tabName);

            if (screener != null)
            {
                if (securityName == null)
                {
                    if (securityRequired)
                    {
                        throw new ArgumentException(
                            $"security_name is required for Screener tabs. Available: {GetScreenerSecuritiesList(screener)}");
                    }

                    throw new ArgumentException(
                        $"Screener tab '{tabName}' has no single position tab. Pass security_name. Available: {GetScreenerSecuritiesList(screener)}");
                }

                BotTabSimple[] tabs = SnapshotScreenerTabs(screener);

                for (int i = 0; i < tabs.Length; i++)
                {
                    if (tabs[i].Connector != null
                        && StripTestPaperSuffix(tabs[i].Connector.SecurityName) == StripTestPaperSuffix(securityName))
                    {
                        return tabs[i];
                    }
                }

                throw new ArgumentException(
                    $"Security '{securityName}' not found in screener tab '{tabName}'. Available: {GetScreenerSecuritiesList(screener)}");
            }

            string unsupportedType = FindUnsupportedTabType(bot, tabName);

            if (unsupportedType != null)
            {
                throw new ArgumentException(
                    $"Tab '{tabName}' of type '{unsupportedType}' does not support position operations. " +
                    "Supported tab types: Simple, Screener");
            }

            throw new ArgumentException($"Tab '{tabName}' not found in bot '{bot.NameStrategyUniq}'");
        }

        private BotTabScreener FindScreenerTabOrNull(BotPanel bot, string tabName)
        {
            if (bot.TabsScreener != null)
            {
                for (int i = 0; i < bot.TabsScreener.Count; i++)
                {
                    if (bot.TabsScreener[i].TabName == tabName)
                    {
                        return bot.TabsScreener[i];
                    }
                }
            }

            return null;
        }

        private BotTabSimple[] SnapshotScreenerTabs(BotTabScreener screener)
        {
            try
            {
                if (screener.Tabs == null)
                {
                    return new BotTabSimple[0];
                }

                return screener.Tabs.ToArray();
            }
            catch
            {
                return new BotTabSimple[0];
            }
        }

        private string GetScreenerSecuritiesList(BotTabScreener screener)
        {
            List<string> names = new List<string>();
            BotTabSimple[] tabs = SnapshotScreenerTabs(screener);

            for (int i = 0; i < tabs.Length; i++)
            {
                if (tabs[i].Connector != null
                    && !string.IsNullOrEmpty(tabs[i].Connector.SecurityName))
                {
                    names.Add(tabs[i].Connector.SecurityName);
                }
            }

            if (names.Count == 0)
            {
                return "(no internal tabs yet)";
            }

            return string.Join(", ", names);
        }

        private void AddOpenPositions(List<object> positions, BotTabSimple tab)
        {
            Position[] snapshot;

            try
            {
                snapshot = tab.PositionsOpenAll.ToArray();
            }
            catch
            {
                snapshot = new Position[0];
            }

            for (int i = 0; i < snapshot.Length; i++)
            {
                positions.Add(BuildPositionResponse(snapshot[i], tab));
            }
        }

        private object BuildPositionResponse(Position position, BotTabSimple tab)
        {
            return new
            {
                position_number = position.Number,
                security_name = tab.Connector != null ? tab.Connector.SecurityName : null,
                direction = position.Direction.ToString(),
                state = position.State.ToString(),
                open_volume = position.OpenVolume,
                entry_price = position.EntryPrice
            };
        }

        private Position FindOpenPosition(BotTabSimple tab, int positionNumber)
        {
            Position[] snapshot;

            try
            {
                snapshot = tab.PositionsOpenAll.ToArray();
            }
            catch
            {
                snapshot = new Position[0];
            }

            for (int i = 0; i < snapshot.Length; i++)
            {
                if (snapshot[i].Number == positionNumber)
                {
                    return snapshot[i];
                }
            }

            throw new ArgumentException($"Open position number {positionNumber} not found in tab '{tab.TabName}'");
        }

        private decimal ResolveLastPrice(BotTabSimple tab)
        {
            if (tab.PriceBestAsk > 0)
            {
                return tab.PriceBestAsk;
            }

            if (tab.PriceBestBid > 0)
            {
                return tab.PriceBestBid;
            }

            try
            {
                if (tab.CandlesAll != null && tab.CandlesAll.Count > 0)
                {
                    return tab.CandlesAll[^1].Close;
                }
            }
            catch
            {
                // свечи могут меняться во время чтения
            }

            return 0;
        }

        private string GetOptionalString(JsonElement parameters, string name, string defaultValue)
        {
            if (parameters.TryGetProperty(name, out JsonElement element)
                && element.ValueKind == JsonValueKind.String)
            {
                return element.GetString();
            }

            return defaultValue;
        }

        private bool GetOptionalBool(JsonElement parameters, string name, bool defaultValue)
        {
            if (parameters.TryGetProperty(name, out JsonElement element)
                && (element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False))
            {
                return element.GetBoolean();
            }

            return defaultValue;
        }

        private decimal? GetOptionalPrice(JsonElement parameters, bool isFake)
        {
            if (!parameters.TryGetProperty("price", out JsonElement priceElement))
            {
                return null;
            }

            if (!isFake)
            {
                throw new ArgumentException("price is allowed only with is_fake=true");
            }

            if (priceElement.ValueKind != JsonValueKind.Number
                || !priceElement.TryGetDecimal(out decimal price)
                || price <= 0)
            {
                throw new ArgumentException("price must be greater than 0");
            }

            return price;
        }

        #endregion

        #region Index tab configuration

        private object GetBotConfigTabIndex(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);

            if (!parameters.TryGetProperty("tab_name", out JsonElement tabNameElement)
                || tabNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("tab_name is required");
            }

            string tabName = tabNameElement.GetString();
            BotTabIndex index = FindBotTabIndex(bot, tabName);

            ConnectorCandles first = null;
            if (index.Tabs != null && index.Tabs.Count > 0)
            {
                first = index.Tabs[0];
            }

            List<object> securities = new List<object>();
            if (index.Tabs != null)
            {
                for (int i = 0; i < index.Tabs.Count; i++)
                {
                    ConnectorCandles connector = index.Tabs[i];

                    if (string.IsNullOrEmpty(connector.SecurityName))
                    {
                        continue;
                    }

                    securities.Add(new
                    {
                        name = connector.SecurityName,
                        class_name = connector.SecurityClass,
                        is_on = true
                    });
                }
            }

            bool buildNonTradingCandles = false;
            if (first?.TimeFrameBuilder?.CandleSeriesRealization is Simple simpleSeries)
            {
                buildNonTradingCandles = simpleSeries.BuildNonTradingCandles.ValueBool;
            }

            return new
            {
                tab_name = index.TabName,
                server_type = first?.ServerType.ToString() ?? string.Empty,
                server_name = first?.ServerFullName ?? string.Empty,
                portfolio_name = first?.PortfolioName ?? string.Empty,
                emulator_is_on = first?.EmulatorIsOn ?? false,
                candle_market_data_type = first?.CandleMarketDataType.ToString() ?? string.Empty,
                candle_create_method_type = first?.CandleCreateMethodType ?? string.Empty,
                commission_type = first?.CommissionType.ToString() ?? string.Empty,
                commission_value = first?.CommissionValue ?? 0m,
                save_trades_in_candles = first?.SaveTradesInCandles ?? false,
                time_frame = first?.TimeFrame.ToString() ?? string.Empty,
                securities_class = first?.SecurityClass ?? string.Empty,
                events_is_on = index.EventsIsOn,
                candle_series_realization = first?.TimeFrameBuilder?.CandleSeriesRealization?.GetType().Name,
                build_non_trading_candles = buildNonTradingCandles,
                user_formula = index.UserFormula ?? string.Empty,
                calculation_depth = index.CalculationDepth,
                percent_normalization = index.PercentNormalization,
                auto_formula = GetIndexAutoFormulaConfig(index.AutoFormulaBuilder),
                securities = securities,
                tabs_count = index.Tabs?.Count ?? 0
            };
        }

        private object SetBotConfigTabIndex(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            McpConfigPayloadValidator.Validate(parameters, "bot_set_config_tab_index", SendLog);

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);

            if (!parameters.TryGetProperty("tab_name", out JsonElement tabNameElement)
                || tabNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("tab_name is required");
            }

            string tabName = tabNameElement.GetString();
            BotTabIndex index = FindBotTabIndex(bot, tabName);

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                ApplyBotConfigTabIndex(index, bot, parameters);
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(() => ApplyBotConfigTabIndex(index, bot, parameters));
            }

            return GetBotConfigTabIndex(parameters);
        }

        private void ApplyBotConfigTabIndex(BotTabIndex index, BotPanel bot, JsonElement parameters)
        {
            MassSourcesCreator creator = index.Creator;

            if (creator == null)
            {
                creator = new MassSourcesCreator(bot.StartProgram);
            }

            if (index.Tabs != null && index.Tabs.Count > 0)
            {
                ConnectorCandles first = index.Tabs[0];
                creator.ServerType = first.ServerType;
                creator.ServerName = first.ServerFullName;
                creator.TimeFrame = first.TimeFrame;
                creator.EmulatorIsOn = first.EmulatorIsOn;
                creator.SecuritiesClass = first.SecurityClass;
                creator.PortfolioName = first.PortfolioName;
                creator.SaveTradesInCandles = first.SaveTradesInCandles;
                creator.CandleCreateMethodType = first.CandleCreateMethodType;
                creator.CandleMarketDataType = first.CandleMarketDataType;
                creator.CommissionType = first.CommissionType;
                creator.CommissionValue = first.CommissionValue;
                creator.CandleSeriesRealization.SetSaveString(first.TimeFrameBuilder.CandleSeriesRealization.GetSaveString());
            }

            bool needReload = false;

            if (parameters.TryGetProperty("server_type", out JsonElement serverTypeElement)
                && serverTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleServerType(serverTypeElement.GetString(), out ServerType serverType))
            {
                creator.ServerType = serverType;
                needReload = true;
            }

            if (parameters.TryGetProperty("server_name", out JsonElement serverNameElement)
                && serverNameElement.ValueKind == JsonValueKind.String)
            {
                creator.ServerName = serverNameElement.GetString();
                needReload = true;
            }

            if (parameters.TryGetProperty("portfolio_name", out JsonElement portfolioNameElement)
                && portfolioNameElement.ValueKind == JsonValueKind.String)
            {
                creator.PortfolioName = portfolioNameElement.GetString();
                needReload = true;
            }

            if (parameters.TryGetProperty("emulator_is_on", out JsonElement emulatorIsOnElement)
                && (emulatorIsOnElement.ValueKind == JsonValueKind.True || emulatorIsOnElement.ValueKind == JsonValueKind.False))
            {
                creator.EmulatorIsOn = emulatorIsOnElement.GetBoolean();
                needReload = true;
            }

            if (parameters.TryGetProperty("candle_market_data_type", out JsonElement candleMarketDataTypeElement)
                && candleMarketDataTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<CandleMarketDataType>(candleMarketDataTypeElement.GetString(), true, out CandleMarketDataType candleMarketDataType))
            {
                creator.CandleMarketDataType = candleMarketDataType;
                needReload = true;
            }

            if (parameters.TryGetProperty("candle_create_method_type", out JsonElement candleCreateMethodTypeElement)
                && candleCreateMethodTypeElement.ValueKind == JsonValueKind.String)
            {
                creator.CandleCreateMethodType = candleCreateMethodTypeElement.GetString();
                needReload = true;
            }

            if (parameters.TryGetProperty("commission_type", out JsonElement commissionTypeElement)
                && commissionTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<CommissionType>(commissionTypeElement.GetString(), true, out CommissionType commissionType))
            {
                creator.CommissionType = commissionType;
                needReload = true;
            }

            if (parameters.TryGetProperty("commission_value", out JsonElement commissionValueElement)
                && commissionValueElement.ValueKind == JsonValueKind.Number
                && commissionValueElement.TryGetDecimal(out decimal commissionValue))
            {
                creator.CommissionValue = commissionValue;
                needReload = true;
            }

            if (parameters.TryGetProperty("save_trades_in_candles", out JsonElement saveTradesElement)
                && (saveTradesElement.ValueKind == JsonValueKind.True || saveTradesElement.ValueKind == JsonValueKind.False))
            {
                creator.SaveTradesInCandles = saveTradesElement.GetBoolean();
                needReload = true;
            }

            if (parameters.TryGetProperty("securities_class", out JsonElement securitiesClassElement)
                && securitiesClassElement.ValueKind == JsonValueKind.String)
            {
                creator.SecuritiesClass = securitiesClassElement.GetString();
                needReload = true;
            }

            if (parameters.TryGetProperty("time_frame", out JsonElement timeFrameElement)
                && timeFrameElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<TimeFrame>(timeFrameElement.GetString(), true, out TimeFrame timeFrame))
            {
                creator.TimeFrame = timeFrame;
                needReload = true;
            }

            List<ActivatedSecurity> currentSecurities = new List<ActivatedSecurity>();
            if (index.Tabs != null)
            {
                for (int i = 0; i < index.Tabs.Count; i++)
                {
                    ConnectorCandles connector = index.Tabs[i];

                    if (string.IsNullOrEmpty(connector.SecurityName))
                    {
                        continue;
                    }

                    currentSecurities.Add(new ActivatedSecurity
                    {
                        SecurityName = connector.SecurityName,
                        SecurityClass = connector.SecurityClass,
                        IsOn = true
                    });
                }
            }

            List<ActivatedSecurity> newSecurities = currentSecurities;

            if (parameters.TryGetProperty("securities", out JsonElement securitiesElement)
                && securitiesElement.ValueKind == JsonValueKind.Array)
            {
                newSecurities = new List<ActivatedSecurity>();

                foreach (JsonElement secElement in securitiesElement.EnumerateArray())
                {
                    if (secElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    ActivatedSecurity sec = new ActivatedSecurity();

                    if (secElement.TryGetProperty("name", out JsonElement nameElement)
                        && nameElement.ValueKind == JsonValueKind.String)
                    {
                        sec.SecurityName = nameElement.GetString();
                    }

                    if (secElement.TryGetProperty("class_name", out JsonElement classElement)
                        && classElement.ValueKind == JsonValueKind.String)
                    {
                        sec.SecurityClass = classElement.GetString();
                    }
                    else if (secElement.TryGetProperty("class", out JsonElement classAliasElement)
                        && classAliasElement.ValueKind == JsonValueKind.String)
                    {
                        sec.SecurityClass = classAliasElement.GetString();
                    }

                    if (secElement.TryGetProperty("is_on", out JsonElement isOnElement)
                        && (isOnElement.ValueKind == JsonValueKind.True || isOnElement.ValueKind == JsonValueKind.False))
                    {
                        sec.IsOn = isOnElement.GetBoolean();
                    }
                    else
                    {
                        sec.IsOn = true;
                    }

                    newSecurities.Add(sec);
                }

                needReload = true;
            }

            if (creator.CandleSeriesRealization != null)
            {
                for (int i = 0; i < creator.CandleSeriesRealization.Parameters.Count; i++)
                {
                    ICandleSeriesParameter param = creator.CandleSeriesRealization.Parameters[i];
                    if (param.SysName == "TimeFrame" && param.Type == CandlesParameterType.StringCollection)
                    {
                        ((CandlesParameterString)param).ValueString = creator.TimeFrame.ToString();
                    }
                }
            }

            index.Creator = creator;

            if (needReload)
            {
                index.SetNewSecuritiesList(newSecurities);
            }

            if (parameters.TryGetProperty("user_formula", out JsonElement userFormulaElement)
                && userFormulaElement.ValueKind == JsonValueKind.String)
            {
                index.UserFormula = userFormulaElement.GetString();
            }

            if (parameters.TryGetProperty("calculation_depth", out JsonElement calculationDepthElement)
                && calculationDepthElement.ValueKind == JsonValueKind.Number
                && calculationDepthElement.TryGetInt32(out int calculationDepth))
            {
                index.CalculationDepth = calculationDepth;

                if (IndexHasCandles(index))
                {
                    index.RebuildHard();
                }
            }

            if (parameters.TryGetProperty("percent_normalization", out JsonElement percentNormalizationElement)
                && (percentNormalizationElement.ValueKind == JsonValueKind.True || percentNormalizationElement.ValueKind == JsonValueKind.False))
            {
                index.PercentNormalization = percentNormalizationElement.GetBoolean();

                if (IndexHasCandles(index))
                {
                    index.RebuildHard();
                }
            }

            if (parameters.TryGetProperty("events_is_on", out JsonElement eventsIsOnElement)
                && (eventsIsOnElement.ValueKind == JsonValueKind.True || eventsIsOnElement.ValueKind == JsonValueKind.False))
            {
                index.EventsIsOn = eventsIsOnElement.GetBoolean();
            }

            if (parameters.TryGetProperty("auto_formula", out JsonElement autoFormulaElement)
                && autoFormulaElement.ValueKind == JsonValueKind.Object)
            {
                ApplyIndexAutoFormulaConfig(index.AutoFormulaBuilder, autoFormulaElement);
            }
        }

        private object GetIndexAutoFormulaConfig(IndexFormulaBuilder builder)
        {
            if (builder == null)
            {
                return new
                {
                    regime = "Off",
                    day_of_week = "Monday",
                    hour = 10,
                    sec_count = 5,
                    days_look_back = 20,
                    sort_type = "FirstInArray",
                    mult_type = "PriceWeighted",
                    write_log_on_rebuild = true
                };
            }

            return new
            {
                regime = builder.Regime.ToString(),
                day_of_week = builder.DayOfWeekToRebuildIndex.ToString(),
                hour = builder.HourInDayToRebuildIndex,
                sec_count = builder.IndexSecCount,
                days_look_back = builder.DaysLookBackInBuilding,
                sort_type = builder.IndexSortType.ToString(),
                mult_type = builder.IndexMultType.ToString(),
                write_log_on_rebuild = builder.WriteLogMessageOnRebuild
            };
        }

        private void ApplyIndexAutoFormulaConfig(IndexFormulaBuilder builder, JsonElement config)
        {
            if (builder == null || config.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (config.TryGetProperty("regime", out JsonElement regimeElement)
                && regimeElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<IndexAutoFormulaBuilderRegime>(regimeElement.GetString(), true, out IndexAutoFormulaBuilderRegime regime))
            {
                builder.Regime = regime;
            }

            if (config.TryGetProperty("day_of_week", out JsonElement dayOfWeekElement)
                && dayOfWeekElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<DayOfWeek>(dayOfWeekElement.GetString(), true, out DayOfWeek dayOfWeek))
            {
                builder.DayOfWeekToRebuildIndex = dayOfWeek;
            }

            if (config.TryGetProperty("hour", out JsonElement hourElement)
                && hourElement.ValueKind == JsonValueKind.Number
                && hourElement.TryGetInt32(out int hour))
            {
                builder.HourInDayToRebuildIndex = hour;
            }

            if (config.TryGetProperty("sec_count", out JsonElement secCountElement)
                && secCountElement.ValueKind == JsonValueKind.Number
                && secCountElement.TryGetInt32(out int secCount))
            {
                builder.IndexSecCount = secCount;
            }

            if (config.TryGetProperty("days_look_back", out JsonElement daysLookBackElement)
                && daysLookBackElement.ValueKind == JsonValueKind.Number
                && daysLookBackElement.TryGetInt32(out int daysLookBack))
            {
                builder.DaysLookBackInBuilding = daysLookBack;
            }

            if (config.TryGetProperty("sort_type", out JsonElement sortTypeElement)
                && sortTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<SecuritySortType>(sortTypeElement.GetString(), true, out SecuritySortType sortType))
            {
                builder.IndexSortType = sortType;
            }

            if (config.TryGetProperty("mult_type", out JsonElement multTypeElement)
                && multTypeElement.ValueKind == JsonValueKind.String
                && TryParseSingleEnumName<IndexMultType>(multTypeElement.GetString(), true, out IndexMultType multType))
            {
                builder.IndexMultType = multType;
            }

            if (config.TryGetProperty("write_log_on_rebuild", out JsonElement writeLogElement)
                && (writeLogElement.ValueKind == JsonValueKind.True || writeLogElement.ValueKind == JsonValueKind.False))
            {
                builder.WriteLogMessageOnRebuild = writeLogElement.GetBoolean();
            }
        }

        private bool IndexHasCandles(BotTabIndex index)
        {
            if (index == null ||
                index.Tabs == null ||
                index.Tabs.Count <= 1)
            {
                return false;
            }

            for (int i = 0; i < index.Tabs.Count; i++)
            {
                if (index.Tabs[i] == null)
                {
                    return false;
                }

                List<Candle> candles = index.Tabs[i].Candles(true);

                if (candles == null || candles.Count == 0)
                {
                    return false;
                }
            }

            return true;
        }

        private BotTabIndex FindBotTabIndex(BotPanel bot, string tabName)
        {
            List<BotTabIndex> indices = bot.TabsIndex;

            if (indices == null || indices.Count == 0)
            {
                throw new InvalidOperationException($"Bot '{bot.NameStrategyUniq}' has no Index tabs");
            }

            for (int i = 0; i < indices.Count; i++)
            {
                if (indices[i].TabName == tabName)
                {
                    return indices[i];
                }
            }

            throw new ArgumentException($"Index tab '{tabName}' not found in bot '{bot.NameStrategyUniq}'");
        }

        #endregion

        #region Config tab pair

        private object GetBotConfigTabPair(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);

            if (!parameters.TryGetProperty("tab_name", out JsonElement tabNameElement)
                || tabNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("tab_name is required");
            }

            BotTabPair tab = FindBotTabPair(bot, tabNameElement.GetString());

            List<object> pairs = new List<object>();
            for (int i = 0; i < tab.Pairs.Count; i++)
            {
                pairs.Add(BuildPairConfigNode(tab.Pairs[i]));
            }

            return new
            {
                tab_name = tab.TabName,
                type = "Pair",
                sec1_trade_regime = tab.Sec1TradeRegime.ToString(),
                sec2_trade_regime = tab.Sec2TradeRegime.ToString(),
                sec1_volume_type = tab.Sec1VolumeType.ToString(),
                sec2_volume_type = tab.Sec2VolumeType.ToString(),
                sec1_slippage_type = tab.Sec1SlippageType.ToString(),
                sec2_slippage_type = tab.Sec2SlippageType.ToString(),
                sec1_slippage = tab.Sec1Slippage,
                sec2_slippage = tab.Sec2Slippage,
                sec1_volume = tab.Sec1Volume,
                sec2_volume = tab.Sec2Volume,
                correlation_look_back = tab.CorrelationLookBack,
                cointegration_look_back = tab.CointegrationLookBack,
                cointegration_deviation = tab.CointegrationDeviation,
                auto_rebuild_correlation = tab.AutoRebuildCorrelation,
                auto_rebuild_cointegration = tab.AutoRebuildCointegration,
                events_is_on = tab.EventsIsOn,
                emulator_is_on = tab.EmulatorIsOn,
                pairs = pairs,
                count = pairs.Count
            };
        }

        private object SetBotConfigTabPair(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            // pair name is generated by the engine (TabName + number). pair_num is the only pair key
            if (parameters.TryGetProperty("pair_name", out _))
            {
                throw new ArgumentException("Unknown property 'pair_name'. Pair name is generated by the engine. Use 'pair_num' to edit an existing pair or 'create_pair': true to create a new one");
            }

            // pair_name gate stays first: its guidance would be buried by the generic rejection.
            McpConfigPayloadValidator.Validate(parameters, "bot_set_config_tab_pair", SendLog);

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            BotPanel bot = FindBot(master, botIdElement);

            if (!parameters.TryGetProperty("tab_name", out JsonElement tabNameElement)
                || tabNameElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("tab_name is required");
            }

            string tabName = tabNameElement.GetString();
            BotTabPair tab = FindBotTabPair(bot, tabName);

            PairConfigReader reader = new PairConfigReader(parameters);

            bool hasPairNum = reader.Has("pair_num");
            bool createPair = reader.ReadBool("create_pair") == true;

            if (hasPairNum && createPair)
            {
                throw new ArgumentException("Specify only pair_num or create_pair, not both");
            }

            if (hasPairNum)
            {
                reader.ReadInt("pair_num", 0);
            }

            string[] prefixes = new string[] { "sec1_", "sec2_" };
            string[] legConnectionSuffixes = new string[]
            {
                "server_type", "server_full_name", "portfolio_name",
                "security_name", "security_class", "time_frame",
                "commission_type", "commission_value"
            };

            // the tab standard has no connector: leg connection fields need a concrete pair
            if (!hasPairNum && !createPair)
            {
                for (int leg = 0; leg < 2; leg++)
                {
                    for (int s = 0; s < legConnectionSuffixes.Length; s++)
                    {
                        if (reader.Has(prefixes[leg] + legConnectionSuffixes[s]))
                        {
                            throw new ArgumentException($"Field '{prefixes[leg] + legConnectionSuffixes[s]}' is set per pair. Specify 'pair_num' or 'create_pair'");
                        }
                    }
                }
            }

            // ConnectorCandles does not subscribe on Tester with events off, so the pair gets no data. Reject explicitly
            bool? eventsIsOn = reader.ReadBool("events_is_on");

            if (eventsIsOn == false && tab.StartProgram == StartProgram.IsTester)
            {
                throw new ArgumentException("events_is_on=false is not allowed for Tester robots: the events/candles subscription will not start and the pair receives no data. Keep events_is_on=true on Tester");
            }

            ValidatePairConfigFields(reader, prefixes);

            if (createPair)
            {
                // dedup before creation: state must stay untouched when the pair already trades
                string candidateName1 = reader.ReadString("sec1_security_name");
                string candidateName2 = reader.ReadString("sec2_security_name");

                if (candidateName1 != null && candidateName2 != null)
                {
                    TimeFrame candidateTf1 = reader.ReadEnum<TimeFrame>("sec1_time_frame") ?? default(TimeFrame);
                    TimeFrame candidateTf2 = reader.ReadEnum<TimeFrame>("sec2_time_frame") ?? candidateTf1;
                    ServerType candidateServerType = reader.ReadEnum<ServerType>("sec1_server_type") ?? default(ServerType);
                    string candidateServerName = reader.ReadString("sec1_server_full_name") ?? default;

                    if (HavePairConfigDuplicate(tab, candidateName1, candidateName2,
                        reader.ReadString("sec1_security_class"), reader.ReadString("sec2_security_class"),
                        candidateTf1, candidateTf2, candidateServerType, candidateServerName))
                    {
                        throw new ArgumentException($"Pair '{candidateName1}_|_{candidateName2}' already exists on tab '{tabName}'. Use 'pair_num' to edit the existing pair");
                    }
                }
            }

            // the tab and its connectors belong to the UI thread. Fall back to direct call when running headless (no Application)
            System.Windows.Threading.Dispatcher dispatcher =
                System.Windows.Application.Current == null
                    ? null : System.Windows.Application.Current.Dispatcher;

            if (dispatcher == null || dispatcher.CheckAccess())
            {
                ApplyBotConfigTabPair(tab, parameters);
            }
            else
            {
                dispatcher.Invoke(new Action(() => ApplyBotConfigTabPair(tab, parameters)));
            }

            return GetBotConfigTabPair(parameters);
        }

        private void ApplyBotConfigTabPair(BotTabPair tab, JsonElement parameters)
        {
            PairConfigReader reader = new PairConfigReader(parameters);

            bool createPair = reader.ReadBool("create_pair") == true;
            int? pairNum = reader.Has("pair_num") ? reader.ReadInt("pair_num", 0) : null;

            PairToTrade pair = null;

            if (createPair)
            {
                int countBefore = tab.Pairs.Count;
                tab.CreatePair();

                if (tab.Pairs.Count != countBefore + 1)
                {
                    throw new InvalidOperationException("create_pair failed: tab did not add a new pair");
                }

                pair = tab.Pairs[tab.Pairs.Count - 1];
            }
            else if (pairNum != null)
            {
                pair = FindBotPairByNum(tab, pairNum.Value);
            }

            string[] prefixes = new string[] { "sec1_", "sec2_" };

            if (pair == null)
            {
                ApplyPairStandardSettings(tab, reader, prefixes);
                return;
            }

            BotTabSimple[] legs = new BotTabSimple[] { pair.Tab1, pair.Tab2 };
            bool[] legChanged = new bool[2];

            for (int leg = 0; leg < 2; leg++)
            {
                ConnectorCandles connector = legs[leg].Connector;

                ServerType? serverType = reader.ReadEnum<ServerType>(prefixes[leg] + "server_type");
                if (serverType != null)
                {
                    connector.ServerType = serverType.Value;
                    legChanged[leg] = true;
                }

                string serverFullName = reader.ReadString(prefixes[leg] + "server_full_name");
                if (serverFullName != null)
                {
                    connector.ServerFullName = serverFullName;
                    legChanged[leg] = true;
                }

                string portfolioName = reader.ReadString(prefixes[leg] + "portfolio_name");
                if (portfolioName != null)
                {
                    connector.PortfolioName = portfolioName;
                    legChanged[leg] = true;
                }

                string securityClass = reader.ReadString(prefixes[leg] + "security_class");
                if (securityClass != null)
                {
                    connector.SecurityClass = securityClass;
                    legChanged[leg] = true;
                }

                string securityName = reader.ReadString(prefixes[leg] + "security_name");
                if (securityName != null)
                {
                    connector.SecurityName = securityName;
                    legChanged[leg] = true;
                }

                TimeFrame? timeFrame = reader.ReadEnum<TimeFrame>(prefixes[leg] + "time_frame");
                if (timeFrame != null)
                {
                    // single write through the connector: it proxies to TimeFrameBuilder and reconnects. Never write the builder directly
                    connector.TimeFrame = timeFrame.Value;
                    connector.TimeFrameBuilder.Save();
                    legChanged[leg] = true;
                }

                CommissionType? commissionType = reader.ReadEnum<CommissionType>(prefixes[leg] + "commission_type");
                if (commissionType != null)
                {
                    legs[leg].CommissionType = commissionType.Value;   // via the leg tab: writes the journal and the connector
                }

                decimal? commissionValue = reader.ReadDecimal(prefixes[leg] + "commission_value", 0, false);
                if (commissionValue != null)
                {
                    legs[leg].CommissionValue = commissionValue.Value;   // via the leg tab: writes the journal and the connector
                }
            }

            AssignPairNumericFields(pair, reader);

            bool? eventsIsOn = reader.ReadBool("events_is_on");
            if (eventsIsOn != null)
            {
                pair.EventsIsOn = eventsIsOn.Value;   // pair-level (F1): engine setter writes both legs and saves the pair
            }

            bool? emulatorIsOn = reader.ReadBool("emulator_is_on");
            if (emulatorIsOn != null)
            {
                pair.EmulatorIsOn = emulatorIsOn.Value;
            }

            pair.Save();

            for (int leg = 0; leg < 2; leg++)
            {
                if (legChanged[leg])
                {
                    legs[leg].Connector.Save();
                    legs[leg].Connector.ReconnectHard();
                }
            }
        }

        /// <summary>
        /// Set without a pair key = tab standard. Numbers/regimes/auto-rebuild are written to the
        /// standard and cascaded to existing pairs; flags cascade through the tab properties
        /// </summary>
        private void ApplyPairStandardSettings(BotTabPair tab, PairConfigReader reader, string[] prefixes)
        {
            bool standardChanged = false;

            PairTraderSecurityTradeRegime? regime1 = reader.ReadEnum<PairTraderSecurityTradeRegime>(prefixes[0] + "trade_regime");
            if (regime1 != null)
            {
                tab.Sec1TradeRegime = regime1.Value;
                standardChanged = true;
            }

            PairTraderSecurityTradeRegime? regime2 = reader.ReadEnum<PairTraderSecurityTradeRegime>(prefixes[1] + "trade_regime");
            if (regime2 != null)
            {
                tab.Sec2TradeRegime = regime2.Value;
                standardChanged = true;
            }

            PairTraderVolumeType? volumeType1 = reader.ReadEnum<PairTraderVolumeType>(prefixes[0] + "volume_type");
            if (volumeType1 != null)
            {
                tab.Sec1VolumeType = volumeType1.Value;
                standardChanged = true;
            }

            PairTraderVolumeType? volumeType2 = reader.ReadEnum<PairTraderVolumeType>(prefixes[1] + "volume_type");
            if (volumeType2 != null)
            {
                tab.Sec2VolumeType = volumeType2.Value;
                standardChanged = true;
            }

            PairTraderSlippageType? slippageType1 = reader.ReadEnum<PairTraderSlippageType>(prefixes[0] + "slippage_type");
            if (slippageType1 != null)
            {
                tab.Sec1SlippageType = slippageType1.Value;
                standardChanged = true;
            }

            PairTraderSlippageType? slippageType2 = reader.ReadEnum<PairTraderSlippageType>(prefixes[1] + "slippage_type");
            if (slippageType2 != null)
            {
                tab.Sec2SlippageType = slippageType2.Value;
                standardChanged = true;
            }

            decimal? slippage1 = reader.ReadDecimal(prefixes[0] + "slippage", 0, false);
            if (slippage1 != null)
            {
                tab.Sec1Slippage = slippage1.Value;
                standardChanged = true;
            }

            decimal? slippage2 = reader.ReadDecimal(prefixes[1] + "slippage", 0, false);
            if (slippage2 != null)
            {
                tab.Sec2Slippage = slippage2.Value;
                standardChanged = true;
            }

            decimal? volume1 = reader.ReadDecimal(prefixes[0] + "volume", 0, true);
            if (volume1 != null)
            {
                tab.Sec1Volume = volume1.Value;
                standardChanged = true;
            }

            decimal? volume2 = reader.ReadDecimal(prefixes[1] + "volume", 0, true);
            if (volume2 != null)
            {
                tab.Sec2Volume = volume2.Value;
                standardChanged = true;
            }

            int? correlationLookBack = reader.ReadInt("correlation_look_back", 2);
            if (correlationLookBack != null)
            {
                tab.CorrelationLookBack = correlationLookBack.Value;
                standardChanged = true;
            }

            int? cointegrationLookBack = reader.ReadInt("cointegration_look_back", 2);
            if (cointegrationLookBack != null)
            {
                tab.CointegrationLookBack = cointegrationLookBack.Value;
                standardChanged = true;
            }

            decimal? cointegrationDeviation = reader.ReadDecimal("cointegration_deviation", 0, true);
            if (cointegrationDeviation != null)
            {
                tab.CointegrationDeviation = cointegrationDeviation.Value;
                standardChanged = true;
            }

            bool? autoRebuildCorrelation = reader.ReadBool("auto_rebuild_correlation");
            if (autoRebuildCorrelation != null)
            {
                tab.AutoRebuildCorrelation = autoRebuildCorrelation.Value;
                standardChanged = true;
            }

            bool? autoRebuildCointegration = reader.ReadBool("auto_rebuild_cointegration");
            if (autoRebuildCointegration != null)
            {
                tab.AutoRebuildCointegration = autoRebuildCointegration.Value;
                standardChanged = true;
            }

            bool? emulatorIsOn = reader.ReadBool("emulator_is_on");
            if (emulatorIsOn != null)
            {
                tab.EmulatorIsOn = emulatorIsOn.Value;   // cascades to both legs of every pair and saves the standard
            }

            bool? eventsIsOn = reader.ReadBool("events_is_on");
            if (eventsIsOn != null)
            {
                tab.EventsIsOn = eventsIsOn.Value;   // false already rejected for Tester by SetBotConfigTabPair
            }

            if (standardChanged)
            {
                tab.ApplySettingsFromStandardToAll();
            }

            tab.SaveStandartSettings();
        }

        private void AssignPairNumericFields(PairToTrade pair, PairConfigReader reader)
        {
            PairTraderSecurityTradeRegime? regime1 = reader.ReadEnum<PairTraderSecurityTradeRegime>("sec1_trade_regime");
            if (regime1 != null)
            {
                pair.Sec1TradeRegime = regime1.Value;
            }

            PairTraderSecurityTradeRegime? regime2 = reader.ReadEnum<PairTraderSecurityTradeRegime>("sec2_trade_regime");
            if (regime2 != null)
            {
                pair.Sec2TradeRegime = regime2.Value;
            }

            PairTraderVolumeType? volumeType1 = reader.ReadEnum<PairTraderVolumeType>("sec1_volume_type");
            if (volumeType1 != null)
            {
                pair.Sec1VolumeType = volumeType1.Value;
            }

            PairTraderVolumeType? volumeType2 = reader.ReadEnum<PairTraderVolumeType>("sec2_volume_type");
            if (volumeType2 != null)
            {
                pair.Sec2VolumeType = volumeType2.Value;
            }

            PairTraderSlippageType? slippageType1 = reader.ReadEnum<PairTraderSlippageType>("sec1_slippage_type");
            if (slippageType1 != null)
            {
                pair.Sec1SlippageType = slippageType1.Value;
            }

            PairTraderSlippageType? slippageType2 = reader.ReadEnum<PairTraderSlippageType>("sec2_slippage_type");
            if (slippageType2 != null)
            {
                pair.Sec2SlippageType = slippageType2.Value;
            }

            decimal? slippage1 = reader.ReadDecimal("sec1_slippage", 0, false);
            if (slippage1 != null)
            {
                pair.Sec1Slippage = slippage1.Value;
            }

            decimal? slippage2 = reader.ReadDecimal("sec2_slippage", 0, false);
            if (slippage2 != null)
            {
                pair.Sec2Slippage = slippage2.Value;
            }

            decimal? volume1 = reader.ReadDecimal("sec1_volume", 0, true);
            if (volume1 != null)
            {
                pair.Sec1Volume = volume1.Value;
            }

            decimal? volume2 = reader.ReadDecimal("sec2_volume", 0, true);
            if (volume2 != null)
            {
                pair.Sec2Volume = volume2.Value;
            }

            int? correlationLookBack = reader.ReadInt("correlation_look_back", 2);
            if (correlationLookBack != null)
            {
                pair.CorrelationLookBack = correlationLookBack.Value;
            }

            int? cointegrationLookBack = reader.ReadInt("cointegration_look_back", 2);
            if (cointegrationLookBack != null)
            {
                pair.CointegrationLookBack = cointegrationLookBack.Value;
            }

            decimal? cointegrationDeviation = reader.ReadDecimal("cointegration_deviation", 0, true);
            if (cointegrationDeviation != null)
            {
                pair.CointegrationDeviation = cointegrationDeviation.Value;
            }

            bool? autoRebuildCorrelation = reader.ReadBool("auto_rebuild_correlation");
            if (autoRebuildCorrelation != null)
            {
                pair.AutoRebuildCorrelation = autoRebuildCorrelation.Value;
            }

            bool? autoRebuildCointegration = reader.ReadBool("auto_rebuild_cointegration");
            if (autoRebuildCointegration != null)
            {
                pair.AutoRebuildCointegration = autoRebuildCointegration.Value;
            }
        }

        /// <summary>
        /// Validation before any write: every provided field must parse and stay in range,
        /// otherwise the call throws and the state is untouched
        /// </summary>
        private void ValidatePairConfigFields(PairConfigReader reader, string[] prefixes)
        {
            for (int leg = 0; leg < 2; leg++)
            {
                reader.ReadEnum<ServerType>(prefixes[leg] + "server_type");
                reader.ReadString(prefixes[leg] + "server_full_name");
                reader.ReadString(prefixes[leg] + "portfolio_name");
                reader.ReadEnum<TimeFrame>(prefixes[leg] + "time_frame");
                reader.ReadEnum<CommissionType>(prefixes[leg] + "commission_type");
                reader.ReadDecimal(prefixes[leg] + "commission_value", 0, false);

                string securityClass = reader.ReadString(prefixes[leg] + "security_class");
                if (securityClass != null && securityClass.Trim().Length == 0)
                {
                    throw new ArgumentException($"{prefixes[leg]}security_class must not be empty");
                }

                string securityName = reader.ReadString(prefixes[leg] + "security_name");
                if (securityName != null && securityName.Trim().Length == 0)
                {
                    throw new ArgumentException($"{prefixes[leg]}security_name must not be empty");
                }

                if (securityClass != null && HasIllegalNameContent(securityClass))
                {
                    throw new ArgumentException($"{prefixes[leg]}security_class must not contain control characters or the '_|_' key separator");
                }

                if (securityName != null && HasIllegalNameContent(securityName))
                {
                    throw new ArgumentException($"{prefixes[leg]}security_name must not contain control characters or the '_|_' key separator");
                }
            }

            reader.ReadEnum<PairTraderSecurityTradeRegime>("sec1_trade_regime");
            reader.ReadEnum<PairTraderSecurityTradeRegime>("sec2_trade_regime");
            reader.ReadEnum<PairTraderVolumeType>("sec1_volume_type");
            reader.ReadEnum<PairTraderVolumeType>("sec2_volume_type");
            reader.ReadEnum<PairTraderSlippageType>("sec1_slippage_type");
            reader.ReadEnum<PairTraderSlippageType>("sec2_slippage_type");
            reader.ReadDecimal("sec1_slippage", 0, false);
            reader.ReadDecimal("sec2_slippage", 0, false);
            reader.ReadDecimal("sec1_volume", 0, true);
            reader.ReadDecimal("sec2_volume", 0, true);
            reader.ReadInt("correlation_look_back", 2);
            reader.ReadInt("cointegration_look_back", 2);
            reader.ReadDecimal("cointegration_deviation", 0, true);
            reader.ReadBool("auto_rebuild_correlation");
            reader.ReadBool("auto_rebuild_cointegration");
            reader.ReadBool("emulator_is_on");
        }

        /// <summary>
        /// security_key and CreatedPairs join names with the "_|_" separator; control characters
        /// break the line-based Engine\*.txt formats. Both must stay out of names and classes
        /// </summary>
        private static bool HasIllegalNameContent(string value)
        {
            if (value.IndexOf("_|_", StringComparison.Ordinal) >= 0)
            {
                return true;
            }

            for (int i = 0; i < value.Length; i++)
            {
                if (char.IsControl(value[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static object BuildPairConfigNode(PairToTrade pair)
        {
            ConnectorCandles leg1 = pair.Tab1.Connector;
            ConnectorCandles leg2 = pair.Tab2.Connector;

            // leg fields are read from the connector: Security stays null until the tester set is loaded, get must not fail
            return new
            {
                pair_num = pair.PairNum,
                pair_name = pair.Name,
                security_key = leg1.SecurityName + "_|_" + leg2.SecurityName,
                events_is_on = pair.EventsIsOn,
                emulator_is_on = pair.EmulatorIsOn,
                sec1_security_name = leg1.SecurityName,
                sec1_security_class = leg1.SecurityClass,
                sec1_time_frame = leg1.TimeFrame.ToString(),
                sec1_server_type = leg1.ServerType.ToString(),
                sec1_server_full_name = leg1.ServerFullName,
                sec1_portfolio_name = leg1.PortfolioName,
                sec1_commission_type = leg1.CommissionType.ToString(),
                sec1_commission_value = leg1.CommissionValue,
                sec2_security_name = leg2.SecurityName,
                sec2_security_class = leg2.SecurityClass,
                sec2_time_frame = leg2.TimeFrame.ToString(),
                sec2_server_type = leg2.ServerType.ToString(),
                sec2_server_full_name = leg2.ServerFullName,
                sec2_portfolio_name = leg2.PortfolioName,
                sec2_commission_type = leg2.CommissionType.ToString(),
                sec2_commission_value = leg2.CommissionValue,
                sec1_trade_regime = pair.Sec1TradeRegime.ToString(),
                sec2_trade_regime = pair.Sec2TradeRegime.ToString(),
                sec1_volume_type = pair.Sec1VolumeType.ToString(),
                sec2_volume_type = pair.Sec2VolumeType.ToString(),
                sec1_slippage_type = pair.Sec1SlippageType.ToString(),
                sec2_slippage_type = pair.Sec2SlippageType.ToString(),
                sec1_slippage = pair.Sec1Slippage,
                sec2_slippage = pair.Sec2Slippage,
                sec1_volume = pair.Sec1Volume,
                sec2_volume = pair.Sec2Volume,
                correlation_look_back = pair.CorrelationLookBack,
                cointegration_look_back = pair.CointegrationLookBack,
                cointegration_deviation = pair.CointegrationDeviation,
                auto_rebuild_correlation = pair.AutoRebuildCorrelation,
                auto_rebuild_cointegration = pair.AutoRebuildCointegration,
                correlation_last = pair.CorrelationLast,
                cointegration_last = pair.CointegrationLast
            };
        }

        /// <summary>
        /// Dedup for create_pair, mirrors BotTabPair.HaveThisPairInTrade but allows different
        /// security classes on the legs (engine check takes one class for both)
        /// </summary>
        private static bool HavePairConfigDuplicate(BotTabPair tab,
            string sec1, string sec2, string class1, string class2,
            TimeFrame timeFrame1, TimeFrame timeFrame2, ServerType serverType, string serverFullName)
        {
            if (class1 == class2
                && tab.HaveThisPairInTrade(sec1, sec2, class1, timeFrame1, serverType, serverFullName))
            {
                return true;
            }

            for (int i = 0; i < tab.Pairs.Count; i++)
            {
                ConnectorCandles leg1 = tab.Pairs[i].Tab1.Connector;
                ConnectorCandles leg2 = tab.Pairs[i].Tab2.Connector;

                bool sameOrder = sec1 == leg1.SecurityName && sec2 == leg2.SecurityName;
                bool swapped = sec1 == leg2.SecurityName && sec2 == leg1.SecurityName;

                if (!sameOrder && !swapped)
                {
                    continue;
                }

                bool timeFramesMatch =
                    (timeFrame1 == leg1.TimeFrame && timeFrame2 == leg2.TimeFrame)
                    || (timeFrame1 == leg2.TimeFrame && timeFrame2 == leg1.TimeFrame);

                if (!timeFramesMatch
                    || leg1.ServerType != serverType || leg2.ServerType != serverType
                    || !string.Equals(leg1.ServerFullName, serverFullName)
                    || !string.Equals(leg2.ServerFullName, serverFullName))
                {
                    continue;
                }

                bool classesMatch = class1 == null || class2 == null
                    || (class1 == leg1.SecurityClass && class2 == leg2.SecurityClass)
                    || (class1 == leg2.SecurityClass && class2 == leg1.SecurityClass);

                if (classesMatch)
                {
                    return true;
                }
            }

            return false;
        }

        private BotTabPair FindBotTabPair(BotPanel bot, string tabName)
        {
            if (bot.TabsPair == null)
            {
                throw new InvalidOperationException($"Bot '{bot.NameStrategyUniq}' has no Pair tabs");
            }

            for (int i = 0; i < bot.TabsPair.Count; i++)
            {
                if (bot.TabsPair[i].TabName == tabName)
                {
                    return bot.TabsPair[i];
                }
            }

            throw new ArgumentException($"Pair tab '{tabName}' not found in bot '{bot.NameStrategyUniq}'");
        }

        private static PairToTrade FindBotPairByNum(BotTabPair tab, int pairNum)
        {
            for (int i = 0; i < tab.Pairs.Count; i++)
            {
                if (tab.Pairs[i].PairNum == pairNum)
                {
                    return tab.Pairs[i];
                }
            }

            throw new ArgumentException($"Pair {pairNum} not found in tab '{tab.TabName}'");
        }

        /// <summary>
        /// Strict reader of optional set fields: wrong kind, unknown enum name or out-of-range
        /// value throws a named error before any state is touched
        /// </summary>
        private sealed class PairConfigReader
        {
            private readonly JsonElement _parameters;

            public PairConfigReader(JsonElement parameters)
            {
                _parameters = parameters;
            }

            public bool Has(string name)
            {
                return _parameters.TryGetProperty(name, out _);
            }

            public string ReadString(string name)
            {
                if (!_parameters.TryGetProperty(name, out JsonElement element))
                {
                    return null;
                }

                if (element.ValueKind != JsonValueKind.String)
                {
                    throw new ArgumentException($"{name} must be a string");
                }

                return element.GetString();
            }

            public bool? ReadBool(string name)
            {
                if (!_parameters.TryGetProperty(name, out JsonElement element))
                {
                    return null;
                }

                if (element.ValueKind != JsonValueKind.True && element.ValueKind != JsonValueKind.False)
                {
                    throw new ArgumentException($"{name} must be a boolean");
                }

                return element.GetBoolean();
            }

            public decimal? ReadDecimal(string name, decimal minimum, bool exclusive)
            {
                if (!_parameters.TryGetProperty(name, out JsonElement element))
                {
                    return null;
                }

                if (element.ValueKind != JsonValueKind.Number || !element.TryGetDecimal(out decimal value))
                {
                    throw new ArgumentException($"{name} must be a number");
                }

                if (exclusive ? value <= minimum : value < minimum)
                {
                    throw new ArgumentException($"Invalid {name} {value}. {name} must be {(exclusive ? "greater than" : "not less than")} {minimum}");
                }

                return value;
            }

            public int? ReadInt(string name, int minimum)
            {
                if (!_parameters.TryGetProperty(name, out JsonElement element))
                {
                    return null;
                }

                if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out int value))
                {
                    throw new ArgumentException($"{name} must be an integer");
                }

                if (value < minimum)
                {
                    throw new ArgumentException($"Invalid {name} {value}. {name} must be {minimum} or greater");
                }

                return value;
            }

            public T? ReadEnum<T>(string name) where T : struct
            {
                if (!_parameters.TryGetProperty(name, out JsonElement element))
                {
                    return null;
                }

                string text = element.ValueKind == JsonValueKind.String ? element.GetString() : null;

                // "+1" and " 1" parse as enum values (leading sign and whitespace are allowed by Enum.TryParse),
                // so only plain identifier-shaped member names are accepted
                T parsed;
                if (text != null && text.Length > 0 && char.IsLetter(text[0])
                    && text.All(c => char.IsLetterOrDigit(c) || c == '_')
                    && Enum.TryParse<T>(text, true, out parsed)
                    && Enum.IsDefined(typeof(T), parsed))
                {
                    return parsed;
                }

                throw new ArgumentException($"Invalid {name} '{element.GetRawText()}'. Allowed values: "
                    + string.Join(", ", Enum.GetNames(typeof(T))));
            }
        }

        #endregion

        #region Journal settings

        private object GetJournalSettings(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            string botName = ResolveOptionalBotName(master, parameters);

            List<JournalBotSetting> settings = LoadJournalSettings(master, botName);

            return new { robots = settings, count = settings.Count };
        }

        private object SetJournalSettings(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            string botName = ResolveOptionalBotName(master, parameters);

            if (!parameters.TryGetProperty("settings", out JsonElement settingsElement)
                || settingsElement.ValueKind != JsonValueKind.Array)
            {
                throw new ArgumentException("settings array is required");
            }

            List<JournalBotSetting> current = LoadJournalSettings(master, null);
            List<string> updated = new List<string>();

            foreach (JsonElement item in settingsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string name = ResolveOptionalBotName(master, item) ?? string.Empty;

                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (botName != null && name != botName)
                {
                    continue;
                }

                if (!BotWithNameExists(master, name))
                {
                    continue;
                }

                JournalBotSetting setting = current.Find(s => s.BotName == name);

                if (setting == null)
                {
                    setting = new JournalBotSetting
                    {
                        BotName = name,
                        Group = string.Empty,
                        Mult = 100m,
                        IsOn = true
                    };
                    current.Add(setting);
                }

                if (item.TryGetProperty("group", out JsonElement groupElement)
                    && groupElement.ValueKind == JsonValueKind.String)
                {
                    setting.Group = groupElement.GetString() ?? string.Empty;
                }

                if (item.TryGetProperty("mult", out JsonElement multElement)
                    && multElement.ValueKind == JsonValueKind.Number
                    && multElement.TryGetDecimal(out decimal mult))
                {
                    setting.Mult = mult;
                }

                if (item.TryGetProperty("is_on", out JsonElement isOnElement)
                    && (isOnElement.ValueKind == JsonValueKind.True || isOnElement.ValueKind == JsonValueKind.False))
                {
                    setting.IsOn = isOnElement.GetBoolean();
                }

                updated.Add(name);
            }

            SaveJournalSettings(master._startProgram, current);

            return new { updated = updated, updated_count = updated.Count };
        }

        // Роботы.VPS: "Миграция" на главном экране (BotTabsPainter, сервисная строка, coluIndex == 10 ->
        // new BotsMigrationUi(_master)). OsTraderMaster.SaveBotsPreset/LoadBotsPreset читают/пишут ПУТЬ К
        // ФАЙЛУ напрямую — на десктопе это локальный путь, потому что приложение и движок это один процесс.
        // Пользователь явно попросил, чтобы Save/Load работали через файл на ЕГО машине, а не на сервере —
        // поэтому эти два инструмента отдают/принимают содержимое пресета ТЕКСТОМ, а сам файл на диске
        // создаёт/читает клиент (RobotsVpsMigrationUi), через собственный SaveFileDialog/OpenFileDialog.
        // Экспорт/импорт всё равно идёт через SaveBotsPreset/LoadBotsPreset (не дублируем их логику) —
        // просто с временным файлом на сервере, который тут же читается/удаляется.
        private object ExportBotsMigrationPreset(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (master.PanelsArray == null || master.PanelsArray.Count == 0)
            {
                throw new InvalidOperationException("No robots to export");
            }

            string prefix = (GetOptionalString(parameters, "prefix") ?? string.Empty).Trim();

            if (prefix.Contains("@") || prefix.Contains(":"))
            {
                throw new ArgumentException("prefix must not contain '@' or ':'");
            }

            int botCount = master.PanelsArray.Count;
            string tempPath = Path.Combine("Engine", "mcp_migration_export_" + Guid.NewGuid().ToString("N") + ".txt");

            try
            {
                master.SaveBotsPreset(tempPath, prefix);

                if (!File.Exists(tempPath))
                {
                    throw new InvalidOperationException("Export failed — see the OsEngine log for details");
                }

                string content = File.ReadAllText(tempPath);
                return new { content = content, bot_count = botCount };
            }
            finally
            {
                TryDeleteFile(tempPath);
                TryDeleteFile(tempPath + ".tmp");
            }
        }

        private object ImportBotsMigrationPreset(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            string content = GetRequiredString(parameters, "content");

            // Те же две проверки формата, что LoadBotsPreset делает перед показом
            // CustomMessageBoxUi.ShowDialog() — на headless-сервере такой модальный диалог повис бы навсегда
            // в ожидании клика, которого никогда не будет, поэтому здесь бросаем обычную ошибку раньше,
            // не давая дойти до LoadBotsPreset с заведомо невалидным содержимым.
            string[] lines = content.Replace("\r\n", "\n").Split('\n');

            if (lines.Length == 0 || !lines[0].StartsWith("OsEngine Bots Preset v"))
            {
                throw new ArgumentException("Not a valid bots preset (missing or incorrect header)");
            }

            if (Array.IndexOf(lines, "---") < 0)
            {
                throw new ArgumentException("Not a valid bots preset (missing '---' separator)");
            }

            int botCountBefore = master.PanelsArray?.Count ?? 0;
            string tempPath = Path.Combine("Engine", "mcp_migration_import_" + Guid.NewGuid().ToString("N") + ".txt");

            try
            {
                File.WriteAllText(tempPath, content);
                master.LoadBotsPreset(tempPath);
            }
            finally
            {
                TryDeleteFile(tempPath);
            }

            int botCountAfter = master.PanelsArray?.Count ?? 0;
            return new
            {
                status = "Ok",
                bots_before = botCountBefore,
                bots_after = botCountAfter,
                bots_added = botCountAfter - botCountBefore
            };
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // временный файл миграции — сбой очистки не должен рушить сам экспорт/импорт
            }
        }

        private string ResolveOptionalBotName(OsTraderMaster master, JsonElement parameters)
        {
            if (parameters.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string resolvedByName = null;
            if (parameters.TryGetProperty("bot_name", out JsonElement botNameElement)
                && botNameElement.ValueKind != JsonValueKind.Null)
            {
                if (botNameElement.ValueKind != JsonValueKind.String)
                {
                    throw new ArgumentException("bot_name must be a string");
                }

                string candidate = botNameElement.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    if (!BotWithNameExists(master, candidate))
                    {
                        throw new ArgumentException($"Robot '{candidate}' not found");
                    }

                    resolvedByName = candidate;
                }
            }

            string resolvedById = null;
            if (parameters.TryGetProperty("bot_id", out JsonElement botIdElement)
                && botIdElement.ValueKind != JsonValueKind.Null)
            {
                if (botIdElement.ValueKind != JsonValueKind.String
                    || !string.IsNullOrWhiteSpace(botIdElement.GetString()))
                {
                    BotPanel bot = FindBot(master, botIdElement);
                    resolvedById = bot.NameStrategyUniq;
                }
            }

            if (resolvedByName != null && resolvedById != null && resolvedByName != resolvedById)
            {
                throw new ArgumentException(
                    $"Conflicting 'bot_name' ('{resolvedByName}') and 'bot_id' ('{resolvedById}') refer to different robots");
            }

            return resolvedByName ?? resolvedById;
        }

        private bool BotWithNameExists(OsTraderMaster master, string name)
        {
            if (master.PanelsArray == null)
            {
                return false;
            }

            for (int i = 0; i < master.PanelsArray.Count; i++)
            {
                if (master.PanelsArray[i].NameStrategyUniq == name)
                {
                    return true;
                }
            }

            return false;
        }

        private List<JournalBotSetting> LoadJournalSettings(OsTraderMaster master, string targetBotName)
        {
            string path = GetJournalSettingsPath(master._startProgram);
            List<JournalBotSetting> settings = new List<JournalBotSetting>();
            HashSet<string> processed = new HashSet<string>();

            if (master.PanelsArray != null)
            {
                for (int i = 0; i < master.PanelsArray.Count; i++)
                {
                    string name = master.PanelsArray[i].NameStrategyUniq;

                    if (targetBotName != null && name != targetBotName)
                    {
                        continue;
                    }

                    settings.Add(new JournalBotSetting
                    {
                        BotName = name,
                        Group = string.Empty,
                        Mult = 100m,
                        IsOn = true
                    });

                    processed.Add(name);
                }
            }

            if (File.Exists(path))
            {
                using (StreamReader reader = new StreamReader(path))
                {
                    while (!reader.EndOfStream)
                    {
                        string line = reader.ReadLine();

                        if (string.IsNullOrWhiteSpace(line))
                        {
                            continue;
                        }

                        string[] parts = line.Split('&');

                        if (parts.Length < 4)
                        {
                            continue;
                        }

                        string botName = parts[0];

                        if (targetBotName != null && botName != targetBotName)
                        {
                            continue;
                        }

                        if (!processed.Contains(botName))
                        {
                            continue;
                        }

                        JournalBotSetting setting = settings.Find(s => s.BotName == botName);

                        if (setting == null)
                        {
                            continue;
                        }

                        setting.Group = parts[1];

                        if (decimal.TryParse(parts[2], NumberStyles.Any, CultureInfo.InvariantCulture, out decimal mult))
                        {
                            setting.Mult = mult;
                        }

                        if (bool.TryParse(parts[3], out bool isOn))
                        {
                            setting.IsOn = isOn;
                        }
                    }
                }
            }

            return settings;
        }

        private void SaveJournalSettings(StartProgram startProgram, List<JournalBotSetting> settings)
        {
            string path = GetJournalSettingsPath(startProgram);
            string directory = Path.GetDirectoryName(path) ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using (StreamWriter writer = new StreamWriter(path, false))
            {
                for (int i = 0; i < settings.Count; i++)
                {
                    JournalBotSetting setting = settings[i];
                    writer.WriteLine($"{setting.BotName}&{setting.Group}&{setting.Mult.ToString(CultureInfo.InvariantCulture)}&{setting.IsOn}");
                }
            }
        }

        private string GetJournalSettingsPath(StartProgram startProgram)
        {
            return Path.Combine("Engine", $"{startProgram}JournalSettings.txt");
        }

        private class JournalBotSetting
        {
            [System.Text.Json.Serialization.JsonPropertyName("bot_name")]
            public string BotName { get; set; } = string.Empty;

            [System.Text.Json.Serialization.JsonPropertyName("group")]
            public string Group { get; set; } = string.Empty;

            [System.Text.Json.Serialization.JsonPropertyName("mult")]
            public decimal Mult { get; set; }

            [System.Text.Json.Serialization.JsonPropertyName("is_on")]
            public bool IsOn { get; set; }
        }

        #endregion

        #region Journal data

        private object GetJournalSummary(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            string botName = ResolveOptionalBotName(master, parameters);

            List<Position> positions = GetPositions(master, botName, PositionSet.ClosedAndOpen);
            List<Position> deals = positions.FindAll(p => p.State != PositionStateType.OpeningFail);

            if (deals != null && deals.Count > 1)
            {
                deals = deals.OrderBy(p => p.TimeOpen).ToList();
            }

            decimal totalProfitAbs = 0;
            decimal totalProfitPercent = 0;
            DateTime periodStart = DateTime.MinValue;
            DateTime periodEnd = DateTime.MinValue;

            if (deals.Count > 0)
            {
                Position[] dealsArray = deals.ToArray();
                totalProfitAbs = PositionStatisticGenerator.GetAllProfitInAbsolute(dealsArray, false);
                totalProfitPercent = PositionStatisticGenerator.GetAllProfitPercent(dealsArray, false);

                periodStart = deals.Min(p => p.TimeOpen);
                periodEnd = deals.Max(p => p.TimeClose);
            }

            return new
            {
                total_profit_abs = totalProfitAbs,
                total_profit_percent = totalProfitPercent,
                period_start = periodStart == DateTime.MinValue ? null : periodStart.ToString("O"),
                period_end = periodEnd == DateTime.MinValue ? null : periodEnd.ToString("O")
            };
        }

        private object GetJournalEquity(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            string botName = ResolveOptionalBotName(master, parameters);

            string chartType = GetOptionalString(parameters, "chart_type") ?? "DepositPercent";

            List<Position> positions = GetPositions(master, botName, PositionSet.ClosedAndOpen);
            List<Position> deals = positions.FindAll(p => p.State != PositionStateType.OpeningFail);
            deals = deals.OrderBy(p => p.TimeOpen).ToList();

            List<object> points = new List<object>();
            decimal cumulative = 0;

            for (int i = 0; i < deals.Count; i++)
            {
                Position pos = deals[i];
                decimal value = GetPositionProfitForChartType(pos, chartType);
                cumulative += value * (pos.MultToJournal / 100);

                DateTime time = pos.State == PositionStateType.Done ? pos.TimeClose : pos.TimeOpen;
                if (time == DateTime.MinValue)
                {
                    time = pos.TimeOpen;
                }

                points.Add(new { time = time.ToString("O"), value = cumulative });
            }

            return new { points = points, count = points.Count };
        }

        private object GetJournalStatistics(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            string botName = ResolveOptionalBotName(master, parameters);

            string side = GetOptionalString(parameters, "side") ?? "All";

            List<Position> positions = GetPositions(master, botName, PositionSet.ClosedAndOpen);
            List<Position> deals = positions.FindAll(p => p.State != PositionStateType.OpeningFail);
            deals = FilterBySide(deals, side);

            if (deals != null && deals.Count > 1)
            {
                deals = deals.OrderBy(p => p.TimeOpen).ToList();
            }

            if (deals.Count == 0)
            {
                return new
                {
                    net_profit = 0m,
                    net_profit_percent = 0m,
                    deals_count = 0,
                    average_holding_time = "",
                    sharpe = 0m,
                    profit_factor = 0m,
                    recovery = 0m,
                    profitable_deals = 0,
                    losing_deals = 0,
                    max_drawdown_percent = 0m,
                    commission = 0m,
                    avg_profit_abs_1_contract = 0m,
                    avg_profit_percent_1_contract = 0m,
                    avg_profit_abs_to_deposit = 0m,
                    avg_profit_percent_to_deposit = 0m,
                    avg_profit_abs_winning = 0m,
                    avg_profit_percent_winning = 0m,
                    avg_profit_abs_winning_to_deposit = 0m,
                    avg_profit_percent_winning_to_deposit = 0m,
                    max_win_streak = 0,
                    avg_loss_abs = 0m,
                    avg_loss_percent = 0m,
                    avg_loss_abs_to_deposit = 0m,
                    avg_loss_percent_to_deposit = 0m,
                    max_loss_streak = 0,
                    capital_utilization_percent = 0m
                };
            }

            Position[] dealsArray = deals.ToArray();

            return new
            {
                net_profit = PositionStatisticGenerator.GetAllProfitInAbsolute(dealsArray, false),
                net_profit_percent = Math.Round(PositionStatisticGenerator.GetAllProfitPercent(dealsArray, false), 4),
                deals_count = PositionStatisticGenerator.GetAllDealsCount(dealsArray),
                average_holding_time = PositionStatisticGenerator.GetAverageTimeOnPoses(dealsArray),
                sharpe = Math.Round(PositionStatisticGenerator.GetSharpRatio(dealsArray, 7), 4),
                profit_factor = Math.Round(PositionStatisticGenerator.GetProfitFactor(dealsArray), 4),
                recovery = Math.Round(PositionStatisticGenerator.GetRecovery(dealsArray), 4),
                profitable_deals = PositionStatisticGenerator.GetProfitDeal(dealsArray),
                losing_deals = deals.Count - PositionStatisticGenerator.GetProfitDeal(dealsArray),
                max_drawdown_percent = Math.Round(PositionStatisticGenerator.GetMaxDownPercent(dealsArray), 4),
                commission = Math.Round(PositionStatisticGenerator.GetCommissionAmount(dealsArray), 4),
                // средний П/У на 1 контракт / на депозит — раздельно по всем/прибыльным/убыточным сделкам,
                // как в оригинальном PositionStatisticGenerator.GetStatisticNew (строки 8-11,15-19,23-27)
                avg_profit_abs_1_contract = PositionStatisticGenerator.GetMiddleProfitInAbsolute(dealsArray),
                avg_profit_percent_1_contract = PositionStatisticGenerator.GetMiddleProfitInPercentOneContract(dealsArray),
                avg_profit_abs_to_deposit = PositionStatisticGenerator.GetMiddleProfitInAbsoluteToDeposit(dealsArray),
                avg_profit_percent_to_deposit = PositionStatisticGenerator.GetMiddleProfitInPercentToDeposit(dealsArray),
                avg_profit_abs_winning = PositionStatisticGenerator.GetAllMiddleProfitInProfitInAbsolute(dealsArray),
                avg_profit_percent_winning = PositionStatisticGenerator.GetAllMiddleProfitInProfitInPercent(dealsArray),
                avg_profit_abs_winning_to_deposit = PositionStatisticGenerator.GetAllMiddleProfitInProfitInAbsoluteOnDeposit(dealsArray),
                avg_profit_percent_winning_to_deposit = PositionStatisticGenerator.GetAllMiddleProfitInProfitInPercentOnDeposit(dealsArray),
                max_win_streak = PositionStatisticGenerator.GetMaxProfitSeries(dealsArray),
                avg_loss_abs = PositionStatisticGenerator.GetAllMiddleLossInLossInAbsolute(dealsArray),
                avg_loss_percent = PositionStatisticGenerator.GetAllMiddleLossInLossInPercent(dealsArray),
                avg_loss_abs_to_deposit = PositionStatisticGenerator.GetAllMiddleLossInLossInAbsoluteOnDeposit(dealsArray),
                avg_loss_percent_to_deposit = PositionStatisticGenerator.GetAllMiddleLossInLossInPercentOnDeposit(dealsArray),
                max_loss_streak = PositionStatisticGenerator.GetMaxLossSeries(dealsArray),
                capital_utilization_percent = Math.Round(PositionStatisticGenerator.GetCapitalUtilizationPercent(dealsArray), 4)
            };
        }

        private object GetJournalDrawdown(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            string botName = ResolveOptionalBotName(master, parameters);

            List<Position> positions = GetPositions(master, botName, PositionSet.ClosedAndOpen);
            List<Position> deals = positions.FindAll(p => p.State != PositionStateType.OpeningFail);
            deals = deals.OrderBy(p => p.TimeOpen).ToList();

            List<object> points = new List<object>();
            decimal cumulative = 0;
            decimal maxEquity = 0;

            for (int i = 0; i < deals.Count; i++)
            {
                Position pos = deals[i];
                cumulative += pos.ProfitPortfolioAbs * (pos.MultToJournal / 100);

                if (cumulative > maxEquity)
                {
                    maxEquity = cumulative;
                }

                decimal absolute = cumulative - maxEquity;
                decimal percent = maxEquity != 0 ? Math.Round((absolute / maxEquity) * 100, 6) : 0;

                DateTime time = pos.State == PositionStateType.Done ? pos.TimeClose : pos.TimeOpen;
                if (time == DateTime.MinValue)
                {
                    time = pos.TimeOpen;
                }

                points.Add(new
                {
                    time = time.ToString("O"),
                    absolute = absolute,
                    percent = percent
                });
            }

            return new { points = points, count = points.Count };
        }

        private object GetJournalVolume(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            string botName = ResolveOptionalBotName(master, parameters);

            List<Position> positions = GetPositions(master, botName, PositionSet.ClosedAndOpen);
            List<Position> deals = positions.FindAll(p => p.State != PositionStateType.OpeningFail);

            if (deals != null && deals.Count > 1)
            {
                deals = deals.OrderBy(p => p.TimeOpen).ToList();
            }

            List<object> points = new List<object>();

            for (int i = 0; i < deals.Count; i++)
            {
                Position pos = deals[i];
                decimal volume = pos.MaxVolume;

                if (volume == 0)
                {
                    volume = pos.OpenVolume;
                }

                if (volume == 0)
                {
                    continue;
                }

                decimal volumeInMoney = volume * pos.EntryPrice;
                decimal leverage = pos.PortfolioValueOnOpenPosition != 0
                    ? Math.Round(volumeInMoney / pos.PortfolioValueOnOpenPosition, 2)
                    : 0;

                points.Add(new
                {
                    security_name = pos.SecurityName ?? string.Empty,
                    time = pos.TimeCreate.ToString("O"),
                    volume = volume,
                    leverage = leverage
                });
            }

            return new { points = points, count = points.Count };
        }

        private object GetJournalOpenPositions(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            string botName = ResolveOptionalBotName(master, parameters);

            int limit = GetOptionalInt(parameters, "limit") ?? int.MaxValue;
            int offset = GetOptionalInt(parameters, "offset") ?? 0;

            List<Position> positions = GetPositions(master, botName, PositionSet.Open);
            positions = positions.OrderByDescending(p => p.TimeOpen).ToList();
            positions = ApplyPagination(positions, limit, offset);

            return new
            {
                positions = positions.Select(p => PositionToDto(p)).ToList(),
                count = positions.Count
            };
        }

        private object GetJournalClosedPositions(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            string botName = ResolveOptionalBotName(master, parameters);

            bool includeFailed = GetOptionalBool(parameters, "include_failed") ?? false;
            int limit = GetOptionalInt(parameters, "limit") ?? int.MaxValue;
            int offset = GetOptionalInt(parameters, "offset") ?? 0;

            List<Position> positions = GetPositions(master, botName, PositionSet.Closed);

            if (!includeFailed)
            {
                positions = positions.FindAll(p => p.State == PositionStateType.Done);
            }

            positions = positions.OrderByDescending(p => p.TimeClose).ToList();
            positions = ApplyPagination(positions, limit, offset);

            return new
            {
                positions = positions.Select(p => PositionToDto(p)).ToList(),
                count = positions.Count
            };
        }

        // Same data OsTraderMaster/BotPanel pass to JournalUi2 (List<BotPanelJournal>): one entry per robot,
        // one tab per journal from bot.GetJournals(), positions in their native save format so the client
        // can rebuild real Position objects via Position.SetDealFromString().
        private object GetJournalPanels(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            string botName = ResolveOptionalBotName(master, parameters);
            List<object> bots = new List<object>();

            if (master.PanelsArray != null)
            {
                for (int i = 0; i < master.PanelsArray.Count; i++)
                {
                    BotPanel bot = master.PanelsArray[i];

                    if (botName != null && bot.NameStrategyUniq != botName)
                    {
                        continue;
                    }

                    List<JournalClass> journals = bot.GetJournals();

                    if (journals == null)
                    {
                        continue;
                    }

                    List<object> tabs = new List<object>();

                    for (int j = 0; j < journals.Count; j++)
                    {
                        List<string> positions = new List<string>();
                        List<Position> all = journals[j]?.AllPosition ?? new List<Position>();

                        for (int k = 0; k < all.Count; k++)
                        {
                            if (all[k] != null)
                            {
                                positions.Add(all[k].GetStringForSave().ToString());
                            }
                        }

                        tabs.Add(new { tab_num = j, tab_name = journals[j]?.Name, positions = positions });
                    }

                    bots.Add(new
                    {
                        bot_name = bot.NameStrategyUniq,
                        bot_class = bot.GetNameStrategyType(),
                        tabs = tabs
                    });
                }
            }

            return new { bots = bots, count = bots.Count };
        }

        // 1:1 with JournalUi2.DeletePosition: find the position by number in the given journal and call
        // Journal.DeletePosition — works for open and closed positions alike, no order is sent.
        private object DeleteJournalPosition(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            string botName = GetRequiredString(parameters, "bot_name");
            int tabNum = GetRequiredInt(parameters, "tab_num");
            int positionNumber = GetRequiredInt(parameters, "position_number");

            BotPanel bot = master.PanelsArray?.Find(b => b.NameStrategyUniq == botName);

            if (bot == null)
            {
                throw new ArgumentException($"Robot '{botName}' not found");
            }

            List<JournalClass> journals = bot.GetJournals();

            if (journals == null || tabNum < 0 || tabNum >= journals.Count || journals[tabNum] == null)
            {
                throw new ArgumentException($"Journal {tabNum} not found for robot '{botName}'");
            }

            JournalClass journal = journals[tabNum];
            Position position = journal.AllPosition?.Find(p => p != null && p.Number == positionNumber);

            if (position == null)
            {
                throw new ArgumentException($"Position {positionNumber} not found in journal {tabNum} of robot '{botName}'");
            }

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                journal.DeletePosition(position);
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(() => journal.DeletePosition(position));
            }

            return new
            {
                bot_name = botName,
                tab_num = tabNum,
                position_number = positionNumber,
                state = position.State.ToString()
            };
        }

        // 1:1 with OsTraderMaster._buyAtStopPosViewer_UserSelectActionEvent (Stop Limit table menu): all simple tabs and
        // screener child tabs of all robots; "all" = BuyAtStopCancel + SellAtStopCancel on each tab, one = remove the opener
        // with that number and UpdateStopLimits.
        private object CancelStopLimits(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            int? number = GetOptionalInt(parameters, "number");

            List<BotTabSimple> allTabs = new List<BotTabSimple>();

            for (int i = 0; master.PanelsArray != null && i < master.PanelsArray.Count; i++)
            {
                BotPanel bot = master.PanelsArray[i];

                if (bot.TabsSimple != null) allTabs.AddRange(bot.TabsSimple);

                for (int j = 0; bot.TabsScreener != null && j < bot.TabsScreener.Count; j++)
                {
                    if (bot.TabsScreener[j]?.Tabs != null) allTabs.AddRange(bot.TabsScreener[j].Tabs);
                }
            }

            int cancelled = 0;

            void Cancel()
            {
                for (int i = 0; i < allTabs.Count; i++)
                {
                    BotTabSimple tab = allTabs[i];

                    if (number == null)
                    {
                        cancelled += tab.PositionOpenerToStop?.Count ?? 0;
                        tab.BuyAtStopCancel();
                        tab.SellAtStopCancel();
                        continue;
                    }

                    for (int k = 0; tab.PositionOpenerToStop != null && k < tab.PositionOpenerToStop.Count; k++)
                    {
                        if (tab.PositionOpenerToStop[k].Number == number.Value)
                        {
                            tab.PositionOpenerToStop.RemoveAt(k);
                            tab.UpdateStopLimits();
                            cancelled = 1;
                            return;
                        }
                    }
                }
            }

            if (MainWindow.GetDispatcher.CheckAccess())
            {
                Cancel();
            }
            else
            {
                MainWindow.GetDispatcher.Invoke(Cancel);
            }

            if (number != null && cancelled == 0)
            {
                throw new ArgumentException($"Stop-limit opener {number.Value} not found");
            }

            return new { number = number, cancelled_count = cancelled };
        }

        private object GetJournalStopLimitPositions(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();
            string botName = ResolveOptionalBotName(master, parameters);
            List<object> result = new List<object>();

            if (master.PanelsArray != null)
            {
                for (int i = 0; i < master.PanelsArray.Count; i++)
                {
                    BotPanel bot = master.PanelsArray[i];
                    if (botName != null && bot.NameStrategyUniq != botName)
                        continue;

                    List<BotTabSimple> tabs = bot.TabsSimple ?? new List<BotTabSimple>();
                    if (bot.TabsScreener != null)
                    {
                        for (int j = 0; j < bot.TabsScreener.Count; j++)
                        {
                            if (bot.TabsScreener[j]?.Tabs != null)
                                tabs.AddRange(bot.TabsScreener[j].Tabs);
                        }
                    }

                    foreach (BotTabSimple tab in tabs)
                    {
                        PositionOpenerToStopLimit[] snapshot;
                        try
                        {
                            snapshot = tab.PositionOpenerToStopsAll?.ToArray() ?? new PositionOpenerToStopLimit[0];
                        }
                        catch
                        {
                            snapshot = new PositionOpenerToStopLimit[0];
                        }

                        foreach (PositionOpenerToStopLimit opener in snapshot)
                        {
                            if (opener == null) continue;
                            result.Add(new
                            {
                                number = opener.Number,
                                time_create = opener.TimeCreate.ToString("O", CultureInfo.InvariantCulture),
                                tab_name = opener.TabName ?? tab.TabName ?? string.Empty,
                                security_name = opener.Security ?? string.Empty,
                                volume = opener.Volume,
                                side = opener.Side.ToString(),
                                activate_type = opener.ActivateType.ToString(),
                                price_red_line = opener.PriceRedLine,
                                price_order = opener.PriceOrder,
                                expires_bars = opener.ExpiresBars,
                                lifetime_type = opener.LifeTimeType.ToString()
                            });
                        }
                    }
                }
            }

            return new { positions = result, count = result.Count };
        }

        #endregion

        #region Journal helpers

        private enum PositionSet
        {
            ClosedAndOpen,
            Open,
            Closed
        }

        private List<Position> GetPositions(OsTraderMaster master, string botName, PositionSet set)
        {
            List<Position> result = new List<Position>();

            if (master.PanelsArray == null)
            {
                return result;
            }

            for (int i = 0; i < master.PanelsArray.Count; i++)
            {
                BotPanel bot = master.PanelsArray[i];

                if (botName != null && bot.NameStrategyUniq != botName)
                {
                    continue;
                }

                List<JournalClass> journals = bot.GetJournals();

                if (journals == null)
                {
                    continue;
                }

                for (int j = 0; j < journals.Count; j++)
                {
                    JournalClass journal = journals[j];

                    if (journal == null)
                    {
                        continue;
                    }

                    switch (set)
                    {
                        case PositionSet.Open:
                            result.AddRange(journal.OpenPositions ?? new List<Position>());
                            break;
                        case PositionSet.Closed:
                            result.AddRange(journal.CloseAllPositions ?? new List<Position>());
                            break;
                        default:
                            result.AddRange(journal.AllPosition ?? new List<Position>());
                            break;
                    }
                }
            }

            return result;
        }

        private List<Position> FilterBySide(List<Position> positions, string side)
        {
            if (string.IsNullOrWhiteSpace(side)
                || side.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                return positions;
            }

            if (side.Equals("Long", StringComparison.OrdinalIgnoreCase))
            {
                return positions.FindAll(p => p.Direction == Side.Buy);
            }

            if (side.Equals("Short", StringComparison.OrdinalIgnoreCase))
            {
                return positions.FindAll(p => p.Direction == Side.Sell);
            }

            throw new ArgumentException($"Unknown side '{side}'. Use All, Long or Short.");
        }

        private decimal GetPositionProfitForChartType(Position pos, string chartType)
        {
            if (chartType.Equals("Percent1Contract", StringComparison.OrdinalIgnoreCase))
            {
                return pos.ProfitOperationPercent;
            }

            if (chartType.Equals("DepositPercent", StringComparison.OrdinalIgnoreCase))
            {
                return pos.ProfitPortfolioPercent;
            }

            return pos.ProfitPortfolioAbs;
        }

        private List<Position> ApplyPagination(List<Position> positions, int limit, int offset)
        {
            if (offset < 0)
            {
                offset = 0;
            }

            if (offset >= positions.Count)
            {
                return new List<Position>();
            }

            if (limit < 0)
            {
                limit = int.MaxValue;
            }

            int take = Math.Min(limit, positions.Count - offset);
            return positions.GetRange(offset, take);
        }

        private object PositionToDto(Position pos)
        {
            string direction = pos.Direction == Side.Buy ? "Long" : (pos.Direction == Side.Sell ? "Short" : "None");

            return new
            {
                number = pos.Number,
                bot_name = pos.NameBot ?? string.Empty,
                security_name = pos.SecurityName ?? string.Empty,
                direction = direction,
                state = pos.State.ToString(),
                // ToUniversalTime() — как в GetBotChartSnapshot для candle.TimeStart. Без него эти поля
                // уезжали без явной зоны (DateTimeKind.Unspecified), а свечи — с явным "Z" (UTC), и удалённый
                // график (RobotsVpsChartWindow.GetTimeIndex, сравнение по тикам DateTime) не мог сопоставить
                // сделку со свечой при разнице между локальным временем сервера и UTC: маркеры входа/выхода
                // просто не появлялись на графике.
                time_create = pos.TimeCreate == DateTime.MinValue ? null : pos.TimeCreate.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                open_time = pos.TimeOpen == DateTime.MinValue ? null : pos.TimeOpen.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                // время первого исполнения заявки открытия: Position.TimeOpen в ядре возвращает TimeCreate, а у сеток
                // позиции создаются при выставлении лимиток - графику клиента нужно время сделки
                first_trade_time = FirstOpenTradeTimeUtc(pos),
                close_time = pos.TimeClose == DateTime.MinValue ? null : pos.TimeClose.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                entry_price = pos.EntryPrice,
                close_price = pos.ClosePrice,
                price_step = pos.PriceStep,
                side = pos.Direction.ToString(),
                volume = pos.MaxVolume,
                open_volume = pos.OpenVolume,
                wait_volume = pos.WaitVolume,
                profit_abs = pos.ProfitPortfolioAbs,
                profit_percent = pos.ProfitPortfolioPercent,
                profit_operation_percent = pos.ProfitOperationPercent,
                mult_to_journal = pos.MultToJournal,
                stop_order_red_line = pos.StopOrderRedLine,
                stop_order_price = pos.StopOrderPrice,
                profit_order_red_line = pos.ProfitOrderRedLine,
                profit_order_price = pos.ProfitOrderPrice,
                signal_type_open = pos.SignalTypeOpen ?? string.Empty,
                signal_type_close = pos.SignalTypeClose ?? string.Empty,
                commission = pos.CommissionTotal()
            };
        }

        private static string FirstOpenTradeTimeUtc(Position pos)
        {
            try
            {
                DateTime first = DateTime.MaxValue;
                List<Order> orders = pos.OpenOrders;

                if (orders != null)
                {
                    for (int i = 0; i < orders.Count; i++)
                    {
                        Order order = orders[i];

                        if (order != null && order.TradesIsComing && order.TimeExecuteFirstTrade != DateTime.MinValue
                            && order.TimeExecuteFirstTrade < first)
                        {
                            first = order.TimeExecuteFirstTrade;
                        }
                    }
                }

                return first == DateTime.MaxValue ? null : first.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
            }
            catch
            {
                return null;
            }
        }

        private string GetOptionalString(JsonElement parameters, string propertyName)
        {
            if (parameters.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (parameters.TryGetProperty(propertyName, out JsonElement element)
                && element.ValueKind == JsonValueKind.String)
            {
                string value = element.GetString() ?? string.Empty;
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }

            return null;
        }

        private int? GetOptionalInt(JsonElement parameters, string propertyName)
        {
            if (parameters.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (parameters.TryGetProperty(propertyName, out JsonElement element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetInt32(out int value))
            {
                return value;
            }

            return null;
        }

        private bool? GetOptionalBool(JsonElement parameters, string propertyName)
        {
            if (parameters.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (parameters.TryGetProperty(propertyName, out JsonElement element)
                && (element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False))
            {
                return element.GetBoolean();
            }

            return null;
        }

        #endregion

        private void SendLog(string message, LogMessageType type)
        {
            NewLogMessageEvent?.Invoke(message, type);
        }

        #region Bot log buffer

        private class BotLogEntry
        {
            public string Message;
            public string Type;
        }

        private class BotLogBuffer
        {
            public readonly List<BotLogEntry> Messages = new List<BotLogEntry>();
            public int Cursor;
            public readonly AutoResetEvent Signal = new AutoResetEvent(false);
            public Action<string, LogMessageType> Handler;
        }

        private void AttachBotLog(BotPanel bot)
        {
            if (bot == null)
            {
                return;
            }

            string botName = bot.NameStrategyUniq;

            Action<string, LogMessageType> handler = (message, type) => AppendBotLog(botName, message, type);

            lock (_botLogLocker)
            {
                if (_botLogBuffers.ContainsKey(botName))
                {
                    return;
                }

                BotLogBuffer buffer = new BotLogBuffer { Handler = handler };
                _botLogBuffers[botName] = buffer;

                bot.LogMessageEvent += handler;
            }
        }

        private void DetachBotLog(BotPanel bot)
        {
            if (bot == null)
            {
                return;
            }

            lock (_botLogLocker)
            {
                if (_botLogBuffers.TryGetValue(bot.NameStrategyUniq, out BotLogBuffer buffer))
                {
                    bot.LogMessageEvent -= buffer.Handler;
                    _botLogBuffers.Remove(bot.NameStrategyUniq);
                }
            }
        }

        private void AppendBotLog(string botName, string message, LogMessageType type)
        {
            lock (_botLogLocker)
            {
                if (_botLogBuffers.TryGetValue(botName, out BotLogBuffer buffer))
                {
                    buffer.Messages.Add(new BotLogEntry { Message = message, Type = type.ToString() });
                    buffer.Signal.Set();
                }
            }
        }

        private BotLogBuffer GetOrCreateBuffer(BotPanel bot)
        {
            string botName = bot.NameStrategyUniq;

            lock (_botLogLocker)
            {
                if (_botLogBuffers.TryGetValue(botName, out BotLogBuffer buffer))
                {
                    return buffer;
                }
            }

            AttachBotLog(bot);

            lock (_botLogLocker)
            {
                return _botLogBuffers[botName];
            }
        }

        private object WaitBotMessage(JsonElement parameters)
        {
            OsTraderMaster master = GetMasterRequired();

            if (parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Parameters must be an object");
            }

            if (!parameters.TryGetProperty("bot_id", out JsonElement botIdElement))
            {
                throw new ArgumentException("bot_id is required");
            }

            if (!parameters.TryGetProperty("marker", out JsonElement markerElement)
                || markerElement.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(markerElement.GetString()))
            {
                throw new ArgumentException("marker is required and must be a non-empty string");
            }

            string marker = markerElement.GetString();

            int timeoutSeconds = 0;

            if (parameters.TryGetProperty("timeout_seconds", out JsonElement timeoutElement)
                && timeoutElement.ValueKind == JsonValueKind.Number
                && timeoutElement.TryGetInt32(out int timeout))
            {
                timeoutSeconds = Math.Max(0, timeout);
            }

            BotPanel bot = FindBot(master, botIdElement);
            BotLogBuffer buffer = GetOrCreateBuffer(bot);

            DateTime startedAt = DateTime.Now;

            while (true)
            {
                BotLogEntry found = null;
                int elapsed = (int)(DateTime.Now - startedAt).TotalSeconds;

                lock (_botLogLocker)
                {
                    for (int i = buffer.Cursor; i < buffer.Messages.Count; i++)
                    {
                        if (buffer.Messages[i].Message.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            found = buffer.Messages[i];
                            buffer.Cursor = i + 1;
                            break;
                        }
                    }
                }

                if (found != null)
                {
                    return new
                    {
                        found = true,
                        message = found.Message,
                        type = found.Type,
                        elapsed_seconds = elapsed
                    };
                }

                if (timeoutSeconds > 0 && elapsed >= timeoutSeconds)
                {
                    return new
                    {
                        found = false,
                        timed_out = true,
                        elapsed_seconds = elapsed
                    };
                }

                if (timeoutSeconds > 0)
                {
                    buffer.Signal.WaitOne(TimeSpan.FromSeconds(timeoutSeconds - elapsed));
                }
                else
                {
                    buffer.Signal.WaitOne();
                }
            }
        }

        #endregion

        #region Data freshness

        private static double? AgeSeconds(DateTime serverTime, DateTime? eventTime)
        {
            if (serverTime <= DateTime.MinValue || eventTime == null || eventTime <= DateTime.MinValue) return null;
            double age = (serverTime - eventTime.Value).TotalSeconds;
            return age < 0 ? 0 : age;
        }

        private static DataFreshnessVerdict ClassifyFreshness(bool isConnected, bool isNonTradePeriod, bool timeframeBased,
            double timeFrameSeconds, double? tickAgeSeconds, double? candleAgeSeconds, out string reason)
        {
            reason = string.Empty;
            if (!isConnected) return DataFreshnessVerdict.Disconnected;
            if (tickAgeSeconds == null && candleAgeSeconds == null) return DataFreshnessVerdict.NoData;
            double threshold = timeframeBased ? Math.Max(2 * timeFrameSeconds, 30) : 60; // shortcut: порог = 2 пропущенных бара с floor 30с, для не-временных серий фикс. 60с; параметризация при жалобах
            DataFreshnessVerdict verdict = DataFreshnessVerdict.Fresh;
            if (tickAgeSeconds > threshold) { reason = $"no ticks for {tickAgeSeconds.Value:F0}s"; verdict = DataFreshnessVerdict.Stale; }
            else if (timeframeBased && candleAgeSeconds > threshold) { reason = $"last candle not advanced for {candleAgeSeconds.Value:F0}s"; verdict = DataFreshnessVerdict.Stale; }
            if (isNonTradePeriod) reason = reason.Length == 0 ? "non-trade" : reason + "; non-trade";
            return verdict;
        }

        private static Trade LastTradeSafe(List<Trade> trades)
        {
            // живой список AServer: только Count + последний индекс, без foreach/копирования; гонка индекса и null-элемент -> null
            try { return trades == null || trades.Count == 0 ? null : trades[trades.Count - 1]; }
            catch { return null; }
        }

        private static Candle LastCandleSafe(List<Candle> candles)
        {
            try { return candles == null || candles.Count == 0 ? null : candles[candles.Count - 1]; }
            catch { return null; }
        }

        #endregion
    }

    /// <summary>
    /// Verdict of bot_get_data_freshness for one Simple tab.
    /// </summary>
    internal enum DataFreshnessVerdict { Disconnected, NoData, Stale, Fresh }
}
