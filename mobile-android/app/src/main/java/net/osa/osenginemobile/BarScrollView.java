package net.osa.osenginemobile;

import android.content.Context;
import android.util.AttributeSet;
import android.widget.ScrollView;

/**
 * ScrollView whose always-visible bar is shown only when the content really does not fit;
 * a long drag down from the very top calls the pull listener (pull to refresh).
 */
public class BarScrollView extends ScrollView {
    private Runnable pullListener;
    private float pullStart = -1;

    void setOnPullListener(Runnable listener) { pullListener = listener; }

    @Override public boolean onTouchEvent(android.view.MotionEvent event) {
        if (pullListener != null) {
            switch (event.getActionMasked()) {
                case android.view.MotionEvent.ACTION_DOWN:
                    pullStart = getScrollY() == 0 ? event.getY() : -1;
                    break;
                case android.view.MotionEvent.ACTION_MOVE:
                    if (pullStart < 0 && getScrollY() == 0) pullStart = event.getY();
                    else if (getScrollY() > 0) pullStart = -1;
                    break;
                case android.view.MotionEvent.ACTION_UP:
                    if (pullStart >= 0 && getScrollY() == 0
                        && event.getY() - pullStart > 96 * getResources().getDisplayMetrics().density) pullListener.run();
                    pullStart = -1;
                    break;
                case android.view.MotionEvent.ACTION_CANCEL:
                    pullStart = -1;
                    break;
                default:
                    break;
            }
        }
        return super.onTouchEvent(event);
    }

    public BarScrollView(Context context) { super(context); }
    public BarScrollView(Context context, AttributeSet attrs) { super(context, attrs); }
    public BarScrollView(Context context, AttributeSet attrs, int style) { super(context, attrs, style); }

    @Override protected void onLayout(boolean changed, int left, int top, int right, int bottom) {
        super.onLayout(changed, left, top, right, bottom);
        refreshBar();
    }

    @Override protected void onSizeChanged(int w, int h, int oldw, int oldh) {
        super.onSizeChanged(w, h, oldw, oldh);
        refreshBar();
    }

    private void refreshBar() {
        android.view.View child = getChildCount() == 0 ? null : getChildAt(0);
        boolean scrollable = child != null && child.getHeight() > getHeight() - getPaddingTop() - getPaddingBottom();
        if (isVerticalScrollBarEnabled() != scrollable) setVerticalScrollBarEnabled(scrollable);
    }
}
