using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace VoxIA.Services
{
    /// <summary>
    /// Cifra a chave e o histórico de um jeito que viaja junto com a pasta do VoxIA: abre em qualquer
    /// computador, para o app continuar portátil (pendrive, pasta na rede, outro PC).
    /// Não depende do usuário nem do computador, então protege contra leitura casual do arquivo, mas
    /// quem tiver a pasta "data" tem acesso à chave. Por isso a pasta "data" não deve ser compartilhada.
    /// Arquivos gravados pelas versões antigas (DPAPI, só abrem no PC de origem) continuam sendo lidos
    /// e são regravados neste formato.
    /// </summary>
    public static class PortableProtector
    {
        // Cabeçalho "VXP1" identifica o formato portátil.
        private static readonly byte[] Magic = new byte[] { 0x56, 0x58, 0x50, 0x31 };

        private static readonly byte[] Key = DeriveKey();

        private static byte[] DeriveKey()
        {
            using (var sha = SHA256.Create())
            {
                return sha.ComputeHash(Encoding.UTF8.GetBytes("VoxIA_Portable_Storage_Key_2026"));
            }
        }

        public static bool IsPortableFormat(byte[] data)
        {
            if (data == null || data.Length < Magic.Length + 16) return false;
            for (int i = 0; i < Magic.Length; i++)
            {
                if (data[i] != Magic[i]) return false;
            }
            return true;
        }

        public static byte[] Protect(byte[] plain)
        {
            using (var aes = Aes.Create())
            {
                aes.Key = Key;
                aes.GenerateIV();
                using (var ms = new MemoryStream())
                {
                    ms.Write(Magic, 0, Magic.Length);
                    ms.Write(aes.IV, 0, aes.IV.Length);
                    using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                    {
                        cs.Write(plain, 0, plain.Length);
                        cs.FlushFinalBlock();
                    }
                    return ms.ToArray();
                }
            }
        }

        /// <summary>
        /// Abre um arquivo no formato portátil ou, se for de uma versão antiga, protegido pelo Windows (DPAPI).
        /// O DPAPI só funciona no computador e usuário que gravaram; fora dele lança exceção.
        /// </summary>
        public static byte[] Unprotect(byte[] data, byte[] legacyDpapiEntropy)
        {
            if (IsPortableFormat(data))
            {
                using (var aes = Aes.Create())
                {
                    aes.Key = Key;
                    byte[] iv = new byte[16];
                    Buffer.BlockCopy(data, Magic.Length, iv, 0, iv.Length);
                    aes.IV = iv;
                    int offset = Magic.Length + iv.Length;
                    using (var ms = new MemoryStream())
                    {
                        using (var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
                        {
                            cs.Write(data, offset, data.Length - offset);
                            cs.FlushFinalBlock();
                        }
                        return ms.ToArray();
                    }
                }
            }

            return ProtectedData.Unprotect(data, legacyDpapiEntropy, DataProtectionScope.CurrentUser);
        }
    }
}
