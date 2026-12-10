package net.dot.android.test.java;

import com.google.common.util.concurrent.ListenableFuture;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.Callable;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.Executor;
import java.util.concurrent.FutureTask;

// Java futures, awaited from C# with the generated `*Async` members.
public class Futures {
    private ListenableFuture<Void> pending;

    public ListenableFuture<String> greet(String name) {
        return start(() -> "Hello, " + name);
    }

    public ListenableFuture<Integer> fail(String message) {
        return start(() -> {
            throw new IllegalStateException(message);
        });
    }

    // Does not complete until it is canceled.
    public ListenableFuture<Void> waitForever() {
        pending = new TaskFuture<>(() -> null);
        return pending;
    }

    // Does not complete, and cancel throws.
    public ListenableFuture<Void> failToCancel() {
        return new TaskFuture<Void>(() -> null) {
            @Override
            public boolean cancel(boolean mayInterruptIfRunning) {
                throw new IllegalStateException("cannot cancel");
            }
        };
    }

    public boolean isPendingCancelled() {
        return pending != null && pending.isCancelled();
    }

    public boolean cancelPending() {
        return pending.cancel(true);
    }

    public CompletableFuture<Integer> add(int a, int b) {
        return CompletableFuture.supplyAsync(() -> a + b);
    }

    public CompletableFuture<Integer> divide(int a, int b) {
        return CompletableFuture.supplyAsync(() -> a / b);
    }

    private static <V> ListenableFuture<V> start(Callable<V> callable) {
        TaskFuture<V> future = new TaskFuture<>(callable);
        new Thread(future).start();
        return future;
    }

    // A small ListenableFuture, so that the library does not need all of Guava.
    private static class TaskFuture<V> extends FutureTask<V> implements ListenableFuture<V> {
        private final List<Runnable> listeners = new ArrayList<>();

        TaskFuture(Callable<V> callable) {
            super(callable);
        }

        @Override
        public void addListener(Runnable listener, Executor executor) {
            synchronized (listeners) {
                if (!isDone()) {
                    listeners.add(() -> executor.execute(listener));
                    return;
                }
            }
            executor.execute(listener);
        }

        @Override
        protected void done() {
            List<Runnable> run;
            synchronized (listeners) {
                run = new ArrayList<>(listeners);
                listeners.clear();
            }
            for (Runnable listener : run)
                listener.run();
        }
    }
}
