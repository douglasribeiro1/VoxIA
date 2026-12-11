using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VoxIA.Services
{
    public static class RetryService
    {
        private static System.Threading.Timer _retryTimer;
        private static bool _isProcessing = false;
        private static readonly object _lock = new object();

        public static event Action<string, string> OnProcessingCompleted;
        public static event Action<string> OnProcessingFailed;
        /// <summary>O texto foi colado, mas sem a correção da IA (o argumento diz o motivo).</summary>
        public static event Action<string> OnCorrectionWarning;
        /// <summary>
        /// O texto foi colado, mas algum trecho ficou com palavras de menos para a fala gravada,
        /// mesmo depois de reenviado (o argumento diz onde conferir).
        /// </summary>
        public static event Action<string> OnTranscriptionWarning;

        /// <summary>
        /// Revisão de alta precisão (só em ditados feitos agora, não nos reenvios em segundo plano):
        /// recebe o texto do Whisper, o texto final e os avisos de trecho pulado; devolve o texto a inserir
        /// ou null se a pessoa cancelou.
        /// </summary>
        public static Func<string, string, List<string>, Task<string>> ReviewHandler;

        public static void Start()
        {
            if (_retryTimer == null)
            {
                // Check every 30 seconds for pending retry items
                _retryTimer = new System.Threading.Timer(TimerCallback, null, 5000, 30000);
                Logger.LogInfo("Background RetryService started.");
            }
        }

        public static void Stop()
        {
            if (_retryTimer != null)
            {
                _retryTimer.Dispose();
                _retryTimer = null;
            }
        }

        public static Task ProcessItemAsync(AudioQueueItem item)
        {
            return ProcessItemAsync(item, false);
        }

        public static async Task ProcessItemAsync(AudioQueueItem item, bool interactive)
        {
            if (item == null) return;

            lock (_lock)
            {
                if (_isProcessing) return;
                _isProcessing = true;
            }

            try
            {
                Logger.LogInfo(string.Format("Processing queue item {0} (Attempt {1})...", item.Id, item.RetryCount + 1));

                // Step 1: Transcribe with Groq Whisper
                PendingAudioRepository.UpdateStatus(item.Id, AudioQueueStatus.TRANSCRIBING);
                string fieldContext = item.TargetContext != null ? item.TargetContext.ContextText : null;
                string prefix = item.PrefixText ?? "";
                var suspects = item.SuspectNotes != null ? new List<string>(item.SuspectNotes) : new List<string>();
                string tailText = item.AudioIsSilent
                    ? ""
                    : await TranscriptionService.TranscribeAudioAsync(item.FilePath, null, fieldContext, prefix, item.SpeechFrames == 0 ? -1 : item.SpeechFrames, suspects);
                string rawText = TranscriptionService.JoinText(prefix, tailText);
                if (prefix.Length > 0)
                {
                    Logger.LogInfo(string.Format("{0} chars were already transcribed while the user was speaking.", prefix.Length));
                }

                if (string.IsNullOrWhiteSpace(rawText))
                {
                    Logger.LogInfo(string.Format("Queue item {0} was silent or filtered as hallucination. Discarding cleanly.", item.Id));
                    PendingAudioRepository.MarkCompleted(item.Id, "", "");
                    if (OnProcessingCompleted != null)
                        OnProcessingCompleted("", "");
                    return;
                }

                Logger.LogInfo(string.Format("Whisper raw transcript: {0} chars.", rawText.Length));

                // Step 2: Correct text with Groq LLM
                PendingAudioRepository.UpdateStatus(item.Id, AudioQueueStatus.CORRECTING);
                // Comandos falados ("abrir tópico ... fechar tópico") não são mais tratados pelo app:
                // vão para a IA como parte do ditado e só valem se o prompt Personalizado pedir.
                string finalText = await TextCorrectionService.CorrectTextAsync(rawText, null, fieldContext);
                string correctionIssue = TextCorrectionService.LastIssue;

                if (string.IsNullOrWhiteSpace(finalText))
                {
                    finalText = rawText;
                }

                // Step 2.5: Deterministic Local Dictionary & Custom Vocabulary Replacements
                finalText = DictionaryService.ApplyReplacements(finalText);

                // Step 2.6: Compatibilidade com sistemas legados (hífens Unicode, aspas curvas, espaços especiais -> ANSI)
                finalText = TextSanitizer.NormalizeForLegacyApps(finalText);

                Logger.LogInfo(string.Format("Final post-processed text: {0} chars.", finalText.Length));

                // Step 2.7: Revisão de alta precisão (janela com os trechos duvidosos)
                bool cancelled = false;
                if (interactive && SettingsService.Current.HighPrecisionReview && ReviewHandler != null)
                {
                    PendingAudioRepository.UpdateStatus(item.Id, AudioQueueStatus.CORRECTING);
                    string reviewed = await ReviewHandler(rawText, finalText, suspects);
                    if (reviewed == null) cancelled = true;
                    else
                    {
                        finalText = TextSanitizer.NormalizeForLegacyApps(reviewed);
                        suspects.Clear(); // já foram mostrados na janela
                    }
                }

                // Step 3: Text Insertion & Clipboard
                if (cancelled)
                {
                    // Cancelado na revisão: nada é colado, mas o texto fica na área de transferência e no histórico
                    ClipboardService.SetText(finalText);
                    Logger.LogInfo("Review cancelled: text copied to clipboard only.");
                }
                else
                {
                    TextInsertionService.InsertTextIntoContext(finalText, item.TargetContext);
                }

                if (SettingsService.Current.AutoCopyToClipboard)
                {
                    ClipboardService.SetText(finalText);
                }

                // Step 4: Record history & Mark completed (which deletes local audio file)
                string procName = (item.TargetContext != null && item.TargetContext.ProcessName != null) ? item.TargetContext.ProcessName : "Unknown";
                HistoryRepository.AddRecord(rawText, finalText, item.DurationSeconds, procName);
                PendingAudioRepository.MarkCompleted(item.Id, rawText, finalText);

                AudioFeedbackService.PlaySuccessBeep();
                if (correctionIssue != null && OnCorrectionWarning != null)
                    OnCorrectionWarning(correctionIssue);
                if (suspects.Count > 0 && OnTranscriptionWarning != null)
                    OnTranscriptionWarning(DescribeSuspects(suspects));
                if (OnProcessingCompleted != null)
                    OnProcessingCompleted(rawText, finalText);

                Logger.LogInfo(string.Format("Queue item {0} fully completed and audio purged.", item.Id));
            }
            catch (Exception ex)
            {
                Logger.LogError(string.Format("Error processing queue item {0}: {1}", item.Id, ex.Message), ex);

                // If error is permanently unrecoverable (e.g. audio too short or corrupted format), delete item instead of looping forever
                if (ex.Message != null && (ex.Message.IndexOf("too short", StringComparison.OrdinalIgnoreCase) >= 0 || ex.Message.IndexOf("HTTP 400", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    PendingAudioRepository.DeleteItem(item.Id);
                    Logger.LogWarning(string.Format("Queue item {0} permanently deleted due to unrecoverable client error.", item.Id));
                }
                else
                {
                    PendingAudioRepository.UpdateStatus(item.Id, AudioQueueStatus.ERROR, ex.Message);
                }

                if (OnProcessingFailed != null)
                    OnProcessingFailed(ex.Message);
            }
            finally
            {
                lock (_lock)
                {
                    _isProcessing = false;
                }
            }
        }

        private static string DescribeSuspects(List<string> suspects)
        {
            if (suspects.Count == 1) return "Confira " + suspects[0] + ".";
            return string.Format("Confira {0} trechos: {1}.", suspects.Count, string.Join("; ", suspects.ToArray()));
        }

        private static async void TimerCallback(object state)
        {
            if (!SettingsService.Current.AutoRetryOnReconnect) return;

            var pending = PendingAudioRepository.GetPendingItems();
            if (pending != null && pending.Count > 0)
            {
                Logger.LogInfo(string.Format("RetryService found {0} pending items. Triggering processing...", pending.Count));
                foreach (var item in pending)
                {
                    await ProcessItemAsync(item);
                }
            }
        }
    }
}
