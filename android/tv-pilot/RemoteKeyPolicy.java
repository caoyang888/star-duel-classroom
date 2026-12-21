package net.novaclassroom.tv;

import java.util.HashSet;
import java.util.Set;

// Android KeyEvent numeric constants. Keep in sync with the C# contract test.
final class RemoteKeyPolicy {
    static final int PASS = 0, SEND = 1, CONSUME = 2;
    private final Set<Integer> ownedDown = new HashSet<>();
    private final Set<Integer> forwardedDown = new HashSet<>();
    private boolean enabled;

    void setEnabled(boolean capture) {
        enabled = capture;
        if (!capture) forwardedDown.clear();
    }

    void focusLost() {
        // An old repeat cannot become a new first press after regaining focus.
        ownedDown.clear();
        forwardedDown.clear();
    }

    int dispatch(int code, boolean down, int repeats) {
        if (!isClassroomKey(code)) return PASS;
        if (down) {
            if (ownedDown.contains(code)) return CONSUME;
            if (!enabled || repeats != 0) return PASS;
            ownedDown.add(code);
            forwardedDown.add(code);
            return SEND;
        }
        if (!ownedDown.remove(code)) return PASS;
        return forwardedDown.remove(code) && enabled ? SEND : CONSUME;
    }

    private static boolean isClassroomKey(int code) {
        return code == 4 || (code >= 8 && code <= 11) || (code >= 19 && code <= 23) ||
            code == 66 || (code >= 145 && code <= 148) || code == 160;
    }
}
