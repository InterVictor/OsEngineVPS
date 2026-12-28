/*
 *Your rights to use the code are governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 *Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

using System;
using System.Linq;
using System.Text;
using Nethereum.Signer;
using Nethereum.Util;

namespace OsEngine.Market.Servers.Aster.Futures
{
    /// <summary>
    /// Подпись запросов Aster API V3: EIP-712, домен AsterSignTransaction (version 1, chainId 1666),
    /// тип Message(string msg), где msg — url-кодированная строка параметров запроса.
    /// Возвращает 65 байт r||s||v в hex с префиксом 0x (v = 27 или 28).
    /// </summary>
    public class AsterSigner
    {
        public const long ChainIdMainnet = 1666;

        public const long ChainIdTestnet = 714;

        public AsterSigner(string privateKeyHex, long chainId = ChainIdMainnet)
        {
            _chainId = chainId;
            _key = new EthECKey(privateKeyHex);
            SignerAddress = _key.GetPublicAddress();
        }

        private readonly EthECKey _key;

        private readonly long _chainId;

        /// <summary>
        /// Адрес API-кошелька, который выводится из приватного ключа (должен совпадать с параметром signer)
        /// </summary>
        public string SignerAddress { get; }

        public string Sign(string message)
        {
            byte[] digest = BuildDigest(message, _chainId);
            EthECDSASignature signature = _key.SignAndCalculateV(digest);
            return EthECDSASignature.CreateStringSignature(signature);
        }

        public static byte[] BuildDigest(string message, long chainIdValue = ChainIdMainnet)
        {
            Sha3Keccack keccak = Sha3Keccack.Current;

            byte[] domainTypeHash = keccak.CalculateHash(
                Encoding.UTF8.GetBytes("EIP712Domain(string name,string version,uint256 chainId,address verifyingContract)"));
            byte[] nameHash = keccak.CalculateHash(Encoding.UTF8.GetBytes("AsterSignTransaction"));
            byte[] versionHash = keccak.CalculateHash(Encoding.UTF8.GetBytes("1"));
            byte[] chainId = Pad32(BitConverter.GetBytes(chainIdValue).Reverse().ToArray());
            byte[] verifyingContract = new byte[32];

            byte[] domainSeparator = keccak.CalculateHash(
                domainTypeHash.Concat(nameHash).Concat(versionHash).Concat(chainId).Concat(verifyingContract).ToArray());

            byte[] messageTypeHash = keccak.CalculateHash(Encoding.UTF8.GetBytes("Message(string msg)"));
            byte[] msgHash = keccak.CalculateHash(Encoding.UTF8.GetBytes(message));
            byte[] structHash = keccak.CalculateHash(messageTypeHash.Concat(msgHash).ToArray());

            byte[] prefix = new byte[] { 0x19, 0x01 };
            return keccak.CalculateHash(prefix.Concat(domainSeparator).Concat(structHash).ToArray());
        }

        private static byte[] Pad32(byte[] value)
        {
            byte[] result = new byte[32];
            Buffer.BlockCopy(value, 0, result, 32 - value.Length, value.Length);
            return result;
        }
    }
}
