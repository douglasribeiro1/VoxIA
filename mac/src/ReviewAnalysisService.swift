import Foundation

/// Trecho realçado na janela de revisão de alta precisão.
public final class ReviewMark {
    public enum Kind { case changed, doubt }   // changed: a IA trocou o que o Whisper ouviu; doubt: a IA desconfia
    public var range: NSRange
    public var text: String
    public var kind: Kind
    public var original: String
    public var suggestion: String
    public var reason: String

    init(range: NSRange, text: String, kind: Kind, original: String = "", suggestion: String = "", reason: String = "") {
        self.range = range; self.text = text; self.kind = kind
        self.original = original; self.suggestion = suggestion; self.reason = reason
    }
}

/// Encontra o que conferir: o que a IA mudou em relação ao Whisper (comparação palavra a palavra)
/// e o que a própria IA aponta como duvidoso.
public enum ReviewAnalysisService {
    private static let endpoint = URL(string: "https://api.groq.com/openai/v1/chat/completions")!
    private static let wordRegex = try! NSRegularExpression(pattern: "[\\p{L}\\p{N}][\\p{L}\\p{N}'\\-]*")

    private struct Token { let range: NSRange; let key: String }

    public static func analyze(raw: String, finalText: String) async -> [ReviewMark] {
        var marks = diffMarks(raw: raw, finalText: finalText)
        let doubts = await askDoubts(raw: raw, finalText: finalText)
        merge(&marks, doubts, finalText: finalText)
        return marks.sorted { $0.range.location < $1.range.location }
    }

    private static func tokens(_ text: String) -> [Token] {
        let ns = text as NSString
        return wordRegex.matches(in: text, range: NSRange(location: 0, length: ns.length)).map {
            Token(range: $0.range, key: ns.substring(with: $0.range).folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil))
        }
    }

    static func diffMarks(raw: String, finalText: String) -> [ReviewMark] {
        let a = tokens(raw), b = tokens(finalText)
        let n = a.count, m = b.count
        guard m > 0, n <= 3000, m <= 3000 else { return [] }
        var lcs = [[Int]](repeating: [Int](repeating: 0, count: m + 1), count: n + 1)
        if n > 0 {
            for i in stride(from: n - 1, through: 0, by: -1) {
                for j in stride(from: m - 1, through: 0, by: -1) {
                    lcs[i][j] = a[i].key == b[j].key ? lcs[i + 1][j + 1] + 1 : max(lcs[i + 1][j], lcs[i][j + 1])
                }
            }
        }
        let rawNS = raw as NSString, finalNS = finalText as NSString
        var result: [ReviewMark] = []
        var x = 0, y = 0
        while x < n || y < m {
            if x < n && y < m && a[x].key == b[y].key { x += 1; y += 1; continue }
            let ax = x, by = y
            while x < n || y < m {
                if x < n && y < m && a[x].key == b[y].key { break }
                if y < m && (x >= n || lcs[x][y + 1] >= lcs[x + 1][y]) { y += 1 } else { x += 1 }
            }
            if y > by {
                let start = b[by].range.location
                let end = b[y - 1].range.location + b[y - 1].range.length
                let r = NSRange(location: start, length: end - start)
                var original = ""
                if x > ax {
                    let os = a[ax].range.location
                    original = rawNS.substring(with: NSRange(location: os, length: a[x - 1].range.location + a[x - 1].range.length - os))
                }
                result.append(ReviewMark(range: r, text: finalNS.substring(with: r), kind: .changed, original: original,
                                         reason: original.isEmpty ? "A IA acrescentou esta palavra." : "A IA trocou o que o Whisper ouviu."))
            }
        }
        return result
    }

    private static func merge(_ marks: inout [ReviewMark], _ doubts: [ReviewMark], finalText: String) {
        let ns = finalText as NSString
        for d in doubts {
            var search = NSRange(location: 0, length: ns.length)
            var found: NSRange?
            while search.length > 0 {
                let r = ns.range(of: d.text, options: .caseInsensitive, range: search)
                if r.location == NSNotFound { break }
                if !marks.contains(where: { $0.kind == .doubt && NSIntersectionRange($0.range, r).length > 0 }) { found = r; break }
                search = NSRange(location: r.location + 1, length: ns.length - r.location - 1)
            }
            guard let r = found else { continue }
            if let o = marks.first(where: { NSIntersectionRange($0.range, r).length > 0 }) {
                o.reason += " " + d.reason
                if o.suggestion.isEmpty { o.suggestion = d.suggestion }
                o.kind = .doubt
                continue
            }
            d.range = r
            d.text = ns.substring(with: r)
            marks.append(d)
        }
    }

    private static func askDoubts(raw: String, finalText: String) async -> [ReviewMark] {
        let apiKey = SecureCredentialService.getApiKey()
        guard !apiKey.isEmpty, !finalText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return [] }
        let system = """
        Você revisa ditados transcritos por reconhecimento de voz (Whisper) e depois corrigidos por uma IA. Sua tarefa NÃO é reescrever: é apontar trechos do TEXTO FINAL que provavelmente estão errados, para uma pessoa conferir. Aponte: palavras que não existem ou parecem mal ouvidas; termos técnicos, nomes próprios, medicamentos ou siglas que não se encaixam; palavras que não fazem sentido no contexto da frase; números, doses ou datas suspeitos. Não aponte estilo, pontuação nem acentuação. Se estiver tudo certo, devolva lista vazia. Cada "trecho" deve ser copiado EXATAMENTE como aparece no TEXTO FINAL (uma a quatro palavras). Responda somente JSON no formato {"duvidas":[{"trecho":"...","motivo":"frase curta","sugestao":"provável forma correta ou vazio"}]}.
        """
        let user = "TEXTO DO WHISPER (o que foi ouvido):\n\(raw)\n\nTEXTO FINAL (corrigido pela IA):\n\(finalText)"
        let payload: [String: Any] = [
            "model": SettingsService.current.correctionModel,
            "temperature": 0.0,
            "max_tokens": 2048,
            "response_format": ["type": "json_object"],
            "messages": [["role": "system", "content": system], ["role": "user", "content": user]]
        ]
        var req = URLRequest(url: endpoint)
        req.httpMethod = "POST"
        req.timeoutInterval = 40
        req.setValue("Bearer \(apiKey)", forHTTPHeaderField: "Authorization")
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        do {
            req.httpBody = try JSONSerialization.data(withJSONObject: payload)
            let (data, resp) = try await URLSession.shared.data(for: req)
            guard (resp as? HTTPURLResponse)?.statusCode == 200,
                  let json = try JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let choices = json["choices"] as? [[String: Any]],
                  let msg = choices.first?["message"] as? [String: Any],
                  var content = msg["content"] as? String else { return [] }
            if let s = content.firstIndex(of: "{"), let e = content.lastIndex(of: "}") { content = String(content[s...e]) }
            guard let parsed = try JSONSerialization.jsonObject(with: Data(content.utf8)) as? [String: Any],
                  let items = parsed["duvidas"] as? [[String: Any]] else { return [] }
            let list: [ReviewMark] = items.compactMap { it in
                let t = ((it["trecho"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                guard !t.isEmpty, t.count <= 80 else { return nil }
                return ReviewMark(range: NSRange(location: 0, length: 0), text: t, kind: .doubt,
                                  suggestion: (it["sugestao"] as? String) ?? "", reason: (it["motivo"] as? String) ?? "")
            }
            Logger.info("Review: AI flagged \(list.count) doubtful passages.")
            return list
        } catch {
            Logger.error("Review: AI doubt analysis failed: \(error.localizedDescription)")
            return []
        }
    }
}
