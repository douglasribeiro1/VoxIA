using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VoxIA.Services
{
    /// <summary>
    /// Proteções para ditados longos, iguais no Windows, no Android e no Mac:
    /// - a correção pela IA vai em trechos (a IA omitia frases quando recebia o texto inteiro);
    /// - conferência de que o texto corrigido ainda tem as palavras ditadas;
    /// - laços de repetição do Whisper ("e o paciente e o paciente e o paciente...");
    /// - créditos de legenda inventados no fim, sem apagar frases ditadas.
    /// </summary>
    public static class TranscriptGuards
    {
        /// <summary>Acima disso a correção é feita em trechos (modos Parágrafos e Linha única).</summary>
        public const int SegmentAboveChars = 1800;
        private const int SegmentTargetChars = 1200;
        private const int SegmentMaxChars = 1600;

        private static readonly Regex WordRegex = new Regex(@"[\p{L}\p{N}]+");

        /// <summary>
        /// Divide o texto em trechos de ~1200 caracteres, sempre no fim de uma frase quando possível.
        /// Texto curto volta inteiro (lista com um item).
        /// </summary>
        public static List<string> SplitForCorrection(string text)
        {
            var parts = new List<string>();
            text = (text ?? "").Trim();
            if (text.Length <= SegmentAboveChars)
            {
                parts.Add(text);
                return parts;
            }

            int start = 0;
            while (text.Length - start > SegmentMaxChars)
            {
                int cut = FindBreak(text, start + SegmentTargetChars / 2, start + SegmentMaxChars, start + SegmentTargetChars);
                parts.Add(text.Substring(start, cut - start).Trim());
                start = cut;
                while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
            }
            if (start < text.Length) parts.Add(text.Substring(start).Trim());
            parts.RemoveAll(p => p.Length == 0);
            return parts;
        }

        // Melhor ponto de corte entre lo e hi: fim de frase mais perto do alvo; senão vírgula; senão espaço.
        private static int FindBreak(string text, int lo, int hi, int target)
        {
            hi = Math.Min(hi, text.Length);
            int best = FindNear(text, lo, hi, target, ".!?");
            if (best < 0) best = FindNear(text, lo, hi, target, ";:");
            if (best < 0) best = FindNear(text, lo, hi, target, ",");
            if (best < 0)
            {
                int sp = text.LastIndexOf(' ', hi - 1, hi - lo);
                best = sp > lo ? sp : hi;
            }
            return best;
        }

        private static int FindNear(string text, int lo, int hi, int target, string marks)
        {
            int best = -1;
            int bestDist = int.MaxValue;
            for (int i = lo; i < hi - 1; i++)
            {
                if (marks.IndexOf(text[i]) < 0) continue;
                if (!char.IsWhiteSpace(text[i + 1])) continue; // "1.5", "Dr.Fulano" não são fim de frase
                int dist = Math.Abs(i - target);
                if (dist < bestDist) { bestDist = dist; best = i + 1; }
            }
            return best;
        }

        /// <summary>Quantas palavras (sem acento, sem maiúsculas) do ditado existem no texto corrigido.</summary>
        public static int CountWords(string text)
        {
            return string.IsNullOrEmpty(text) ? 0 : WordRegex.Matches(text).Count;
        }

        /// <summary>
        /// Fração das palavras do ditado que continuam no texto corrigido (0 a 1). Correções de
        /// ortografia e de palavras trocadas mexem em poucas palavras; uma frase omitida derruba o valor.
        /// </summary>
        public static double WordCoverage(string raw, string corrected)
        {
            var rawWords = Words(raw);
            if (rawWords.Count == 0) return 1.0;
            var available = new Dictionary<string, int>();
            foreach (string w in Words(corrected))
            {
                int c;
                available.TryGetValue(w, out c);
                available[w] = c + 1;
            }
            int found = 0;
            foreach (string w in rawWords)
            {
                int c;
                if (available.TryGetValue(w, out c) && c > 0)
                {
                    found++;
                    available[w] = c - 1;
                }
            }
            return found / (double)rawWords.Count;
        }

        private static List<string> Words(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (Match m in WordRegex.Matches(RemoveAccents(text.ToLowerInvariant()))) list.Add(m.Value);
            return list;
        }

        private static string RemoveAccents(string s)
        {
            string d = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (char c in d)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            }
            return sb.ToString();
        }

        // ---------- Trecho engolido pelo Whisper ----------

        /// <summary>Abaixo disso de fala no bloco, não dá para julgar se faltou texto.</summary>
        private const double MinSpeechSecondsToJudge = 4.0;

        /// <summary>
        /// Palavras por segundo de fala abaixo do qual o bloco provavelmente perdeu frases. Ditado em
        /// português fica em 2 a 3 palavras por segundo de fala; 0,8 só pega perdas grandes (frases
        /// inteiras), não uma palavra trocada.
        /// </summary>
        private const double MinWordsPerSpeechSecond = 0.8;

        /// <summary>
        /// True quando o texto tem palavras demais de menos para a fala medida no áudio: sinal de que o
        /// Whisper pulou um trecho. <paramref name="speechFrames"/> são quadros de 20 ms com fala
        /// (-1 = não medido, e aí nunca acusa).
        /// </summary>
        public static bool LooksIncomplete(string text, int speechFrames)
        {
            if (speechFrames < 0) return false;
            double speechSeconds = speechFrames * 0.02;
            if (speechSeconds < MinSpeechSecondsToJudge) return false;
            return CountWords(text) < speechSeconds * MinWordsPerSpeechSecond;
        }

        /// <summary>As primeiras palavras de um trecho, para a pessoa achar onde conferir.</summary>
        public static string Snippet(string text, int maxWords)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string[] tokens = text.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length <= maxWords) return string.Join(" ", tokens);
            string[] first = new string[maxWords];
            Array.Copy(tokens, first, maxWords);
            return string.Join(" ", first) + "…";
        }

        // ---------- Números e doses na correção pela IA ----------

        private static readonly Regex NumberRegex = new Regex(@"\d+(?:[.,]\d+)*");
        private static readonly Regex ThousandsRegex = new Regex(@"^\d{1,3}(?:\.\d{3})+$");

        // "um"/"uma" ficam de fora: na maioria das vezes são artigo, não número.
        private static readonly Dictionary<string, int> NumberWords = new Dictionary<string, int>
        {
            { "zero", 0 }, { "dois", 2 }, { "duas", 2 }, { "tres", 3 }, { "quatro", 4 }, { "cinco", 5 },
            { "seis", 6 }, { "sete", 7 }, { "oito", 8 }, { "nove", 9 }, { "dez", 10 }, { "onze", 11 },
            { "doze", 12 }, { "treze", 13 }, { "catorze", 14 }, { "quatorze", 14 }, { "quinze", 15 },
            { "dezesseis", 16 }, { "dezessete", 17 }, { "dezoito", 18 }, { "dezenove", 19 }, { "vinte", 20 },
            { "trinta", 30 }, { "quarenta", 40 }, { "cinquenta", 50 }, { "sessenta", 60 }, { "setenta", 70 },
            { "oitenta", 80 }, { "noventa", 90 }, { "cem", 100 }
        };

        /// <summary>
        /// Confere se todo número do ditado (doses, horários, valores de exame) continua no texto
        /// corrigido. A conferência de palavras não pega "40 mg" virando "400 mg": é uma palavra só.
        /// Escrever o número por extenso ou em algarismos conta como o mesmo número.
        /// <paramref name="missing"/> recebe o primeiro número que sumiu ou mudou.
        /// </summary>
        public static bool NumbersPreserved(string raw, string corrected, out string missing)
        {
            missing = null;
            List<string> rawNumbers = ExtractNumbers(raw, false);
            if (rawNumbers.Count == 0) return true;

            var available = new Dictionary<string, int>();
            foreach (string n in ExtractNumbers(corrected, true))
            {
                int c;
                available.TryGetValue(n, out c);
                available[n] = c + 1;
            }
            foreach (string n in rawNumbers)
            {
                int c;
                if (available.TryGetValue(n, out c) && c > 0)
                {
                    available[n] = c - 1;
                    continue;
                }
                missing = n;
                return false;
            }
            return true;
        }

        /// <summary>
        /// Números do texto, normalizados ("08" = "8", "1.5" = "1,5", "1.000" = "1000").
        /// Com <paramref name="expandTens"/>, um número de 21 a 99 conta também como dezena + unidade,
        /// porque "vinte e cinco" ditado vira "25" na correção.
        /// </summary>
        private static List<string> ExtractNumbers(string text, bool expandTens)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (Match m in NumberRegex.Matches(text))
            {
                string n = NormalizeNumber(m.Value);
                list.Add(n);
                int v;
                if (expandTens && int.TryParse(n, out v) && v > 20 && v < 100 && v % 10 != 0)
                {
                    list.Add(((v / 10) * 10).ToString(CultureInfo.InvariantCulture));
                    list.Add((v % 10).ToString(CultureInfo.InvariantCulture));
                }
            }
            foreach (string w in Words(text))
            {
                int v;
                if (NumberWords.TryGetValue(w, out v)) list.Add(v.ToString(CultureInfo.InvariantCulture));
            }
            return list;
        }

        private static string NormalizeNumber(string token)
        {
            string t = ThousandsRegex.IsMatch(token) ? token.Replace(".", "") : token.Replace('.', ',');
            string[] parts = t.Split(',');
            string integer = parts[0].TrimStart('0');
            if (integer.Length == 0) integer = "0";
            if (parts.Length == 1) return integer;
            var sb = new StringBuilder(integer);
            for (int i = 1; i < parts.Length; i++)
            {
                string p = i == parts.Length - 1 ? parts[i].TrimEnd('0') : parts[i];
                if (p.Length > 0) sb.Append(',').Append(p);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Laço de repetição do Whisper: o mesmo trecho de 2 a 15 palavras três vezes seguidas (ou a
        /// mesma palavra quatro vezes) fica uma vez só. Repetições ditadas de propósito raramente
        /// passam de duas.
        /// </summary>
        public static string CollapseRepetitions(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return text ?? "";
            string[] tokens = text.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int n = tokens.Length;
            if (n < 4) return text.Trim();
            var norm = new string[n];
            for (int i = 0; i < n; i++) norm[i] = NormalizeToken(tokens[i]);

            var output = new List<string>(n);
            bool changed = false;
            int pos = 0;
            while (pos < n)
            {
                int bestSize = 0, bestReps = 0;
                for (int size = 1; size <= 15 && pos + size * 3 <= n + (size == 1 ? -1 : 0); size++)
                {
                    int reps = 1;
                    while (pos + (reps + 1) * size <= n && SameRun(norm, pos, pos + reps * size, size)) reps++;
                    int needed = size == 1 ? 4 : 3;
                    if (reps >= needed && norm[pos].Length > 0)
                    {
                        bestSize = size;
                        bestReps = reps;
                        break;
                    }
                }
                if (bestSize > 0)
                {
                    for (int k = 0; k < bestSize; k++) output.Add(tokens[pos + k]);
                    pos += bestSize * bestReps;
                    changed = true;
                }
                else
                {
                    output.Add(tokens[pos]);
                    pos++;
                }
            }
            if (!changed) return text.Trim();
            Logger.LogWarning("Whisper repetition loop removed from the transcript.");
            return string.Join(" ", output.ToArray());
        }

        private static bool SameRun(string[] norm, int a, int b, int size)
        {
            for (int k = 0; k < size; k++)
            {
                if (norm[a + k] != norm[b + k]) return false;
            }
            return true;
        }

        private static string NormalizeToken(string t)
        {
            var sb = new StringBuilder(t.Length);
            foreach (char c in t.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Créditos de legenda que o Whisper inventa no fim ("Legendas por Fulano", "Transcrição: Maria").
        /// Só sai quando é mesmo um crédito: palavra-chave + "por"/"by"/":" + até 5 palavras no fim.
        /// A regra antiga apagava tudo depois de "transcrição", "tradução" ou "legenda" ditados.
        /// </summary>
        public static string StripTrailingCredits(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            return Regex.Replace(text,
                @"(^|[.!?])\s*(?:legendas?\s+(?:por|pela|de|feitas\s+por)|legendado\s+por|legendas?\s*:|transcri(?:ç[ãa]o|to)\s+por|transcri[çc][ãa]o\s*:|tradu(?:ç[ãa]o|zido)\s+por|subtitles?\s+by|captioned\s+by)\s*[:\-]?\s*[\p{L}\.]+(?:\s+[\p{L}\.]+){0,4}\s*$",
                "$1", RegexOptions.IgnoreCase).Trim();
        }
    }
}
