using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace VoxIA.Services
{
    public class DictationHistoryItem
    {
        public string Id { get; set; }
        public DateTime Timestamp { get; set; }
        public double DurationSeconds { get; set; }
        public string RawTranscript { get; set; }
        public string FinalText { get; set; }
        public string TargetProcess { get; set; }
        public int WordCount { get; set; }
    }

    /// <summary>
    /// Histórico de ditados, gravado cifrado na pasta de dados (formato portátil, abre em qualquer PC;
    /// o history.dat das versões anteriores, em DPAPI, é convertido) e apagado depois do prazo escolhido
    /// nas configurações (HistoryRetentionDays).
    /// </summary>
    public static class HistoryRepository
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("VoxIA_History_Entropy_2026");
        private static List<DictationHistoryItem> _history = new List<DictationHistoryItem>();
        private static readonly object _lock = new object();

        // A pasta pode estar aberta em mais de um computador ao mesmo tempo: antes de ler ou mudar,
        // relê o arquivo se outro PC o gravou, para não apagar o que foi feito lá.
        private static DateTime _fileTimeUtc = DateTime.MinValue;

        private static DateTime FileTimeUtc()
        {
            try
            {
                string path = AppPathService.ProtectedHistoryFilePath;
                return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            }
            catch { return _fileTimeUtc; }
        }

        private static void ReloadIfChanged()
        {
            if (FileTimeUtc() != _fileTimeUtc) Load();
        }

        static HistoryRepository()
        {
            Load();
        }

        public static List<DictationHistoryItem> GetAll()
        {
            lock (_lock)
            {
                ReloadIfChanged();
                ApplyRetention();
                return _history.OrderByDescending(h => h.Timestamp).ToList();
            }
        }

        public static void AddRecord(string rawText, string finalText, double durationSec, string targetProcess)
        {
            if (string.IsNullOrEmpty(finalText)) return;
            if (SettingsService.Current.HistoryRetentionDays == 0) return;

            int wordCount = finalText.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).Length;

            var item = new DictationHistoryItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Timestamp = DateTime.Now,
                DurationSeconds = Math.Round(durationSec, 1),
                RawTranscript = rawText,
                FinalText = finalText,
                TargetProcess = targetProcess,
                WordCount = wordCount
            };

            lock (_lock)
            {
                ReloadIfChanged();
                _history.Add(item);
                // Keep history capped at 1000 items to avoid bloating
                if (_history.Count > 1000)
                {
                    _history = _history.OrderByDescending(h => h.Timestamp).Take(1000).ToList();
                }
                ApplyRetention();
                Save();
            }
        }

        public static void ClearAll()
        {
            lock (_lock)
            {
                ReloadIfChanged();
                _history.Clear();
                Save();
            }
        }

        /// <summary>Apaga os ditados mais antigos que o prazo configurado (ou todos, se o histórico estiver desligado).</summary>
        public static void ApplyRetention()
        {
            lock (_lock)
            {
                ReloadIfChanged();
                int days = SettingsService.Current.HistoryRetentionDays;
                if (days < 0) return;

                DateTime cutoff = days == 0 ? DateTime.MaxValue : DateTime.Now.AddDays(-days);
                int removed = _history.RemoveAll(h => h.Timestamp < cutoff);
                if (removed > 0)
                {
                    Logger.LogInfo(string.Format("History retention removed {0} old dictation(s).", removed));
                    Save();
                }
            }
        }

        private static void Load()
        {
            lock (_lock)
            {
                _fileTimeUtc = FileTimeUtc();
                try
                {
                    var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                    if (File.Exists(AppPathService.ProtectedHistoryFilePath))
                    {
                        byte[] stored = File.ReadAllBytes(AppPathService.ProtectedHistoryFilePath);
                        byte[] raw = PortableProtector.Unprotect(stored, Entropy);
                        _history = serializer.Deserialize<List<DictationHistoryItem>>(Encoding.UTF8.GetString(raw)) ?? new List<DictationHistoryItem>();
                        if (!PortableProtector.IsPortableFormat(stored))
                        {
                            Save(); // converte o history.dat antigo (DPAPI) para o formato portátil
                            Logger.LogInfo("Dictation history converted from DPAPI to the portable format.");
                        }
                    }
                    else if (File.Exists(AppPathService.HistoryFilePath))
                    {
                        // Migração: o history.json antigo, em texto puro, vira history.dat protegido.
                        string json = File.ReadAllText(AppPathService.HistoryFilePath);
                        _history = serializer.Deserialize<List<DictationHistoryItem>>(json) ?? new List<DictationHistoryItem>();
                        Save();
                        if (File.Exists(AppPathService.ProtectedHistoryFilePath))
                        {
                            File.Delete(AppPathService.HistoryFilePath);
                            Logger.LogInfo("Dictation history migrated to protected storage.");
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Ex.: history.dat antigo (DPAPI) vindo de outro computador. Guarda o arquivo de lado em vez
                    // de sobrescrevê-lo, para ele poder ser convertido abrindo o VoxIA no PC de origem.
                    Logger.LogError("Failed to load dictation history", ex);
                    _history = new List<DictationHistoryItem>();
                    PreserveUnreadableHistory();
                }

                ApplyRetention();
            }
        }

        private static void PreserveUnreadableHistory()
        {
            try
            {
                string path = AppPathService.ProtectedHistoryFilePath;
                if (!File.Exists(path)) return;
                string backup = Path.Combine(Path.GetDirectoryName(path),
                    "history_nao_lido_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".dat");
                File.Move(path, backup);
                Logger.LogInfo("Unreadable history.dat kept as " + Path.GetFileName(backup));
            }
            catch (Exception ex)
            {
                Logger.LogError("Failed to set aside unreadable history.dat", ex);
            }
        }

        private static void Save()
        {
            try
            {
                if (_history.Count == 0)
                {
                    if (File.Exists(AppPathService.ProtectedHistoryFilePath)) File.Delete(AppPathService.ProtectedHistoryFilePath);
                    if (File.Exists(AppPathService.HistoryFilePath)) File.Delete(AppPathService.HistoryFilePath);
                    _fileTimeUtc = FileTimeUtc();
                    return;
                }

                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                byte[] plain = Encoding.UTF8.GetBytes(serializer.Serialize(_history));
                File.WriteAllBytes(AppPathService.ProtectedHistoryFilePath, PortableProtector.Protect(plain));
                _fileTimeUtc = FileTimeUtc();
            }
            catch (Exception ex)
            {
                Logger.LogError("Failed to save dictation history", ex);
            }
        }
    }
}
