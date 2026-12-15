package net.dot.android.test.java;

public final class HighArityCallbacks {
    public static int invoke(HighArityCallback callback) {
        callback.record(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17);
        return callback.sum(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17);
    }
}
