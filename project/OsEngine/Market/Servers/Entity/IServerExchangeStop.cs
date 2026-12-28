using System.Collections.Generic;
using OsEngine.Entity;

namespace OsEngine.Market.Servers.Entity
{
    /// <summary>
    /// optional interface of a server realization that can keep an emergency stop-market order ON THE EXCHANGE which closes the
    /// whole position of a security (reduce-only / close-position). It is an insurance for the case when the terminal hangs or
    /// loses connection: the order is not attached to terminal positions, its fill is not tracked by the journal.
    /// необязательный интерфейс реализации сервера: аварийный стоп-маркет НА БИРЖЕ, закрывающий всю позицию по инструменту
    /// (reduce-only / close-position). Страховка на случай зависания терминала или обрыва связи: заявка не привязана к позициям
    /// терминала, её исполнение журнал не отслеживает.
    /// </summary>
    public interface IServerExchangeStop
    {
        /// <summary>
        /// place a stop-market that closes the position of positionDirection when the last price reaches triggerPrice.
        /// volume is a cap for exchanges that need a size (Hyperliquid); the others close the whole position.
        /// clientId - our tag (latin letters and digits only, up to 15 chars: OKX and Hyperliquid limits), used to recognize our orders. Returns false and a reason in message
        /// поставить стоп-маркет, закрывающий позицию направления positionDirection при достижении ценой triggerPrice.
        /// volume - потолок объёма для бирж, которым нужен размер (Hyperliquid); остальные закрывают всю позицию.
        /// clientId - наша метка (только латиница и цифры, до 15 символов: ограничения OKX и Hyperliquid), по ней узнаём свои заявки
        /// </summary>
        bool PlaceExchangeStop(string securityNameCode, Side positionDirection, decimal triggerPrice, decimal volume,
            string clientId, out string exchangeId, out string message);

        /// <summary>
        /// cancel the stop by the id returned from PlaceExchangeStop or GetExchangeStops. An order that is already gone counts as success
        /// снять стоп по номеру из PlaceExchangeStop или GetExchangeStops. Если заявки уже нет - тоже успех
        /// </summary>
        bool CancelExchangeStop(string securityNameCode, string exchangeId, out string message);

        /// <summary>
        /// active (not triggered) close stops of the account. securityNameCode null or empty - all securities.
        /// Returns null if the request failed (reason in message)
        /// активные (не сработавшие) закрывающие стопы счёта. securityNameCode null или пусто - все инструменты.
        /// null, если запрос не удался (причина в message)
        /// </summary>
        List<ExchangeStopOrder> GetExchangeStops(string securityNameCode, out string message);
    }

    /// <summary>
    /// stop-market order on the exchange as GetExchangeStops reports it
    /// стоп-маркет на бирже по данным GetExchangeStops
    /// </summary>
    public class ExchangeStopOrder
    {
        public string ExchangeId;

        public string ClientId;

        public string SecurityNameCode;

        /// <summary>
        /// direction of the position the stop closes (Sell stop closes a Buy position)
        /// направление позиции, которую закрывает стоп (стоп на продажу закрывает Buy)
        /// </summary>
        public Side PositionDirection;

        public decimal TriggerPrice;

        public decimal Volume;

        /// <summary>
        /// number from an exchange answer; null, empty or bad text gives 0
        /// число из ответа биржи; null, пусто или мусор - 0
        /// </summary>
        public static decimal ParseDecimal(string value)
        {
            decimal result;

            if (string.IsNullOrEmpty(value) == false
                && decimal.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result))
            {
                return result;
            }

            return 0;
        }
    }
}
