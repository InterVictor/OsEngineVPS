/*
 *Your rights to use the code are governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 *Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Nethereum.Signer;
using Nethereum.Util;

namespace OsEngine.Market.Servers.Hyperliquid.Futures
{
    /// <summary>
    /// Подпись торговых действий Hyperliquid (L1 actions): действие кодируется в msgpack (порядок полей важен),
    /// к нему добавляются nonce (8 байт, big-endian) и маркер vault-адреса, всё хешируется keccak256 (connectionId),
    /// затем подписывается EIP-712 «phantom agent»: домен Exchange / версия 1 / chainId 1337, тип Agent(string source, bytes32 connectionId),
    /// source = "a" для mainnet и "b" для testnet.
    /// Эталон: hyperliquid-python-sdk (utils/signing.py), проверка по его тестовым векторам.
    /// </summary>
    public class HyperliquidSigner
    {
        public HyperliquidSigner(string privateKeyHex)
        {
            _key = new EthECKey(privateKeyHex);
            SignerAddress = _key.GetPublicAddress();
        }

        private readonly EthECKey _key;

        /// <summary>
        /// Адрес кошелька, который выводится из приватного ключа (адрес агента при подписи API-кошельком)
        /// </summary>
        public string SignerAddress { get; }

        /// <summary>
        /// Подпись действия. action — упорядоченный объект HlMap (порядок ключей обязан совпадать с порядком в ответе документации).
        /// Возвращает r, s (hex с префиксом 0x, по 32 байта) и v (27 или 28).
        /// </summary>
        public HyperliquidSignature SignL1Action(object action, long nonce, bool isMainnet, string vaultAddress = null, long? expiresAfter = null)
        {
            byte[] connectionId = ActionHash(action, nonce, vaultAddress, expiresAfter);
            byte[] digest = BuildDigest(connectionId, isMainnet);

            EthECDSASignature signature = _key.SignAndCalculateV(digest);

            HyperliquidSignature result = new HyperliquidSignature();
            result.R = "0x" + ToHex32(signature.R);
            result.S = "0x" + ToHex32(signature.S);
            result.V = signature.V[0];
            return result;
        }

        public static byte[] ActionHash(object action, long nonce, string vaultAddress, long? expiresAfter)
        {
            List<byte> data = new List<byte>();
            data.AddRange(HlMsgPack.Pack(action));
            data.AddRange(ToBigEndian8(nonce));

            if (string.IsNullOrEmpty(vaultAddress))
            {
                data.Add(0x00);
            }
            else
            {
                data.Add(0x01);
                data.AddRange(HexToBytes(vaultAddress));
            }

            if (expiresAfter != null)
            {
                data.Add(0x00);
                data.AddRange(ToBigEndian8(expiresAfter.Value));
            }

            return Sha3Keccack.Current.CalculateHash(data.ToArray());
        }

        public static byte[] BuildDigest(byte[] connectionId, bool isMainnet)
        {
            Sha3Keccack keccak = Sha3Keccack.Current;

            byte[] domainTypeHash = keccak.CalculateHash(
                Encoding.UTF8.GetBytes("EIP712Domain(string name,string version,uint256 chainId,address verifyingContract)"));
            byte[] nameHash = keccak.CalculateHash(Encoding.UTF8.GetBytes("Exchange"));
            byte[] versionHash = keccak.CalculateHash(Encoding.UTF8.GetBytes("1"));
            byte[] chainId = Pad32(ToBigEndian8(1337));
            byte[] verifyingContract = new byte[32];

            byte[] domainSeparator = keccak.CalculateHash(
                domainTypeHash.Concat(nameHash).Concat(versionHash).Concat(chainId).Concat(verifyingContract).ToArray());

            byte[] agentTypeHash = keccak.CalculateHash(Encoding.UTF8.GetBytes("Agent(string source,bytes32 connectionId)"));
            byte[] sourceHash = keccak.CalculateHash(Encoding.UTF8.GetBytes(isMainnet ? "a" : "b"));
            byte[] structHash = keccak.CalculateHash(agentTypeHash.Concat(sourceHash).Concat(connectionId).ToArray());

            byte[] prefix = new byte[] { 0x19, 0x01 };
            return keccak.CalculateHash(prefix.Concat(domainSeparator).Concat(structHash).ToArray());
        }

        private static byte[] ToBigEndian8(long value)
        {
            byte[] bytes = BitConverter.GetBytes(value);

            if (BitConverter.IsLittleEndian)
            {
                Array.Reverse(bytes);
            }

            return bytes;
        }

        private static byte[] Pad32(byte[] value)
        {
            byte[] result = new byte[32];
            Buffer.BlockCopy(value, 0, result, 32 - value.Length, value.Length);
            return result;
        }

        private static string ToHex32(byte[] raw)
        {
            // R и S могут прийти короче 32 байт (ведущие нули отрезаны) или с лишним нулевым байтом знака
            if (raw.Length > 32)
            {
                raw = raw.Skip(raw.Length - 32).ToArray();
            }

            return BitConverter.ToString(Pad32(raw)).Replace("-", "").ToLowerInvariant();
        }

        private static byte[] HexToBytes(string hex)
        {
            if (hex.StartsWith("0x") || hex.StartsWith("0X"))
            {
                hex = hex.Substring(2);
            }

            byte[] result = new byte[hex.Length / 2];

            for (int i = 0; i < result.Length; i++)
            {
                result[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }

            return result;
        }
    }

    public class HyperliquidSignature
    {
        public string R;
        public string S;
        public int V;
    }

    /// <summary>
    /// Упорядоченный словарь для msgpack: порядок добавления ключей сохраняется (от него зависит подпись)
    /// </summary>
    public class HlMap
    {
        public List<KeyValuePair<string, object>> Items = new List<KeyValuePair<string, object>>();

        public HlMap Add(string key, object value)
        {
            Items.Add(new KeyValuePair<string, object>(key, value));
            return this;
        }
    }

    /// <summary>
    /// Минимальный msgpack-писатель под действия Hyperliquid: map (HlMap), array (List), str, bool, целые, nil.
    /// Целые пишутся самым коротким форматом, как msgpack-python.
    /// </summary>
    public static class HlMsgPack
    {
        public static byte[] Pack(object value)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                Write(stream, value);
                return stream.ToArray();
            }
        }

        private static void Write(MemoryStream s, object value)
        {
            if (value == null)
            {
                s.WriteByte(0xc0);
            }
            else if (value is bool boolValue)
            {
                s.WriteByte(boolValue ? (byte)0xc3 : (byte)0xc2);
            }
            else if (value is string stringValue)
            {
                WriteString(s, stringValue);
            }
            else if (value is HlMap map)
            {
                WriteHeader(s, map.Items.Count, 0x80, 0xde, 0xdf);

                for (int i = 0; i < map.Items.Count; i++)
                {
                    WriteString(s, map.Items[i].Key);
                    Write(s, map.Items[i].Value);
                }
            }
            else if (value is System.Collections.IList list)
            {
                WriteHeader(s, list.Count, 0x90, 0xdc, 0xdd);

                for (int i = 0; i < list.Count; i++)
                {
                    Write(s, list[i]);
                }
            }
            else if (value is int || value is long || value is uint || value is ulong || value is short || value is byte)
            {
                WriteInteger(s, Convert.ToInt64(value));
            }
            else
            {
                throw new ArgumentException("msgpack: unsupported type " + value.GetType().Name);
            }
        }

        private static void WriteHeader(MemoryStream s, int count, byte fixBase, byte code16, byte code32)
        {
            if (count < 16)
            {
                s.WriteByte((byte)(fixBase | count));
            }
            else if (count < 65536)
            {
                s.WriteByte(code16);
                s.WriteByte((byte)(count >> 8));
                s.WriteByte((byte)count);
            }
            else
            {
                s.WriteByte(code32);
                s.WriteByte((byte)(count >> 24));
                s.WriteByte((byte)(count >> 16));
                s.WriteByte((byte)(count >> 8));
                s.WriteByte((byte)count);
            }
        }

        private static void WriteString(MemoryStream s, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);

            if (bytes.Length < 32)
            {
                s.WriteByte((byte)(0xa0 | bytes.Length));
            }
            else if (bytes.Length < 256)
            {
                s.WriteByte(0xd9);
                s.WriteByte((byte)bytes.Length);
            }
            else if (bytes.Length < 65536)
            {
                s.WriteByte(0xda);
                s.WriteByte((byte)(bytes.Length >> 8));
                s.WriteByte((byte)bytes.Length);
            }
            else
            {
                s.WriteByte(0xdb);
                s.WriteByte((byte)(bytes.Length >> 24));
                s.WriteByte((byte)(bytes.Length >> 16));
                s.WriteByte((byte)(bytes.Length >> 8));
                s.WriteByte((byte)bytes.Length);
            }

            s.Write(bytes, 0, bytes.Length);
        }

        private static void WriteInteger(MemoryStream s, long value)
        {
            if (value >= 0)
            {
                if (value < 128)
                {
                    s.WriteByte((byte)value);
                }
                else if (value < 256)
                {
                    s.WriteByte(0xcc);
                    s.WriteByte((byte)value);
                }
                else if (value < 65536)
                {
                    s.WriteByte(0xcd);
                    s.WriteByte((byte)(value >> 8));
                    s.WriteByte((byte)value);
                }
                else if (value < 4294967296L)
                {
                    s.WriteByte(0xce);
                    for (int shift = 24; shift >= 0; shift -= 8)
                    {
                        s.WriteByte((byte)(value >> shift));
                    }
                }
                else
                {
                    s.WriteByte(0xcf);
                    for (int shift = 56; shift >= 0; shift -= 8)
                    {
                        s.WriteByte((byte)(value >> shift));
                    }
                }
            }
            else
            {
                if (value >= -32)
                {
                    s.WriteByte((byte)value);
                }
                else if (value >= -128)
                {
                    s.WriteByte(0xd0);
                    s.WriteByte((byte)value);
                }
                else if (value >= -32768)
                {
                    s.WriteByte(0xd1);
                    s.WriteByte((byte)(value >> 8));
                    s.WriteByte((byte)value);
                }
                else if (value >= -2147483648L)
                {
                    s.WriteByte(0xd2);
                    for (int shift = 24; shift >= 0; shift -= 8)
                    {
                        s.WriteByte((byte)(value >> shift));
                    }
                }
                else
                {
                    s.WriteByte(0xd3);
                    for (int shift = 56; shift >= 0; shift -= 8)
                    {
                        s.WriteByte((byte)(value >> shift));
                    }
                }
            }
        }
    }
}
