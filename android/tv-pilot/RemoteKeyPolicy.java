package net.novaclassroom.tv;

import java.util.HashSet;
import java.util.Set;

// Android KeyEvent numeric constants. Keep in sync with the C# contract test.
final class RemoteKeyPolicy {
    static final int PASS = 0, SEND = 1, CONSUME = 2;
    static final int NONE = 0, CLASSROOM = 1, BACK_ONLY = 2;
    private final Set<Integer> ownedDown = new HashSet<>();
    private final Set<Integer> forwardedDown = new HashSet<>();
    private int mode;

    void setMode(int capture) {
        // A mode/epoch change must not send an up into a different input owner.
        forwardedDown.clear();
        mode = capture;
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
            if (!captures(code) || repeats != 0) return PASS;
            ownedDown.add(code);
            forwardedDown.add(code);
            return SEND;
        }
        if (!ownedDown.remove(code)) return PASS;
        return forwardedDown.remove(code) && captures(code) ? SEND : CONSUME;
    }

    private boolean captures(int code) {
        return mode == CLASSROOM || (mode == BACK_ONLY && code == 4);
    }

    private static boolean isClassroomKey(int code) {
        return code == 4 || (code >= 8 && code <= 11) || (code >= 19 && code <= 23) ||
            code == 66 || (code >= 145 && code <= 148) || code == 160;
    }
}
