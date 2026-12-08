package de.blinkt.openvpn.minab

import android.content.Context
import android.util.AttributeSet
import android.view.View
import android.view.ViewGroup
import kotlin.math.max

/**
 * Lightweight wrapping ViewGroup for multi-row category chips.
 * Supports horizontal/vertical spacing, MarginLayoutParams, wrap_content, and RTL direction.
 */
class MinabFlowLayout @JvmOverloads constructor(
    context: Context,
    attrs: AttributeSet? = null,
    defStyleAttr: Int = 0
) : ViewGroup(context, attrs, defStyleAttr) {

    var horizontalSpacing: Int = dp(6)
        set(value) {
            if (field != value) {
                field = value
                requestLayout()
            }
        }

    var verticalSpacing: Int = dp(6)
        set(value) {
            if (field != value) {
                field = value
                requestLayout()
            }
        }

    private fun dp(value: Int): Int =
        (value * resources.displayMetrics.density).toInt()

    override fun generateLayoutParams(attrs: AttributeSet?): LayoutParams =
        MarginLayoutParams(context, attrs)

    override fun generateDefaultLayoutParams(): LayoutParams =
        MarginLayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT)

    override fun generateLayoutParams(p: LayoutParams?): LayoutParams =
        if (p is MarginLayoutParams) MarginLayoutParams(p) else MarginLayoutParams(p)

    override fun checkLayoutParams(p: LayoutParams?): Boolean =
        p is MarginLayoutParams

    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        val widthMode = MeasureSpec.getMode(widthMeasureSpec)
        val widthSize = MeasureSpec.getSize(widthMeasureSpec)
        val heightMode = MeasureSpec.getMode(heightMeasureSpec)
        val heightSize = MeasureSpec.getSize(heightMeasureSpec)

        val maxAvailWidth = if (widthMode == MeasureSpec.UNSPECIFIED) {
            Int.MAX_VALUE
        } else {
            max(0, widthSize - paddingLeft - paddingRight)
        }

        var lineWidth = 0
        var lineHeight = 0
        var totalHeight = paddingTop + paddingBottom
        var maxUsedWidth = 0

        for (i in 0 until childCount) {
            val child = getChildAt(i)
            if (child.visibility == View.GONE) continue

            measureChildWithMargins(child, widthMeasureSpec, 0, heightMeasureSpec, 0)
            val lp = child.layoutParams as MarginLayoutParams
            val childW = child.measuredWidth + lp.leftMargin + lp.rightMargin
            val childH = child.measuredHeight + lp.topMargin + lp.bottomMargin

            val needSpacing = if (lineWidth > 0) horizontalSpacing else 0
            if (lineWidth > 0 && lineWidth + needSpacing + childW > maxAvailWidth) {
                totalHeight += lineHeight + verticalSpacing
                maxUsedWidth = max(maxUsedWidth, lineWidth)
                lineWidth = childW
                lineHeight = childH
            } else {
                lineWidth += needSpacing + childW
                lineHeight = max(lineHeight, childH)
            }
        }

        if (lineWidth > 0 || lineHeight > 0) {
            totalHeight += lineHeight
            maxUsedWidth = max(maxUsedWidth, lineWidth)
        }

        val desiredWidth = maxUsedWidth + paddingLeft + paddingRight
        val finalWidth = when (widthMode) {
            MeasureSpec.EXACTLY -> widthSize
            MeasureSpec.AT_MOST -> desiredWidth.coerceAtMost(widthSize)
            else -> desiredWidth
        }

        val finalHeight = when (heightMode) {
            MeasureSpec.EXACTLY -> heightSize
            MeasureSpec.AT_MOST -> totalHeight.coerceAtMost(heightSize)
            else -> totalHeight
        }

        setMeasuredDimension(finalWidth, finalHeight)
    }

    override fun onLayout(changed: Boolean, l: Int, t: Int, r: Int, b: Int) {
        val isRtl = layoutDirection == View.LAYOUT_DIRECTION_RTL
        val availWidth = r - l - paddingLeft - paddingRight

        var lineX = 0
        var curTop = paddingTop
        var lineHeight = 0
        val lineChildren = ArrayList<View>()

        fun flushLine() {
            if (lineChildren.isEmpty()) return
            var xOffset = if (isRtl) (r - l - paddingRight) else paddingLeft
            for (idx in lineChildren.indices) {
                val child = lineChildren[idx]
                val lp = child.layoutParams as MarginLayoutParams
                val cw = child.measuredWidth
                val ch = child.measuredHeight
                val childTop = curTop + lp.topMargin + ((lineHeight - (ch + lp.topMargin + lp.bottomMargin)) / 2).coerceAtLeast(0)
                if (isRtl) {
                    val childRight = xOffset - lp.rightMargin
                    val childLeft = childRight - cw
                    child.layout(childLeft, childTop, childRight, childTop + ch)
                    xOffset = childLeft - lp.leftMargin - horizontalSpacing
                } else {
                    val childLeft = xOffset + lp.leftMargin
                    val childRight = childLeft + cw
                    child.layout(childLeft, childTop, childRight, childTop + ch)
                    xOffset = childRight + lp.rightMargin + horizontalSpacing
                }
            }
            curTop += lineHeight + verticalSpacing
            lineChildren.clear()
            lineX = 0
            lineHeight = 0
        }

        for (i in 0 until childCount) {
            val child = getChildAt(i)
            if (child.visibility == View.GONE) continue
            val lp = child.layoutParams as MarginLayoutParams
            val childW = child.measuredWidth + lp.leftMargin + lp.rightMargin
            val childH = child.measuredHeight + lp.topMargin + lp.bottomMargin
            val spacing = if (lineChildren.isEmpty()) 0 else horizontalSpacing
            if (lineChildren.isNotEmpty() && lineX + spacing + childW > availWidth) {
                flushLine()
            }
            lineX += (if (lineChildren.isEmpty()) 0 else horizontalSpacing) + childW
            lineHeight = max(lineHeight, childH)
            lineChildren.add(child)
        }
        flushLine()
    }
}
