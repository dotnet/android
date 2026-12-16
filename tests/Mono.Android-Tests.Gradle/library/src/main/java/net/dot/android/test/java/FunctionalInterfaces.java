package net.dot.android.test.java;

import androidx.annotation.NonNull;

import java.util.ArrayList;
import java.util.function.Consumer;

public final class FunctionalInterfaces {
    public interface IntTransform {
        int apply(int value);
    }

    private final ArrayList<Consumer<String>> listeners = new ArrayList<>();

    public void addListener(@NonNull Consumer<String> listener) { listeners.add(listener); }
    public void removeListener(@NonNull Consumer<String> listener) { listeners.remove(listener); }

    public void send(@NonNull String message) {
        for (Consumer<String> listener : new ArrayList<>(listeners))
            listener.accept(message);
    }

    public int transform(@NonNull IntTransform transform, int value) { return transform.apply(value); }
}
