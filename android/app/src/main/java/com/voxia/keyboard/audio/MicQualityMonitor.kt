package com.voxia.keyboard.audio

import kotlin.math.log10

/**
 * Acompanha o pico do microfone durante a gravação e diz, em linguagem simples,
 * se a voz está sendo bem captada. Recebe uma amostra a cada ~50 ms.
 */
class MicQualityMonitor {

    enum class Quality { STARTING, NO_SIGNAL, SILENCE, LOW, GOOD, TOO_LOUD }

    private val window = ArrayDeque<Int>()      // últimos ~2 s de picos
    private var samples = 0
    private var maxEver = 0
    private var lastClipTick = -1000

    fun reset() {
        window.clear(); samples = 0; maxEver = 0; lastClipTick = -1000
    }

    /** Converte o pico bruto (0..32767) numa altura de barra 0..1, em escala logarítmica. */
    fun levelOf(peak: Int): Float {
        if (peak <= NOISE_FLOOR) return 0f
        val v = log10(peak / NOISE_FLOOR.toFloat()) / log10(FULL_SCALE / NOISE_FLOOR.toFloat())
        return v.coerceIn(0f, 1f)
    }

    fun push(peak: Int): Quality {
        samples++
        if (peak > maxEver) maxEver = peak
        if (peak >= CLIP_PEAK) lastClipTick = samples
        window.addLast(peak)
        while (window.size > WINDOW) window.removeFirst()
        return quality()
    }

    fun quality(): Quality {
        if (samples < 12) return Quality.STARTING               // primeiros ~0,6 s
        val recentMax = window.maxOrNull() ?: 0
        // Microfone mudo/bloqueado: só zeros ou ruído minúsculo desde o início
        if (maxEver <= DEAD_PEAK && samples >= 40) return Quality.NO_SIGNAL
        if (samples - lastClipTick < 30) return Quality.TOO_LOUD
        if (recentMax >= GOOD_PEAK) return Quality.GOOD
        if (recentMax >= LOW_PEAK) return Quality.LOW
        // Sem voz nos últimos 2 s: se nunca houve voz depois de ~3 s, avisa
        if (maxEver < LOW_PEAK && samples >= 60) return Quality.NO_SIGNAL
        return Quality.SILENCE
    }

    companion object {
        /** Mensagem curta para o usuário durante a gravação. */
        fun message(q: Quality): String = when (q) {
            Quality.STARTING -> "🎙 Gravando… pode falar"
            Quality.GOOD -> "🟢 Captando bem sua voz · toque para finalizar"
            Quality.LOW -> "🟡 Áudio baixo · fale mais perto ou mais alto"
            Quality.TOO_LOUD -> "🟠 Áudio alto demais · afaste um pouco o microfone"
            Quality.SILENCE -> "🎙 Gravando… (silêncio)"
            Quality.NO_SIGNAL -> "🔴 Microfone não está captando som! Verifique e grave de novo"
        }

        /** Cor das barras e do texto para cada qualidade. */
        fun color(q: Quality): Int = when (q) {
            Quality.GOOD -> 0xFF16A34A.toInt()
            Quality.LOW, Quality.TOO_LOUD -> 0xFFD97706.toInt()
            Quality.NO_SIGNAL -> 0xFFDC2626.toInt()
            Quality.STARTING, Quality.SILENCE -> 0xFF5E636E.toInt()
        }

        const val NOISE_FLOOR = 40
        const val FULL_SCALE = 24000
        const val DEAD_PEAK = 12
        const val LOW_PEAK = 700
        const val GOOD_PEAK = 2500
        const val CLIP_PEAK = 32000
        private const val WINDOW = 40
    }
}
