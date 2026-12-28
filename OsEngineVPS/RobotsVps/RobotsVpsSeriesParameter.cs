using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace OsEngine.OsTrader.Gui.RobotsVps
{
    /// <summary>
    /// One candle builder parameter of a data connection or screener tab on the VPS (candle_series_parameters of the MCP API),
    /// shared by the data settings window and the screener settings window.
    /// </summary>
    internal sealed class RemoteSeriesParameter
    {
        public string SysName;
        public string Label;
        public string Type;
        public object Value;
        public List<string> Values = new List<string>();

        public static RemoteSeriesParameter FromJson(JsonElement item)
        {
            if (!item.TryGetProperty("sys_name", out JsonElement name)) return null;
            JsonElement value = item.TryGetProperty("value", out JsonElement raw) ? raw : default;
            List<string> choices = new List<string>();
            if (item.TryGetProperty("values", out JsonElement options) && options.ValueKind == JsonValueKind.Array)
                foreach (JsonElement option in options.EnumerateArray()) if (option.ValueKind == JsonValueKind.String) choices.Add(option.GetString());
            return new RemoteSeriesParameter
            {
                SysName = name.GetString(), Label = GetText(item, "label"), Type = GetText(item, "type"),
                Value = value.ValueKind == JsonValueKind.True ? (object)true : value.ValueKind == JsonValueKind.False ? false
                    : value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : value.ValueKind == JsonValueKind.String ? value.GetString() : null,
                Values = choices
            };
        }

        public object ConvertValue(object value)
        {
            if (Type == "Int") return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            if (Type == "Decimal")
            {
                string text = value.ToString();
                if (decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal invariantValue)) return invariantValue;
                if (decimal.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out decimal localValue)) return localValue;
                throw new FormatException("Invalid decimal value: " + text);
            }
            if (Type == "Bool") return Convert.ToBoolean(value, CultureInfo.InvariantCulture);
            return value.ToString();
        }

        private static string GetText(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value)) return string.Empty;
            return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        }
    }
}
