using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace VoxIA.Services
{
    /// <summary>
    /// Guarda a chave da Groq cifrada dentro da pasta de dados do VoxIA (api_key.dat), num formato que
    /// abre em qualquer computador: copiar ou abrir a pasta em outro PC leva a chave junto.
    /// A chave gravada pelas versões anteriores (api_key.dpapi, presa ao PC de origem) é convertida
    /// na primeira vez que o app abre nesse PC.
    /// </summary>
    public static class SecureCredentialService
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("VoxIA_Secure_Entropy_2026");
        private static readonly object _lock = new object();
        private static string _cachedKey;
        // Data do api_key.dat quando a chave foi lida/gravada; se outro computador trocar a chave na
        // pasta compartilhada, a data muda e a chave é relida (não fica a chave antiga na memória).
        private static DateTime _cachedKeyFileTimeUtc = DateTime.MinValue;

        private static DateTime KeyFileTimeUtc()
        {
            try
            {
                string path = AppPathService.ApiKeyDataFilePath;
                return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            }
            catch { return _cachedKeyFileTimeUtc; }
        }

        // Chave e IV fixos da versão antiga do credentials.dat. Usados só para migrar e apagar esse arquivo.
        private static readonly byte[] LegacyCryptoKey = new byte[] {
            0x56, 0x6F, 0x78, 0x49, 0x41, 0x5F, 0x53, 0x65,
            0x63, 0x75, 0x72, 0x65, 0x5F, 0x32, 0x30, 0x32,
            0x36, 0x5F, 0x47, 0x72, 0x6F, 0x71, 0x5F, 0x56,
            0x61, 0x75, 0x6C, 0x74, 0x5F, 0x4B, 0x65, 0x79
        };

        private static readonly byte[] LegacyCryptoIv = new byte[] {
            0x56, 0x6F, 0x78, 0x49, 0x41, 0x5F, 0x49, 0x56,
            0x5F, 0x32, 0x30, 0x32, 0x36, 0x5F, 0x30, 0x31
        };

        public static void SaveApiKey(string apiKey)
        {
            string cleanKey = !string.IsNullOrEmpty(apiKey) ? apiKey.Trim() : string.Empty;

            lock (_lock)
            {
                try
                {
                    string path = AppPathService.ApiKeyDataFilePath;
                    if (cleanKey.Length > 0)
                    {
                        WriteAtomically(path, PortableProtector.Protect(Encoding.UTF8.GetBytes(cleanKey)));
                    }
                    else if (File.Exists(path))
                    {
                        File.Delete(path);
                    }

                    _cachedKey = cleanKey;
                    _cachedKeyFileTimeUtc = KeyFileTimeUtc();
                    DeleteLegacyCopies();
                    Logger.LogInfo("Groq API key saved in the app data folder (portable).");
                }
                catch (Exception ex)
                {
                    Logger.LogError("Failed to save Groq API key", ex);
                }
            }
        }

        public static string GetApiKey()
        {
            lock (_lock)
            {
                DateTime fileTime = KeyFileTimeUtc();
                if (_cachedKey != null && fileTime == _cachedKeyFileTimeUtc) return _cachedKey;
                _cachedKey = null;
                _cachedKeyFileTimeUtc = fileTime;

                string path = AppPathService.ApiKeyDataFilePath;
                if (File.Exists(path))
                {
                    try
                    {
                        byte[] raw = PortableProtector.Unprotect(File.ReadAllBytes(path), Entropy);
                        string key = Encoding.UTF8.GetString(raw).Trim();
                        if (key.Length > 0)
                        {
                            _cachedKey = key;
                            return _cachedKey;
                        }
                    }
                    catch (Exception ex)
                    {
                        // Ex.: a pasta da rede oscilou. Não memoriza "sem chave": tenta ler de novo na próxima vez.
                        _cachedKeyFileTimeUtc = DateTime.MinValue;
                        Logger.LogError("Saved Groq API key (api_key.dat) could not be read", ex);
                    }
                }

                // Versão anterior: api_key.dpapi, que só abre no computador e usuário que a gravaram.
                string dpapiPath = AppPathService.ProtectedApiKeyFilePath;
                if (File.Exists(dpapiPath))
                {
                    try
                    {
                        byte[] raw = ProtectedData.Unprotect(File.ReadAllBytes(dpapiPath), Entropy, DataProtectionScope.CurrentUser);
                        string key = Encoding.UTF8.GetString(raw).Trim();
                        if (key.Length > 0)
                        {
                            SaveApiKey(key); // lock reentrante: mesma thread; grava api_key.dat e apaga o .dpapi
                            Logger.LogInfo("Groq API key converted from DPAPI to the portable format.");
                            return key;
                        }
                    }
                    catch (Exception ex)
                    {
                        // Pasta vinda de outro PC com a versão antiga: o arquivo fica, para ser convertido lá.
                        Logger.LogError("Old DPAPI Groq API key could not be unlocked on this computer; open VoxIA once on the original PC to convert it", ex);
                    }
                }

                string legacyKey = ReadLegacyKey();
                if (!string.IsNullOrEmpty(legacyKey))
                {
                    SaveApiKey(legacyKey); // lock reentrante: mesma thread
                    Logger.LogInfo("Groq API key migrated from the old unprotected storage.");
                    return legacyKey;
                }

                _cachedKey = string.Empty;
                return _cachedKey;
            }
        }

        /// <summary>Lê a chave das versões antigas: settings.json, api_key.txt ou credentials.dat.</summary>
        private static string ReadLegacyKey()
        {
            if (!string.IsNullOrWhiteSpace(SettingsService.LegacyApiKey))
                return SettingsService.LegacyApiKey.Trim();

            string plainPath = AppPathService.ApiKeyFilePath;
            if (File.Exists(plainPath))
            {
                try
                {
                    string key = File.ReadAllText(plainPath);
                    if (!string.IsNullOrWhiteSpace(key)) return key.Trim();
                }
                catch { }
            }

            if (File.Exists(AppPathService.CredentialsFilePath))
            {
                try
                {
                    byte[] raw = DecryptLegacyBytes(File.ReadAllBytes(AppPathService.CredentialsFilePath));
                    if (raw != null)
                    {
                        string key = Encoding.UTF8.GetString(raw);
                        if (!string.IsNullOrWhiteSpace(key)) return key.Trim();
                    }
                }
                catch (Exception ex)
                {
                    Logger.LogError("Failed to migrate legacy credentials.dat", ex);
                }
            }

            return string.Empty;
        }

        private static void WriteAtomically(string path, byte[] data)
        {
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        /// <summary>Apaga as cópias da chave deixadas pelas versões antigas.</summary>
        private static void DeleteLegacyCopies()
        {
            try { if (File.Exists(AppPathService.ProtectedApiKeyFilePath)) File.Delete(AppPathService.ProtectedApiKeyFilePath); } catch { }
            try { if (File.Exists(AppPathService.ApiKeyFilePath)) File.Delete(AppPathService.ApiKeyFilePath); } catch { }
            try { if (File.Exists(AppPathService.CredentialsFilePath)) File.Delete(AppPathService.CredentialsFilePath); } catch { }

            if (SettingsService.LegacyApiKey != null)
            {
                // Regrava o settings.json, que deixa de ter o campo ApiKey.
                SettingsService.LegacyApiKey = null;
                SettingsService.Save();
            }
        }

        private static byte[] DecryptLegacyBytes(byte[] cipher)
        {
            try
            {
                using (var aes = Aes.Create())
                {
                    aes.Key = LegacyCryptoKey;
                    aes.IV = LegacyCryptoIv;
                    using (var ms = new MemoryStream())
                    {
                        using (var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
                        {
                            cs.Write(cipher, 0, cipher.Length);
                            cs.FlushFinalBlock();
                        }
                        return ms.ToArray();
                    }
                }
            }
            catch
            {
                try
                {
                    return ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
                }
                catch
                {
                    return null;
                }
            }
        }
    }
}
