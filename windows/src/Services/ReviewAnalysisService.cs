using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace VoxIA.Services
{
    /// <summary>Trecho realçado na janela de revisão de alta precisão.</summary>
    public class ReviewMark
    {
        public const string KindChanged = "ia";       // a IA trocou o que o Whisper ouviu
        public const string KindDoubt = "duvida";     // a IA desconfia do trecho (termo desconhecido, sem sentido)

        public int Start;
        public int Length;
        public string Text;        // o trecho como está no texto final
        public string Kind;
        public string Original;    // o que o Whisper ouviu (quando a IA mudou)
        public string Suggestion;  // sugestão da IA (quando houver)
        public string Reason;
    }

    /// <summary>
    /// Encontra os trechos que merecem conferência: o que a IA mudou em relação ao Whisper
    /// (comparação palavra a palavra, sem custo) e o que a própria IA aponta como duvidoso.
    /// </summary>
    public static class ReviewAnalysisService
    {
        private const string GroqChatEndpoint = "https://api.groq.com/openai/v1/chat/completions";
        private static readonly Regex WordRegex = new Regex(@"[\p{L}\p{N}][\p{L}\p{N}'\-]*", RegexOptions.Compiled);

        private class Token
        {
            public int Start;
            public int Length;
            public string Key;
        }

        public static async Task<List<ReviewMark>> AnalyzeAsync(string rawText, string finalText)
        {
            var marks = DiffMarks(rawText ?? "", finalText ?? "");
            try
            {
                var doubts = await AskDoubtsAsync(rawText ?? "", finalText ?? "");
                MergeDoubts(marks, doubts, finalText ?? "");
            }
            catch (Exception ex)
            {
                Logger.LogWarning("Review: AI doubt analysis failed: " + ex.Message);
            }
            marks.Sort((a, b) => a.Start.CompareTo(b.Start));
            return marks;
        }

        private static List<Token> Tokenize(string text)
        {
            var list = new List<Token>();
            foreach (Match m in WordRegex.Matches(text))
            {
                list.Add(new Token { Start = m.Index, Length = m.Length, Key = Normalize(m.Value) });
            }
            return list;
        }

        private static string Normalize(string s)
        {
            string d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (char c in d)
            {
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>Palavras do texto final que não existem, na mesma ordem, no texto do Whisper.</summary>
        public static List<ReviewMark> DiffMarks(string raw, string final)
        {
            var result = new List<ReviewMark>();
            var a = Tokenize(raw);
            var b = Tokenize(final);
            if (b.Count == 0) return result;
            if (a.Count > 3000 || b.Count > 3000) return result; // ditado enorme: pula a comparação

            int n = a.Count, m = b.Count;
            var lcs = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    lcs[i, j] = a[i].Key == b[j].Key ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

            int x = 0, y = 0;
            while (x < n || y < m)
            {
                if (x < n && y < m && a[x].Key == b[y].Key) { x++; y++; continue; }
                int ax = x, by = y;
                while (x < n || y < m)
                {
                    if (x < n && y < m && a[x].Key == b[y].Key) break;
                    if (y < m && (x >= n || lcs[x, y + 1] >= lcs[x + 1, y])) y++;
                    else x++;
                }
                if (y > by)
                {
                    int start = b[by].Start;
                    int end = b[y - 1].Start + b[y - 1].Length;
                    string original = x > ax ? raw.Substring(a[ax].Start, a[x - 1].Start + a[x - 1].Length - a[ax].Start) : "";
                    result.Add(new ReviewMark
                    {
                        Start = start,
                        Length = end - start,
                        Text = final.Substring(start, end - start),
                        Kind = ReviewMark.KindChanged,
                        Original = original,
                        Reason = original.Length > 0 ? "A IA trocou o que o Whisper ouviu." : "A IA acrescentou esta palavra."
                    });
                }
            }
            return result;
        }

        private static void MergeDoubts(List<ReviewMark> marks, List<ReviewMark> doubts, string final)
        {
            foreach (var d in doubts)
            {
                if (string.IsNullOrWhiteSpace(d.Text)) continue;
                int searchFrom = 0;
                int idx = -1;
                while (true)
                {
                    idx = final.IndexOf(d.Text, searchFrom, StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) break;
                    bool clash = false;
                    foreach (var mk in marks)
                    {
                        if (mk.Kind == ReviewMark.KindDoubt && idx < mk.Start + mk.Length && mk.Start < idx + d.Text.Length) { clash = true; break; }
                    }
                    if (!clash) break;
                    searchFrom = idx + 1;
                }
                if (idx < 0) continue;

                ReviewMark overlap = marks.Find(mk => idx < mk.Start + mk.Length && mk.Start < idx + d.Text.Length);
                if (overlap != null)
                {
                    // Já realçado porque a IA mudou: junta o motivo e a sugestão
                    overlap.Reason = (overlap.Reason ?? "") + " " + d.Reason;
                    if (string.IsNullOrEmpty(overlap.Suggestion)) overlap.Suggestion = d.Suggestion;
                    overlap.Kind = ReviewMark.KindDoubt;
                    continue;
                }
                d.Start = idx;
                d.Length = d.Text.Length;
                d.Text = final.Substring(idx, d.Length);
                marks.Add(d);
            }
        }

        private static async Task<List<ReviewMark>> AskDoubtsAsync(string raw, string final)
        {
            var list = new List<ReviewMark>();
            string apiKey = SecureCredentialService.GetApiKey();
            if (string.IsNullOrEmpty(apiKey) || string.IsNullOrWhiteSpace(final)) return list;

            string system =
                "Você revisa ditados transcritos por reconhecimento de voz (Whisper) e depois corrigidos por uma IA. " +
                "Sua tarefa NÃO é reescrever: é apontar trechos do TEXTO FINAL que provavelmente estão errados, para uma pessoa conferir. " +
                "Aponte: palavras que não existem ou parecem mal ouvidas; termos técnicos, nomes próprios, medicamentos ou siglas que não se encaixam; " +
                "palavras que não fazem sentido no contexto da frase; números, doses ou datas suspeitos. " +
                "Não aponte estilo, pontuação nem acentuação. Se estiver tudo certo, devolva lista vazia. " +
                "Cada \"trecho\" deve ser copiado EXATAMENTE como aparece no TEXTO FINAL (uma a quatro palavras). " +
                "Responda somente JSON no formato {\"duvidas\":[{\"trecho\":\"...\",\"motivo\":\"frase curta\",\"sugestao\":\"provável forma correta ou vazio\"}]}.";
            string user = "TEXTO DO WHISPER (o que foi ouvido):\n" + raw + "\n\nTEXTO FINAL (corrigido pela IA):\n" + final;

            string model = SettingsService.Current.CorrectionModel;
            if (string.IsNullOrEmpty(model)) model = "openai/gpt-oss-120b";

            using (var http = new HttpClient())
            {
                http.Timeout = TimeSpan.FromSeconds(40);
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                var payload = new Dictionary<string, object>
                {
                    { "model", model },
                    { "temperature", 0.0 },
                    { "max_tokens", 2048 },
                    { "reasoning_effort", "low" },
                    { "response_format", new Dictionary<string, object> { { "type", "json_object" } } },
                    { "messages", new object[]
                        {
                            new { role = "system", content = system },
                            new { role = "user", content = user }
                        }
                    }
                };
                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var resp = await http.PostAsync(GroqChatEndpoint, new StringContent(ser.Serialize(payload), Encoding.UTF8, "application/json"));
                string body = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                {
                    Logger.LogWarning(string.Format("Review: Groq returned HTTP {0}", (int)resp.StatusCode));
                    return list;
                }
                var dict = ser.Deserialize<Dictionary<string, object>>(body);
                var choices = dict != null && dict.ContainsKey("choices") ? dict["choices"] as ArrayList : null;
                var first = choices != null && choices.Count > 0 ? choices[0] as Dictionary<string, object> : null;
                var msg = first != null && first.ContainsKey("message") ? first["message"] as Dictionary<string, object> : null;
                string content = msg != null && msg.ContainsKey("content") && msg["content"] != null ? msg["content"].ToString() : "";
                int brace = content.IndexOf('{');
                int last = content.LastIndexOf('}');
                if (brace < 0 || last <= brace) return list;
                var parsed = ser.Deserialize<Dictionary<string, object>>(content.Substring(brace, last - brace + 1));
                var items = parsed != null && parsed.ContainsKey("duvidas") ? parsed["duvidas"] as ArrayList : null;
                if (items == null) return list;
                foreach (var o in items)
                {
                    var it = o as Dictionary<string, object>;
                    if (it == null) continue;
                    string trecho = Str(it, "trecho").Trim();
                    if (trecho.Length == 0 || trecho.Length > 80) continue;
                    list.Add(new ReviewMark
                    {
                        Text = trecho,
                        Kind = ReviewMark.KindDoubt,
                        Reason = Str(it, "motivo"),
                        Suggestion = Str(it, "sugestao")
                    });
                }
                Logger.LogInfo(string.Format("Review: AI flagged {0} doubtful passages.", list.Count));
            }
            return list;
        }

        private static string Str(Dictionary<string, object> d, string k)
        {
            return d.ContainsKey(k) && d[k] != null ? d[k].ToString() : "";
        }
    }
}
