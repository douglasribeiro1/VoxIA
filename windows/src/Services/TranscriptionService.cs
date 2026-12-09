using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace VoxIA.Services
{
    public static class TranscriptionService
    {
        private const string GroqTranscriptionEndpoint = "https://api.groq.com/openai/v1/audio/transcriptions";

        private const string BasePrompt = "Ditado por voz em português brasileiro sem legendas.";

        private const int ClearSpeechFrames = 25; // 0,5 s de fala em quadros de 20 ms

        private const int MaxWhisperVocabularyChars = 350;

        public static Task<string> TranscribeAudioAsync(string audioFilePath, string modelOverride, string contextText)
        {
            return TranscribeAudioAsync(audioFilePath, modelOverride, contextText, null, -1);
        }

        /// <summary>
        /// <paramref name="prefixText"/> = o que já foi transcrito durante a fala (blocos anteriores
        /// deste ditado); ele serve de prompt no lugar do texto do campo. Devolve só o texto deste arquivo.
        /// <paramref name="speechFrames"/> = quadros de 20 ms com fala (-1 = não medido).
        /// </summary>
        public static Task<string> TranscribeAudioAsync(string audioFilePath, string modelOverride, string contextText, string prefixText, int speechFrames)
        {
            return TranscribeAudioAsync(audioFilePath, modelOverride, contextText, prefixText, speechFrames, null);
        }

        /// <summary>
        /// <paramref name="suspects"/> (opcional) recebe a descrição de cada trecho que continuou com
        /// texto de menos para a fala mesmo depois de reenviado (ver <see cref="TranscriptGuards.LooksIncomplete"/>).
        /// </summary>
        public static async Task<string> TranscribeAudioAsync(string audioFilePath, string modelOverride, string contextText, string prefixText, int speechFrames, List<string> suspects)
        {
            string vocabulary = DictionaryService.GetVocabularyTerms();
            string firstContext = string.IsNullOrWhiteSpace(prefixText) ? contextText : prefixText.Trim();

            string apiKey = SecureCredentialService.GetApiKey();
            if (string.IsNullOrEmpty(apiKey))
            {
                throw new InvalidOperationException("Groq API key is missing. Please configure your API key in Settings.");
            }

            if (!File.Exists(audioFilePath))
            {
                throw new FileNotFoundException(string.Format("Audio file not found: {0}", audioFilePath));
            }

            string model = "whisper-large-v3";

            Logger.LogInfo(string.Format("Initiating Groq Whisper transcription with model '{0}' for file: {1}", model, Path.GetFileName(audioFilePath)));

            List<string> parts = AudioChunker.GetParts(audioFilePath);
            if (parts.Count == 0)
            {
                string prompt = BuildPrompt(vocabulary, firstContext);
                byte[] fileBytes = File.ReadAllBytes(audioFilePath);
                string fileName = Path.GetFileName(audioFilePath);
                string mime = AudioEncoderService.GetMimeType(audioFilePath);
                CheckedPiece whole = await SendCheckedAsync(
                    p => SendBytesToWhisperAsync(fileBytes, fileName, mime, model, apiKey, p),
                    prompt, BuildPrompt(vocabulary, null),
                    raw =>
                    {
                        string c = SanitizeWhisperText(raw);
                        if (IsPromptEcho(c, firstContext) || IsVocabularyEcho(c, vocabulary, speechFrames))
                        {
                            Logger.LogInfo("Whisper returned only the context or vocabulary it was given (no real speech). Discarding.");
                            return string.Empty;
                        }
                        return c;
                    },
                    speechFrames, "Whisper (whole file)");
                if (whole.Suspect) AddSuspect(suspects, whole.Text, prefixText);
                Logger.LogInfo(string.Format("Groq Whisper transcription success ({0} chars).", whole.Text.Length));
                return whole.Text;
            }

            // Blocks are sent one after the other; each one gets the end of the text so far
            // as its prompt, so sentences and punctuation continue naturally across the cut.
            var sb = new StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                string soFar = sb.ToString();
                string promptContext = soFar.Length == 0 ? firstContext : JoinText(prefixText, soFar);
                string prompt = BuildPrompt(vocabulary, promptContext);
                string partPath = parts[i];
                string label = string.Format("Whisper block {0}/{1}", i + 1, parts.Count);
                CheckedPiece checkedPiece = await SendCheckedAsync(
                    p => SendToWhisperAsync(partPath, model, apiKey, p),
                    prompt, BuildPrompt(vocabulary, null),
                    raw =>
                    {
                        string c = TranscriptGuards.CollapseRepetitions(StripSoundTags(raw));
                        if (IsPromptEcho(c, promptContext))
                        {
                            Logger.LogInfo(label + " only repeated its prompt; ignored.");
                            return string.Empty;
                        }
                        return c;
                    },
                    AudioChunker.GetPartSpeechFrames(partPath), label);
                string piece = checkedPiece.Text;
                if (checkedPiece.Suspect) AddSuspect(suspects, piece, JoinText(prefixText, soFar));
                Logger.LogInfo(string.Format("{0}: {1} chars.", label, piece.Length));
                if (piece.Length == 0) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(piece);
            }

            string joined = sb.ToString();
            string result = SanitizeWhisperText(joined);
            Logger.LogInfo(string.Format("Groq Whisper transcription success ({0} blocks, raw: {1} chars, cleaned: {2} chars).", parts.Count, joined.Length, result.Length));
            return result;
        }

        /// <summary>
        /// Um bloco cortado numa pausa enquanto a pessoa ainda fala (ver LiveTranscriber). Vai em FLAC
        /// (sem perdas). Devolve "" quando o Whisper só repetiu o prompt.
        /// </summary>
        public static async Task<string> TranscribeLiveChunkAsync(byte[] pcm, int sampleRate, string promptContext, int speechFrames)
        {
            CheckedPiece r = await TranscribeLiveChunkCheckedAsync(pcm, sampleRate, promptContext, speechFrames);
            return r.Text;
        }

        /// <summary>Como <see cref="TranscribeLiveChunkAsync"/>, dizendo também se o bloco ficou com texto de menos.</summary>
        public static async Task<CheckedPiece> TranscribeLiveChunkCheckedAsync(byte[] pcm, int sampleRate, string promptContext, int speechFrames)
        {
            string apiKey = SecureCredentialService.GetApiKey();
            if (string.IsNullOrEmpty(apiKey))
            {
                throw new InvalidOperationException("Groq API key is missing. Please configure your API key in Settings.");
            }
            string vocabulary = DictionaryService.GetVocabularyTerms();
            string prompt = BuildPrompt(vocabulary, promptContext);
            byte[] flac = FlacEncoder.Encode(pcm, sampleRate);
            return await SendCheckedAsync(
                p => SendBytesToWhisperAsync(flac, "bloco.flac", "audio/flac", "whisper-large-v3", apiKey, p),
                prompt, BuildPrompt(vocabulary, null),
                raw =>
                {
                    string piece = SanitizeWhisperText(StripSoundTags(raw));
                    if (IsPromptEcho(piece, promptContext) || IsVocabularyEcho(piece, vocabulary, speechFrames))
                    {
                        Logger.LogInfo("Live block only repeated its prompt; ignored.");
                        return string.Empty;
                    }
                    return piece;
                },
                speechFrames, "Live block");
        }

        /// <summary>Texto de um bloco e se ele continuou curto demais para a fala que tinha.</summary>
        public class CheckedPiece
        {
            public string Text = "";
            public bool Suspect;
        }

        /// <summary>
        /// Manda um bloco ao Whisper e confere se o texto tem palavras suficientes para a fala do áudio.
        /// Se ficou curto demais (o Whisper pulou frases), manda de novo SEM o texto anterior no prompt:
        /// esse texto é a causa mais comum do pulo, porque o Whisper acha que aquela parte já foi escrita.
        /// Fica a versão com mais palavras; se as duas ficarem curtas, o bloco é marcado para conferir.
        /// </summary>
        private static async Task<CheckedPiece> SendCheckedAsync(Func<string, Task<string>> send, string prompt, string plainPrompt,
            Func<string, string> clean, int speechFrames, string label)
        {
            var result = new CheckedPiece();
            result.Text = (clean(await send(prompt)) ?? "").Trim();
            if (!TranscriptGuards.LooksIncomplete(result.Text, speechFrames)) return result;

            Logger.LogWarning(string.Format("{0}: only {1} words for {2:F1} s of speech; sending again without the previous text in the prompt.",
                label, TranscriptGuards.CountWords(result.Text), speechFrames * 0.02));
            string second;
            try
            {
                second = (clean(await send(plainPrompt)) ?? "").Trim();
            }
            catch (Exception ex)
            {
                // Sem a segunda tentativa, fica a primeira e o bloco vai para conferência
                Logger.LogWarning(label + ": second attempt failed: " + ex.Message);
                second = "";
            }
            if (TranscriptGuards.CountWords(second) > TranscriptGuards.CountWords(result.Text))
            {
                Logger.LogInfo(string.Format("{0}: second attempt kept ({1} words).", label, TranscriptGuards.CountWords(second)));
                result.Text = second;
            }
            result.Suspect = TranscriptGuards.LooksIncomplete(result.Text, speechFrames);
            if (result.Suspect) Logger.LogWarning(label + ": still short after the second attempt; the user will be asked to check it.");
            return result;
        }

        /// <summary>Descreve onde está o trecho a conferir: pelas primeiras palavras dele ou, se veio vazio, pelo que veio antes.</summary>
        public static void AddSuspect(List<string> suspects, string blockText, string textBefore)
        {
            if (suspects == null) return;
            string start = TranscriptGuards.Snippet(blockText, 6);
            if (start.Length > 0)
            {
                suspects.Add("o trecho que começa com \"" + start + "\"");
                return;
            }
            string before = LastWords(textBefore, 6);
            suspects.Add(before.Length > 0 ? "logo depois de \"" + before + "\"" : "o começo do ditado");
        }

        private static string LastWords(string text, int count)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string[] tokens = text.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length <= count) return string.Join(" ", tokens);
            string[] last = new string[count];
            Array.Copy(tokens, tokens.Length - count, last, 0, count);
            return "…" + string.Join(" ", last);
        }

        public static string JoinText(string a, string b)
        {
            a = (a ?? "").Trim();
            b = (b ?? "").Trim();
            if (a.Length == 0) return b;
            if (b.Length == 0) return a;
            return a + " " + b;
        }

        private static Task<string> SendToWhisperAsync(string audioFilePath, string model, string apiKey, string prompt)
        {
            byte[] fileBytes = File.ReadAllBytes(audioFilePath);
            return SendBytesToWhisperAsync(fileBytes, Path.GetFileName(audioFilePath), AudioEncoderService.GetMimeType(audioFilePath), model, apiKey, prompt);
        }

        private static async Task<string> SendBytesToWhisperAsync(byte[] fileBytes, string fileName, string mimeType, string model, string apiKey, string prompt)
        {
            using (var httpClient = new HttpClient())
            {
                httpClient.Timeout = TimeSpan.FromSeconds(120);
                httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

                using (var content = new MultipartFormDataContent())
                {
                    var byteArrayContent = new ByteArrayContent(fileBytes);
                    byteArrayContent.Headers.ContentType = MediaTypeHeaderValue.Parse(mimeType);

                    content.Add(byteArrayContent, "file", fileName);
                    content.Add(new StringContent(model), "model");
                    content.Add(new StringContent("pt"), "language");
                    content.Add(new StringContent("0.0"), "temperature");
                    // Guiding prompt to suppress subtitle / YouTube end-card hallucinations
                    content.Add(new StringContent(prompt), "prompt");

                    HttpResponseMessage response = await httpClient.PostAsync(GroqTranscriptionEndpoint, content);
                    string responseBody = await response.Content.ReadAsStringAsync();

                    if (!response.IsSuccessStatusCode)
                    {
                        Logger.LogError(string.Format("Groq Whisper API error (HTTP {0}): {1}", (int)response.StatusCode, responseBody));
                        throw new HttpRequestException(string.Format("Groq Whisper API returned HTTP {0}: {1}", (int)response.StatusCode, responseBody));
                    }

                    var serializer = new JavaScriptSerializer();
                    var dict = serializer.Deserialize<Dictionary<string, object>>(responseBody);

                    if (dict != null && dict.ContainsKey("text"))
                    {
                        return dict["text"] != null ? dict["text"].ToString() : string.Empty;
                    }
                    throw new InvalidOperationException(string.Format("Invalid JSON response structure from Groq Whisper API: {0}", responseBody));
                }
            }
        }

        private static string StripSoundTags(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;
            string text = Regex.Replace(input.Trim(), @"\[[\s\S]*?\]", "", RegexOptions.IgnoreCase).Trim();
            text = Regex.Replace(text, @"\((?:m[úu]sica|risos|aplausos|sil[êe]ncio|ru[íi]do|legendas?[^\)]*)\)", "", RegexOptions.IgnoreCase).Trim();
            return text;
        }

        public static Task<string> TranscribeAudioAsync(string audioFilePath, string modelOverride)
        {
            return TranscribeAudioAsync(audioFilePath, modelOverride, null);
        }

        public static Task<string> TranscribeAudioAsync(string audioFilePath)
        {
            return TranscribeAudioAsync(audioFilePath, null, null);
        }

        // Whisper conditions on the end of the prompt, so the text already written goes last.
        // The dictionary terms come before it, so Whisper prefers their spelling for similar sounds.
        private static string BuildPrompt(string vocabulary, string contextText)
        {
            vocabulary = LimitVocabulary(vocabulary);
            string basePrompt = string.IsNullOrWhiteSpace(vocabulary) ? BasePrompt : BasePrompt + " Vocabulário: " + vocabulary;
            if (string.IsNullOrWhiteSpace(contextText)) return basePrompt;
            string tail = contextText.Length > 220 ? contextText.Substring(contextText.Length - 220) : contextText;
            int firstSpace = tail.IndexOf(' ');
            if (contextText.Length > 220 && firstSpace > 0 && firstSpace < 40) tail = tail.Substring(firstSpace + 1);
            return basePrompt + " " + tail;
        }

        /// <summary>
        /// O prompt do Whisper tem no máximo 224 tokens e o que passa disso é descartado do começo.
        /// Um dicionário grande empurrava para fora o texto anterior (que dá continuidade entre os
        /// blocos) e fazia o Whisper "ouvir" termos do vocabulário que não foram ditos.
        /// </summary>
        private static string LimitVocabulary(string vocabulary)
        {
            if (string.IsNullOrEmpty(vocabulary) || vocabulary.Length <= MaxWhisperVocabularyChars) return vocabulary;
            string cut = vocabulary.Substring(0, MaxWhisperVocabularyChars);
            int comma = cut.LastIndexOf(',');
            return comma > 0 ? cut.Substring(0, comma) : cut;
        }

        /// <summary>
        /// Fala real não sai só com termos do vocabulário. Uma resposta curta feita apenas deles
        /// ("Disartria.") com pouca fala no áudio é o Whisper repetindo o prompt diante de ruído.
        /// Com fala clara (meio segundo ou mais), ou sem medida (-1), a palavra fica.
        /// </summary>
        private static bool IsVocabularyEcho(string transcript, string vocabulary, int speechFrames)
        {
            if (speechFrames < 0 || speechFrames >= ClearSpeechFrames) return false;
            if (string.IsNullOrWhiteSpace(transcript) || string.IsNullOrWhiteSpace(vocabulary)) return false;
            var words = new Regex(@"[\p{L}\p{N}]+");
            var spoken = new List<string>();
            foreach (Match m in words.Matches(transcript.ToLowerInvariant())) spoken.Add(m.Value);
            if (spoken.Count == 0 || spoken.Count > 4) return false;
            var known = new HashSet<string>();
            foreach (Match m in words.Matches((BasePrompt + " " + vocabulary).ToLowerInvariant())) known.Add(m.Value);
            foreach (string w in spoken)
            {
                if (!known.Contains(w)) return false;
            }
            return true;
        }

        private static bool IsPromptEcho(string transcript, string contextText)
        {
            if (string.IsNullOrWhiteSpace(transcript) || string.IsNullOrWhiteSpace(contextText)) return false;
            string t = transcript.Trim().TrimEnd('.', '!', '?', ' ');
            if (t.Length < 30) return false;
            return contextText.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string SanitizeWhisperText(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;
            string text = input.Trim();

            // 1. Remove bracketed/parenthetical sound descriptors e.g. [Música], (risos), [silêncio], [Legendas]
            text = Regex.Replace(text, @"\[[\s\S]*?\]", "", RegexOptions.IgnoreCase).Trim();
            text = Regex.Replace(text, @"\((?:m[úu]sica|risos|aplausos|sil[êe]ncio|ru[íi]do|legendas?[^\)]*)\)", "", RegexOptions.IgnoreCase).Trim();

            // 2. Check for pure silence hallucination phrases
            string lower = text.ToLowerInvariant().Trim(" \t\r\n.,!?:;\"'".ToCharArray());
            string[] silenceHallucinations = new string[]
            {
                "tchau obrigado", "tchau, obrigado", "e ai tchau obrigado", "e aí tchau obrigado", "e aí: tchau, obrigado",
                "obrigado por assistir", "muito obrigado por assistir", "obrigado por assistir a este vídeo",
                "inscreva-se no canal", "deixe seu like", "curta e compartilhe", "valeu tchau", "tchau tchau",
                "legendas pela comunidade amara.org", "amara.org", "subtitles by", "legendado por", "transcrito por",
                "obrigado", "muito obrigado", "valeu", "tchau"
            };

            foreach (var h in silenceHallucinations)
            {
                if (lower == h || lower == (h + ".") || lower == (h + "!"))
                {
                    Logger.LogInfo(string.Format("Filtered pure silence hallucination: \"{0}\"", text));
                    return string.Empty;
                }
            }

            // 3. Strip trailing subtitle credits e.g. "Legendas por: Fulano de Tal", "Transcrição: Maria"
            text = TranscriptGuards.StripTrailingCredits(text);

            // 4. Strip trailing YouTube/video ending phrases
            text = Regex.Replace(text, @"(?i)(?:obrigado por assistir|inscreva-se no canal|deixe seu like|curta e compartilhe|valeu e até a próxima|e aí: tchau,? obrigado|tchau,? obrigado)[\.!\s]*$", "", RegexOptions.IgnoreCase).Trim();

            // 5. Laços de repetição do Whisper (o mesmo trecho várias vezes seguidas)
            text = TranscriptGuards.CollapseRepetitions(text);

            return text;
        }
    }
}
