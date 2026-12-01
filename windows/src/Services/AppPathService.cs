using System;
using System.IO;

namespace VoxIA.Services
{
    public static class AppPathService
    {
        private static string _dataDirectory;
        private static bool _isPortableMode;

        static AppPathService()
        {
            InitializePaths();
        }

        public static bool IsPortableMode
        {
            get { return _isPortableMode; }
        }

        public static string DataDirectory
        {
            get { return _dataDirectory; }
        }

        public static string AudioQueueDirectory
        {
            get { return Path.Combine(_dataDirectory, "audio_queue"); }
        }

        public static string LogsDirectory
        {
            get { return Path.Combine(_dataDirectory, "logs"); }
        }

        public static string SettingsFilePath
        {
            get { return Path.Combine(_dataDirectory, "settings.json"); }
        }

        public static string QueueFilePath
        {
            get { return Path.Combine(_dataDirectory, "queue.json"); }
        }

        public static string HistoryFilePath
        {
            get { return Path.Combine(_dataDirectory, "history.json"); }
        }

        /// <summary>Histórico cifrado (formato portátil; as versões anteriores usavam DPAPI). O history.json em texto puro é das versões antigas.</summary>
        public static string ProtectedHistoryFilePath
        {
            get { return Path.Combine(_dataDirectory, "history.dat"); }
        }

        public static string DictionaryFilePath
        {
            get { return Path.Combine(_dataDirectory, "dictionary.json"); }
        }

        public static string CredentialsFilePath
        {
            get { return Path.Combine(_dataDirectory, "credentials.dat"); }
        }

        /// <summary>Chave da Groq cifrada no formato portátil (abre em qualquer computador).</summary>
        public static string ApiKeyDataFilePath
        {
            get { return Path.Combine(_dataDirectory, "api_key.dat"); }
        }

        /// <summary>Chave protegida pelo Windows (DPAPI) das versões anteriores; convertida e apagada.</summary>
        public static string ProtectedApiKeyFilePath
        {
            get { return Path.Combine(_dataDirectory, "api_key.dpapi"); }
        }

        /// <summary>Chave em texto puro das versões antigas; só é lida para migrar e depois apagada.</summary>
        public static string ApiKeyFilePath
        {
            get { return Path.Combine(_dataDirectory, "api_key.txt"); }
        }

        /// <summary>
        /// Os dados ficam SEMPRE na pasta "data" ao lado do VoxIA.exe (ex.: a pasta compartilhada na
        /// intranet). Nada é gravado no perfil do Windows, para que qualquer computador que abra o
        /// VoxIA pela mesma pasta use a mesma chave, o mesmo prompt e as mesmas configurações.
        /// Se uma versão antiga deixou dados em %APPDATA%\VoxIA (opção "modo não portátil"), eles são
        /// trazidos para a pasta "data" uma única vez.
        /// </summary>
        public static void InitializePaths()
        {
            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            _isPortableMode = true;
            _dataDirectory = Path.Combine(appDir, "data");

            EnsureDirectoriesExist();

            string nonPortableMarkerFile = Path.Combine(appDir, "non_portable.txt");
            bool hadNonPortableMarker = File.Exists(nonPortableMarkerFile);
            MigrateFromWindowsProfile(hadNonPortableMarker);
            if (hadNonPortableMarker)
            {
                try { File.Delete(nonPortableMarkerFile); } catch { }
            }

            string portableMarkerFile = Path.Combine(appDir, "portable.txt");
            try
            {
                if (!File.Exists(portableMarkerFile))
                    File.WriteAllText(portableMarkerFile, "VoxIA Portable Mode Marker");
            }
            catch { }
        }

        /// <summary>Mantido por compatibilidade: o VoxIA agora é sempre portátil.</summary>
        public static void EnablePortableMode(bool enable)
        {
            InitializePaths();
        }

        /// <summary>
        /// Copia para a pasta "data" os arquivos que versões antigas gravaram em %APPDATA%\VoxIA.
        /// Com o marcador non_portable.txt, os dados do perfil eram os que estavam em uso e têm
        /// prioridade; sem ele, só preenchem o que estiver faltando na pasta "data".
        /// </summary>
        private static void MigrateFromWindowsProfile(bool profileWasActive)
        {
            try
            {
                string legacyDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VoxIA");
                if (!Directory.Exists(legacyDir)) return;
                if (string.Equals(Path.GetFullPath(legacyDir).TrimEnd('\\'), Path.GetFullPath(_dataDirectory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;

                string[] names = { "settings.json", "api_key.dat", "api_key.dpapi", "api_key.txt", "credentials.dat",
                                   "dictionary.json", "history.dat", "history.json" };
                int copied = 0;
                foreach (string name in names)
                {
                    string src = Path.Combine(legacyDir, name);
                    if (!File.Exists(src)) continue;
                    string dst = Path.Combine(_dataDirectory, name);
                    if (File.Exists(dst) && !profileWasActive) continue;
                    try { File.Copy(src, dst, true); copied++; } catch { }
                }

                // Tira os dados do perfil do Windows: a pasta é renomeada (não apagada) para não perder nada.
                string backup = legacyDir + ".migrado_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                try { Directory.Move(legacyDir, backup); } catch { }

                if (copied > 0)
                    Logger.LogInfo(string.Format("Moved {0} file(s) from %APPDATA%\\VoxIA to the app data folder.", copied));
            }
            catch { }
        }

        public static void EnsureDirectoriesExist()
        {
            if (!Directory.Exists(_dataDirectory))
                Directory.CreateDirectory(_dataDirectory);

            if (!Directory.Exists(AudioQueueDirectory))
                Directory.CreateDirectory(AudioQueueDirectory);

            if (!Directory.Exists(LogsDirectory))
                Directory.CreateDirectory(LogsDirectory);
        }
    }
}
