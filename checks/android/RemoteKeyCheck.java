package net.novaclassroom.tv;

public final class RemoteKeyCheck {
    public static void main(String[] args) {
        RemoteKeyPolicy p = new RemoteKeyPolicy();
        expect(p.dispatch(8, true, 0), RemoteKeyPolicy.PASS);
        expect(p.dispatch(8, false, 0), RemoteKeyPolicy.PASS);
        p.setMode(RemoteKeyPolicy.CLASSROOM);
        int[] handled = {4, 8, 9, 10, 11, 19, 20, 21, 22, 23, 66, 145, 146, 147, 148, 160};
        for (int key : handled) {
            expect(p.dispatch(key, true, 0), RemoteKeyPolicy.SEND);
            expect(p.dispatch(key, true, 1), RemoteKeyPolicy.CONSUME);
            expect(p.dispatch(key, true, 0), RemoteKeyPolicy.CONSUME);
            expect(p.dispatch(key, false, 0), RemoteKeyPolicy.SEND);
        }
        for (int key : new int[]{3, 7, 12, 24, 25, 67, 164})
            expect(p.dispatch(key, true, 0), RemoteKeyPolicy.PASS);
        expect(p.dispatch(8, true, 0), RemoteKeyPolicy.SEND);
        p.setMode(RemoteKeyPolicy.NONE);
        p.setMode(RemoteKeyPolicy.CLASSROOM);
        expect(p.dispatch(8, true, 1), RemoteKeyPolicy.CONSUME);
        expect(p.dispatch(8, false, 0), RemoteKeyPolicy.CONSUME);
        expect(p.dispatch(8, true, 0), RemoteKeyPolicy.SEND);
        p.focusLost();
        expect(p.dispatch(8, true, 2), RemoteKeyPolicy.PASS);
        expect(p.dispatch(8, false, 0), RemoteKeyPolicy.PASS);
        expect(p.dispatch(8, true, 0), RemoteKeyPolicy.SEND);
        p.setMode(RemoteKeyPolicy.BACK_ONLY);
        expect(p.dispatch(8, false, 0), RemoteKeyPolicy.CONSUME);
        for (int key : new int[]{8, 19, 20, 21, 22, 23, 66, 160}) {
            expect(p.dispatch(key, true, 0), RemoteKeyPolicy.PASS);
            expect(p.dispatch(key, false, 0), RemoteKeyPolicy.PASS);
        }
        expect(p.dispatch(4, true, 0), RemoteKeyPolicy.SEND);
        // Opening the confirmation changes the epoch even when both screens use BACK_ONLY.
        p.setMode(RemoteKeyPolicy.BACK_ONLY);
        expect(p.dispatch(4, true, 1), RemoteKeyPolicy.CONSUME);
        expect(p.dispatch(4, false, 0), RemoteKeyPolicy.CONSUME);
        expect(p.dispatch(4, true, 0), RemoteKeyPolicy.SEND);
        expect(p.dispatch(4, false, 0), RemoteKeyPolicy.SEND);
        System.out.println("PASS Android key routing policy: native/system isolation, repeated and retained keys");
    }

    private static void expect(int actual, int expected) {
        if (actual != expected) throw new AssertionError("routing " + actual + " versus " + expected);
    }
}
