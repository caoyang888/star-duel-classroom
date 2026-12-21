package net.novaclassroom.tv;

import android.view.KeyEvent;
import com.unity3d.player.UnityPlayer;
import com.unity3d.player.UnityPlayerActivity;

/** Opt-in Unity Player Activity for the Android TV pilot only. */
public final class NovaTvActivity extends UnityPlayerActivity {
    private final RemoteKeyPolicy keys = new RemoteKeyPolicy();
    private String target;
    private long epoch;

    // JNI call originates on Unity's C# thread; activate on Android's UI thread.
    public void novaConfigureRemote(final String objectName, final long version, final boolean enabled) {
        runOnUiThread(() -> {
            if (version < epoch) return;
            epoch = version;
            target = enabled ? objectName : null;
            keys.setEnabled(enabled && target != null);
        });
    }

    @Override public boolean dispatchKeyEvent(KeyEvent event) {
        final int action = event.getAction();
        if (action == KeyEvent.ACTION_UP || action == KeyEvent.ACTION_DOWN) {
            final boolean down = action == KeyEvent.ACTION_DOWN;
            int route = keys.dispatch(event.getKeyCode(), down, event.getRepeatCount());
            if (route == RemoteKeyPolicy.SEND && target != null) {
                UnityPlayer.UnitySendMessage(target, "OnNovaAndroidRemote",
                    epoch + ":" + event.getKeyCode() + ":" + (down ? "1" : "0"));
            }
            if (route != RemoteKeyPolicy.PASS) return true;
        }
        // Leave text entry, Android system shortcuts and unsupported keys alone.
        return super.dispatchKeyEvent(event);
    }

    @Override public void onWindowFocusChanged(boolean focused) {
        super.onWindowFocusChanged(focused);
        if (!focused) {
            keys.focusLost();
            if (target != null)
                UnityPlayer.UnitySendMessage(target, "OnNovaAndroidRemote", epoch + ":reset");
        }
    }
}
