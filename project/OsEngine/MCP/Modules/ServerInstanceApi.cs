/*
 * Your rights to use code governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 * Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using OsEngine.Entity;
using OsEngine.Language;
using OsEngine.Logging;
using OsEngine.Market;
using OsEngine.Market.Servers;
using OsEngine.Market.Servers.Entity;
using OsEngine.MCP.Json;

namespace OsEngine.MCP.Modules
{
    /// <summary>
    /// MCP API handlers for operations on a specific server instance.
    /// </summary>
    public class ServerInstanceApi : IMcpToolProvider
    {
        #region Fields

        private readonly Action<string, object> _publishEvent;
        private readonly Dictionary<(ServerType, int), Action<string>> _statusSubscriptions = new Dictionary<(ServerType, int), Action<string>>();
        private readonly Dictionary<(ServerType, int), Action<List<Security>>> _securitiesSubscriptions = new Dictionary<(ServerType, int), Action<List<Security>>>();
        private readonly Dictionary<(ServerType, int), Action<List<Portfolio>>> _portfolioSubscriptions = new Dictionary<(ServerType, int), Action<List<Portfolio>>>();
        private readonly Dictionary<(ServerType, int), Action<string, LogMessageType>> _logSubscriptions = new Dictionary<(ServerType, int), Action<string, LogMessageType>>();
        private readonly object _subscriptionsLocker = new object();
        private readonly Dictionary<(ServerType, int), Action<Order>> _orderSubscriptions = new Dictionary<(ServerType, int), Action<Order>>();
        private readonly Dictionary<(ServerType, int), List<Order>> _orderCache = new Dictionary<(ServerType, int), List<Order>>();
        private readonly object _orderCacheLocker = new object();

        #endregion

        #region Events

        public event Action<string, LogMessageType> NewLogMessageEvent;

        #endregion

        #region Constructors

        public ServerInstanceApi(Action<string, object> publishEvent)
        {
            _publishEvent = publishEvent;
            ServerMaster.ServerCreateEvent += ServerMaster_ServerCreateEvent;
            ServerMaster.ServerDeleteEvent += ServerMaster_ServerDeleteEvent;
            List<AServer> existingServers = ServerMaster.GetAServers();
            if (existingServers != null)
                foreach (AServer server in existingServers)
                    SubscribeToOrderEvents(server);
        }

        private void ServerMaster_ServerCreateEvent(IServer server)
        {
            if (server is AServer aServer) SubscribeToOrderEvents(aServer);
        }

        private void ServerMaster_ServerDeleteEvent(IServer server)
        {
            if (server is not AServer aServer) return;
            var key = (aServer.ServerType, aServer.ServerNum);
            lock (_orderCacheLocker)
            {
                if (_orderSubscriptions.TryGetValue(key, out Action<Order> handler))
                {
                    aServer.NewOrderIncomeEvent -= handler;
                    _orderSubscriptions.Remove(key);
                }
                _orderCache.Remove(key);
            }
        }

        private void SubscribeToOrderEvents(AServer server)
        {
            if (server == null) return;
            var key = (server.ServerType, server.ServerNum);
            lock (_orderCacheLocker)
            {
                if (_orderSubscriptions.ContainsKey(key)) return;
                _orderCache[key] = new List<Order>();
                Action<Order> handler = order => CacheOrder(key, order);
                _orderSubscriptions[key] = handler;
                server.NewOrderIncomeEvent += handler;
            }
        }

        private void CacheOrder((ServerType, int) key, Order order)
        {
            if (order == null) return;
            lock (_orderCacheLocker)
            {
                if (!_orderCache.TryGetValue(key, out List<Order> orders))
                {
                    orders = new List<Order>();
                    _orderCache[key] = orders;
                }

                int index = orders.FindIndex(existing =>
                    (order.NumberUser != 0 && existing.NumberUser == order.NumberUser)
                    || (!string.IsNullOrEmpty(order.NumberMarket) && existing.NumberMarket == order.NumberMarket));
                if (index >= 0) orders[index] = order;
                else orders.Add(order);
                if (orders.Count > 1000) orders.RemoveAt(0);
            }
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
                    case "server_instance_get_params":
                        response.Result = GetServerParams(request.Params);
                        break;

                    case "server_instance_set_params":
                        response.Result = SetServerParams(request.Params);
                        break;

                    case "server_instance_create":
                        response.Result = CreateServerInstance(request.Params);
                        break;

                    case "server_instance_delete":
                        response.Result = DeleteServerInstance(request.Params);
                        break;

                    case "server_instance_connect":
                        response.Result = ConnectServerInstance(request.Params);
                        break;

                    case "server_instance_disconnect":
                        response.Result = DisconnectServerInstance(request.Params);
                        break;

                    case "server_instance_get_securities":
                        response.Result = GetServerSecurities(request.Params);
                        break;
                    case "server_instance_set_security":
                        response.Result = SetServerSecurity(request.Params);
                        break;
                    case "server_instance_get_non_trade_periods":
                        response.Result = GetNonTradePeriods(request.Params);
                        break;
                    case "server_instance_set_non_trade_periods":
                        response.Result = SetNonTradePeriods(request.Params);
                        break;

                    case "server_instance_get_portfolios":
                        response.Result = GetServerPortfolios(request.Params);
                        break;

                    case "server_instance_get_margin_info":
                        response.Result = GetServerMarginInfo(request.Params);
                        break;

                    case "server_instance_set_margin_info":
                        response.Result = SetServerMarginInfo(request.Params);
                        break;

                    case "server_instance_close_position_on_board":
                        response.Result = ClosePositionOnBoard(request.Params);
                        break;

                    case "server_instance_get_status":
                        response.Result = GetServerStatus(request.Params);
                        break;

                    case "server_instance_get_active_orders":
                        response.Result = GetServerOrders(request.Params, false);
                        break;

                    case "server_instance_get_historical_orders":
                        response.Result = GetServerOrders(request.Params, true);
                        break;

                    case "server_instance_get_log":
                        response.Result = GetServerLog(request.Params);
                        break;

                    default:
                        response.Error = new McpJsonRpcError
                        {
                            Code = -32601,
                            Message = $"Method '{request.Method}' not found in server instance API"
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
                    Name = "server_instance_get_params",
                    Description = "Get parameters of a specific server instance",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new
                            {
                                type = "string",
                                description = "Server type name, e.g. TInvest, BinanceSpot, MoexDataServer"
                            },
                            number = new
                            {
                                type = "integer",
                                description = "Server instance number (default: 0)"
                            }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_create",
                    Description = "Create a new instance of a server connector type",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new
                            {
                                type = "string",
                                description = "Server type name, e.g. TInvest, BinanceSpot, MoexDataServer"
                            }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_delete",
                    Description = "Delete a server instance by type and number",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new
                            {
                                type = "string",
                                description = "Server type name, e.g. TInvest, Binance, MoexDataServer"
                            },
                            number = new
                            {
                                type = "integer",
                                description = "Server instance number (default: 0). Instance 0 cannot be deleted, only stopped."
                            }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_get_status",
                    Description = "Get current connection status of a server instance",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new
                            {
                                type = "string",
                                description = "Server type name, e.g. TInvest, Binance, MoexDataServer"
                            },
                            number = new
                            {
                                type = "integer",
                                description = "Server instance number (default: 0)"
                            }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_get_active_orders",
                    Description = "Get active orders from a server instance using the same order list source as the terminal",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new { type = "string" },
                            number = new { type = "integer" },
                            offset = new { type = "integer" },
                            limit = new { type = "integer" }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_get_historical_orders",
                    Description = "Get completed orders from a server instance",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new { type = "string" },
                            number = new { type = "integer" },
                            offset = new { type = "integer" },
                            limit = new { type = "integer" }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_get_securities",
                    Description = "Get list of securities from a server instance",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new
                            {
                                type = "string",
                                description = "Server type name, e.g. TInvest, Binance, MoexDataServer"
                            },
                            number = new
                            {
                                type = "integer",
                                description = "Server instance number (default: 0)"
                            },
                            className = new
                            {
                                type = "string",
                                description = "Optional filter by security class"
                            },
                            filter = new
                            {
                                type = "string",
                                description = "Optional filter by security code/name substring"
                            },
                            reload = new
                            {
                                type = "boolean",
                                description = "Reload securities from server before returning"
                            }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_set_security",
                    Description = "Save security settings on the remote connector",
                    InputSchema = new { type = "object", properties = new { type = new { type = "string" }, number = new { type = "integer" }, security = new { type = "object" } }, required = new[] { "type", "security" } }
                },
                new McpTool
                {
                    Name = "server_instance_get_non_trade_periods",
                    Description = "Get connector non-trading periods",
                    InputSchema = new { type = "object", properties = new { type = new { type = "string" }, number = new { type = "integer" } }, required = new[] { "type" } }
                },
                new McpTool
                {
                    Name = "server_instance_set_non_trade_periods",
                    Description = "Set connector non-trading periods",
                    InputSchema = new { type = "object", properties = new { type = new { type = "string" }, number = new { type = "integer" }, values = new { type = "array", items = new { type = "string" } } }, required = new[] { "type", "values" } }
                },                new McpTool
                {
                    Name = "server_instance_get_portfolios",
                    Description = "Get list of portfolios and positions from a server instance",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new
                            {
                                type = "string",
                                description = "Server type name, e.g. TInvest, Binance, MoexDataServer"
                            },
                            number = new
                            {
                                type = "integer",
                                description = "Server instance number (default: 0)"
                            }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_get_margin_info",
                    Description = "Read only: margin mode (isolated or cross) and leverage of securities as the exchange reported them last time (Binance Futures). Without security_names returns all securities the connector knows. Securities without data are listed in unknown_count, not returned",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new { type = "string", description = "Server type name, e.g. BinanceFutures" },
                            number = new { type = "integer", description = "Server instance number (default: 0)" },
                            security_names = new { type = "array", items = new { type = "string" }, description = "Securities to report (default: all)" },
                            only_isolated = new { type = "boolean", description = "Return only securities on isolated margin" },
                            min_leverage = new { type = "number", description = "Return only securities with leverage not below this value" }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_set_margin_info",
                    Description = "WRITES to the exchange account: sets margin mode (Isolated or Cross) and leverage for the securities. The settings belong to the exchange account, so every terminal and manual trading on that account see the change. The connector refuses while its server parameter \"Block margin and leverage changes\" is on (default). Securities with an open position or order cannot change margin mode (the exchange refuses, it is reported per security)",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new { type = "string", description = "Server type name, e.g. BinanceFutures" },
                            number = new { type = "integer", description = "Server instance number (default: 0)" },
                            security_names = new { type = "array", items = new { type = "string" }, description = "Securities to change (at most 200)" },
                            margin_mode = new { type = "string", description = "Isolated or Cross" },
                            leverage = new { type = "integer", description = "Whole number, 1 or more; the exchange limits it per security" }
                        },
                        required = new[] { "type", "security_names", "margin_mode", "leverage" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_close_position_on_board",
                    Description = "The \"Close\" button of a position in the portfolio table: cancels the robots' orders and deletes their open positions in this security, then closes the remaining exchange position with a market order. The server must be connected",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new { type = "string", description = "Server type name, e.g. BinanceFutures" },
                            number = new { type = "integer", description = "Server instance number (default: 0)" },
                            security_name = new { type = "string", description = "Position name as in server_instance_get_portfolios (securityNameCode)" }
                        },
                        required = new[] { "type", "security_name" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_get_log",
                    Description = "Get recent log messages from a server instance",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new
                            {
                                type = "string",
                                description = "Server type name, e.g. TInvest, Binance, MoexDataServer"
                            },
                            number = new
                            {
                                type = "integer",
                                description = "Server instance number (default: 0)"
                            },
                            count = new
                            {
                                type = "integer",
                                description = "Maximum number of log entries (default: 100)"
                            }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_connect",
                    Description = "Connect a server instance",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new
                            {
                                type = "string",
                                description = "Server type name, e.g. TInvest, Binance, MoexDataServer"
                            },
                            number = new
                            {
                                type = "integer",
                                description = "Server instance number (default: 0)"
                            }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_disconnect",
                    Description = "Disconnect a server instance",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new
                            {
                                type = "string",
                                description = "Server type name, e.g. TInvest, Binance, MoexDataServer"
                            },
                            number = new
                            {
                                type = "integer",
                                description = "Server instance number (default: 0)"
                            }
                        },
                        required = new[] { "type" }
                    }
                },
                new McpTool
                {
                    Name = "server_instance_set_params",
                    Description = "Set parameters of a specific server instance",
                    InputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            type = new
                            {
                                type = "string",
                                description = "Server type name, e.g. TInvest, BinanceSpot, MoexDataServer"
                            },
                            number = new
                            {
                                type = "integer",
                                description = "Server instance number (default: 0)"
                            },
                            parameters = new
                            {
                                type = "array",
                                description = "Parameters to set",
                                items = new
                                {
                                    type = "object",
                                    properties = new
                                    {
                                        name = new { type = "string" },
                                        value = new { type = new[] { "string", "integer", "number", "boolean" } }
                                    },
                                    required = new[] { "name", "value" }
                                }
                            }
                        },
                        required = new[] { "type", "parameters" }
                    }
                }
            };
        }

        #endregion

        #region Private methods

        private static object GetServerParams(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);

            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            List<object> values = ConvertServerParameters(server.ServerParameters);
            return new { type = serverType.ToString(), number = serverNumber, server_name = server.ServerNameAndPrefix, status = server.ServerStatus.ToString(), parameter_count = values.Count, parameters = values };
        }

        private static AServer FindServer(ServerType serverType, int serverNumber)
        {
            List<AServer> servers = ServerMaster.GetAServers();

            if (servers == null)
            {
                return null;
            }

            for (int i = 0; i < servers.Count; i++)
            {
                AServer server = servers[i];

                if (server.ServerType == serverType
                    && server.ServerNum == serverNumber)
                {
                    return server;
                }
            }

            return null;
        }

        private static List<object> ConvertServerParameters(List<IServerParameter> parameters)
        {
            List<object> result = new List<object>();

            if (parameters == null)
            {
                return result;
            }

            for (int i = 0; i < parameters.Count; i++)
            {
                IServerParameter parameter = parameters[i];

                // buttons are kept (the VPS client opens its dialogs by button_action), the upstream skips them
                object value = parameter.Type == ServerParameterType.Button ? null : GetParameterValue(parameter);
                List<string> enumValues = parameter.Type == ServerParameterType.Enum
                    ? ((ServerParameterEnum)parameter).EnumValues ?? new List<string>()
                    : new List<string>();
                // the upstream rule (exact names) plus ours (any name with "key" / "secret"): the connectors of Aster,
                // Hyperliquid, Lighter keep keys in String parameters with other names — masking more is the safe side
                bool isSecret = IsSecretParameter(parameter)
                    || parameter.Name.IndexOf("key", StringComparison.OrdinalIgnoreCase) >= 0
                    || parameter.Name.IndexOf("secret", StringComparison.OrdinalIgnoreCase) >= 0;

                result.Add(new
                {
                    name = parameter.Name,
                    type = parameter.Type.ToString(),
                    value = isSecret ? MaskSecret(value) : value,
                    is_secret = isSecret,
                    button_action = GetConnectorButtonAction(parameter),
                    comment = parameter.Comment,
                    enum_values = enumValues
                });
            }

            return result;
        }

        private static string GetConnectorButtonAction(IServerParameter parameter)
        {
            if (parameter == null || parameter.Type != ServerParameterType.Button)
            {
                return string.Empty;
            }

            if (string.Equals(parameter.Name, OsLocalization.Market.ServerParam12, StringComparison.OrdinalIgnoreCase)
                || string.Equals(parameter.Name, "View securities", StringComparison.OrdinalIgnoreCase)
                || string.Equals(parameter.Name, "Просмотр бумаг", StringComparison.OrdinalIgnoreCase))
            {
                return "securities";
            }

            if (string.Equals(parameter.Name, OsLocalization.Market.ServerParam14, StringComparison.OrdinalIgnoreCase)
                || string.Equals(parameter.Name, "Non trading periods", StringComparison.OrdinalIgnoreCase)
                || string.Equals(parameter.Name, "Неторговые периоды", StringComparison.OrdinalIgnoreCase))
            {
                return "non_trade_periods";
            }

            return string.Empty;
        }

        private static object GetParameterValue(IServerParameter parameter)
        {
            switch (parameter.Type)
            {
                case ServerParameterType.String:
                    return ((ServerParameterString)parameter).Value;

                case ServerParameterType.Password:
                    return ((ServerParameterPassword)parameter).Value;

                case ServerParameterType.Path:
                    return ((ServerParameterPath)parameter).Value;

                case ServerParameterType.Int:
                    return ((ServerParameterInt)parameter).Value;

                case ServerParameterType.Decimal:
                    return ((ServerParameterDecimal)parameter).Value;

                case ServerParameterType.Bool:
                    return ((ServerParameterBool)parameter).Value;

                case ServerParameterType.Enum:
                    return ((ServerParameterEnum)parameter).Value;

                default:
                    return null;
            }
        }

        internal static string MaskSecret(object value)
        {
            string text = value?.ToString() ?? string.Empty;

            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            // A constant mask: keeping head, tail or exact length of a secret feeds offline recovery of it.
            return "****";
        }

        /// <summary>
        /// Secret-parameter policy (BUG-0421, BUG-0424): Password plus String parameters named exactly
        /// "Public key", "Api key" (Polygon), "Client Secret" (Deribit), "Request Token" (KiteConnect)
        /// — credential values echoed and logged like Password. Names compared exactly (the last three
        /// are hardcoded literals in the connectors, identical in Eng and Ru); no substring matching:
        /// other String parameters keep the raw echo (BUG-0137 guard).
        /// </summary>
        internal static bool IsSecretParameter(IServerParameter parameter)
        {
            if (parameter == null)
            {
                return false;
            }

            if (parameter.Type == ServerParameterType.Password)
            {
                return true;
            }

            return parameter.Type == ServerParameterType.String
                && (parameter.Name == OsEngine.Language.OsLocalization.Market.ServerParamPublicKey
                    || parameter.Name == "Api key"
                    || parameter.Name == "Client Secret"
                    || parameter.Name == "Request Token");
        }

        /// <summary>
        /// Masking of secret values inside a log line before it leaves MCP (BUG-0139).
        /// Only exact matches of secret-parameter (BUG-0421/0424: Password, Public key, Api key, Client Secret, Request Token) values are masked, longest value first,
        /// with the MaskSecret canon. Values shorter than 5 symbols are skipped: they are
        /// indistinguishable from ordinary words. Escaped or transformed occurrences are not covered,
        /// and a common word or number of 5+ symbols equal to a secret value will be masked.
        /// </summary>
        internal static string MaskSecretsInText(string text, List<string> secretValues)
        {
            if (string.IsNullOrEmpty(text)
                || secretValues == null
                || secretValues.Count == 0)
            {
                return text;
            }

            List<string> ordered = new List<string>(secretValues);
            ordered.Sort((first, second) => (second?.Length ?? 0).CompareTo(first?.Length ?? 0));

            string result = text;

            for (int i = 0; i < ordered.Count; i++)
            {
                string secret = ordered[i];

                if (string.IsNullOrEmpty(secret)
                    || secret.Length < 5)
                {
                    continue;
                }

                if (result.IndexOf(secret, StringComparison.Ordinal) >= 0)
                {
                    result = result.Replace(secret, MaskSecret(secret));
                }
            }

            return result;
        }

        /// <summary>
        /// Secret values of the server instance to mask in logs: Password-type parameters and the
        /// String secret parameters accepted by IsSecretParameter (BUG-0421, BUG-0424). Other String
        /// parameters holding hand-made tokens cannot be told apart from non-secrets.
        /// Empty values are dropped, duplicates removed, longest values first.
        /// </summary>
        private static List<string> CollectSecretValues(AServer server)
        {
            List<string> result = new List<string>();

            if (server?.ServerParameters == null)
            {
                return result;
            }

            for (int i = 0; i < server.ServerParameters.Count; i++)
            {
                IServerParameter parameter = server.ServerParameters[i];

                if (parameter == null
                    || !IsSecretParameter(parameter))
                {
                    continue;
                }

                // BUG-0421: Public key is a String parameter, cast by type — Password cast alone would throw on it
                string value = parameter.Type == ServerParameterType.String
                    ? ((ServerParameterString)parameter).Value
                    : ((ServerParameterPassword)parameter).Value;

                if (string.IsNullOrEmpty(value)
                    || result.Contains(value))
                {
                    continue;
                }

                result.Add(value);
            }

            result.Sort((first, second) => second.Length.CompareTo(first.Length));

            return result;
        }

        private static object SetServerParams(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);
            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            if (parameters.ValueKind != JsonValueKind.Object
                || !parameters.TryGetProperty("parameters", out JsonElement paramsArray)
                || paramsArray.ValueKind != JsonValueKind.Array)
            {
                throw new ArgumentException("Parameter 'parameters' is required and must be an array");
            }

            List<Tuple<IServerParameter, object>> validatedParams = new List<Tuple<IServerParameter, object>>();

            foreach (JsonElement item in paramsArray.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("name", out JsonElement nameElement)
                    || nameElement.ValueKind != JsonValueKind.String)
                {
                    throw new ArgumentException("Each parameter must have a string 'name'");
                }

                if (!item.TryGetProperty("value", out JsonElement valueElement))
                {
                    throw new ArgumentException("Each parameter must have a 'value'");
                }

                string paramName = nameElement.GetString();
                IServerParameter parameter = FindParameter(server, paramName);

                if (parameter == null)
                {
                    throw new ArgumentException($"Parameter '{paramName}' not found on server {serverType}#{serverNumber}");
                }

                object convertedValue = ConvertParameterValue(parameter, valueElement);
                validatedParams.Add(new Tuple<IServerParameter, object>(parameter, convertedValue));
            }

            foreach (Tuple<IServerParameter, object> pair in validatedParams)
            {
                SetParameterValue(pair.Item1, pair.Item2);
            }

            return new
            {
                success = true,
                updated = validatedParams.ConvertAll(p => new
                {
                    name = p.Item1.Name,
                    type = p.Item1.Type.ToString(),
                    // Password values masked with the same get_params canon (BUG-0137); Public key added by BUG-0421
                    value = IsSecretParameter(p.Item1) ? MaskSecret(p.Item2) : p.Item2
                })
            };
        }

        private static object CreateServerInstance(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);

            IServerPermission permission = ServerMaster.GetServerPermission(serverType);

            if (permission == null)
            {
                throw new ArgumentException($"No permissions registered for server type {serverType}");
            }

            if (!permission.IsSupports_MultipleInstances)
            {
                throw new ArgumentException($"Server type {serverType} does not support multiple instances");
            }

            List<AServer> servers = ServerMaster.GetAServers();
            int maxNumber = 0;

            if (servers != null)
            {
                for (int i = 0; i < servers.Count; i++)
                {
                    AServer server = servers[i];

                    if (server.ServerType == serverType
                        && server.ServerNum > maxNumber)
                    {
                        maxNumber = server.ServerNum;
                    }
                }
            }

            int newNumber = maxNumber + 1;

            ServerMaster.CreateServer(serverType, false, newNumber);
            ServerMaster.SaveServerInstanceByType(serverType);

            AServer createdServer = FindServer(serverType, newNumber);

            if (createdServer == null)
            {
                throw new InvalidOperationException($"Failed to create server instance {serverType}#{newNumber}");
            }

            return new
            {
                name = createdServer.ServerNameAndPrefix,
                type = createdServer.ServerType.ToString(),
                status = createdServer.ServerStatus.ToString(),
                number = createdServer.ServerNum
            };
        }

        private object DeleteServerInstance(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);

            if (serverNumber < 1)
            {
                throw new ArgumentException("Only instances with number >= 1 can be deleted. Instance 0 can only be stopped.");
            }

            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            UnsubscribeFromServerEvents(server, serverType, serverNumber);
            ServerMaster.DeleteServer(serverType, serverNumber);

            AServer remainingServer = FindServer(serverType, serverNumber);

            if (remainingServer != null)
            {
                throw new InvalidOperationException($"Failed to delete server instance {serverType}#{serverNumber}");
            }

            return new
            {
                type = serverType.ToString(),
                number = serverNumber,
                deleted = true
            };
        }

        private object ConnectServerInstance(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);

            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            SubscribeToServerEvents(server, serverType, serverNumber);
            server.StartServer();

            return new
            {
                type = serverType.ToString(),
                number = serverNumber,
                command = "connect",
                status = server.ServerStatus.ToString()
            };
        }

        private object DisconnectServerInstance(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);

            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            server.StopServer();

            return new
            {
                type = serverType.ToString(),
                number = serverNumber,
                command = "disconnect",
                status = server.ServerStatus.ToString()
            };
        }

        private void SubscribeToServerEvents(AServer server, ServerType serverType, int serverNumber)
        {
            lock (_subscriptionsLocker)
            {
                if (_statusSubscriptions.ContainsKey((serverType, serverNumber)))
                {
                    return;
                }

                Action<string> statusHandler = null;
                statusHandler = (status) =>
                {
                    _publishEvent("server_instance.status_changed", new
                    {
                        type = serverType.ToString(),
                        number = serverNumber,
                        status = status
                    });

                    if (status == "Disconnect")
                    {
                        UnsubscribeFromServerEvents(server, serverType, serverNumber);
                    }
                };

                Action<List<Security>> securitiesHandler = (list) =>
                {
                    _publishEvent("server_instance.security.updated", new
                    {
                        type = serverType.ToString(),
                        number = serverNumber,
                        count = list?.Count ?? 0
                    });
                };

                Action<List<Portfolio>> portfolioHandler = (list) =>
                {
                    _publishEvent("server_instance.portfolio.updated", new
                    {
                        type = serverType.ToString(),
                        number = serverNumber,
                        count = list?.Count ?? 0
                    });
                };

                Action<string, LogMessageType> logHandler = (message, type) =>
                {
                    _publishEvent("server_instance.log", new
                    {
                        type = serverType.ToString(),
                        number = serverNumber,
                        message = MaskSecretsInText(message, CollectSecretValues(server)),
                        messageType = type.ToString()
                    });
                };

                server.ConnectStatusChangeEvent += statusHandler;
                server.SecuritiesChangeEvent += securitiesHandler;
                server.PortfoliosChangeEvent += portfolioHandler;
                server.LogMessageEvent += logHandler;

                _statusSubscriptions[(serverType, serverNumber)] = statusHandler;
                _securitiesSubscriptions[(serverType, serverNumber)] = securitiesHandler;
                _portfolioSubscriptions[(serverType, serverNumber)] = portfolioHandler;
                _logSubscriptions[(serverType, serverNumber)] = logHandler;
            }
        }

        private void UnsubscribeFromServerEvents(AServer server, ServerType serverType, int serverNumber)
        {
            lock (_subscriptionsLocker)
            {
                if (_statusSubscriptions.TryGetValue((serverType, serverNumber), out Action<string> statusHandler))
                {
                    server.ConnectStatusChangeEvent -= statusHandler;
                    _statusSubscriptions.Remove((serverType, serverNumber));
                }

                if (_securitiesSubscriptions.TryGetValue((serverType, serverNumber), out Action<List<Security>> securitiesHandler))
                {
                    server.SecuritiesChangeEvent -= securitiesHandler;
                    _securitiesSubscriptions.Remove((serverType, serverNumber));
                }

                if (_portfolioSubscriptions.TryGetValue((serverType, serverNumber), out Action<List<Portfolio>> portfolioHandler))
                {
                    server.PortfoliosChangeEvent -= portfolioHandler;
                    _portfolioSubscriptions.Remove((serverType, serverNumber));
                }

                if (_logSubscriptions.TryGetValue((serverType, serverNumber), out Action<string, LogMessageType> logHandler))
                {
                    server.LogMessageEvent -= logHandler;
                    _logSubscriptions.Remove((serverType, serverNumber));
                }
            }
        }

        private static object GetServerStatus(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);

            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            return new
            {
                type = serverType.ToString(),
                number = serverNumber,
                status = server.ServerStatus.ToString()
            };
        }

        private object GetServerOrders(JsonElement parameters, bool historical)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);
            AServer server = FindServer(serverType, serverNumber);
            if (server == null)
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");

            int offset = ReadNonNegativeInt(parameters, "offset", 0);
            int limit = ReadNonNegativeInt(parameters, "limit", 100);
            if (limit == 0) limit = 100;
            limit = Math.Min(limit, 100);

            List<Order> connectorOrders = historical
                ? server.GetHistoricalOrders(0, 100)
                : server.GetActiveOrders(0, 100);
            List<Order> cachedOrders;
            lock (_orderCacheLocker)
                cachedOrders = _orderCache.TryGetValue((serverType, serverNumber), out List<Order> cached)
                    ? new List<Order>(cached) : new List<Order>();

            Dictionary<string, Order> uniqueOrders = new Dictionary<string, Order>();
            AddOrdersByIdentity(uniqueOrders, connectorOrders);
            AddOrdersByIdentity(uniqueOrders, cachedOrders);
            List<Order> orders = uniqueOrders.Values
                .Where(order => historical
                    ? order.State != OrderStateType.Active && order.State != OrderStateType.Pending && order.State != OrderStateType.None && order.State != OrderStateType.Partial
                    : order.State == OrderStateType.Active || order.State == OrderStateType.Pending || order.State == OrderStateType.None || order.State == OrderStateType.Partial)
                .OrderByDescending(order => order.TimeCreate)
                .Skip(offset).Take(limit).ToList();
            List<object> result = new List<object>();
            if (orders != null)
            {
                foreach (Order order in orders)
                {
                    if (order == null) continue;
                    result.Add(new
                    {
                        number_user = order.NumberUser,
                        number_market = order.NumberMarket,
                        time_create = order.TimeCreate.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                        security = order.SecurityNameCode,
                        portfolio = order.PortfolioNumber,
                        side = order.Side.ToString(),
                        state = order.State.ToString(),
                        price = order.Price,
                        price_real = order.PriceReal,
                        volume = order.Volume,
                        volume_execute = order.VolumeExecute,
                        type = order.TypeOrder.ToString(),
                        round_trip = order.TimeRoundTrip.ToString()
                    });
                }
            }

            return new { type = serverType.ToString(), number = serverNumber, orders = result, count = result.Count };
        }

        private static void AddOrdersByIdentity(Dictionary<string, Order> destination, List<Order> orders)
        {
            if (orders == null) return;
            foreach (Order order in orders)
            {
                if (order == null) continue;
                string identity = order.NumberUser != 0
                    ? "user:" + order.NumberUser
                    : !string.IsNullOrEmpty(order.NumberMarket)
                        ? "market:" + order.NumberMarket
                        : "time:" + order.TimeCreate.Ticks + ":" + order.SecurityNameCode;
                destination[identity] = order;
            }
        }

        private static int ReadNonNegativeInt(JsonElement parameters, string name, int defaultValue)
        {
            if (parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty(name, out JsonElement value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt32(out int parsed)
                && parsed >= 0)
                return parsed;
            return defaultValue;
        }

        private static object GetNonTradePeriods(JsonElement parameters)
        {
            AServer server = FindServer(ParseServerType(parameters), ParseServerNumber(parameters));
            if (server == null) throw new ArgumentException("Connector instance not found");
            return new { values = server.GetNonTradePeriodsSettings() };
        }

        private static object SetNonTradePeriods(JsonElement parameters)
        {
            AServer server = FindServer(ParseServerType(parameters), ParseServerNumber(parameters));
            if (server == null) throw new ArgumentException("Connector instance not found");
            if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("values", out JsonElement array) || array.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("Parameter 'values' must be an array of nine strings");
            List<string> values = array.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToList();
            if (!server.SetNonTradePeriodsSettings(values)) throw new ArgumentException("Exactly nine non-trade period values are required");
            return new { saved = true };
        }

        private static object SetServerSecurity(JsonElement parameters)
        {
            ServerType type = ParseServerType(parameters);
            int number = ParseServerNumber(parameters);
            AServer server = FindServer(type, number);
            if (server == null) throw new ArgumentException($"Server {type}#{number} not found");
            if (!parameters.TryGetProperty("security", out JsonElement item) || item.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Parameter 'security' is required");
            Security updated = new Security { Name = ReadString(item, "name"), NameFull = ReadString(item, "nameFull"), NameId = ReadString(item, "nameId"), NameClass = ReadString(item, "nameClass") };
            if (!Enum.TryParse(ReadString(item, "securityType"), true, out updated.SecurityType)) throw new ArgumentException("Invalid securityType");
            if (!Enum.TryParse(ReadString(item, "minTradeAmountType"), true, out updated.MinTradeAmountType)) throw new ArgumentException("Invalid minTradeAmountType");
            updated.Lot = ReadDecimal(item, "lot"); updated.PriceStep = ReadDecimal(item, "priceStep"); updated.PriceStepCost = ReadDecimal(item, "priceStepCost");
            updated.Decimals = ReadInt(item, "decimals"); updated.DecimalsVolume = ReadInt(item, "decimalsVolume");
            updated.MinTradeAmount = ReadDecimal(item, "minTradeAmount"); updated.VolumeStep = ReadDecimal(item, "volumeStep");
            updated.PriceLimitHigh = ReadDecimal(item, "priceLimitHigh"); updated.PriceLimitLow = ReadDecimal(item, "priceLimitLow");
            updated.MarginBuy = ReadDecimal(item, "marginBuy"); updated.MarginSell = ReadDecimal(item, "marginSell"); updated.Strike = ReadDecimal(item, "strike");
            if (!server.SaveSecuritySettings(updated)) throw new ArgumentException("Security was not found on the connector");
            return new { saved = true };
        }

        private static string ReadString(JsonElement item, string name) => item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : string.Empty;
        private static decimal ReadDecimal(JsonElement item, string name)
        {
            if (!item.TryGetProperty(name, out JsonElement value)) return 0m;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal number)) return number;
            return decimal.TryParse(value.ToString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out number) ? number : 0m;
        }
        private static int ReadInt(JsonElement item, string name) => item.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int number) ? number : 0;
        private static object GetServerSecurities(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);

            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            string classFilter = string.Empty;
            string codeFilter = string.Empty;
            bool reload = false;

            if (parameters.ValueKind == JsonValueKind.Object)
            {
                if (parameters.TryGetProperty("className", out JsonElement classElement)
                    && classElement.ValueKind == JsonValueKind.String)
                {
                    classFilter = classElement.GetString();
                }

                if (parameters.TryGetProperty("filter", out JsonElement filterElement)
                    && filterElement.ValueKind == JsonValueKind.String)
                {
                    codeFilter = filterElement.GetString();
                }

                if (parameters.TryGetProperty("reload", out JsonElement reloadElement)
                    && reloadElement.ValueKind == JsonValueKind.True)
                {
                    reload = true;
                }
            }

            if (reload)
            {
                server.ReloadSecurities();
            }

            List<Security> securities = server.Securities;
            List<object> result = new List<object>();

            if (securities != null)
            {
                for (int i = 0; i < securities.Count; i++)
                {
                    Security security = securities[i];

                    if (!string.IsNullOrWhiteSpace(classFilter)
                    && security.NameClass != classFilter)
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(codeFilter)
                        && !security.Name.Contains(codeFilter))
                    {
                        continue;
                    }

                    result.Add(ConvertSecurity(security));
                }
            }

            return new
            {
                type = serverType.ToString(),
                number = serverNumber,
                count = result.Count,
                securities = result
            };
        }

        private static object ConvertSecurity(Security security)
        {
            return new
            {
                name = security.Name,
                nameFull = security.NameFull,
                nameClass = security.NameClass,
                nameId = security.NameId,
                exchange = security.Exchange,
                state = security.State.ToString(),
                securityType = security.SecurityType.ToString(),
                priceStep = security.PriceStep,
                priceStepCost = security.PriceStepCost,
                lot = security.Lot,
                decimals = security.Decimals,
                decimalsVolume = security.DecimalsVolume,
                volumeStep = security.VolumeStep,
                minTradeAmount = security.MinTradeAmount,
                minTradeAmountType = security.MinTradeAmountType.ToString(),
                marginBuy = security.MarginBuy,
                marginSell = security.MarginSell,
                priceLimitLow = security.PriceLimitLow,
                priceLimitHigh = security.PriceLimitHigh,
                underlyingAsset = security.UnderlyingAsset,
                optionType = security.OptionType.ToString(),
                strike = security.Strike,
                expiration = security.Expiration,
                nominalInitial = security.NominalInitial,
                nominalCurrent = security.NominalCurrent,
                maturityDate = security.MaturityDate,
                aciValue = security.AciValue
            };
        }

        private static object GetServerPortfolios(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);

            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            List<Portfolio> portfolios = server.Portfolios;
            List<object> result = new List<object>();

            if (portfolios != null)
            {
                for (int i = 0; i < portfolios.Count; i++)
                {
                    result.Add(ConvertPortfolio(portfolios[i]));
                }
            }

            return new
            {
                type = serverType.ToString(),
                number = serverNumber,
                count = result.Count,
                portfolios = result
            };
        }

        // Read only: margin mode and leverage from AServer.GetMarginInfo (the connector keeps what the exchange reported with the account state)
        private static object GetServerMarginInfo(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);

            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            List<string> names = new List<string>();

            if (parameters.TryGetProperty("security_names", out JsonElement namesElement)
                && namesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in namesElement.EnumerateArray())
                {
                    string name = item.GetString();

                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        names.Add(name);
                    }
                }
            }
            else
            {
                List<Security> securities = server.Securities;

                for (int i = 0; securities != null && i < securities.Count; i++)
                {
                    names.Add(securities[i].Name);
                }
            }

            bool onlyIsolated = parameters.TryGetProperty("only_isolated", out JsonElement isolatedElement)
                && isolatedElement.ValueKind == JsonValueKind.True;

            decimal minLeverage = parameters.TryGetProperty("min_leverage", out JsonElement leverageElement)
                && leverageElement.ValueKind == JsonValueKind.Number
                ? leverageElement.GetDecimal() : 0;

            List<object> result = new List<object>();
            int unknown = 0;
            int isolatedCount = 0;

            for (int i = 0; i < names.Count; i++)
            {
                SecurityMarginInfo info = server.GetMarginInfo(names[i]);

                if (info == null)
                {
                    unknown++;
                    continue;
                }

                if (info.IsIsolated)
                {
                    isolatedCount++;
                }

                if ((onlyIsolated && !info.IsIsolated) || info.Leverage < minLeverage)
                {
                    continue;
                }

                result.Add(new
                {
                    security_name = info.SecurityNameCode,
                    leverage = info.Leverage,
                    is_isolated = info.IsIsolated,
                    time_update = info.TimeUpdate
                });
            }

            return new
            {
                type = serverType.ToString(),
                number = serverNumber,
                count = result.Count,
                unknown_count = unknown,
                isolated_count = isolatedCount,
                securities = result
            };
        }

        // Writes margin mode and leverage to the exchange through AServer.SetMarginInfo; the connector has its own block switch
        private static object SetServerMarginInfo(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);

            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            if (!parameters.TryGetProperty("security_names", out JsonElement namesElement)
                || namesElement.ValueKind != JsonValueKind.Array)
            {
                throw new ArgumentException("security_names is required (array)");
            }

            List<string> names = new List<string>();

            foreach (JsonElement item in namesElement.EnumerateArray())
            {
                string name = item.GetString();

                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name);
                }
            }

            if (names.Count == 0 || names.Count > 200)
            {
                throw new ArgumentException("security_names must hold from 1 to 200 names");
            }

            string modeText = parameters.TryGetProperty("margin_mode", out JsonElement modeElement) ? modeElement.GetString() : null;
            bool isolated;

            if (string.Equals(modeText, "Isolated", StringComparison.OrdinalIgnoreCase))
            {
                isolated = true;
            }
            else if (string.Equals(modeText, "Cross", StringComparison.OrdinalIgnoreCase)
                || string.Equals(modeText, "Crossed", StringComparison.OrdinalIgnoreCase))
            {
                isolated = false;
            }
            else
            {
                throw new ArgumentException("margin_mode must be Isolated or Cross");
            }

            if (!parameters.TryGetProperty("leverage", out JsonElement leverageElement)
                || leverageElement.ValueKind != JsonValueKind.Number)
            {
                throw new ArgumentException("leverage is required (a whole number)");
            }

            decimal leverage = leverageElement.GetDecimal();

            List<object> result = new List<object>();
            int done = 0;

            for (int i = 0; i < names.Count; i++)
            {
                bool ok = server.SetMarginInfo(names[i], isolated, leverage, out string message);

                if (ok)
                {
                    done++;
                }

                result.Add(new { security_name = names[i], ok, message });

                // a refusal that is the same for every security (blocked, not connected) is not repeated 200 times
                if (!ok && i == 0 && (message.Contains("blocked") || message.Contains("not connected") || message.Contains("cannot change")))
                {
                    break;
                }

                System.Threading.Thread.Sleep(150);
            }

            return new
            {
                type = serverType.ToString(),
                number = serverNumber,
                requested = names.Count,
                done,
                results = result
            };
        }

        // Mirrors ServerMasterPortfoliosPainter.ClosePositionOnBoardClick (without its confirmation dialog — the client asks).
        private static object ClosePositionOnBoard(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);

            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            if (!parameters.TryGetProperty("security_name", out JsonElement nameElement)
                || string.IsNullOrWhiteSpace(nameElement.GetString()))
            {
                throw new ArgumentException("security_name is required");
            }

            string fullName = nameElement.GetString();

            // OsTraderMaster only writes "server must be connected" to its log and returns — say it to the caller instead
            if (server.ServerStatus != ServerConnectStatus.Connect)
            {
                throw new InvalidOperationException($"Server {serverType}#{serverNumber} is not connected");
            }

            PositionOnBoard position = null;

            for (int i = 0; server.Portfolios != null && i < server.Portfolios.Count && position == null; i++)
            {
                List<PositionOnBoard> positions = server.Portfolios[i].GetPositionOnBoard();
                position = positions?.Find(p => p != null && p.SecurityNameCode == fullName);
            }

            if (position == null)
            {
                throw new ArgumentException($"No position \"{fullName}\" in the portfolios of {serverType}#{serverNumber}");
            }

            string securityName = ServerMaster.TrimSecurityNameForClosing(fullName, server);
            decimal volume = position.ValueCurrent;

            // like the painter: run the robots' cleanup and the closing order in the background
            System.Threading.Tasks.Task.Run(() => ServerMaster.ClearPositionOnBoard(securityName, server, fullName));

            return new
            {
                type = serverType.ToString(),
                number = serverNumber,
                security_name = fullName,
                order_security = securityName,
                value_current = volume,
                requested = true
            };
        }

        private static object ConvertPortfolio(Portfolio portfolio)
        {
            List<object> positions = new List<object>();

            if (portfolio.PositionOnBoard != null)
            {
                for (int i = 0; i < portfolio.PositionOnBoard.Count; i++)
                {
                    PositionOnBoard position = portfolio.PositionOnBoard[i];

                    positions.Add(new
                    {
                        securityNameCode = position.SecurityNameCode,
                        securityNameClass = position.SecurityNameClass,
                        valueBegin = position.ValueBegin,
                        valueCurrent = position.ValueCurrent,
                        valueBlocked = position.ValueBlocked,
                        unrealizedPnl = position.UnrealizedPnl
                    });
                }
            }

            return new
            {
                number = portfolio.Number,
                valueBegin = portfolio.ValueBegin,
                valueCurrent = portfolio.ValueCurrent,
                valueBlocked = portfolio.ValueBlocked,
                unrealizedPnl = portfolio.UnrealizedPnl,
                serverType = portfolio.ServerType.ToString(),
                serverUniqueName = portfolio.ServerUniqueName,
                positions = positions
            };
        }

        private static object GetServerLog(JsonElement parameters)
        {
            ServerType serverType = ParseServerType(parameters);
            int serverNumber = ParseServerNumber(parameters);

            AServer server = FindServer(serverType, serverNumber);

            if (server == null)
            {
                throw new ArgumentException($"Server {serverType}#{serverNumber} not found");
            }

            int count = 100;

            if (parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("count", out JsonElement countElement)
                && countElement.ValueKind == JsonValueKind.Number
                && countElement.TryGetInt32(out int requestedCount)
                && requestedCount > 0)
            {
                count = requestedCount;
            }

            List<LogMessage> messages = server.Log?.GetLastMessagesFromFile(count) ?? new List<LogMessage>();

            List<string> secretValues = CollectSecretValues(server);

            if (messages.Count > count)
            {
                messages = messages.Skip(messages.Count - count).ToList();
            }

            List<object> result = new List<object>(messages.Count);

            for (int i = 0; i < messages.Count; i++)
            {
                LogMessage message = messages[i];

                result.Add(new
                {
                    time = message.Time,
                    type = message.Type.ToString(),
                    message = MaskSecretsInText(message.Message, secretValues)
                });
            }

            return new
            {
                type = serverType.ToString(),
                number = serverNumber,
                count = result.Count,
                messages = result
            };
        }

        private static IServerParameter FindParameter(AServer server, string name)
        {
            List<IServerParameter> parameters = server.ServerParameters;

            if (parameters == null)
            {
                return null;
            }

            for (int i = 0; i < parameters.Count; i++)
            {
                if (parameters[i].Name == name)
                {
                    return parameters[i];
                }
            }

            return null;
        }

        private static object ConvertParameterValue(IServerParameter parameter, JsonElement valueElement)
        {
            switch (parameter.Type)
            {
                case ServerParameterType.String:
                case ServerParameterType.Password:
                case ServerParameterType.Path:
                    if (valueElement.ValueKind != JsonValueKind.String)
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' requires a string value");
                    }
                    return valueElement.GetString();

                case ServerParameterType.Enum:
                    if (valueElement.ValueKind != JsonValueKind.String)
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' requires a string value");
                    }
                    string enumValue = valueElement.GetString();
                    ServerParameterEnum enumParameter = (ServerParameterEnum)parameter;
                    if (enumParameter.EnumValues != null && !enumParameter.EnumValues.Contains(enumValue))
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' value '{enumValue}' is not in allowed values");
                    }
                    return enumValue;

                case ServerParameterType.Int:
                    if (valueElement.ValueKind != JsonValueKind.Number || !valueElement.TryGetInt32(out int intValue))
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' requires an integer value");
                    }
                    return intValue;

                case ServerParameterType.Decimal:
                    if (valueElement.ValueKind != JsonValueKind.Number || !valueElement.TryGetDecimal(out decimal decimalValue))
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' requires a decimal value");
                    }
                    return decimalValue;

                case ServerParameterType.Bool:
                    if (valueElement.ValueKind != JsonValueKind.True && valueElement.ValueKind != JsonValueKind.False)
                    {
                        throw new ArgumentException($"Parameter '{parameter.Name}' requires a boolean value");
                    }
                    return valueElement.GetBoolean();

                case ServerParameterType.Button:
                    throw new ArgumentException($"Parameter '{parameter.Name}' is a button and cannot be set");

                default:
                    throw new ArgumentException($"Parameter '{parameter.Name}' has unsupported type '{parameter.Type}'");
            }
        }

        private static void SetParameterValue(IServerParameter parameter, object value)
        {
            switch (parameter.Type)
            {
                case ServerParameterType.String:
                    ((ServerParameterString)parameter).Value = (string)value;
                    break;

                case ServerParameterType.Password:
                    ((ServerParameterPassword)parameter).Value = (string)value;
                    break;

                case ServerParameterType.Path:
                    ((ServerParameterPath)parameter).Value = (string)value;
                    break;

                case ServerParameterType.Enum:
                    ((ServerParameterEnum)parameter).Value = (string)value;
                    break;

                case ServerParameterType.Int:
                    ((ServerParameterInt)parameter).Value = (int)value;
                    break;

                case ServerParameterType.Decimal:
                    ((ServerParameterDecimal)parameter).Value = (decimal)value;
                    break;

                case ServerParameterType.Bool:
                    ((ServerParameterBool)parameter).Value = (bool)value;
                    break;
            }
        }

        private static int ParseServerNumber(JsonElement parameters)
        {
            if (parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("number", out JsonElement numberElement)
                && numberElement.ValueKind == JsonValueKind.Number
                && numberElement.TryGetInt32(out int number))
            {
                return number;
            }

            return 0;
        }

        private static ServerType ParseServerType(JsonElement parameters)
        {
            if (parameters.ValueKind != JsonValueKind.Object
                || !parameters.TryGetProperty("type", out JsonElement typeElement)
                || typeElement.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("Parameter 'type' is required and must be a string");
            }

            string typeName = typeElement.GetString();

            if (string.IsNullOrWhiteSpace(typeName))
            {
                throw new ArgumentException("Parameter 'type' cannot be empty");
            }

            typeName = typeName.Trim(); // Enum.TryParse сам толерантен к обрамляющим пробелам — сохраняем

            // Имена enum начинаются с буквы или '_'; цифра/знак = числовая строка, которую TryParse молча принимает
            if (!(char.IsLetter(typeName[0]) || typeName[0] == '_') || typeName.Contains(','))
            {
                throw new ArgumentException($"Parameter 'type' must be a single server type, got '{typeName}'");
            }

            if (!Enum.TryParse<ServerType>(typeName, true, out ServerType serverType)
                || !Enum.IsDefined(typeof(ServerType), serverType))
            {
                throw new ArgumentException($"Unknown server type '{typeName}'");
            }

            return serverType;
        }

        private void SendLog(string message, LogMessageType type)
        {
            NewLogMessageEvent?.Invoke(message, type);
        }

        #endregion
    }
}
