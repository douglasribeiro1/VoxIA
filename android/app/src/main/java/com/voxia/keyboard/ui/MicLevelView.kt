package com.voxia.keyboard.ui

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.util.AttributeSet
import android.view.View

/**
 * Onda do microfone que rola da direita para a esquerda: no silêncio fica só
 * uma fileira de pontinhos; com voz, aparecem barras altas. A cor indica a qualidade.
 */
class MicLevelView @JvmOverloads constructor(
    context: Context, attrs: AttributeSet? = null
) : View(context, attrs) {

    private val bars = 22
    private val levels = FloatArray(bars)
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { strokeCap = Paint.Cap.ROUND }

    var color: Int = 0xFF4ADE80.toInt()
        set(value) { field = value; invalidate() }

    fun push(level: Float) {
        System.arraycopy(levels, 1, levels, 0, bars - 1)
        levels[bars - 1] = level.coerceIn(0f, 1f)
        invalidate()
    }

    fun clear() {
        levels.fill(0f); invalidate()
    }

    override fun onDraw(canvas: Canvas) {
        val w = width.toFloat(); val h = height.toFloat()
        if (w <= 0f || h <= 0f) return
        val step = w / bars
        val stroke = step * 0.55f
        paint.strokeWidth = stroke
        paint.color = color
        val cy = h / 2f
        val maxHalf = h / 2f - stroke / 2f
        for (i in 0 until bars) {
            val x = step * i + step / 2f
            val half = (levels[i] * maxHalf).coerceAtLeast(0.01f)
            // Barras antigas um pouco mais transparentes
            paint.alpha = 110 + (145 * i / (bars - 1))
            canvas.drawLine(x, cy - half, x, cy + half, paint)
        }
    }
}
