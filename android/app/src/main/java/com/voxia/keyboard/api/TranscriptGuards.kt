package com.voxia.keyboard.api

import android.util.Log
import java.text.Normalizer

/**
 * Proteções para ditados longos, iguais no Windows, no Android e no Mac:
 * - a correção pela IA vai em trechos (a IA omitia frases quando recebia o texto inteiro);
 * - conferência de que o texto corrigido ainda tem as palavras ditadas;
 * - laços de repetição do Whisper ("e o paciente e o paciente e o paciente...");
 * - créditos de legenda inventados no fim, sem apagar frases ditadas.
 */
object TranscriptGuards {
    /** Acima disso a correção é feita em trechos (modos Parágrafos e Linha única). */
    const val SEGMENT_ABOVE_CHARS = 1800
    private const val SEGMENT_TARGET_CHARS = 1200
    private const val SEGMENT_MAX_CHARS = 1600

    private val wordRegex = Regex("[\\p{L}\\p{N}]+")
    private val accentRegex = Regex("\\p{Mn}+")

    /** Divide o texto em trechos de ~1200 caracteres, sempre no fim de uma frase quando possível. */
    fun splitForCorrection(input: String): List<String> {
        val text = input.trim()
        if (text.length <= SEGMENT_ABOVE_CHARS) return listOf(text)
        val parts = mutableListOf<String>()
        var start = 0
        while (text.length - start > SEGMENT_MAX_CHARS) {
            val cut = findBreak(text, start + SEGMENT_TARGET_CHARS / 2, start + SEGMENT_MAX_CHARS, start + SEGMENT_TARGET_CHARS)
            parts.add(text.substring(start, cut).trim())
            start = cut
            while (start < text.length && text[start].isWhitespace()) start++
        }
        if (start < text.length) parts.add(text.substring(start).trim())
        return parts.filter { it.isNotEmpty() }
    }

    private fun findBreak(text: String, lo: Int, hiIn: Int, target: Int): Int {
        val hi = minOf(hiIn, text.length)
        var best = findNear(text, lo, hi, target, ".!?")
        if (best < 0) best = findNear(text, lo, hi, target, ";:")
        if (best < 0) best = findNear(text, lo, hi, target, ",")
        if (best < 0) {
            val sp = text.lastIndexOf(' ', hi - 1)
            best = if (sp > lo) sp else hi
        }
        return best
    }

    private fun findNear(text: String, lo: Int, hi: Int, target: Int, marks: String): Int {
        var best = -1
        var bestDist = Int.MAX_VALUE
        for (i in lo until hi - 1) {
            if (marks.indexOf(text[i]) < 0) continue
            if (!text[i + 1].isWhitespace()) continue // "1.5", "Dr.Fulano" não são fim de frase
            val dist = Math.abs(i - target)
            if (dist < bestDist) {
                bestDist = dist
                best = i + 1
            }
        }
        return best
    }

    fun countWords(text: String): Int = wordRegex.findAll(text).count()

    /**
     * Fração das palavras do ditado que continuam no texto corrigido (0 a 1). Correções de
     * ortografia e de palavras trocadas mexem em poucas palavras; uma frase omitida derruba o valor.
     */
    fun wordCoverage(raw: String, corrected: String): Double {
        val rawWords = words(raw)
        if (rawWords.isEmpty()) return 1.0
        val available = HashMap<String, Int>()
        for (w in words(corrected)) available[w] = (available[w] ?: 0) + 1
        var found = 0
        for (w in rawWords) {
            val c = available[w] ?: 0
            if (c > 0) {
                found++
                available[w] = c - 1
            }
        }
        return found.toDouble() / rawWords.size
    }

    private fun words(text: String): List<String> {
        val plain = accentRegex.replace(Normalizer.normalize(text.lowercase(), Normalizer.Form.NFD), "")
        return wordRegex.findAll(plain).map { it.value }.toList()
    }

    /**
     * Laço de repetição do Whisper: o mesmo trecho de 2 a 15 palavras três vezes seguidas (ou a
     * mesma palavra quatro vezes) fica uma vez só.
     */
    fun collapseRepetitions(input: String): String {
        val text = input.trim()
        val tokens = text.split(Regex("\\s+")).filter { it.isNotEmpty() }
        val n = tokens.size
        if (n < 4) return text
        val norm = tokens.map { t -> t.lowercase().filter { it.isLetterOrDigit() } }
        val out = ArrayList<String>(n)
        var changed = false
        var pos = 0
        while (pos < n) {
            var bestSize = 0
            var bestReps = 0
            var size = 1
            while (size <= 15) {
                val needed = if (size == 1) 4 else 3
                if (pos + size * needed > n) break
                var reps = 1
                while (pos + (reps + 1) * size <= n && sameRun(norm, pos, pos + reps * size, size)) reps++
                if (reps >= needed && norm[pos].isNotEmpty()) {
                    bestSize = size
                    bestReps = reps
                    break
                }
                size++
            }
            if (bestSize > 0) {
                for (k in 0 until bestSize) out.add(tokens[pos + k])
                pos += bestSize * bestReps
                changed = true
            } else {
                out.add(tokens[pos])
                pos++
            }
        }
        if (!changed) return text
        Log.w("TranscriptGuards", "Laço de repetição do Whisper removido.")
        return out.joinToString(" ")
    }

    private fun sameRun(norm: List<String>, a: Int, b: Int, size: Int): Boolean {
        for (k in 0 until size) if (norm[a + k] != norm[b + k]) return false
        return true
    }

    private val creditsRegex = Regex(
        """(^|[.!?])\s*(?:legendas?\s+(?:por|pela|de|feitas\s+por)|legendado\s+por|legendas?\s*:|transcri(?:ç[ãa]o|to)\s+por|transcri[çc][ãa]o\s*:|tradu(?:ç[ãa]o|zido)\s+por|subtitles?\s+by|captioned\s+by)\s*[:\-]?\s*[\p{L}.]+(?:\s+[\p{L}.]+){0,4}\s*$""",
        RegexOption.IGNORE_CASE
    )

    /**
     * Créditos de legenda que o Whisper inventa no fim ("Legendas por Fulano"). Só sai quando é
     * mesmo um crédito; a regra antiga apagava tudo depois de "transcrição" ou "legenda" ditados.
     */
    fun stripTrailingCredits(text: String): String = creditsRegex.replace(text, "$1").trim()
}
