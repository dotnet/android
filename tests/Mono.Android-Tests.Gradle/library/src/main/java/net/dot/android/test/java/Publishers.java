package net.dot.android.test.java;

import org.reactivestreams.Publisher;
import org.reactivestreams.Subscriber;
import org.reactivestreams.Subscription;

import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;

public class Publishers {
    private int subscriptions;
    private int cancellations;
    private int itemsSent;
    private long largestRequest;
    private Subscriber<? super Integer> pending;
    private CountDownLatch blockingRequestStarted;
    private CountDownLatch blockingRequestRelease;
    private final AtomicBoolean blockingRequestActive = new AtomicBoolean();
    private final AtomicBoolean blockingCancelOverlappedRequest = new AtomicBoolean();
    private final AtomicBoolean blockingCanceled = new AtomicBoolean();

    public Publisher<Integer> range(int count) {
        return implementation(count);
    }

    public RangePublisher implementation(int count) {
        return new RangePublisher(count);
    }

    public Publisher<Integer> failing() {
        return subscriber -> {
            subscriptions++;
            subscriber.onSubscribe(new Subscription() {
                private boolean done;
                public void request(long n) {
                    largestRequest = Math.max(largestRequest, n);
                    if (done) return;
                    done = true;
                    subscriber.onNext(1);
                    subscriber.onError(new IllegalStateException("publisher failed"));
                }
                public void cancel() { cancellations++; }
            });
        };
    }

    public Publisher<Integer> errorBeforeSubscription() {
        return subscriber -> subscriber.onError(new IllegalStateException("publisher failed before subscription"));
    }

    public Publisher<Integer> blockingRequest() {
        blockingRequestStarted = new CountDownLatch(1);
        blockingRequestRelease = new CountDownLatch(1);
        blockingRequestActive.set(false);
        blockingCancelOverlappedRequest.set(false);
        blockingCanceled.set(false);
        return subscriber -> subscriber.onSubscribe(new Subscription() {
            public void request(long n) {
                blockingRequestActive.set(true);
                blockingRequestStarted.countDown();
                try {
                    blockingRequestRelease.await();
                } catch (InterruptedException e) {
                    Thread.currentThread().interrupt();
                    subscriber.onError(new IllegalStateException("request interrupted", e));
                } finally {
                    blockingRequestActive.set(false);
                }
            }
            public void cancel() {
                if (blockingRequestActive.get()) blockingCancelOverlappedRequest.set(true);
                blockingCanceled.set(true);
            }
        });
    }

    public boolean awaitBlockingRequest() throws InterruptedException {
        return blockingRequestStarted.await(30, TimeUnit.SECONDS);
    }
    public void releaseBlockingRequest() { blockingRequestRelease.countDown(); }
    public boolean wasBlockingCancelOverlappedRequest() { return blockingCancelOverlappedRequest.get(); }
    public boolean wasBlockingCanceled() { return blockingCanceled.get(); }

    public Publisher<Integer> waiting(boolean delaySubscription) {
        return subscriber -> {
            subscriptions++;
            pending = subscriber;
            if (!delaySubscription) completeSubscription();
        };
    }

    public void completeSubscription() {
        Subscriber<? super Integer> subscriber = pending;
        pending = null;
        subscriber.onSubscribe(new Subscription() {
            public void request(long n) { largestRequest = Math.max(largestRequest, n); }
            public void cancel() { cancellations++; }
        });
    }

    public int getSubscriptions() { return subscriptions; }
    public int getCancellations() { return cancellations; }
    public int getItemsSent() { return itemsSent; }
    public long getLargestRequest() { return largestRequest; }

    public class RangePublisher implements Publisher<Integer> {
        private final int count;
        RangePublisher(int count) { this.count = count; }

        public void subscribe(Subscriber<? super Integer> subscriber) {
            subscriptions++;
            subscriber.onSubscribe(new Subscription() {
                private int current;
                private boolean done;
                public void request(long n) {
                    largestRequest = Math.max(largestRequest, n);
                    if (done) return;
                    if (n != 1) throw new IllegalArgumentException("expected bounded demand");
                    if (current < count) {
                        itemsSent++;
                        subscriber.onNext(++current);
                    }
                    if (current == count) {
                        done = true;
                        subscriber.onComplete();
                    }
                }
                public void cancel() { done = true; cancellations++; }
            });
        }
    }
}
