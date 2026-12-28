using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.Json;
using OsEngine.Charts.CandleChart.Elements;
using OsEngine.Entity;

namespace OsEngine.OsTrader.Gui.RobotsVps
{
    // Уровни сеток (TradeGrid) вкладки - горизонтальными линиями на графике. Родной график OsEngine сетки не рисует
    // (они видны только в таблице "Сетки"), поэтому линии строит клиент по bot_grid_get:
    //   - уровень без набранной позиции - серый пунктир (лимитка ждёт цену);
    //   - уровень с набранной позицией - сплошная линия цвета стороны (Buy - зелёная, Sell - красная);
    //   - цены остановки сетки (TradeGridStopBy, вверх / вниз) - оранжевые пунктиры с подписью.
    // Начало линий - время появления сетки. Сервер его не отдаёт, а позиции уровней у сетки с трейлингом пересоздаются
    // на каждом шаге (их time_create - время последнего шага, линии сжимались к правому краю). Поэтому окно помнит
    // начало каждой сетки: сетка, которая уже была при открытии окна, - от первой свечи окна; сетка, появившаяся при
    // открытом окне, - от самого раннего time_create её уровней за всё время наблюдения (время только уменьшается).
    // Линии, цена которых далеко за диапазоном загруженных свечей (стоп / тейк сетки), не рисуются: график OsEngine
    // учитывает горизонтальные линии в масштабе оси Y и растягивался бы до них.
    public partial class RobotsVpsChartWindow
    {
        private readonly List<LineHorisontal> _gridLines = new List<LineHorisontal>();
        private readonly Dictionary<int, DateTime> _positionCreateTimes = new Dictionary<int, DateTime>();
        private string _paintedGridLinesKey = string.Empty;
        private readonly Dictionary<int, DateTime> _gridStartTimes = new Dictionary<int, DateTime>();
        private bool _gridStartTimesInitialized;

        // запас по цене вокруг диапазона свечей (доля высоты диапазона), в котором линии сетки ещё рисуются
        private const decimal GridLinesPriceMargin = 0.25m;

        // как часто заново отдавать графику неизменившиеся линии сеток, секунд
        private const int GridLinesRepaintSeconds = 15;
        private DateTime _gridLinesSentUtc = DateTime.MinValue;

        private void RememberPositionCreateTime(JsonElement p)
        {
            int number = ReadInt(p, "number");
            DateTime created = ReadDateTime(p, "time_create");

            if (number > 0 && created != DateTime.MinValue)
            {
                _positionCreateTimes[number] = created;
            }
        }

        private async System.Threading.Tasks.Task RefreshChartGridLinesAsync(List<Candle> candles)
        {
            if (_chartMaster == null)
            {
                return;
            }

            try
            {
                JsonElement response = await _client.CallToolAsync("bot_grid_get", new { bot_id = _botId, tab_name = _tabName });

                List<LineHorisontal> lines = new List<LineHorisontal>();
                StringBuilder key = new StringBuilder();

                // список bot_grid_get отдаёт по сетке только номер, тип и режим; линии и StopBy - только запрос с grid_number
                if (response.TryGetProperty("grids", out JsonElement grids) && grids.ValueKind == JsonValueKind.Array)
                {
                    List<int> numbers = new List<int>();

                    foreach (JsonElement grid in grids.EnumerateArray())
                    {
                        if (!string.Equals(ReadString(grid, "regime"), "Off", StringComparison.OrdinalIgnoreCase))
                        {
                            numbers.Add(ReadInt(grid, "number"));
                        }
                    }

                    GetGridLinesPriceRange(candles, out decimal minPrice, out decimal maxPrice);

                    foreach (int number in numbers)
                    {
                        JsonElement full = await _client.CallToolAsync("bot_grid_get",
                            new { bot_id = _botId, tab_name = _tabName, grid_number = number });
                        BuildGridLines(full, lines, key, minPrice, maxPrice);
                    }

                    // номер сетки, которой больше нет, может достаться новой сетке - её начало считаем заново
                    List<int> gone = new List<int>();

                    foreach (int known in _gridStartTimes.Keys)
                    {
                        if (!numbers.Contains(known))
                        {
                            gone.Add(known);
                        }
                    }

                    foreach (int number in gone)
                    {
                        _gridStartTimes.Remove(number);
                    }

                    _gridStartTimesInitialized = true;
                }

                string newKey = key.ToString();

                if (newKey == _paintedGridLinesKey)
                {
                    // Те же линии повторно отдаём графику раз в GridLinesRepaintSeconds: painter OsEngine пропускает
                    // элементы, пришедшие до готовности графика (_isPaint), и сам их потом не перерисовывает - роботы
                    // в терминале обходят это тем, что ставят линии на каждой свече.
                    if (DateTime.UtcNow - _gridLinesSentUtc < TimeSpan.FromSeconds(GridLinesRepaintSeconds))
                    {
                        return;
                    }

                    foreach (LineHorisontal line in _gridLines)
                    {
                        _chartMaster.SetChartElement(line);
                    }

                    _gridLinesSentUtc = DateTime.UtcNow;
                    return;
                }

                // Удаляем только линии, которых больше нет. Линию с тем же именем не удаляем: SetChartElement ниже
                // заменит её сам. Painter OsEngine в одном цикле сначала рисует очередь новых элементов, а потом
                // чистит очередь удалённых по имени - удаление старой линии стёрло бы только что нарисованную новую
                // с тем же именем (линий не было видно, оставались только подписи цен на оси).
                HashSet<string> newNames = new HashSet<string>();

                foreach (LineHorisontal line in lines)
                {
                    newNames.Add(line.UniqName);
                }

                foreach (LineHorisontal old in _gridLines)
                {
                    if (!newNames.Contains(old.UniqName))
                    {
                        _chartMaster.DeleteChartElement(old);
                    }
                }

                _gridLines.Clear();

                foreach (LineHorisontal line in lines)
                {
                    _chartMaster.SetChartElement(line);
                    _gridLines.Add(line);
                }

                _paintedGridLinesKey = newKey;
                _gridLinesSentUtc = DateTime.UtcNow;
            }
            catch
            {
                // линии сеток - необязательная надстройка; сбой не должен ронять обновление свечей и таблиц
            }
        }

        // Диапазон цен, в котором рисуются линии: от минимума до максимума загруженных свечей с запасом.
        // Нет свечей - без ограничения (0 / MaxValue)
        private static void GetGridLinesPriceRange(List<Candle> candles, out decimal minPrice, out decimal maxPrice)
        {
            minPrice = 0;
            maxPrice = decimal.MaxValue;

            if (candles == null || candles.Count == 0)
            {
                return;
            }

            decimal low = decimal.MaxValue;
            decimal high = decimal.MinValue;

            for (int i = 0; i < candles.Count; i++)
            {
                if (candles[i].Low > 0 && candles[i].Low < low)
                {
                    low = candles[i].Low;
                }

                if (candles[i].High > high)
                {
                    high = candles[i].High;
                }
            }

            if (low == decimal.MaxValue || high <= 0 || high < low)
            {
                return;
            }

            decimal margin = (high - low) * GridLinesPriceMargin;

            if (margin <= 0)
            {
                margin = high * 0.01m;
            }

            minPrice = low - margin;
            maxPrice = high + margin;
        }

        // Начало линий сетки (см. комментарий к классу)
        private DateTime GetGridStartTime(int number, DateTime earliestCreate)
        {
            if (!_gridStartTimes.TryGetValue(number, out DateTime start))
            {
                // сетка была при открытии окна (или время создания уровней неизвестно) - от первой свечи окна
                start = !_gridStartTimesInitialized || earliestCreate == DateTime.MaxValue ? DateTime.MinValue : earliestCreate;
            }
            else if (earliestCreate < start)
            {
                start = earliestCreate;
            }

            _gridStartTimes[number] = start;
            return start;
        }

        private void BuildGridLines(JsonElement grid, List<LineHorisontal> target, StringBuilder key, decimal minPrice, decimal maxPrice)
        {
            string regime = ReadString(grid, "regime");

            if (string.Equals(regime, "Off", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            int number = ReadInt(grid, "number");
            DateTime start = DateTime.MaxValue;

            if (grid.TryGetProperty("lines", out JsonElement lines) && lines.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement line in lines.EnumerateArray())
                {
                    if (_positionCreateTimes.TryGetValue(ReadInt(line, "position_num"), out DateTime created) && created < start)
                    {
                        start = created;
                    }
                }

                start = GetGridStartTime(number, start);

                int i = 0;

                foreach (JsonElement line in lines.EnumerateArray())
                {
                    decimal price = ReadDecimal(line, "price_enter");

                    if (price <= 0 || price < minPrice || price > maxPrice)
                    {
                        i++;
                        continue;
                    }

                    bool filled = ReadDecimal(line, "open_volume") > 0;
                    bool buy = string.Equals(ReadString(line, "side"), "Buy", StringComparison.OrdinalIgnoreCase);

                    // цена и состояние уровня - в имени: у существующей серии painter меняет только точки, но не цвет
                    // и стиль, поэтому изменившийся уровень рисуется новой линией, а старая удаляется по своему имени
                    LineHorisontal element = new LineHorisontal("vpsGrid" + number + "_" + i + "_"
                        + price.ToString(CultureInfo.InvariantCulture) + (filled ? "_f" : "_w"), "Prime", false);
                    element.Value = price;
                    element.TimeStart = start;
                    element.TimeEnd = DateTime.MaxValue;

                    if (filled)
                    {
                        element.Color = buy ? Color.LimeGreen : Color.OrangeRed;
                        element.LineWidth = 2;
                        element.LineDashStyle = System.Windows.Forms.DataVisualization.Charting.ChartDashStyle.Solid;
                    }
                    else
                    {
                        element.Color = Color.Gray;
                        element.LineWidth = 1;
                        element.LineDashStyle = System.Windows.Forms.DataVisualization.Charting.ChartDashStyle.Dash;
                    }

                    target.Add(element);
                    key.Append(number).Append(':').Append(i).Append(':')
                        .Append(price.ToString(CultureInfo.InvariantCulture)).Append(':').Append(filled ? '1' : '0').Append(';');
                    i++;
                }
            }

            else
            {
                start = GetGridStartTime(number, DateTime.MaxValue);
            }

            key.Append(number).Append('@').Append(start.Ticks).Append(';');

            if (grid.TryGetProperty("view_settings", out JsonElement view)
                && view.TryGetProperty("stop_by", out JsonElement stopBy)
                && stopBy.ValueKind == JsonValueKind.Object)
            {
                AddGridStopLine(stopBy, "StopGridByPriceUpValue", "vpsGrid" + number + "_up", start, target, key, minPrice, maxPrice);
                AddGridStopLine(stopBy, "StopGridByPriceDownValue", "vpsGrid" + number + "_down", start, target, key, minPrice, maxPrice);
            }
        }

        private static void AddGridStopLine(JsonElement stopBy, string field, string name, DateTime start,
            List<LineHorisontal> target, StringBuilder key, decimal minPrice, decimal maxPrice)
        {
            decimal price = ReadDecimal(stopBy, field);

            // стоп / тейк далеко за диапазоном свечей растянул бы ось Y графика
            if (price <= 0 || price < minPrice || price > maxPrice)
            {
                return;
            }

            LineHorisontal element = new LineHorisontal(name, "Prime", false);
            element.Value = price;
            element.TimeStart = start;
            element.TimeEnd = DateTime.MaxValue;
            element.Color = Color.Orange;
            element.LineWidth = 1;
            element.LineDashStyle = System.Windows.Forms.DataVisualization.Charting.ChartDashStyle.DashDot;

            target.Add(element);
            key.Append(name).Append(':').Append(price.ToString(CultureInfo.InvariantCulture)).Append(';');
        }
    }
}
