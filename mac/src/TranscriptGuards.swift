import Foundation

/// Proteções para ditados longos, iguais no Windows, no Android e no Mac:
/// - a correção pela IA vai em trechos (a IA omitia frases quando recebia o texto inteiro);
/// - conferência de que o texto corrigido ainda tem as palavras ditadas;
/// - laços de repetição do Whisper ("e o paciente e o paciente e o paciente...");
/// - créditos de legenda inventados no fim, sem apagar frases ditadas.
public enum TranscriptGuards {
    /// Acima disso a correção é feita em trechos (modos Parágrafos e Linha única).
    public static let segmentAboveChars = 1800
    private static let segmentTargetChars = 1200
    private static let segmentMaxChars = 1600

    /// Divide o texto em trechos de ~1200 caracteres, sempre no fim de uma frase quando possível.
    public static func splitForCorrection(_ input: String) -> [String] {
        let text = Array(input.trimmingCharacters(in: .whitespacesAndNewlines))
        if text.count <= segmentAboveChars { return [String(text)] }
        var parts: [String] = []
        var start = 0
        while text.count - start > segmentMaxChars {
            let cut = findBreak(text, lo: start + segmentTargetChars / 2, hi: start + segmentMaxChars, target: start + segmentTargetChars)
            parts.append(String(text[start..<cut]).trimmingCharacters(in: .whitespacesAndNewlines))
            start = cut
            while start < text.count && text[start].isWhitespace { start += 1 }
        }
        if start < text.count { parts.append(String(text[start...]).trimmingCharacters(in: .whitespacesAndNewlines)) }
        return parts.filter { !$0.isEmpty }
    }

    private static func findBreak(_ text: [Character], lo: Int, hi hiIn: Int, target: Int) -> Int {
        let hi = min(hiIn, text.count)
        var best = findNear(text, lo: lo, hi: hi, target: target, marks: ".!?")
        if best < 0 { best = findNear(text, lo: lo, hi: hi, target: target, marks: ";:") }
        if best < 0 { best = findNear(text, lo: lo, hi: hi, target: target, marks: ",") }
        if best < 0 {
            var sp = hi - 1
            while sp > lo && text[sp] != " " { sp -= 1 }
            best = sp > lo ? sp : hi
        }
        return best
    }

    private static func findNear(_ text: [Character], lo: Int, hi: Int, target: Int, marks: String) -> Int {
        var best = -1
        var bestDist = Int.max
        var i = lo
        while i < hi - 1 {
            // "1.5", "Dr.Fulano" não são fim de frase
            if marks.contains(text[i]) && text[i + 1].isWhitespace {
                let dist = abs(i - target)
                if dist < bestDist { bestDist = dist; best = i + 1 }
            }
            i += 1
        }
        return best
    }

    public static func countWords(_ text: String) -> Int { return words(text).count }

    /// Fração das palavras do ditado que continuam no texto corrigido (0 a 1). Correções de
    /// ortografia e de palavras trocadas mexem em poucas palavras; uma frase omitida derruba o valor.
    public static func wordCoverage(raw: String, corrected: String) -> Double {
        let rawWords = words(raw)
        if rawWords.isEmpty { return 1.0 }
        var available: [String: Int] = [:]
        for w in words(corrected) { available[w, default: 0] += 1 }
        var found = 0
        for w in rawWords {
            if let c = available[w], c > 0 {
                found += 1
                available[w] = c - 1
            }
        }
        return Double(found) / Double(rawWords.count)
    }

    private static func words(_ text: String) -> [String] {
        let plain = text.folding(options: [.diacriticInsensitive, .caseInsensitive], locale: Locale(identifier: "pt_BR")).lowercased()
        return plain.components(separatedBy: CharacterSet.alphanumerics.inverted).filter { !$0.isEmpty }
    }

    /// Laço de repetição do Whisper: o mesmo trecho de 2 a 15 palavras três vezes seguidas (ou a
    /// mesma palavra quatro vezes) fica uma vez só.
    public static func collapseRepetitions(_ input: String) -> String {
        let text = input.trimmingCharacters(in: .whitespacesAndNewlines)
        let tokens = text.split(whereSeparator: { $0.isWhitespace }).map(String.init)
        let n = tokens.count
        if n < 4 { return text }
        let norm = tokens.map { String($0.lowercased().filter { $0.isLetter || $0.isNumber }) }
        var out: [String] = []
        var changed = false
        var pos = 0
        while pos < n {
            var bestSize = 0, bestReps = 0
            var size = 1
            while size <= 15 {
                let needed = size == 1 ? 4 : 3
                if pos + size * needed > n { break }
                var reps = 1
                while pos + (reps + 1) * size <= n && sameRun(norm, pos, pos + reps * size, size) { reps += 1 }
                if reps >= needed && !norm[pos].isEmpty {
                    bestSize = size
                    bestReps = reps
                    break
                }
                size += 1
            }
            if bestSize > 0 {
                out.append(contentsOf: tokens[pos..<(pos + bestSize)])
                pos += bestSize * bestReps
                changed = true
            } else {
                out.append(tokens[pos])
                pos += 1
            }
        }
        if !changed { return text }
        Logger.info("Whisper repetition loop removed from the transcript.")
        return out.joined(separator: " ")
    }

    private static func sameRun(_ norm: [String], _ a: Int, _ b: Int, _ size: Int) -> Bool {
        for k in 0..<size where norm[a + k] != norm[b + k] { return false }
        return true
    }

    /// Créditos de legenda que o Whisper inventa no fim ("Legendas por Fulano"). Só sai quando é
    /// mesmo um crédito; a regra antiga apagava tudo depois de "transcrição" ou "legenda" ditados.
    public static func stripTrailingCredits(_ text: String) -> String {
        let pattern = "(?i)(^|[.!?])\\s*(?:legendas?\\s+(?:por|pela|de|feitas\\s+por)|legendado\\s+por|legendas?\\s*:|transcri(?:ç[ãa]o|to)\\s+por|transcri[çc][ãa]o\\s*:|tradu(?:ç[ãa]o|zido)\\s+por|subtitles?\\s+by|captioned\\s+by)\\s*[:\\-]?\\s*[\\p{L}.]+(?:\\s+[\\p{L}.]+){0,4}\\s*$"
        return text.replacingOccurrences(of: pattern, with: "$1", options: .regularExpression)
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }
}
